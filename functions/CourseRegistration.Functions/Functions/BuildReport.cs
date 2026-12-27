using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Azure.Storage.Blobs;
using CourseRegistration.Functions.Infrastructure;
using CourseRegistration.Functions.Models;
using Dapper;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace CourseRegistration.Functions.Functions;

/// <summary>
/// Builds the registration and occupancy summary for the reporting workflow.
/// Period: the active semester, cumulative up to the time the report is generated.
/// The Logic App stores the returned report in the "reports" container.
/// </summary>
public class BuildReport(ILogger<BuildReport> logger)
{
    private const string OperationName = "BuildReport";

    [Function(OperationName)]
    public async Task<HttpResponseData> Run(
        [HttpTrigger(AuthorizationLevel.Function, "post")] HttpRequestData request)
    {
        try
        {
            var input = await HttpJson.ReadBodyAsync<BuildReportInput>(request);
            var generatedAt = DateTime.UtcNow;

            await using var connection = await Db.OpenAsync();

            var semester = string.IsNullOrWhiteSpace(input.Semester)
                ? await connection.QuerySingleAsync<string>(
                    "SELECT SettingValue FROM SystemSettings WHERE SettingKey = 'ActiveSemester';")
                : input.Semester.Trim();

            // Registration requests per status, for this semester
            var counts = (await connection.QueryAsync<StatusCount>(
                """
                SELECT Status, COUNT(*) AS Total
                  FROM RegistrationRequests
                 WHERE Semester = @semester
                 GROUP BY Status;
                """,
                new { semester })).ToDictionary(c => c.Status, c => c.Total);

            int Count(string status) => counts.TryGetValue(status, out var n) ? n : 0;

            var fullyApproved = Count("APPROVED");
            var partiallyApproved = Count("PARTIALLY_APPROVED");
            var rejected = Count("REJECTED");
            var totalProcessed = fullyApproved + partiallyApproved + rejected;

            var notificationsFailed = await connection.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM RegistrationRequests WHERE Semester = @semester AND NotificationStatus = 'FAILED';",
                new { semester });

            // Requests rejected before a valid semester could be read (invalid file, wrong or missing semester)
            var outsideSemester = await connection.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM RegistrationRequests WHERE Semester IS NULL OR Semester <> @semester;",
                new { semester });

            // Occupancy per section. EnrolledStudents is the stored counter;
            // ActualEnrolments is counted from Enrollments to verify it.
            var sections = (await connection.QueryAsync<SectionReportRow>(
                """
                SELECT s.CourseId, c.CourseName, s.SectionId, s.MaxCapacity,
                       s.EnrolledCount AS EnrolledStudents,
                       (SELECT COUNT(*) FROM Enrollments e
                         WHERE e.CourseId = s.CourseId AND e.SectionId = s.SectionId AND e.Semester = s.Semester)
                           AS ActualEnrolments
                  FROM CourseSections s
                  JOIN Courses c ON c.CourseId = s.CourseId
                 WHERE s.Semester = @semester
                 ORDER BY s.CourseId, s.SectionId;
                """,
                new { semester })).ToList();

            var mismatches = sections
                .Where(s => s.EnrolledStudents != s.ActualEnrolments)
                .Select(s => $"{s.CourseId}-{s.SectionId}: stored {s.EnrolledStudents}, actual {s.ActualEnrolments}")
                .ToList();

            var totalCapacity = sections.Sum(s => s.MaxCapacity);
            var totalEnrolled = sections.Sum(s => s.EnrolledStudents);
            var stamp = generatedAt.ToString("yyyyMMdd'T'HHmmss'Z'");

            var report = new
            {
                reportId = $"REPORT-{semester}-{stamp}",
                generatedAtUtc = generatedAt,
                semester,
                reportPeriod = $"Cumulative for {semester}, up to the generation time",
                note = totalProcessed == 0 ? "No registration requests have been processed for this semester yet." : null,
                registrationSummary = new
                {
                    totalProcessed,
                    fullyApproved,
                    partiallyApproved,
                    rejected,
                    failed = Count("FAILED"),
                    inProgress = Count("PROCESSING"),
                    notificationsFailed,
                    rejectedOutsideActiveSemester = outsideSemester
                },
                sections = sections.Select(s => new
                {
                    s.CourseId,
                    s.CourseName,
                    s.SectionId,
                    s.MaxCapacity,
                    s.EnrolledStudents,
                    s.RemainingCapacity,
                    s.OccupancyPercent,
                    s.IsFull
                }),
                fullSections = sections.Where(s => s.IsFull).Select(s => $"{s.CourseId}-{s.SectionId}"),
                totals = new
                {
                    sectionCount = sections.Count,
                    totalCapacity,
                    totalEnrolled,
                    overallOccupancyPercent = totalCapacity == 0 ? 0 : Math.Round(100.0 * totalEnrolled / totalCapacity, 1)
                },
                dataConsistency = new { ok = mismatches.Count == 0, mismatches },
                blobName = $"{semester}/report-{stamp}.json"
            };

            // Store the report in the "reports" container when called by the reporting workflow
            if (input.Store)
            {
                var container = new BlobContainerClient(
                    Environment.GetEnvironmentVariable("StorageConnectionString"), "reports");
                var json = JsonSerializer.Serialize(report, new JsonSerializerOptions(HttpJson.Options) { WriteIndented = true });
                await container.GetBlobClient(report.blobName).UploadAsync(BinaryData.FromString(json), overwrite: true);
            }

            logger.LogInformation(
                "Report for {Semester}: processed={Processed}, full sections={Full}, consistent={Ok}",
                semester, totalProcessed, sections.Count(s => s.IsFull), mismatches.Count == 0);

            return await HttpJson.OkAsync(request, report);
        }
        catch (Exception ex)
        {
            return await HttpJson.FailureAsync(request, ex, logger, OperationName);
        }
    }
}