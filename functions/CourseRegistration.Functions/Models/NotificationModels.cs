namespace CourseRegistration.Functions.Models;

/// <summary>Input for SendNotification.</summary>
public record NotificationInput(string? RegistrationId);

/// <summary>Input for MarkFailed, called from the workflow's Catch scopes.</summary>
public record MarkFailedInput(string? RegistrationId, string? Stage, string? ErrorMessage);