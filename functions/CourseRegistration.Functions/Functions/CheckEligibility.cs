using System;
using System.Threading.Tasks;
using CourseRegistration.Functions.Infrastructure;
using CourseRegistration.Functions.Models;
using Dapper;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace CourseRegistration.Functions.Functions;

/// <summary>
/// Request-level check, run in PARALLEL with CheckTuition.
/// A student is eligible only if they exist in the database and their status is ACTIVE.
/// The result is data (passed = true/false), not an error: the Choice state decides what to do with it.
/// </summary>
public class CheckEligibility(ILogger<CheckEligibility> logger)
{
    private const string OperationName = "CheckEligibility";

    [Function(OperationName)]
    public async Task<HttpResponseData> Run(
        [HttpTrigger(AuthorizationLevel.Function, "post")] HttpRequestData request)
    {
        try
        {
            var input = await HttpJson.ReadBodyAsync<StudentCheckInput>(request);

            await using var connection = await Db.OpenAsync();
            await FaultInjector.ThrowIfInjectedAsync(connection, input.RegistrationId, OperationName);

            var status = string.IsNullOrWhiteSpace(input.StudentId)
                ? null
                : await connection.QuerySingleOrDefaultAsync<string>(
                    "SELECT Status FROM Students WHERE StudentId = @studentId;",
                    new { studentId = input.StudentId });

            var result = status switch
            {
                null => new CheckResult(false, "STUDENT_NOT_FOUND"),
                "ACTIVE" => new CheckResult(true, null),
                _ => new CheckResult(false, $"STUDENT_NOT_ACTIVE ({status})")
            };

            logger.LogInformation(
                "Eligibility for {StudentId} ({RegistrationId}): passed={Passed}, reason={Reason}",
                input.StudentId, input.RegistrationId, result.Passed, result.Reason);

            return await HttpJson.OkAsync(request, result);
        }
        catch (Exception ex)
        {
            return await HttpJson.FailureAsync(request, ex, logger, OperationName);
        }
    }
}
