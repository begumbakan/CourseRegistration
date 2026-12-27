using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Text.Json;
using Azure.Storage.Blobs;
using CourseRegistration.Functions.Infrastructure;
using CourseRegistration.Functions.Models;
using Dapper;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace CourseRegistration.Functions.Functions;

/// <summary>
/// STEP 1 of the registration workflow.
/// - Downloads the uploaded registration file from the "incoming" container
/// - Validates its structure (request-level validation)
/// - Detects duplicate requests by RegistrationId
/// - Records the request in the database with Status = PROCESSING
///
/// Business problems (invalid file, wrong semester...) are NOT errors: they return 200 with
/// isValid = false so the workflow's Choice state can reject the request.
/// Only technical problems return an error status (see FailureClassifier).
/// </summary>
public class ParseRequest(ILogger<ParseRequest> logger)
{
    private const string OperationName = "ParseRequest";
    private const string IncomingContainer = "incoming";
    private const int MaxCoursesPerRequest = 10;

    [Function(OperationName)]
    public async Task<HttpResponseData> Run(
        [HttpTrigger(AuthorizationLevel.Function, "post")] HttpRequestData request)
    {
        try
        {
            var input = await HttpJson.ReadBodyAsync<ParseRequestInput>(request);
            if (string.IsNullOrWhiteSpace(input.BlobUrl))
            {
                throw new PermanentFailureException("blobUrl is required.");
            }

            // ---- 1. Download the file ----
            var blobUri = new BlobUriBuilder(new Uri(input.BlobUrl));
            if (blobUri.BlobContainerName != IncomingContainer)
            {
                throw new PermanentFailureException(
                    $"Only files in the '{IncomingContainer}' container are processed (got '{blobUri.BlobContainerName}').");
            }

            var blob = new BlobClient(
                Environment.GetEnvironmentVariable("StorageConnectionString"),
                blobUri.BlobContainerName,
                blobUri.BlobName);

            var downloaded = (await blob.DownloadContentAsync()).Value.Content;

            // ---- 2. Parse ----
            var errors = new List<string>();
            RegistrationFile? file = null;
            try
            {
                // Reading from a stream also copes with files saved with a UTF-8 BOM.
                await using var stream = downloaded.ToStream();
                file = await JsonSerializer.DeserializeAsync<RegistrationFile>(stream, HttpJson.Options);
            }
            catch (JsonException)
            {
                // handled below
            }

            if (file is null)
            {
                errors.Add("INVALID_JSON");
            }

            var registrationId = file?.RegistrationId?.Trim();
            var studentId = file?.StudentId?.Trim();
            var semester = file?.Semester?.Trim();
            var courses = (file?.Courses ?? [])
                .Select((c, index) => new CourseItem(
                    index + 1,
                    c.CourseId?.Trim().ToUpperInvariant() ?? "",
                    c.SectionId?.Trim() ?? ""))
                .ToList();

            // A request without a usable RegistrationId is still recorded (as rejected),
            // under an ID made from the file name.
            if (string.IsNullOrEmpty(registrationId) || registrationId.Length > 50)
            {
                if (file is not null)
                {
                    errors.Add(string.IsNullOrEmpty(registrationId) ? "MISSING_REGISTRATION_ID" : "INVALID_REGISTRATION_ID");
                }

                var fileName = Path.GetFileNameWithoutExtension(blobUri.BlobName);
                registrationId = $"INVALID-{fileName}";
                if (registrationId.Length > 50)
                {
                    registrationId = registrationId[..50];
                }
            }

            await using var connection = await Db.OpenAsync();
            await FaultInjector.ThrowIfInjectedAsync(connection, registrationId, OperationName);

            // ---- 3. Request-level validation ----
            if (file is not null)
            {
                var activeSemester = await connection.QuerySingleAsync<string>(
                    "SELECT SettingValue FROM SystemSettings WHERE SettingKey = 'ActiveSemester';");

                if (string.IsNullOrEmpty(studentId))
                {
                    errors.Add("MISSING_STUDENT_ID");
                }
                else if (studentId.Length > 20)
                {
                    errors.Add("INVALID_STUDENT_ID");
                }

                if (string.IsNullOrEmpty(semester))
                {
                    errors.Add("MISSING_SEMESTER");
                }
                else if (semester != activeSemester)
                {
                    errors.Add("SEMESTER_NOT_OPEN");
                }

                if (courses.Count == 0)
                {
                    errors.Add("NO_COURSES");
                }
                else if (courses.Count > MaxCoursesPerRequest)
                {
                    errors.Add("TOO_MANY_COURSES");
                }

                if (courses.Any(c => c.CourseId.Length is 0 or > 20 || c.SectionId.Length is 0 or > 10))
                {
                    errors.Add("INVALID_COURSE_ENTRY");
                }
            }

            // Only store values that fit the columns; anything else is already flagged as invalid.
            var storedStudentId = studentId is { Length: > 0 and <= 20 } ? studentId : null;
            var storedSemester = semester is { Length: > 0 and <= 20 } ? semester : null;

            // ---- 4. Duplicate detection + record the request ----
            var (isDuplicate, existingStatus) = await RecordRequestAsync(
                connection, registrationId, storedStudentId, storedSemester, blobUri.BlobName, input.WorkflowRunId);

            logger.LogInformation(
                "Parsed {RegistrationId} from {File}: valid={IsValid}, duplicate={IsDuplicate}, errors={Errors}",
                registrationId, blobUri.BlobName, errors.Count == 0, isDuplicate, string.Join(",", errors));

            return await HttpJson.OkAsync(request, new
            {
                registrationId,
                studentId = storedStudentId,
                semester = storedSemester,
                courses,
                isValid = errors.Count == 0,
                validationErrors = errors,
                isDuplicate,
                existingStatus,
                sourceFile = blobUri.BlobName
            });
        }
        catch (Exception ex)
        {
            return await HttpJson.FailureAsync(request, ex, logger, OperationName);
        }
    }

