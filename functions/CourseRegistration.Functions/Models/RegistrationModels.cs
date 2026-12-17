namespace CourseRegistration.Functions.Models;

// ----- The JSON file a student uploads to the "incoming" container -----

public class RegistrationFile
{
    public string? RegistrationId { get; set; }
    public string? StudentId { get; set; }
    public string? Semester { get; set; }
    public List<RegistrationFileCourse>? Courses { get; set; }
}

public class RegistrationFileCourse
{
    public string? CourseId { get; set; }
    public string? SectionId { get; set; }
}

// ----- Shapes passed between workflow steps -----

/// <summary>One requested course. ItemNo is its position in the request (1 = first = highest priority).</summary>
public record CourseItem(int ItemNo, string CourseId, string SectionId);

/// <summary>Input for ParseRequest, sent by the Logic App from the Event Grid event.</summary>
public record ParseRequestInput(string? BlobUrl, string? WorkflowRunId);
