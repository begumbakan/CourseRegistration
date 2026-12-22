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
/// Course-level check, called once PER REQUESTED COURSE by the workflow's Map state (For each).
/// Each course is evaluated independently, which is why the Map can run them in parallel.
///
/// Checks, in order (the first failure is the rejection reason):
///   1. SECTION_NOT_FOUND     - not offered in this semester
///   2. ALREADY_COMPLETED     - student already PASSED this course
///   3. ALREADY_ENROLLED      - already enrolled in this course this semester (any section)
///   4. PREREQUISITE_NOT_MET  - at least one prerequisite not PASSED
///   5. CAPACITY_FULL         - no seats left right now
///
/// The capacity check here is preliminary. Seats are taken in CommitRegistration with an
/// atomic UPDATE, which is the authoritative check (two students can both see "1 seat left"
/// here, but only one can get it there).
///
/// Cross-course rules (timetable clashes, credit limit) are checked in ResolveConflicts,
/// which uses the credits and schedule returned here.
/// </summary>
public class EvaluateCourse(ILogger<EvaluateCourse> logger)
{
    private const string OperationName = "EvaluateCourse";

    [Function(OperationName)]
    public async Task<HttpResponseData> Run(
        [HttpTrigger(AuthorizationLevel.Function, "post")] HttpRequestData request)
    {
        try
        {
            var input = await HttpJson.ReadBodyAsync<EvaluateCourseInput>(request);
            if (input.Course is null || string.IsNullOrWhiteSpace(input.StudentId) || string.IsNullOrWhiteSpace(input.Semester))
            {
                throw new PermanentFailureException("studentId, semester and course are required.");
            }

            var course = input.Course;

            await using var connection = await Db.OpenAsync();
            await FaultInjector.ThrowIfInjectedAsync(connection, input.RegistrationId, OperationName);

            var parameters = new
            {
                studentId = input.StudentId,
                semester = input.Semester,
                courseId = course.CourseId,
                sectionId = course.SectionId
            };

            CourseEvaluation Result(bool eligible, string? reason, int credits = 0,
                List<MeetingSlot>? schedule = null, List<string>? missing = null) =>
                new(course.ItemNo, course.CourseId, course.SectionId, eligible, reason, credits,
                    schedule ?? [], missing ?? []);

            // 1. Does the section exist in this semester?
            var section = await connection.QuerySingleOrDefaultAsync<SectionInfo>(
                """
                SELECT c.Credits, s.MaxCapacity, s.EnrolledCount
                  FROM CourseSections s
                  JOIN Courses c ON c.CourseId = s.CourseId
                 WHERE s.CourseId = @courseId AND s.SectionId = @sectionId AND s.Semester = @semester;
                """,
                parameters);

            CourseEvaluation evaluation;

            if (section is null)
            {
                evaluation = Result(false, "SECTION_NOT_FOUND");
            }
            else
            {
                var schedule = (await connection.QueryAsync<MeetingSlot>(
                    """
                    SELECT MeetingDay                       AS Day,
                           CONVERT(char(5), StartTime, 108) AS [Start],
                           CONVERT(char(5), EndTime, 108)   AS [End]
                      FROM SectionSchedule
                     WHERE CourseId = @courseId AND SectionId = @sectionId AND Semester = @semester
                     ORDER BY MeetingDay, StartTime;
                    """,
                    parameters)).ToList();

                // 2. Already passed this course?
                var alreadyPassed = await connection.ExecuteScalarAsync<int>(
                    """
                    SELECT COUNT(*) FROM AcademicHistory
                     WHERE StudentId = @studentId AND CourseId = @courseId AND CompletionStatus = 'PASSED';
                    """,
                    parameters);

                // 3. Already enrolled in this course this semester (any section)?
                var alreadyEnrolled = await connection.ExecuteScalarAsync<int>(
                    """
                    SELECT COUNT(*) FROM Enrollments
                     WHERE StudentId = @studentId AND CourseId = @courseId AND Semester = @semester;
                    """,
                    parameters);

                // 4. Which prerequisites have NOT been passed?
                var missingPrerequisites = (await connection.QueryAsync<string>(
                    """
                    SELECT p.PrerequisiteCourseId
                      FROM CoursePrerequisites p
                     WHERE p.CourseId = @courseId
                       AND NOT EXISTS (
                           SELECT 1 FROM AcademicHistory h
                            WHERE h.StudentId = @studentId
                              AND h.CourseId = p.PrerequisiteCourseId
                              AND h.CompletionStatus = 'PASSED')
                     ORDER BY p.PrerequisiteCourseId;
                    """,
                    parameters)).ToList();

                evaluation =
                    alreadyPassed > 0 ? Result(false, "ALREADY_COMPLETED", section.Credits, schedule)
                    : alreadyEnrolled > 0 ? Result(false, "ALREADY_ENROLLED", section.Credits, schedule)
                    : missingPrerequisites.Count > 0 ? Result(false, "PREREQUISITE_NOT_MET", section.Credits, schedule, missingPrerequisites)
                    // 5. Seats left (preliminary - see class comment)
                    : section.EnrolledCount >= section.MaxCapacity ? Result(false, "CAPACITY_FULL", section.Credits, schedule)
                    : Result(true, null, section.Credits, schedule);
            }

            logger.LogInformation(
                "Evaluated {CourseId}-{SectionId} for {StudentId} ({RegistrationId}): eligible={Eligible}, reason={Reason}",
                course.CourseId, course.SectionId, input.StudentId, input.RegistrationId,
                evaluation.Eligible, evaluation.Reason);

            return await HttpJson.OkAsync(request, evaluation);
        }
        catch (Exception ex)
        {
            return await HttpJson.FailureAsync(request, ex, logger, OperationName);
        }
    }
}