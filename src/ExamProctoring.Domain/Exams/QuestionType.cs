namespace ExamProctoring.Domain.Exams;

// Stored as a string (§5.1). True/False is a two-option Mcq (§2.2).
public enum QuestionType
{
    Mcq,
    Essay,
    Code
}
