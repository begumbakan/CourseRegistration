using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Net;
using Azure;
using Dapper;
using Microsoft.Data.SqlClient;

namespace CourseRegistration.Functions.Infrastructure;

/// <summary>A failure that may succeed if tried again (DB paused/busy, timeout, network).</summary>
public class TransientFailureException(string message) : Exception(message);

/// <summary>A failure that will not fix itself by retrying (missing file, bad configuration).</summary>
public class PermanentFailureException(string message) : Exception(message);

/// <summary>
/// Decides which HTTP status a failure is returned with.
/// The Logic App's retry policy retries 408, 429 and 5xx responses but NOT other 4xx responses, so:
///   transient failure -> 503 (retried with exponential backoff)
///   permanent failure -> 422 (not retried, goes straight to the Catch scope)
///   unexpected bug    -> 500 (retried, then caught)
/// </summary>
public static class FailureClassifier
{
    // Azure SQL error numbers that are documented as transient
    // (database paused/resuming, throttling, failover, connection drops, timeout, deadlock).
    private static readonly HashSet<int> TransientSqlErrors =
    [
        -2, 20, 64, 233, 1205, 4060, 4221, 10053, 10054, 10060, 10928, 10929,
        40143, 40197, 40501, 40540, 40613, 42108, 42109, 49918, 49919, 49920
    ];

    public static (HttpStatusCode Status, string Kind) Classify(Exception ex) => ex switch
    {
        TransientFailureException => (HttpStatusCode.ServiceUnavailable, "TRANSIENT"),
        PermanentFailureException => (HttpStatusCode.UnprocessableEntity, "PERMANENT"),
        SqlException sql when sql.Errors.Cast<SqlError>().Any(e => TransientSqlErrors.Contains(e.Number))
            => (HttpStatusCode.ServiceUnavailable, "TRANSIENT"),
        TimeoutException => (HttpStatusCode.ServiceUnavailable, "TRANSIENT"),
        HttpRequestException => (HttpStatusCode.ServiceUnavailable, "TRANSIENT"),
        RequestFailedException rf when rf.Status == 429 || rf.Status >= 500
            => (HttpStatusCode.ServiceUnavailable, "TRANSIENT"),
        RequestFailedException rf when rf.Status == 404
            => (HttpStatusCode.UnprocessableEntity, "PERMANENT"),
        _ => (HttpStatusCode.InternalServerError, "UNEXPECTED")
    };
}

/// <summary>
/// TEST ONLY (T9 / T10). If a FaultInjection row matches this registration and operation,
/// throws the configured failure and decrements RemainingFailures.
/// A TRANSIENT row with RemainingFailures = 2 fails twice, then lets the 3rd attempt succeed.
/// </summary>
public static class FaultInjector
{
    public static async Task ThrowIfInjectedAsync(SqlConnection connection, string? registrationId, string operationName)
    {
        if (string.IsNullOrWhiteSpace(registrationId))
        {
            return;
        }

        var faultType = await connection.QuerySingleOrDefaultAsync<string>(
            """
            UPDATE FaultInjection
               SET RemainingFailures = RemainingFailures - 1
            OUTPUT inserted.FaultType
             WHERE RegistrationId = @registrationId
               AND OperationName  = @operationName
               AND RemainingFailures > 0;
            """,
            new { registrationId, operationName });

        if (faultType == "TRANSIENT")
        {
            throw new TransientFailureException($"Injected transient failure in {operationName}.");
        }

        if (faultType == "PERMANENT")
        {
            throw new PermanentFailureException($"Injected permanent failure in {operationName}.");
        }
    }
}
