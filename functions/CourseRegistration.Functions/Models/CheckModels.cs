namespace CourseRegistration.Functions.Models;

/// <summary>Input for the request-level student checks (CheckEligibility, CheckTuition).</summary>
public record StudentCheckInput(string? RegistrationId, string? StudentId);

/// <summary>Result of a yes/no business check. Reason is null when the check passed.</summary>
public record CheckResult(bool Passed, string? Reason);
