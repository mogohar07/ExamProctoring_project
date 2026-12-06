namespace ExamProctoring.Application.Practice;

// Reads the text of a lecture file (PDF or Word .docx) in memory. The type is detected from the content, never from the
// file name. Implementations never store the file and never log its content.
public interface ILectureTextExtractor
{
    // Stops reading once maxCharacters are collected (only the beginning of a long lecture is used).
    LectureTextResult Extract(byte[] content, int maxPdfPages, int maxCharacters, CancellationToken ct);
}

// FileType: "pdf" or "docx" when recognised. Failure: unsupported (neither, an old .doc or an encrypted Office file),
// unreadable (damaged, password-protected PDF, too slow to read), too_many_pages, or null on success. Incomplete: reading
// stopped at maxCharacters before the end of the file.
public sealed record LectureTextResult(string? FileType, string Text, string? Failure, bool Incomplete = false)
{
    public const string Pdf = "pdf";
    public const string Docx = "docx";
    public const string Unsupported = "unsupported";
    public const string Unreadable = "unreadable";
    public const string TooManyPages = "too_many_pages";

    public static LectureTextResult Fail(string failure, string? fileType = null) => new(fileType, string.Empty, failure);
}
