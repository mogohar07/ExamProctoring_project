using ExamProctoring.Domain.Exams;

namespace ExamProctoring.Application.Exams;

// An exam as instructors see it (D28): exactly these fields. EndsAt and Phase are calculated on read; RowVersion and
// InstructorId are never returned.
public sealed record ExamResponse(
    Guid Id,
    string Title,
    string? Description,
    DateTimeOffset StartsAt,
    int DurationMinutes,
    DateTimeOffset EndsAt,
    string Status,
    string Phase,
    int WarningLimit,
    DateTimeOffset? PublishedAt)
{
    public Guid? SubjectId { get; init; }

    public decimal? PlannedTotalMarks { get; init; }

    public string? Instructions { get; init; }

    public decimal? PassMarkPercent { get; init; }

    public bool RandomizeQuestions { get; init; }

    public bool RandomizeOptions { get; init; }

    public bool AllowBackNavigation { get; init; }

    public bool AssignSubjectStudents { get; init; }

    // SpecificStudents, SpecificGroups, AllActiveStudents, or null when not chosen yet.
    public string? AccessMode { get; init; }

    public bool RequireIdentityVerification { get; init; }

    public string? CreationMethod { get; init; }

    public DateTimeOffset? ResultsPublishedAt { get; init; }

    internal static ExamResponse From(Exam exam, DateTimeOffset now) => Base(exam, now) with
    {
        SubjectId = exam.SubjectId,
        PlannedTotalMarks = exam.PlannedTotalMarks,
        Instructions = exam.Instructions,
        PassMarkPercent = exam.PassMarkPercent,
        RandomizeQuestions = exam.RandomizeQuestions,
        RandomizeOptions = exam.RandomizeOptions,
        AllowBackNavigation = exam.AllowBackNavigation,
        AssignSubjectStudents = exam.AssignSubjectStudents,
        AccessMode = exam.AccessMode?.ToString(),
        RequireIdentityVerification = exam.RequireIdentityVerification,
        CreationMethod = exam.CreationMethod,
        ResultsPublishedAt = exam.ResultsPublishedAt,
    };

    private static ExamResponse Base(Exam exam, DateTimeOffset now) => new(
        exam.Id,
        exam.Title,
        exam.Description,
        exam.StartsAt,
        exam.DurationMinutes,
        exam.EndsAt,
        exam.DisplayStatusAt(now),
        exam.PhaseAt(now).ToString(),
        exam.WarningLimit,
        exam.PublishedAt);
}
