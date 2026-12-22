using System.Collections.Generic;

namespace CourseRegistration.Functions.Models;

/// <summary>
/// Input for CommitRegistration. Two modes:
///  - RequestRejectionReason set  -> whole request rejected (invalid / ineligible / unpaid); Courses are recorded as rejected
///  - otherwise                   -> apply Decisions from ResolveConflicts
/// </summary>
public record CommitRegistrationInput(
    string? RegistrationId,
    string? StudentId,
    string? Semester,
    string? RequestRejectionReason,
    List<CourseItem>? Courses,
    List<CourseDecision>? Decisions);

/// <summary>Final, persisted result of a registration.</summary>
public record CommitResult(
    string RegistrationId,
    string Status,
    bool AlreadyFinalized,
    int ApprovedCount,
    int RejectedCount,
    List<CourseDecision> Decisions);