using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CourseRegistration.Functions.Infrastructure;
using CourseRegistration.Functions.Models;
using Dapper;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace CourseRegistration.Functions.Functions;

/// <summary>
/// Saves the final result of a registration in ONE transaction (all or nothing).
/// - Duplicates/retries: an already finalized request is returned unchanged.
/// - Last seat: taken with an atomic UPDATE ... WHERE EnrolledCount &lt; MaxCapacity.
/// - Same student, two requests: the student row is locked, so commits run one at a time.
/// </summary>
public class CommitRegistration(ILogger<CommitRegistration> logger)
{
    private const string OperationName = "CommitRegistration";

    [Function(OperationName)]
    public async Task<HttpResponseData> Run(
        [HttpTrigger(AuthorizationLevel.Function, "post")] HttpRequestData request)
    {
        try
        {
            var input = await HttpJson.ReadBodyAsync<CommitRegistrationInput>(request);
            if (string.IsNullOrWhiteSpace(input.RegistrationId))
            {
                throw new PermanentFailureException("registrationId is required.");
            }

            var registrationId = input.RegistrationId;
            var isRequestRejection = !string.IsNullOrWhiteSpace(input.RequestRejectionReason);

            if (!isRequestRejection && (string.IsNullOrWhiteSpace(input.StudentId) || string.IsNullOrWhiteSpace(input.Semester)))
            {
                throw new PermanentFailureException("studentId and semester are required to commit course decisions.");
            }

            await using var connection = await Db.OpenAsync();
            await FaultInjector.ThrowIfInjectedAsync(connection, registrationId, OperationName);

            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
            try
            {
                // 1. Lock the request row. Only a PROCESSING request can be committed.
                var currentStatus = await connection.QuerySingleOrDefaultAsync<string>(
                    "SELECT Status FROM RegistrationRequests WITH (UPDLOCK, HOLDLOCK) WHERE RegistrationId = @registrationId;",
                    new { registrationId }, transaction);

                if (currentStatus is null)
                {
                    throw new PermanentFailureException($"Registration {registrationId} was not recorded by ParseRequest.");
                }

                if (currentStatus != "PROCESSING")
                {
                    await transaction.RollbackAsync();
                    var stored = await LoadStoredResultAsync(connection, registrationId, currentStatus);
                    logger.LogWarning("{RegistrationId} is already {Status}; nothing was changed.", registrationId, currentStatus);
                    return await HttpJson.OkAsync(request, stored);
                }

                // 2. Decide the final outcome of every course
                var finalDecisions = isRequestRejection
                    ? RejectAll(input.Courses, input.RequestRejectionReason!)
                    : await ApplyDecisionsAsync(connection, transaction, input);

                var approvedCount = finalDecisions.Count(d => d.Approved);
                var status = approvedCount == 0 ? "REJECTED"
                    : approvedCount == finalDecisions.Count ? "APPROVED"
                    : "PARTIALLY_APPROVED";

                var rejectionReason = isRequestRejection ? Fit(input.RequestRejectionReason, 200)
                    : approvedCount == 0 ? "ALL_COURSES_REJECTED"
                    : null;

                // 3. Save the per-course results (replacing any left over from an earlier failed attempt)
                await connection.ExecuteAsync(
                    "DELETE FROM RegistrationItems WHERE RegistrationId = @registrationId;",
                    new { registrationId }, transaction);

                await connection.ExecuteAsync(
                    """
                    INSERT INTO RegistrationItems (RegistrationId, ItemNo, CourseId, SectionId, Status, RejectionReason)
                    VALUES (@RegistrationId, @ItemNo, @CourseId, @SectionId, @Status, @RejectionReason);
                    """,
                    finalDecisions.Select(d => new
                    {
                        RegistrationId = registrationId,
                        d.ItemNo,
                        CourseId = Fit(d.CourseId, 20),
                        SectionId = Fit(d.SectionId, 10),
                        Status = d.Approved ? "APPROVED" : "REJECTED",
                        RejectionReason = d.Approved ? null : Fit(d.Reason, 50)
                    }),
                    transaction);

                // 4. Final status of the request
                await connection.ExecuteAsync(
                    """
                    UPDATE RegistrationRequests
                       SET Status = @status, RejectionReason = @rejectionReason, ProcessedAt = SYSUTCDATETIME()
                     WHERE RegistrationId = @registrationId;
                    """,
                    new { registrationId, status, rejectionReason }, transaction);

                await transaction.CommitAsync();

                logger.LogInformation(
                    "Committed {RegistrationId}: {Status}, approved {Approved}/{Total}",
                    registrationId, status, approvedCount, finalDecisions.Count);

                return await HttpJson.OkAsync(request, new CommitResult(
                    registrationId, status, false, approvedCount, finalDecisions.Count - approvedCount, finalDecisions));
            }
            catch
            {
                await SafeRollbackAsync(transaction);
                throw;
            }
        }
        catch (Exception ex)
        {
            return await HttpJson.FailureAsync(request, ex, logger, OperationName);
        }
    }

