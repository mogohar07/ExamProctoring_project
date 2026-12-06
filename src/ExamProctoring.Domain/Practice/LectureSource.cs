namespace ExamProctoring.Domain.Practice;

// A lecture file a student uploaded for AI self-assessment (Sprint 3). Only the extracted text is kept, never the
// original file; the text is private to its owner and used only to generate that student's practice exams.
public class LectureSource
{
    public const int TitleMaxLength = 200;
    public const int FileNameMaxLength = 255;

    public Guid Id { get; set; }

    public Guid OwnerId { get; set; }

    public string Title { get; set; } = string.Empty;

    // The uploaded file's name, for display only (never used as a path).
    public string FileName { get; set; } = string.Empty;

    // "pdf" or "docx", detected from the content.
    public string FileType { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    // SHA-256 of the file (lowercase hex), to tell the student when the same file is uploaded again.
    public string ContentSha256 { get; set; } = string.Empty;

    public string Text { get; set; } = string.Empty;

    public int TextLength { get; set; }

    // True when the extracted text was longer than the limit and only its beginning was kept.
    public bool Truncated { get; set; }

    public DateTimeOffset UploadedAt { get; set; }
}
