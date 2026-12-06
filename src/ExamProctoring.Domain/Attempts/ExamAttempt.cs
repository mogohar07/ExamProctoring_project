namespace ExamProctoring.Domain.Attempts;

public enum AttemptStatus
{
    // Started and not yet submitted; the student can still save answers until the deadline.
    InProgress,

    // Submitted by the student.
    Submitted,

    // Closed by the server at the deadline (the student did not submit).
    AutoSubmitted,

    // Closed by the server when the proctoring warnings reached the exam's warning limit. Answers saved so far are graded.
    Terminated
}

public enum GradingStatus
{
    // Not submitted yet.
    NotGraded,

    // Submitted; automatic grading (MCQ, code) is still to run or some answers need an instructor.
    Pending,

    // Every answer has a score.
    Graded
}

// One student's attempt at one exam (one attempt per student and exam). Times come from the server clock only.
public class ExamAttempt
{
    public const int OrderMaxLength = 40000;

    public Guid Id { get; set; }

    public Guid ExamId { get; set; }

    public Guid StudentId { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    // When answers stop being accepted: the exam's end time.
    public DateTimeOffset Deadline { get; set; }

    public DateTimeOffset? SubmittedAt { get; set; }

    public AttemptStatus Status { get; set; } = AttemptStatus.InProgress;

    // The question ids in the order this student sees them (comma-separated), fixed when the attempt starts.
    public string QuestionOrder { get; set; } = string.Empty;

    // For randomized options: "questionId:optionId,optionId;questionId:..." fixed when the attempt starts.
    public string? OptionOrder { get; set; }

    // With back navigation off: the furthest question position (0-based) the student has reached.
    public int FurthestPosition { get; set; }

    // The question position (0-based) the student was last on, for resuming.
    public int CurrentPosition { get; set; }

    // The client the attempt was started from ("web").
    public string ClientKind { get; set; } = string.Empty;

    public GradingStatus GradingStatus { get; set; } = GradingStatus.NotGraded;

    // Proctoring: events that counted as warnings, and the exam page's last check-in.
    public int WarningCount { get; set; }

    public DateTimeOffset? LastHeartbeatAt { get; set; }

    // Sum of the answers' scores once graded; null while any answer is ungraded.
    public decimal? TotalScore { get; set; }

    public DateTimeOffset? GradedAt { get; set; }

    public byte[] RowVersion { get; set; } = [];

    public bool IsOpenAt(DateTimeOffset now, TimeSpan grace) => Status == AttemptStatus.InProgress && now <= Deadline + grace;
}

// The student's answer to one question of an attempt. Saved repeatedly (autosave); Revision only grows.
public class AttemptAnswer
{
    public const int TextMaxLength = 20000;
    public const int CodeMaxLength = 65536;
    public const int FeedbackMaxLength = 4000;

    public Guid Id { get; set; }

    public Guid AttemptId { get; set; }

    public Guid QuestionId { get; set; }

    // MCQ: the chosen option ids, comma-separated.
    public string? SelectedOptionIds { get; set; }

    // Essay answer.
    public string? TextAnswer { get; set; }

    // Code answer and its language id.
    public string? Code { get; set; }

    public string? Language { get; set; }

    public DateTimeOffset SavedAt { get; set; }

    public int Revision { get; set; }

    // Score from automatic grading (MCQ, code tests), and the final score (instructor override or the automatic one).
    public decimal? AutoScore { get; set; }

    public decimal? AwardedMarks { get; set; }

    public string? Feedback { get; set; }

    public Guid? GradedById { get; set; }

    public DateTimeOffset? GradedAt { get; set; }

    // Code answers: automatic grading by the code-execution service (CodeGradingStatuses), and how many tests passed.
    public string? CodeGradingStatus { get; set; }

    public int? CodeTestsPassed { get; set; }

    public int? CodeTestsTotal { get; set; }
}

public static class CodeGradingStatuses
{
    // Waiting for the code-execution worker.
    public const string Queued = "Queued";

    // Scored from the tests.
    public const string Graded = "Graded";

    // The runner failed (service down, internal error); the instructor marks it.
    public const string Failed = "Failed";

    // No code-execution service is configured; the instructor marks it.
    public const string Manual = "Manual";
}