    /// <summary>
    /// Applies the plan from ResolveConflicts, re-checking everything with fresh data inside the
    /// transaction, in list order. A course approved in the plan can still be rejected here if
    /// something changed in the meantime (another request took the last seat or used the credits).
    /// </summary>
    private static async Task<List<CourseDecision>> ApplyDecisionsAsync(
        SqlConnection connection, SqlTransaction transaction, CommitRegistrationInput input)
    {
        var studentParameters = new { studentId = input.StudentId, semester = input.Semester };

        // Lock the student: commits for the same student now run one at a time
        var maxCredits = await connection.QuerySingleOrDefaultAsync<int?>(
            "SELECT MaxCredits FROM Students WITH (UPDLOCK, HOLDLOCK) WHERE StudentId = @studentId;",
            studentParameters, transaction)
            ?? throw new PermanentFailureException($"Student {input.StudentId} not found.");

        var currentCredits = await connection.ExecuteScalarAsync<int>(
            """
            SELECT COALESCE(SUM(c.Credits), 0)
              FROM Enrollments e
              JOIN Courses c ON c.CourseId = e.CourseId
             WHERE e.StudentId = @studentId AND e.Semester = @semester;
            """,
            studentParameters, transaction);

        var results = new List<CourseDecision>();

        foreach (var decision in (input.Decisions ?? []).OrderBy(d => d.ItemNo))
        {
            if (!decision.Approved)
            {
                results.Add(decision);
                continue;
            }

            var parameters = new
            {
                studentId = input.StudentId,
                semester = input.Semester,
                courseId = decision.CourseId,
                sectionId = decision.SectionId,
                registrationId = input.RegistrationId
            };

            // a. Not enrolled in this course already (another request may have done it meanwhile)
            var alreadyEnrolled = await connection.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM Enrollments WHERE StudentId = @studentId AND CourseId = @courseId AND Semester = @semester;",
                parameters, transaction);
            if (alreadyEnrolled > 0)
            {
                results.Add(decision with { Approved = false, Reason = "ALREADY_ENROLLED" });
                continue;
            }

            // b. Credit limit, using credits from the database (not from the request)
            var credits = await connection.ExecuteScalarAsync<int>(
                "SELECT Credits FROM Courses WHERE CourseId = @courseId;", parameters, transaction);
            if (currentCredits + credits > maxCredits)
            {
                results.Add(decision with { Approved = false, Reason = "CREDIT_LIMIT_EXCEEDED", Credits = credits });
                continue;
            }

            // c. Timetable, against current enrolments (including ones added earlier in this loop)
            var clash = await connection.QuerySingleOrDefaultAsync<string>(
                """
                SELECT TOP 1 e.CourseId + '-' + e.SectionId
                  FROM SectionSchedule mine
                  JOIN Enrollments e
                    ON e.StudentId = @studentId AND e.Semester = @semester
                  JOIN SectionSchedule theirs
                    ON theirs.CourseId = e.CourseId AND theirs.SectionId = e.SectionId AND theirs.Semester = e.Semester
                 WHERE mine.CourseId = @courseId AND mine.SectionId = @sectionId AND mine.Semester = @semester
                   AND mine.MeetingDay = theirs.MeetingDay
                   AND mine.StartTime < theirs.EndTime
                   AND theirs.StartTime < mine.EndTime;
                """,
                parameters, transaction);
            if (clash is not null)
            {
                results.Add(decision with
                {
                    Approved = false, Reason = "TIMETABLE_CONFLICT", Credits = credits,
                    ConflictsWith = $"{clash} (existing enrolment)"
                });
                continue;
            }

            // d. Take a seat atomically - the authoritative capacity check
            var seatTaken = await connection.ExecuteAsync(
                """
                UPDATE CourseSections
                   SET EnrolledCount = EnrolledCount + 1
                 WHERE CourseId = @courseId AND SectionId = @sectionId AND Semester = @semester
                   AND EnrolledCount < MaxCapacity;
                """,
                parameters, transaction);
            if (seatTaken == 0)
            {
                results.Add(decision with { Approved = false, Reason = "CAPACITY_FULL", Credits = credits });
                continue;
            }

            // e. Enrol
            await connection.ExecuteAsync(
                """
                INSERT INTO Enrollments (StudentId, CourseId, SectionId, Semester, RegistrationId)
                VALUES (@studentId, @courseId, @sectionId, @semester, @registrationId);
                """,
                parameters, transaction);

            currentCredits += credits;
            results.Add(decision with { Credits = credits });
        }

        return results;
    }

    /// <summary>Request-level rejection: every requested course is recorded as rejected with the same reason.</summary>
    private static List<CourseDecision> RejectAll(List<CourseItem>? courses, string reason) =>
        (courses ?? [])
            .Select(c => new CourseDecision(c.ItemNo, c.CourseId, c.SectionId, false, reason, 0, null))
            .ToList();

    /// <summary>Returns what was saved earlier, for a request that is already finalized.</summary>
    private static async Task<CommitResult> LoadStoredResultAsync(SqlConnection connection, string registrationId, string status)
    {
        var items = (await connection.QueryAsync<StoredItem>(
            """
            SELECT ItemNo, CourseId, SectionId, Status, RejectionReason
              FROM RegistrationItems
             WHERE RegistrationId = @registrationId
             ORDER BY ItemNo;
            """,
            new { registrationId })).ToList();

        var decisions = items
            .Select(i => new CourseDecision(i.ItemNo, i.CourseId, i.SectionId, i.Status == "APPROVED", i.RejectionReason, 0, null))
            .ToList();

        var approved = decisions.Count(d => d.Approved);
        return new CommitResult(registrationId, status, true, approved, decisions.Count - approved, decisions);
    }

    private static async Task SafeRollbackAsync(SqlTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync();
        }
        catch
        {
            // Connection already broken or transaction already finished - nothing left to undo.
        }
    }

    private static string? Fit(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : value[..maxLength];

    private class StoredItem
    {
        public int ItemNo { get; set; }
        public string CourseId { get; set; } = "";
        public string SectionId { get; set; } = "";
        public string Status { get; set; } = "";
        public string? RejectionReason { get; set; }
    }
}