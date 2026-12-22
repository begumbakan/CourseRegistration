using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CourseRegistration.Functions.Infrastructure;
using CourseRegistration.Functions.Models;
using Dapper;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace CourseRegistration.Functions.Functions;

/// <summary>
/// Runs ONCE after the Map state, with the results of every EvaluateCourse call.
/// These rules depend on the other courses, so they cannot run inside the parallel Map and
/// must run SEQUENTIALLY, in the order the student listed the courses (ItemNo = priority).
///
/// For each course that passed EvaluateCourse, in list order:
///   1. DUPLICATE_COURSE_IN_REQUEST - another section of the same course was already accepted above it
///   2. TIMETABLE_CONFLICT          - overlaps an existing enrolment or a course accepted above it
///   3. CREDIT_LIMIT_EXCEEDED       - would take the total above MaxCredits (later, smaller courses are still tried)
///
/// This produces a PLAN. CommitRegistration applies it inside a transaction and re-checks
/// seats and credits there, so a simultaneous request cannot slip past these rules.
/// </summary>
public class ResolveConflicts(ILogger<ResolveConflicts> logger)
{
    private const string OperationName = "ResolveConflicts";

    [Function(OperationName)]
    public async Task<HttpResponseData> Run(
        [HttpTrigger(AuthorizationLevel.Function, "post")] HttpRequestData request)
    {
        try
        {
            var input = await HttpJson.ReadBodyAsync<ResolveConflictsInput>(request);
            if (string.IsNullOrWhiteSpace(input.StudentId) || string.IsNullOrWhiteSpace(input.Semester))
            {
                throw new PermanentFailureException("studentId and semester are required.");
            }

            var evaluations = (input.Evaluations ?? []).OrderBy(e => e.ItemNo).ToList();

            await using var connection = await Db.OpenAsync();
            await FaultInjector.ThrowIfInjectedAsync(connection, input.RegistrationId, OperationName);

            var parameters = new { studentId = input.StudentId, semester = input.Semester };

            var maxCredits = await connection.QuerySingleOrDefaultAsync<int?>(
                "SELECT MaxCredits FROM Students WHERE StudentId = @studentId;", parameters)
                ?? throw new PermanentFailureException($"Student {input.StudentId} not found.");

            // Credits the student already has this semester (calculated, not stored - decision 10)
            var existingCredits = await connection.ExecuteScalarAsync<int>(
                """
                SELECT COALESCE(SUM(c.Credits), 0)
                  FROM Enrollments e
                  JOIN Courses c ON c.CourseId = e.CourseId
                 WHERE e.StudentId = @studentId AND e.Semester = @semester;
                """,
                parameters);

            // Time slots the student is already busy in
            var busySlots = (await connection.QueryAsync<BusySlot>(
                """
                SELECT e.CourseId + '-' + e.SectionId       AS Owner,
                       'existing enrolment'                 AS Source,
                       ss.MeetingDay                        AS Day,
                       CONVERT(char(5), ss.StartTime, 108)  AS [Start],
                       CONVERT(char(5), ss.EndTime, 108)    AS [End]
                  FROM Enrollments e
                  JOIN SectionSchedule ss
                    ON ss.CourseId = e.CourseId AND ss.SectionId = e.SectionId AND ss.Semester = e.Semester
                 WHERE e.StudentId = @studentId AND e.Semester = @semester;
                """,
                parameters)).ToList();

            var decisions = new List<CourseDecision>();
            var acceptedCourseIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var plannedCredits = existingCredits;

            foreach (var evaluation in evaluations)
            {
                var label = $"{evaluation.CourseId}-{evaluation.SectionId}";
                var schedule = evaluation.Schedule ?? [];

                CourseDecision Reject(string reason, string? conflictsWith = null) =>
                    new(evaluation.ItemNo, evaluation.CourseId, evaluation.SectionId, false,
                        reason, evaluation.Credits, conflictsWith);

                // Already rejected by EvaluateCourse: keep that reason
                if (!evaluation.Eligible)
                {
                    decisions.Add(Reject(evaluation.Reason ?? "NOT_ELIGIBLE"));
                    continue;
                }

                // 1. Another section of this course was already accepted above
                if (acceptedCourseIds.Contains(evaluation.CourseId))
                {
                    decisions.Add(Reject("DUPLICATE_COURSE_IN_REQUEST"));
                    continue;
                }

                // 2. Timetable clash with an existing enrolment or a course accepted above
                var clash = busySlots.FirstOrDefault(busy => schedule.Any(slot => Overlaps(slot, busy)));
                if (clash is not null)
                {
                    decisions.Add(Reject("TIMETABLE_CONFLICT", $"{clash.Owner} ({clash.Source})"));
                    continue;
                }

                // 3. Credit limit
                if (plannedCredits + evaluation.Credits > maxCredits)
                {
                    decisions.Add(Reject("CREDIT_LIMIT_EXCEEDED"));
                    continue;
                }

                // Accepted: it now blocks its time slots and uses its credits
                acceptedCourseIds.Add(evaluation.CourseId);
                plannedCredits += evaluation.Credits;
                busySlots.AddRange(schedule.Select(slot => new BusySlot
                {
                    Owner = label,
                    Source = "earlier in this request",
                    Day = slot.Day,
                    Start = slot.Start,
                    End = slot.End
                }));

                decisions.Add(new CourseDecision(evaluation.ItemNo, evaluation.CourseId, evaluation.SectionId,
                    true, null, evaluation.Credits, null));
            }

            var approvedCount = decisions.Count(d => d.Approved);
            var outcome = approvedCount == 0 ? "REJECTED"
                : approvedCount == decisions.Count ? "APPROVED"
                : "PARTIALLY_APPROVED";

            var result = new ConflictResolution(
                input.RegistrationId, input.StudentId, input.Semester,
                maxCredits, existingCredits, plannedCredits,
                approvedCount, decisions.Count - approvedCount, outcome, decisions);

            logger.LogInformation(
                "Resolved {RegistrationId}: outcome={Outcome}, approved={Approved}/{Total}, credits {Planned}/{Max}",
                input.RegistrationId, outcome, approvedCount, decisions.Count, plannedCredits, maxCredits);

            return await HttpJson.OkAsync(request, result);
        }
        catch (Exception ex)
        {
            return await HttpJson.FailureAsync(request, ex, logger, OperationName);
        }
    }

    /// <summary>
    /// Two meetings overlap if they are on the same day and each starts before the other ends.
    /// Back-to-back meetings (one ends 12:00, the next starts 12:00) do NOT overlap.
    /// Times are "HH:mm", so comparing them as strings gives the right order.
    /// </summary>
    private static bool Overlaps(MeetingSlot slot, BusySlot busy) =>
        slot.Day == busy.Day
        && string.CompareOrdinal(slot.Start, busy.End) < 0
        && string.CompareOrdinal(busy.Start, slot.End) < 0;
}