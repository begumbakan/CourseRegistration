using System.Collections.Generic;

namespace CourseRegistration.Functions.Models;

/// <summary>Input for ResolveConflicts: all EvaluateCourse results collected from the Map.</summary>
public record ResolveConflictsInput(
    string? RegistrationId,
    string? StudentId,
    string? Semester,
    List<CourseEvaluation>? Evaluations);

/// <summary>Final decision for one requested course.</summary>
public record CourseDecision(
    int ItemNo,
    string CourseId,
    string SectionId,
    bool Approved,
    string? Reason,
    int Credits,
    string? ConflictsWith);

/// <summary>Result of ResolveConflicts: the planned outcome that CommitRegistration will apply.</summary>
public record ConflictResolution(
    string? RegistrationId,
    string? StudentId,
    string? Semester,
    int MaxCredits,
    int ExistingCredits,
    int PlannedCredits,
    int ApprovedCount,
    int RejectedCount,
    string Outcome,
    List<CourseDecision> Decisions);

/// <summary>A time slot the student is already busy in (existing enrolment or a course accepted earlier in this request).</summary>
public class BusySlot
{
    public string Owner { get; set; } = "";
    public string Source { get; set; } = "";
    public string Day { get; set; } = "";
    public string Start { get; set; } = "";
    public string End { get; set; } = "";
}