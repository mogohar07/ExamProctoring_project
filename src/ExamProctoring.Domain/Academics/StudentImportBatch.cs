namespace ExamProctoring.Domain.Academics;

// One confirmed per-course student import (Phase 11, TL-B, B12): who uploaded which sheet into which course, and what
// happened to each row. The sheet itself is never stored (P2), and neither is any National ID: rows keep only the
// Academic ID, the name and the outcome.
public class StudentImportBatch
{
    public const int FileHashLength = 64;
    public const int InitialPasswordMaxLength = 30;

    public Guid Id { get; set; }

    public Guid SubjectId { get; set; }

    // The optional study group the new and reused students were also added to (U-7). Kept as a plain value.
    public Guid? GroupId { get; set; }

    public Guid CreatedById { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    // SHA-256 of the uploaded file (hex), so the Admin can see that the same file was imported before.
    public string FileSha256 { get; set; } = string.Empty;

    // How new accounts got their first password: "national_id" or "activation_link" (StudentAccounts:InitialPassword).
    public string InitialPassword { get; set; } = string.Empty;

    public int TotalRows { get; set; }

    // New accounts created.
    public int CreatedCount { get; set; }

    // Existing accounts found by Academic ID and newly enrolled.
    public int EnrolledCount { get; set; }

    // Self-registered accounts with the confirmed university email that got the Academic ID and were enrolled (U-8).
    public int LinkedCount { get; set; }

    // Rows whose student was already enrolled: nothing changed.
    public int AlreadyEnrolledCount { get; set; }

    // Rows held for Admin review: nothing changed (U-8).
    public int ReviewCount { get; set; }
}

// The outcome of one row of a confirmed import.
public class StudentImportRowResult
{
    public const int OutcomeMaxLength = 30;
    public const int ReasonMaxLength = 300;

    public Guid Id { get; set; }

    public Guid BatchId { get; set; }

    public int RowNumber { get; set; }

    public string AcademicId { get; set; } = string.Empty;

    public string FullName { get; set; } = string.Empty;

    // StudentImportOutcomes.
    public string Outcome { get; set; } = string.Empty;

    // The account the row was matched to or created as; null for rows held for review with no single match.
    public Guid? StudentId { get; set; }

    // Why a row was held for review (a code from StudentImportReasons), or a note for other rows.
    public string? Reason { get; set; }
}

public static class StudentImportOutcomes
{
    // A new student account was created and enrolled.
    public const string Created = "created";
    // An existing account with this Academic ID was enrolled.
    public const string Enrolled = "enrolled";
    // A self-registered account with this confirmed university email got the Academic ID and was enrolled (U-8, U-9).
    public const string Linked = "linked";
    // The student was already enrolled in the course; nothing changed.
    public const string AlreadyEnrolled = "already_enrolled";
    // Held for Admin review; nothing changed.
    public const string Review = "review";
    // Only in previews: the row has errors. A file with any invalid row is never imported.
    public const string Invalid = "invalid";
}

public static class StudentImportReasons
{
    public const string NameMismatch = "name_mismatch";
    public const string NationalIdMismatch = "national_id_mismatch";
    public const string NationalIdOnAnotherAccount = "national_id_on_another_account";
    public const string EmailNotConfirmed = "email_not_confirmed";
    public const string EmailInUse = "email_in_use";
    public const string NotAStudent = "not_a_student";
}
