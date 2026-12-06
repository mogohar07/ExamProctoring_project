namespace ExamProctoring.Domain.Exams;

// Stored as a string (§5.1). A new exam is a Draft; publishing is Step 2.4.
public enum ExamStatus
{
    Draft,
    Published,
    Cancelled
}

// The status names clients see: the stored statuses plus Finished (a Published exam after its end time).
public static class ExamDisplayStatus
{
    public const string Draft = "Draft";
    public const string Published = "Published";
    public const string Cancelled = "Cancelled";
    public const string Finished = "Finished";

    public static readonly IReadOnlyList<string> All = [Draft, Published, Cancelled, Finished];
}
