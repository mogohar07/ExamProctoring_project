namespace ExamProctoring.Application.Abstractions;

// General exam settings (D26). Read from configuration for now; Admin-managed settings will replace the source later
// without changing the code that uses them.
public interface IExamSettings
{
    // The warning limit copied onto each new exam.
    int WarningLimit { get; }

    // The most options an MCQ may have (D32).
    int MaxMcqOptions { get; }

    // The default run-time limit for a code question's tests, in seconds.
    int DefaultCodeTimeLimitSeconds => 5;

    // Seconds after the deadline during which a late autosave or submit is still accepted.
    int SubmissionGraceSeconds => 15;
}