    /// <summary>
    /// Inserts the request as PROCESSING, or detects that it was already received.
    /// - New RegistrationId                -> inserted, not a duplicate
    /// - Exists as FAILED                  -> reset to PROCESSING and processed again (resubmission after a failure)
    /// - Same run, still PROCESSING        -> our own retry after a lost response, so processing continues
    /// - Exists with any other status      -> duplicate, nothing is changed
    /// The INSERT relies on the primary key, so two simultaneous uploads of the same
    /// request cannot both be processed.
    /// </summary>
    private static async Task<(bool IsDuplicate, string? ExistingStatus)> RecordRequestAsync(
        SqlConnection connection, string registrationId, string? studentId, string? semester,
        string sourceFile, string? workflowRunId)
    {
        var existingStatus = await connection.QuerySingleOrDefaultAsync<string>(
            "SELECT Status FROM RegistrationRequests WHERE RegistrationId = @registrationId;",
            new { registrationId });

        if (existingStatus is null)
        {
            try
            {
                await connection.ExecuteAsync(
                    """
                    INSERT INTO RegistrationRequests (RegistrationId, StudentId, Semester, Status, SourceFile, WorkflowRunId)
                    VALUES (@registrationId, @studentId, @semester, 'PROCESSING', @sourceFile, @workflowRunId);
                    """,
                    new { registrationId, studentId, semester, sourceFile, workflowRunId });
                return (false, null);
            }
            catch (SqlException ex) when (ex.Number is 2627 or 2601)
            {
                // Inserted a moment ago, by another run or by an earlier attempt of this one.
                return await IsOwnRetryAsync(connection, registrationId, workflowRunId)
                    ? (false, null)
                    : (true, "PROCESSING");
            }
        }

        if (existingStatus == "FAILED")
        {
            var reset = await connection.ExecuteAsync(
                """
                UPDATE RegistrationRequests
                   SET Status = 'PROCESSING', RejectionReason = NULL, NotificationStatus = 'PENDING',
                       StudentId = @studentId, Semester = @semester, SourceFile = @sourceFile,
                       WorkflowRunId = @workflowRunId, ReceivedAt = SYSUTCDATETIME(), ProcessedAt = NULL
                 WHERE RegistrationId = @registrationId AND Status = 'FAILED';
                """,
                new { registrationId, studentId, semester, sourceFile, workflowRunId });

            return reset == 1 ? (false, null) : (true, "PROCESSING");
        }

        return await IsOwnRetryAsync(connection, registrationId, workflowRunId)
            ? (false, null)
            : (true, existingStatus);
    }

    /// <summary>
    /// True if this workflow run already recorded the request and is still processing it.
    /// Without this check, a retry after a lost response would look like a duplicate
    /// and the request would stay in PROCESSING.
    /// </summary>
    private static async Task<bool> IsOwnRetryAsync(
        SqlConnection connection, string registrationId, string? workflowRunId) =>
        await connection.ExecuteScalarAsync<int>(
            """
            SELECT COUNT(*) FROM RegistrationRequests
             WHERE RegistrationId = @registrationId
               AND WorkflowRunId = @workflowRunId
               AND Status = 'PROCESSING';
            """,
            new { registrationId, workflowRunId }) > 0;
}
