using System.Collections.Generic;

namespace CourseRegistration.Functions.Models;

/// <summary>Input for EvaluateCourse: one item of the Map / For each loop.</summary>
public record EvaluateCourseInput(string? RegistrationId, string? StudentId, string? Semester, CourseItem? Course);

/// <summary>
/// Result for one requested course. Credits and Schedule are returned even for rejected
/// courses so the result is easy to read in the workflow run history.
/// </summary>
public record CourseEvaluation(
    int ItemNo,
    string CourseId,
    string SectionId,
    bool Eligible,
    string? Reason,
    int Credits,
    List<MeetingSlot> Schedule,
    List<string> MissingPrerequisites);

/// <summary>One weekly meeting of a section, e.g. MON 09:00-12:00.</summary>
public class MeetingSlot
{
    public string Day { get; set; } = "";
    public string Start { get; set; } = "";
    public string End { get; set; } = "";
}

/// <summary>Row read from CourseSections + Courses.</summary>
public class SectionInfo
{
    public int Credits { get; set; }
    public int MaxCapacity { get; set; }
    public int EnrolledCount { get; set; }
}