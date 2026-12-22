using System;
using System.Linq;
using System.Text;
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
/// Simulated student notification: writes a JSON message to the "notifications" container
/// and sets NotificationStatus = SENT. Runs AFTER the commit, so a failure here never
/// undoes or repeats a completed registration. Safe to call twice (already SENT = skipped).
/// </summary>
public class SendNotification(ILogger<SendNotification> logger)
{
    private const string OperationName = "SendNotification";
    private const string NotificationsContainer = "notifications";

    [Function(OperationName)]
    public async Task<HttpResponseData> Run(
        [HttpTrigger(AuthorizationLevel.Function, "post")] HttpRequestData request)
    {
        try
        {
            var input = await HttpJson.ReadBodyAsync<NotificationInput>(request);
            if (string.IsNullOrWhiteSpace(input.RegistrationId))
            {
                throw new PermanentFailureException("registrationId is required.");
            }

            var registrationId = input.RegistrationId;

            await using var connection = await Db.OpenAsync();
            await FaultInjector.ThrowIfInjectedAsync(connection, registrationId, OperationName);

            var registration = await connection.QuerySingleOrDefaultAsync<NotificationRow>(
                """
                SELECT r.RegistrationId, r.StudentId, s.FullName, r.Semester, r.Status,
                       r.RejectionReason, r.NotificationStatus, r.ProcessedAt
                  FROM RegistrationRequests r
                  LEFT JOIN Students s ON s.StudentId = r.StudentId
                 WHERE r.RegistrationId = @registrationId;
                """,
                new { registrationId })
                ?? throw new PermanentFailureException($"Registration {registrationId} not found.");

            if (registration.NotificationStatus == "SENT")
            {
                logger.LogInformation("Notification for {RegistrationId} was already sent; skipped.", registrationId);
                return await HttpJson.OkAsync(request, new { registrationId, notificationStatus = "SENT", alreadySent = true });
            }

            if (registration.Status == "PROCESSING")
            {
                throw new PermanentFailureException($"Registration {registrationId} is not finalized yet.");
            }

            var courses = (await connection.QueryAsync(
                """
                SELECT ItemNo, CourseId, SectionId, Status, RejectionReason
                  FROM RegistrationItems
                 WHERE RegistrationId = @registrationId
                 ORDER BY ItemNo;
                """,
                new { registrationId }))
                .Select(i => new
                {
                    courseId = (string)i.CourseId,
                    sectionId = (string)i.SectionId,
                    status = (string)i.Status,
                    reason = (string?)i.RejectionReason
                })
                .ToList();

            var name = registration.FullName ?? registration.StudentId ?? "student";
            var notification = new
            {
                to = registration.StudentId,
                studentName = registration.FullName,
                registrationId,
                semester = registration.Semester,
                status = registration.Status,
                message = $"Dear {name}, your registration {registrationId} for {registration.Semester} is {registration.Status}.",
                reason = registration.RejectionReason,
                courses,
                processedAtUtc = registration.ProcessedAt,
                sentAtUtc = DateTime.UtcNow
            };

            // notifications/<studentId>/<registrationId>.json - overwrite keeps it idempotent
            var blobName = $"{registration.StudentId ?? "unknown"}/{registrationId}.json";
            var container = new BlobContainerClient(
                Environment.GetEnvironmentVariable("StorageConnectionString"), NotificationsContainer);

            var json = JsonSerializer.Serialize(notification, new JsonSerializerOptions(HttpJson.Options) { WriteIndented = true });
            await container.GetBlobClient(blobName).UploadAsync(BinaryData.FromString(json), overwrite: true);

            await connection.ExecuteAsync(
                "UPDATE RegistrationRequests SET NotificationStatus = 'SENT' WHERE RegistrationId = @registrationId;",
                new { registrationId });

            logger.LogInformation("Notification for {RegistrationId} written to {Blob}.", registrationId, blobName);
            return await HttpJson.OkAsync(request, new { registrationId, notificationStatus = "SENT", alreadySent = false, blobName });
        }
        catch (Exception ex)
        {
            return await HttpJson.FailureAsync(request, ex, logger, OperationName);
        }
    }

    private class NotificationRow
    {
        public string RegistrationId { get; set; } = "";
        public string? StudentId { get; set; }
        public string? FullName { get; set; }
        public string? Semester { get; set; }
        public string Status { get; set; } = "";
        public string? RejectionReason { get; set; }
        public string NotificationStatus { get; set; } = "";
        public DateTime? ProcessedAt { get; set; }
    }
}