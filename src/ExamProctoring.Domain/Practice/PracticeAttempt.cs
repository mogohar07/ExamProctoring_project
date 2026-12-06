namespace ExamProctoring.Domain.Practice;

// One submission of a practice exam, graded at once (one mark per question, all-or-nothing). A student may take the
// same practice exam again; every attempt is kept as history.
public class PracticeAttempt
{
    public Guid Id { get; set; }

    public Guid PracticeExamId { get; set; }

    public Guid OwnerId { get; set; }

    public DateTimeOffset SubmittedAt { get; set; }

    public int CorrectCount { get; set; }

    public int QuestionCount { get; set; }

    public decimal Percent { get; set; }

    // The selected option ids per question (JSON).
    public string AnswersJson { get; set; } = "[]";
}
