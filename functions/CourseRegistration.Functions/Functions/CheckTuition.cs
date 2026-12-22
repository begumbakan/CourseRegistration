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
/// Request-level check, run in PARALLEL with CheckEligibility.
/// Registration is allowed only if the student's tuition status is PAID.
/// Independent of the eligibility check (different column, no shared state), which is why
/// the two can safely run at the same time.
/// </summary>
public class CheckTuition(ILogger<CheckTuition> logger)
{
    private const string OperationName = "CheckTuition";

    [Function(OperationName)]
    public async Task<HttpResponseData> Run(
        [HttpTrigger(AuthorizationLevel.Function, "post")] HttpRequestData request)
    {
        try
        {
            var input = await HttpJson.ReadBodyAsync<StudentCheckInput>(request);

            await using var connection = await Db.OpenAsync();
            await FaultInjector.ThrowIfInjectedAsync(connection, input.RegistrationId, OperationName);

            var tuitionStatus = string.IsNullOrWhiteSpace(input.StudentId)
                ? null
                : await connection.QuerySingleOrDefaultAsync<string>(
                    "SELECT TuitionStatus FROM Students WHERE StudentId = @studentId;",
                    new { studentId = input.StudentId });

            var result = tuitionStatus switch
            {
                null => new CheckResult(false, "STUDENT_NOT_FOUND"),
                "PAID" => new CheckResult(true, null),
                _ => new CheckResult(false, "TUITION_OUTSTANDING")
            };

            logger.LogInformation(
                "Tuition for {StudentId} ({RegistrationId}): passed={Passed}, reason={Reason}",
                input.StudentId, input.RegistrationId, result.Passed, result.Reason);

            return await HttpJson.OkAsync(request, result);
        }
        catch (Exception ex)
        {
            return await HttpJson.FailureAsync(request, ex, logger, OperationName);
        }
    }
}
