namespace ExamProctoring.Application.Accounts.Import;

// Per-course student import (Phase 11, TL-B): POST /api/admin/subjects/{id}/students/import/preview and
// POST /api/admin/subjects/{id}/students/import (multipart: file, groupId?). The older routes
// /api/admin/students/import[/preview] take the course as the subjectId form field, which is now required.
public sealed record StudentImportRequest(UploadedFile? File, string? SubjectId, string? GroupId)
{
    public const long MaxFileBytes = 2 * 1024 * 1024;
    public const int MaxRows = 500;

    public override string ToString() => "StudentImportRequest { }";
}

// One sheet row as checked. Never carries the National ID.
//  Status: "valid" or "invalid".
//  Action (valid rows): created, enrolled, linked, already_enrolled or review (StudentImportOutcomes); in a preview it is
//  what the import would do.
//  Reason: why a row is held for review (StudentImportReasons).
public sealed record StudentImportRow(
    int RowNumber,
    string FullName,
    string AcademicId,
    string Email,
    string Status,
    string? Action,
    string? Reason,
    Guid? StudentId,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings)
{
    public const string Valid = "valid";
    public const string Invalid = "invalid";

    public override string ToString() => $"StudentImportRow {{ RowNumber = {RowNumber}, Status = {Status}, Action = {Action} }}";
}

public sealed record StudentImportEnrollment(Guid? SubjectId, string? SubjectName, Guid? GroupId, string? GroupName);

public sealed record StudentImportSummary(int Created, int Enrolled, int Linked, int AlreadyEnrolled, int Review);

public sealed record StudentImportPreviewResponse(
    int TotalRows,
    int ValidRows,
    int InvalidRows,
    // True only when there is at least one row and every row is valid. Rows held for review do not block an import.
    bool CanImport,
    StudentImportEnrollment Enrollment,
    StudentImportSummary Summary,
    // How new accounts will get their first password: "national_id" or "activation_link".
    string InitialPassword,
    // When this exact file was last imported into this course, or null.
    DateTimeOffset? SameFileImportedAt,
    IReadOnlyList<StudentImportRow> Rows);

// The result of a confirmed import. No password or National ID is ever returned (K2, B11).
public sealed record StudentImportResponse(
    Guid BatchId,
    int TotalRows,
    StudentImportEnrollment Enrollment,
    StudentImportSummary Summary,
    string InitialPassword,
    IReadOnlyList<StudentImportRow> Rows);

// GET /api/admin/subjects/{id}/student-imports: the course's import history, newest first.
public sealed record StudentImportBatchSummary(
    Guid Id,
    Guid SubjectId,
    Guid? GroupId,
    DateTimeOffset CreatedAt,
    Guid CreatedById,
    string? CreatedByName,
    int TotalRows,
    StudentImportSummary Summary,
    string InitialPassword,
    string FileSha256);

// GET /api/admin/student-imports/{batchId}: one import with every row's outcome.
public sealed record StudentImportBatchDetail(StudentImportBatchSummary Batch, IReadOnlyList<StudentImportRowResultResponse> Rows);

public sealed record StudentImportRowResultResponse(int RowNumber, string AcademicId, string FullName, string Outcome, Guid? StudentId, string? Reason);

// POST /api/admin/subjects/with-students: the new course and the import that enrolled its students.
public sealed record CourseWithStudentsResponse(Academics.SubjectDetailResponse Subject, StudentImportResponse Import);
