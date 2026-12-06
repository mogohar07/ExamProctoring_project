namespace ExamProctoring.Domain.Exams;

// Who may take an exam, chosen explicitly by the instructor (2026-12-02 decision). Stored as a string. An exam with no
// mode (null) has not been given an audience yet: no student can see it and it cannot be published.
//  - SpecificStudents: only the students assigned directly (ExamStudentAssignments).
//  - SpecificGroups: only the members of the assigned groups (ExamGroupAssignments).
//  - AllActiveStudents: every active student account.
// Assignments of the kind the mode does not use are kept but give no access.
public enum ExamAccessMode
{
    SpecificStudents,
    SpecificGroups,
    AllActiveStudents
}

public static class ExamAccessModes
{
    public const string SpecificStudents = "SpecificStudents";
    public const string SpecificGroups = "SpecificGroups";
    public const string AllActiveStudents = "AllActiveStudents";

    public static readonly IReadOnlyList<string> All = [SpecificStudents, SpecificGroups, AllActiveStudents];

    public static bool TryParse(string? value, out ExamAccessMode mode)
    {
        mode = default;
        return value is not null && All.Contains(value) && Enum.TryParse(value, out mode);
    }
}
