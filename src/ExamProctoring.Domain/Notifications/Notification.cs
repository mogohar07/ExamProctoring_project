namespace ExamProctoring.Domain.Notifications;

// An in-app notification for one user. Created by the server when something the user should know about happens.
public class Notification
{
    public const int TitleMaxLength = 200;
    public const int BodyMaxLength = 1000;

    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    // NotificationTypes.
    public string Type { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Body { get; set; } = string.Empty;

    // What it is about, for the client to link to (for example the exam or attempt id).
    public Guid? ExamId { get; set; }

    public Guid? AttemptId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ReadAt { get; set; }
}

public static class NotificationTypes
{
    // Students: an exam assigned to them was published, cancelled, or its results were released.
    public const string ExamPublished = "exam_published";
    public const string ExamCancelled = "exam_cancelled";
    public const string ResultsReleased = "results_released";

    // Student: their attempt was ended at the proctoring warning limit.
    public const string AttemptTerminated = "attempt_terminated";

    // Instructor: a submitted attempt has answers to mark.
    public const string GradingNeeded = "grading_needed";

    // Instructor (Phase 13): a student's attempt on their exam was ended at the proctoring warning limit; the incidents
    // wait for review.
    public const string ProctoringAlert = "proctoring_alert";

    // Instructor: the Examora AI service lost a student's exam monitoring (the browser did not reconnect, or the AI
    // service restarted). The exam is no longer watched by the camera until the student's page starts it again.
    public const string AiMonitoringLost = "ai_monitoring_lost";
}
