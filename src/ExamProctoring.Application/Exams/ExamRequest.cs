namespace ExamProctoring.Application.Exams;

// POST /api/exams and PUT /api/exams/{id} (§7, D25, D27). An update replaces all four fields. The warning limit is
// not part of the request; the server sets it from the general setting (D26).
public sealed record ExamRequest(string? Title, string? Description, string? StartsAt, int? DurationMinutes)
{
    // Optional on create (POST /api/exams); later changed with PUT /api/exams/{id}/settings. Ignored by PUT /api/exams/{id},
    // so a client that only sends the four fields above never clears them.
    public ExamSettingsRequest? Settings { get; init; }
}

// PUT /api/exams/{id}/settings: every value replaced; a missing value takes its default (no subject, no planned total, no
// instructions, no pass mark, no shuffling, back navigation allowed, subject students not assigned automatically).
public sealed record ExamSettingsRequest(
    string? SubjectId,
    decimal? PlannedTotalMarks,
    string? Instructions,
    decimal? PassMarkPercent,
    bool? RandomizeQuestions,
    bool? RandomizeOptions,
    bool? AllowBackNavigation,
    bool? AssignSubjectStudents,
    string? CreationMethod)
{
    // Sprint 2: students must pass the pre-exam face check before starting. Only allowed when face verification is
    // configured on the server. Missing = false.
    public bool? RequireIdentityVerification { get; init; }

    public const int InstructionsMaxLength = 4000;
    public static readonly string[] CreationMethods = ["manual", "word"];
}
