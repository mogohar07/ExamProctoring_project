namespace ExamProctoring.Domain.Exams;

// An exam and its schedule (§5.2), owned by one instructor (§2.2). Only Draft exams may be hard-deleted; published
// exams never are (§5.1).
public class Exam
{
    // The entity's starting value (R4). Exams created through the API take the configured warning limit instead (D26).
    public const int DefaultWarningLimit = 3;

    // D25: an exam lasts at most 6 hours.
    public const int MaxDurationMinutes = 360;

    public Guid Id { get; set; }

    private Guid _instructorId;

    // The instructor who created the exam. History only: never rewritten, also when ownership moves (Phase 10, U-21).
    // Setting it on a new exam also makes that instructor the owner, unless an owner was already set.
    public Guid InstructorId
    {
        get => _instructorId;
        set
        {
            _instructorId = value;
            if (OwnerId == Guid.Empty)
                OwnerId = value;
        }
    }

    // The exam's current owner (Phase 10, U-21). Starts as the creator. When a co-instructor is removed from the exam's
    // course, or a responsible instructor is replaced and not kept, the exams they owned in that course move to the
    // course's responsible instructor. Access to a course exam follows the course's current instructors, not the owner;
    // an exam with no course is managed only by its owner.
    public Guid OwnerId { get; set; }

    public string Title { get; set; } = string.Empty;

    public string? Description { get; set; }

    public DateTimeOffset StartsAt { get; set; }

    public int DurationMinutes { get; set; }

    public ExamStatus Status { get; set; } = ExamStatus.Draft;

    public int WarningLimit { get; set; } = DefaultWarningLimit;

    public DateTimeOffset? PublishedAt { get; set; }

    // The subject the exam belongs to (optional).
    public Guid? SubjectId { get; set; }

    // The total the instructor plans for (optional); the real total is the sum of the questions' marks.
    public decimal? PlannedTotalMarks { get; set; }

    // Instructions shown to students before they start.
    public string? Instructions { get; set; }

    // Pass mark as a percentage of the total (optional). Results report pass/fail only when it is set.
    public decimal? PassMarkPercent { get; set; }

    // Per-attempt shuffling of questions and of MCQ options.
    public bool RandomizeQuestions { get; set; }

    public bool RandomizeOptions { get; set; }

    // Whether students may go back to earlier questions (the server rejects answers to earlier questions when false).
    public bool AllowBackNavigation { get; set; } = true;

    // Who may take the exam (ExamAccessMode). New exams start with CourseEnrollment and publishing sets it (Phase 12);
    // the older modes remain only on exams published before Phase 12.
    public ExamAccessMode? AccessMode { get; set; }

    // Legacy (before 2026-12-02): every student of the subject was assigned. No longer gives access; the data migration
    // AddExamAccessMode copied those students into direct assignments and cleared the flag. New requests cannot set it.
    public bool AssignSubjectStudents { get; set; }

    // Sprint 2: the student must pass a face check (POST /api/exams/{id}/identity-verification) before starting or resuming.
    public bool RequireIdentityVerification { get; set; }

    // How the questions are entered (manual or word); informational only.
    public string? CreationMethod { get; set; }

    public DateTimeOffset? ResultsPublishedAt { get; set; }

    public DateTimeOffset? AnalysisCompletedAt { get; set; }

    // SQL Server rowversion: changes on every update of the exam row and guards against stale updates (§5.1).
    public byte[] RowVersion { get; set; } = [];

    // Fixed window (§2.2). Calculated, not stored.
    public DateTimeOffset EndsAt => StartsAt.AddMinutes(DurationMinutes);

    // The status shown to clients: a Published exam whose end time has passed is Finished. Computed from the stored status
    // and the server clock, so it is right even when nobody uses the system.
    public string DisplayStatusAt(DateTimeOffset now) =>
        Status == ExamStatus.Published && now >= EndsAt ? ExamDisplayStatus.Finished : Status.ToString();

    // D28: Upcoming before StartsAt, Open from StartsAt until EndsAt, Closed from EndsAt on. Calculated on read for
    // every status; it is not the exam's status.
    public ExamPhase PhaseAt(DateTimeOffset now) =>
        now < StartsAt ? ExamPhase.Upcoming
        : now < EndsAt ? ExamPhase.Open
        : ExamPhase.Closed;
}
