namespace ExamProctoring.Domain.Exams;

// One test of a code question: the program's standard input and the expected standard output. Hidden tests are never
// shown to students, before or after the exam; visible ones may be shown as examples.
public class CodeTestCase
{
    public const int InputMaxLength = 20000;
    public const int OutputMaxLength = 20000;

    public Guid Id { get; set; }

    public Guid QuestionId { get; set; }

    public string Input { get; set; } = string.Empty;

    public string ExpectedOutput { get; set; } = string.Empty;

    public bool IsHidden { get; set; }

    // Relative weight within the question (1 by default); the question's marks are split by weight.
    public int Weight { get; set; } = 1;

    public int Position { get; set; }
}

// The languages code questions support. Ids are stored and sent as these lower-case strings.
public static class CodeLanguages
{
    public const string C = "c";
    public const string Cpp = "cpp";
    public const string Java = "java";
    public const string Python = "python";
    public const string JavaScript = "javascript";

    public static readonly IReadOnlyList<string> All = [C, Cpp, Java, Python, JavaScript];

    public static bool IsKnown(string? id) => id is not null && All.Contains(id);
}
