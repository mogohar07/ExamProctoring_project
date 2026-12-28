namespace ExamProctoring.Application.Attempts;

// ---- Student exam list and details ----

public sealed record StudentExamListQuery(string? Filter, int? Page, int? PageSize)
{
    // upcoming: not started yet; available: open now and not submitted; completed: the student took it (submitted, or
    // started and the exam has ended); missed: the exam ended and the student never started it; terminated (Phase 13): the
    // attempt was ended at the proctoring warning limit (also counted as completed); all.
    public static readonly string[] Filters = ["all", "upcoming", "available", "completed", "missed", "terminated"];
}

public sealed record StudentAttemptSummary(Guid Id, string Status, DateTimeOffset StartedAt, DateTimeOffset? SubmittedAt);

public sealed record StudentExamResponse(
    Guid Id,
    string Title,
    string? Description,
    string? SubjectName,
    DateTimeOffset StartsAt,
    int DurationMinutes,
    DateTimeOffset EndsAt,
    string Phase,
    string Status,
    int QuestionCount,
    decimal TotalMarks,
    bool AllowBackNavigation,
    StudentAttemptSummary? Attempt,
    // True while the exam is open and the student has not submitted (starting again resumes the same attempt).
    bool CanStart,
    // True once the instructor has released results and the student has an attempt.
    bool ResultAvailable)
{
    // Details only (null in the list).
    public string? Instructions { get; init; }

    // Details only: whether the student has consented to proctoring for this exam (required before starting).
    public bool? ProctoringConsentGiven { get; init; }

    // Sprint 2: the student must pass a face check (POST /api/exams/{id}/identity-verification) before starting.
    public bool RequiresIdentityVerification { get; init; }

    // The check is the live camera check of the AI service (POST /api/exams/{id}/pre-exam), not one photo.
    public bool LiveIdentityCheck { get; init; }

    // Details only: the end of the student's latest passed check, while it is still valid; otherwise null.
    public DateTimeOffset? IdentityVerifiedUntil { get; init; }
}

public sealed record StudentExamListResponse(IReadOnlyList<StudentExamResponse> Items, int Page, int PageSize, int TotalCount);

// ---- Attempt as the student sees it (never correct options, model answers or hidden tests) ----

public sealed record StudentOptionView(Guid Id, string Text);

public sealed record StudentTestCaseView(string Input, string ExpectedOutput);

public sealed record StudentAnswerView(
    IReadOnlyList<Guid> SelectedOptionIds, string? Text, string? Code, string? Language, int Revision, DateTimeOffset SavedAt);

public sealed record StudentQuestionView(
    Guid Id,
    int Position,
    string Type,
    string Text,
    decimal Marks,
    // MCQ: true when several options are correct (pick all that apply).
    bool AllowsMultipleAnswers,
    IReadOnlyList<StudentOptionView> Options,
    // With back navigation off, questions before the furthest one reached can no longer be changed.
    bool Locked,
    StudentAnswerView? Answer)
{
    // Code questions only.
    public IReadOnlyList<string>? Languages { get; init; }

    public string? DefaultLanguage { get; init; }

    public bool? AutoCompletionEnabled { get; init; }

    public string? StarterCode { get; init; }

    public int? TimeLimitSeconds { get; init; }

    // Visible tests only, as examples.
    public IReadOnlyList<StudentTestCaseView>? ExampleTests { get; init; }
}

public sealed record AttemptTimeResponse(
    Guid AttemptId, string Status, DateTimeOffset ServerNow, DateTimeOffset Deadline, int RemainingSeconds, DateTimeOffset? SubmittedAt)
{
    // Submit response only: true when the result can be read now at GET /api/attempts/{id}/result (only when the
    // instructor has already released the exam's results); false otherwise, MCQ-only exams included (U-11); null on other
    // responses.
    public bool? ResultAvailable { get; init; }
}

public sealed record StudentAttemptResponse(
    Guid Id,
    Guid ExamId,
    string ExamTitle,
    string? Instructions,
    string Status,
    DateTimeOffset StartedAt,
    DateTimeOffset Deadline,
    DateTimeOffset ServerNow,
    int RemainingSeconds,
    DateTimeOffset? SubmittedAt,
    bool AllowBackNavigation,
    int CurrentPosition,
    IReadOnlyList<StudentQuestionView> Questions)
{
    // Proctoring: warnings so far against the exam's limit (the attempt is terminated at the limit), and how often the
    // page should send POST /api/attempts/{id}/heartbeat.
    public int WarningCount { get; init; }

    public int WarningLimit { get; init; }

    public int HeartbeatIntervalSeconds { get; init; }

    // True while the exam camera must stream to the AI service: the page calls POST /api/attempts/{id}/monitoring.
    public bool AiMonitoring { get; init; }
}

// PUT /api/attempts/{id}/answers/{questionId}. Revision is the client's counter for this answer: a save with a
// revision lower than the stored one is ignored as stale (an older autosave arriving late).
public sealed record SaveAnswerRequest(IReadOnlyList<string?>? SelectedOptionIds, string? Text, string? Code, string? Language, int? Revision)
{
    public override string ToString() => "SaveAnswerRequest { }";
}

public sealed record SaveAnswerResponse(Guid QuestionId, int Revision, DateTimeOffset SavedAt, bool Stale, int RemainingSeconds);

// PUT /api/attempts/{id}/progress. Position is 1-based, as in StudentQuestionView.Position.
public sealed record SaveProgressRequest(int? Position);
