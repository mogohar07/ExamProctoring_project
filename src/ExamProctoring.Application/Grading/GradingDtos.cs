namespace ExamProctoring.Application.Grading;

// ---- Instructor: attempts, review and marking ----

public sealed record InstructorAttemptSummary(
    Guid Id,
    Guid StudentId,
    string StudentName,
    string StudentEmail,
    string Status,
    string GradingStatus,
    DateTimeOffset StartedAt,
    DateTimeOffset? SubmittedAt,
    decimal? TotalScore,
    decimal MaxScore,
    // Answers still waiting for the instructor (essays, code not scored yet).
    int AnswersToGrade);

public sealed record InstructorAttemptListResponse(
    Guid ExamId, string ExamTitle, DateTimeOffset? ResultsReleasedAt, IReadOnlyList<InstructorAttemptSummary> Items);

public sealed record ReviewOption(Guid Id, string Text, bool IsCorrect, bool Selected);

public sealed record ReviewTestCase(string Input, string ExpectedOutput, bool IsHidden, int Weight);

public sealed record ReviewAnswer(
    Guid QuestionId,
    int Position,
    string Type,
    string Text,
    decimal Marks,
    string? ModelAnswer,
    IReadOnlyList<ReviewOption> Options,
    string? TextAnswer,
    string? Code,
    string? Language,
    DateTimeOffset? SavedAt,
    decimal? AutoScore,
    decimal? AwardedMarks,
    string? Feedback,
    DateTimeOffset? GradedAt,
    bool NeedsGrading)
{
    public IReadOnlyList<ReviewTestCase>? Tests { get; init; }

    // Code answers: Queued, Graded, Failed or Manual (see CodeGradingStatuses), and the tests passed.
    public string? CodeGradingStatus { get; init; }

    public int? CodeTestsPassed { get; init; }

    public int? CodeTestsTotal { get; init; }
}

public sealed record AttemptReviewResponse(InstructorAttemptSummary Attempt, Guid ExamId, string ExamTitle, IReadOnlyList<ReviewAnswer> Answers);

// PUT /api/attempts/{id}/answers/{questionId}/marks. Marks between 0 and the question's marks (2 decimals).
public sealed record MarkAnswerRequest(decimal? Marks, string? Feedback);

public sealed record MarkAnswerResponse(Guid AttemptId, Guid QuestionId, decimal AwardedMarks, string? Feedback, string GradingStatus, decimal? TotalScore);

public sealed record ResultsReleaseResponse(Guid ExamId, DateTimeOffset ResultsReleasedAt, int ReleasedAttempts);

// ---- Student: released results ----

public sealed record StudentResultSummary(
    Guid AttemptId,
    Guid ExamId,
    string ExamTitle,
    string? SubjectName,
    DateTimeOffset? SubmittedAt,
    decimal Score,
    decimal MaxScore,
    decimal Percent,
    // Null when the exam has no pass mark.
    bool? Passed,
    // When the instructor released the results.
    DateTimeOffset ReleasedAt)
{
    public const string ReleasedByInstructor = "released";

    // Always "released": results are visible only after the instructor's release (U-11). The field stays so clients that
    // read it keep working; the former value "instant" is no longer used.
    public string ReleaseMode { get; init; } = ReleasedByInstructor;
}

public sealed record StudentResultListResponse(IReadOnlyList<StudentResultSummary> Items);

public sealed record StudentResultQuestion(
    int Position,
    Guid QuestionId,
    string Type,
    string Text,
    decimal Marks,
    decimal AwardedMarks,
    string? Feedback,
    IReadOnlyList<Guid> SelectedOptionIds,
    string? TextAnswer,
    string? Code,
    string? Language);

public sealed record StudentResultResponse(StudentResultSummary Summary, IReadOnlyList<StudentResultQuestion> Questions);

// ---- Instructor: exam report ----

public sealed record QuestionStatistics(
    Guid QuestionId, int Position, string Type, string Text, decimal Marks, int Answered, decimal? AverageMarks, int FullMarks);

public sealed record ExamReportResponse(
    Guid ExamId,
    string Title,
    string Status,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    decimal MaxScore,
    decimal? PassMarkPercent,
    int EligibleStudents,
    int Attempts,
    int InProgress,
    int Submitted,
    int Graded,
    decimal? AverageScore,
    decimal? HighestScore,
    decimal? LowestScore,
    int? Passed,
    DateTimeOffset? ResultsReleasedAt,
    IReadOnlyList<QuestionStatistics> Questions);
