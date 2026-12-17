using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Net;
using System.Text.Json;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;

namespace CourseRegistration.Functions.Infrastructure;

/// <summary>Small helpers so every function reads and writes JSON the same way.</summary>
public static class HttpJson
{
    // camelCase names, case-insensitive reading ("registrationId" and "RegistrationId" both work)
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static async Task<T> ReadBodyAsync<T>(HttpRequestData request)
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<T>(request.Body, Options);
            return body ?? throw new PermanentFailureException("Request body is empty.");
        }
        catch (JsonException ex)
        {
            throw new PermanentFailureException($"Request body is not valid JSON: {ex.Message}");
        }
    }

    public static Task<HttpResponseData> OkAsync(HttpRequestData request, object body)
        => WriteAsync(request, HttpStatusCode.OK, body);

    // Serialized with our own options so property names are always camelCase
    // (the Logic App refers to them by exact name, e.g. body('ParseRequest')?['isValid']).
    private static async Task<HttpResponseData> WriteAsync(HttpRequestData request, HttpStatusCode status, object body)
    {
        var response = request.CreateResponse(status);
        response.Headers.Add("Content-Type", "application/json; charset=utf-8");
        await response.WriteStringAsync(JsonSerializer.Serialize(body, Options));
        return response;
    }

    /// <summary>
    /// Logs the failure (visible in Application Insights) and returns it with the status code
    /// that tells the Logic App whether to retry. See FailureClassifier.
    /// </summary>
    public static async Task<HttpResponseData> FailureAsync(
        HttpRequestData request, Exception ex, ILogger logger, string operationName)
    {
        var (status, kind) = FailureClassifier.Classify(ex);

        logger.LogError(ex, "{Operation} failed with a {Kind} failure: {Message}", operationName, kind, ex.Message);

        return await WriteAsync(request, status, new { error = kind, operation = operationName, message = ex.Message });
    }
}
