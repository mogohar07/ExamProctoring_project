namespace ExamProctoring.Domain.Exams;

// Who may take an exam. Stored as a string.
//  - CourseEnrollment (Phase 12, TL-E, U-4, U-7): every active student with an active enrollment in the exam's course.
//    New exams get it, and publishing sets it, so every exam published from Phase 12 on uses it. A student whose
//    enrollment ends keeps only an attempt already started (and its result); a late enrollee gets the exam (Q14).
//  - SpecificStudents, SpecificGroups, AllActiveStudents: the instructor's choice before Phase 12 (2026-12-02 decision).
//    Kept only on exams that were already published when the AddCourseExamDistribution migration ran, until they end:
//    the directly assigned students, the members of the assigned groups, or every active student.
// An exam with no mode (null) has no audience: no student can see it. Assignments of the kind the mode does not use are
// kept but give no access.
public enum ExamAccessMode
{
    SpecificStudents,
    SpecificGroups,
    AllActiveStudents,
    CourseEnrollment
}

public static class ExamAccessModes
{
    public const string SpecificStudents = "SpecificStudents";
    public const string SpecificGroups = "SpecificGroups";
    public const string AllActiveStudents = "AllActiveStudents";
    public const string CourseEnrollment = "CourseEnrollment";

    public static readonly IReadOnlyList<string> All = [SpecificStudents, SpecificGroups, AllActiveStudents, CourseEnrollment];

    // True for the instructor-chosen modes from before Phase 12.
    public static bool IsLegacy(ExamAccessMode? mode) => mode is ExamAccessMode.SpecificStudents or ExamAccessMode.SpecificGroups or ExamAccessMode.AllActiveStudents;

    public static bool TryParse(string? value, out ExamAccessMode mode)
    {
        mode = default;
        return value is not null && All.Contains(value) && Enum.TryParse(value, out mode);
    }
}
