using System;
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
/// Called from the workflow's Catch scopes to record a failure in the database.
/// - Stage "NOTIFICATION": only NotificationStatus = FAILED; the registration result is kept.
/// - Any other stage: Status = FAILED, but only while still PROCESSING (a finished result is never overwritten).
/// No fault injection here: this is the error handler itself.
/// </summary>
public class MarkFailed(ILogger<MarkFailed> logger)
{
    private const string OperationName = "MarkFailed";

    [Function(OperationName)]
    public async Task<HttpResponseData> Run(
        [HttpTrigger(AuthorizationLevel.Function, "post")] HttpRequestData request)
    {
        try
        {
            var input = await HttpJson.ReadBodyAsync<MarkFailedInput>(request);
            var stage = input.Stage ?? "UNKNOWN";
            var message = input.ErrorMessage ?? "Unknown error";
            var reason = $"{stage}: {message}";
            if (reason.Length > 200)
            {
                reason = reason[..200];
            }

            if (string.IsNullOrWhiteSpace(input.RegistrationId))
            {
                // Failed before the request could be identified (e.g. file missing): nothing to update.
                logger.LogError("Failure at {Stage} with no registrationId: {Message}", stage, message);
                return await HttpJson.OkAsync(request, new { recorded = false, reason = "No registrationId" });
            }

            var registrationId = input.RegistrationId;
            await using var connection = await Db.OpenAsync();

            int updated;
            if (stage == "NOTIFICATION")
            {
                updated = await connection.ExecuteAsync(
                    "UPDATE RegistrationRequests SET NotificationStatus = 'FAILED' WHERE RegistrationId = @registrationId;",
                    new { registrationId });
            }
            else
            {
                updated = await connection.ExecuteAsync(
                    """
                    UPDATE RegistrationRequests
                       SET Status = 'FAILED', RejectionReason = @reason, ProcessedAt = SYSUTCDATETIME()
                     WHERE RegistrationId = @registrationId AND Status = 'PROCESSING';
                    """,
                    new { registrationId, reason });

                if (updated == 0)
                {
                    // Not recorded yet (failed inside ParseRequest after reading the ID): record it as FAILED.
                    try
                    {
                        updated = await connection.ExecuteAsync(
                            """
                            INSERT INTO RegistrationRequests (RegistrationId, Status, RejectionReason, ProcessedAt)
                            VALUES (@registrationId, 'FAILED', @reason, SYSUTCDATETIME());
                            """,
                            new { registrationId, reason });
                    }
                    catch (SqlException ex) when (ex.Number is 2627 or 2601)
                    {
                        // Row exists and is already finalized: leave the final result untouched.
                    }
                }
            }

            logger.LogError(
                "Recorded failure for {RegistrationId} at {Stage}: {Message} (rows updated: {Rows})",
                registrationId, stage, message, updated);

            return await HttpJson.OkAsync(request, new { registrationId, stage, recorded = updated > 0 });
        }
        catch (Exception ex)
        {
            return await HttpJson.FailureAsync(request, ex, logger, OperationName);
        }
    }
}