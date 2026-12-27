using System;
using System.Collections.Generic;

namespace CourseRegistration.Functions.Models;

/// <summary>Input for BuildReport. Semester is optional; the active semester is used if empty.</summary>
public record BuildReportInput(string? Semester, bool Store = false);

/// <summary>One course section in the report.</summary>
public class SectionReportRow
{
    public string CourseId { get; set; } = "";
    public string CourseName { get; set; } = "";
    public string SectionId { get; set; } = "";
    public int MaxCapacity { get; set; }
    public int EnrolledStudents { get; set; }
    public int ActualEnrolments { get; set; }
    public int RemainingCapacity => MaxCapacity - EnrolledStudents;
    public double OccupancyPercent => MaxCapacity == 0 ? 0 : Math.Round(100.0 * EnrolledStudents / MaxCapacity, 1);
    public bool IsFull => EnrolledStudents >= MaxCapacity;
}

/// <summary>Number of registration requests per status.</summary>
public class StatusCount
{
    public string Status { get; set; } = "";
    public int Total { get; set; }
}