using System.Security.Cryptography;
using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Accounts.Students;
using ExamProctoring.Application.Audit;
using ExamProctoring.Application.Auth;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Academics;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Users;
using FluentValidation;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ExamProctoring.Application.Accounts.Import;

// Per-course student import (Phase 11; TL-B, U-6 to U-9, Dec-D3):
//  - one sheet per course, columns Student Name, Academic ID and National ID ("University Account" is accepted for the
//    Academic ID); no Email column: the email is {AcademicId}@{UniversityDomain};
//  - every row is checked (name, Academic ID format, National ID format, duplicates inside the file); a file with any
//    invalid row is never imported (Dec-D3), and preview never writes;
//  - each valid row is matched (U-8): by Academic ID first; then, with no Academic ID match, by the generated email,
//    linked only when it is a self-registered student whose email is confirmed (U-9); a name or National ID that
//    conflicts, a National ID already on another account, or an unconfirmed or foreign email holds the row for Admin
//    review, and two accounts are never merged;
//  - existing students are enrolled without any change to their password or other enrollments; students already
//    enrolled are left as they are, so importing the same sheet again changes nothing (idempotent);
//  - new students get an account through StudentAccountProvisioner (first password and account email);
//  - the import, its rows and every account, enrollment and email are saved in one transaction, under a lock on the
//    course, and recorded as import history. The sheet is read in memory and never stored; no National ID is stored,
//    returned or logged (P2, P3).
public sealed class StudentImportService(
    UserManager<ApplicationUser> userManager,
    IAppDbContext db,
    IStudentSpreadsheet spreadsheet,
    StudentAccountProvisioner provisioner,
    AuditTrail audit,
    Notifications.CourseExamNotifier courseExams,
    IClock clock,
    ICurrentUser currentUser,
    ILogger<StudentImportService> logger)
{
    private static readonly string[] NameHeaders = ["studentname", "fullname", "name", "الاسم", "اسمالطالب", "الاسمبالكامل"];
    private static readonly string[] AcademicIdHeaders =
        ["academicid", "universityaccount", "universityid", "studentid", "الرقمالأكاديمي", "الرقمالاكاديمي", "كودالطالب", "الحسابالجامعي"];
    private static readonly string[] NationalIdHeaders = ["nationalid", "nationalidnumber", "الرقمالقومي"];

    private static readonly NameValidator NameRules = new();

    public byte[] Template() => spreadsheet.Template();

    public async Task<Result<StudentImportPreviewResponse>> PreviewAsync(StudentImportRequest request, CancellationToken ct)
    {
        var file = await ReadAsync(request, ct);
        if (file.Error is { } error)
            return Result<StudentImportPreviewResponse>.Failure(error);

        var rows = await AnalyzeAsync(file, ct);
        var sameFileAt = await db.StudentImportBatches.AsNoTracking()
            .Where(b => b.SubjectId == file.Subject!.Id && b.FileSha256 == file.Sha256)
            .OrderByDescending(b => b.CreatedAt).Select(b => (DateTimeOffset?)b.CreatedAt).FirstOrDefaultAsync(ct);
        var valid = rows.Count(r => r.Status == StudentImportRow.Valid);
        return Result<StudentImportPreviewResponse>.Success(new StudentImportPreviewResponse(
            rows.Count, valid, rows.Count - valid, rows.Count > 0 && valid == rows.Count, file.Enrollment,
            Summarize(rows), provisioner.InitialPasswordName, sameFileAt, rows));
    }

    public async Task<Result<StudentImportResponse>> ImportAsync(StudentImportRequest request, CancellationToken ct)
    {
        var file = await ReadAsync(request, ct);
        if (file.Error is { } error)
            return Result<StudentImportResponse>.Failure(error);
        if (file.Rows.Count == 0)
            return Result<StudentImportResponse>.Failure(FileError("The file has no student rows."));
        return await ImportFileAsync(file, newSubject: null, ct);
    }

    // POST /api/admin/subjects/with-students: creates a course and enrolls the students of its Excel sheet in one
    // transaction. The course is saved only when the whole file is valid; otherwise nothing is written (no empty course,
    // no partial enrollment). Existing students are enrolled, new ones get an account (the same rules as the import).
    public async Task<Result<StudentImportResponse>> CreateCourseWithStudentsAsync(Subject newSubject, UploadedFile? excel, CancellationToken ct)
    {
        var file = await ReadAsync(new StudentImportRequest(excel, null, null), ct, newSubject);
        if (file.Error is { } error)
            return Result<StudentImportResponse>.Failure(error);
        if (file.Rows.Count == 0)
            return Result<StudentImportResponse>.Failure(FileError("The file has no student rows."));
        return await ImportFileAsync(file, newSubject, ct);
    }

    // Preview for a course that is not created yet: the same checks as the import, nothing is written.
    public async Task<Result<StudentImportPreviewResponse>> PreviewNewCourseAsync(Subject newSubject, UploadedFile? excel, CancellationToken ct)
    {
        var file = await ReadAsync(new StudentImportRequest(excel, null, null), ct, newSubject);
        if (file.Error is { } error)
            return Result<StudentImportPreviewResponse>.Failure(error);
        var rows = await AnalyzeAsync(file, ct);
        var valid = rows.Count(r => r.Status == StudentImportRow.Valid);
        return Result<StudentImportPreviewResponse>.Success(new StudentImportPreviewResponse(
            rows.Count, valid, rows.Count - valid, rows.Count > 0 && valid == rows.Count, file.Enrollment,
            Summarize(rows), provisioner.InitialPasswordName, null, rows));
    }

    private async Task<Result<StudentImportResponse>> ImportFileAsync(ImportFile file, Subject? newSubject, CancellationToken ct)
    {
        var subject = file.Subject!;
        var now = clock.UtcNow;
        var batch = new StudentImportBatch
        {
            Id = Guid.NewGuid(),
            SubjectId = subject.Id,
            GroupId = file.Group?.Id,
            CreatedById = currentUser.UserId,
            CreatedAt = now,
            FileSha256 = file.Sha256,
            InitialPassword = provisioner.InitialPasswordName,
            TotalRows = file.Rows.Count,
        };

        List<StudentImportRow> rows;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            if (newSubject is not null)
            {
                // A new course: saved inside this transaction, so it disappears with everything else if the file is refused.
                db.Subjects.Add(newSubject);
                await audit.WriteAsync(AuditActions.CreateSubject, "subject", newSubject.Id.ToString(), "source=course_with_students", ct);
                await db.SaveChangesAsync(ct);
            }

            // One import per course at a time: the second waits here and then sees the first one's accounts.
            var locked = await db.Subjects.Where(s => s.Id == subject.Id && s.Status == SubjectStatus.Active)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, now), ct);
            if (locked == 0)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Result<StudentImportResponse>.Failure(SubjectError("The course was archived or deleted. Nothing was imported."));
            }

            // Decisions are made again under the lock, so they reflect every earlier import.
            rows = await AnalyzeAsync(file, ct);
            var invalid = rows.Where(r => r.Status == StudentImportRow.Invalid).ToList();
            if (invalid.Count > 0)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Result<StudentImportResponse>.Failure(new AppError(ErrorCodes.StudentImportHasErrors,
                    $"{invalid.Count} of {rows.Count} rows are invalid. Nothing was imported; correct the file and try again.",
                    invalid.Take(200).ToDictionary(r => $"row {r.RowNumber}", r => r.Errors.ToArray())));
            }

            var nationalIds = file.Rows.ToDictionary(r => r.RowNumber, r => r.NationalId);
            var groupMembers = file.Group is { } group
                ? (await db.GroupStudents.Where(m => m.GroupId == group.Id).Select(m => m.StudentId).ToListAsync(ct)).ToHashSet()
                : [];
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                Guid? studentId = row.StudentId;
                switch (row.Action)
                {
                    case StudentImportOutcomes.Created:
                        var created = await provisioner.CreateAsync(row.FullName, row.AcademicId, nationalIds[row.RowNumber], currentUser.UserId, now, ct)
                            ?? throw new StudentImportRaceException();
                        studentId = created.Id;
                        await audit.WriteAsync(AuditActions.CreateStudent, "account", created.Id.ToString(),
                            $"source=import;batch={batch.Id};initial_password={provisioner.InitialPasswordName}", ct);
                        break;
                    case StudentImportOutcomes.Linked:
                    case StudentImportOutcomes.Enrolled:
                    case StudentImportOutcomes.AlreadyEnrolled:
                        var account = await db.Users.SingleAsync(u => u.Id == studentId, ct);
                        if (row.Action == StudentImportOutcomes.Linked)
                        {
                            account.AcademicId = row.AcademicId;
                            account.InstitutionCode = provisioner.Options.EffectiveInstitutionCode;
                            await audit.WriteAsync(AuditActions.LinkStudentAccount, "account", account.Id.ToString(),
                                $"subject={subject.Id};batch={batch.Id}", ct);
                        }

                        // An account imported before the hash existed gets it now; a different one was held for review.
                        account.NationalIdHash ??= provisioner.HashNationalId(nationalIds[row.RowNumber]);
                        break;
                    default:
                        continue;
                }

                if (row.Action != StudentImportOutcomes.AlreadyEnrolled)
                    db.SubjectStudents.Add(new SubjectStudent
                    {
                        SubjectId = subject.Id, StudentId = studentId!.Value, AssignedAt = now, ImportBatchId = batch.Id,
                    });
                if (file.Group is { } targetGroup && groupMembers.Add(studentId!.Value))
                    db.GroupStudents.Add(new GroupStudent { GroupId = targetGroup.Id, StudentId = studentId.Value, AssignedAt = now });
                rows[i] = row with { StudentId = studentId };
            }

            var summary = Summarize(rows);
            batch.CreatedCount = summary.Created;
            batch.EnrolledCount = summary.Enrolled;
            batch.LinkedCount = summary.Linked;
            batch.AlreadyEnrolledCount = summary.AlreadyEnrolled;
            batch.ReviewCount = summary.Review;
            db.StudentImportBatches.Add(batch);
            db.StudentImportRowResults.AddRange(rows.Select(r => new StudentImportRowResult
            {
                BatchId = batch.Id, RowNumber = r.RowNumber, AcademicId = r.AcademicId, FullName = r.FullName,
                Outcome = r.Action!, StudentId = r.StudentId, Reason = r.Reason,
            }));
            await audit.WriteAsync(AuditActions.ImportStudentsToCourse, "subject", subject.Id.ToString(),
                $"subject={subject.Id};batch={batch.Id};rows={rows.Count};created={summary.Created};enrolled={summary.Enrolled};" +
                $"linked={summary.Linked};already={summary.AlreadyEnrolled};review={summary.Review};initial_password={batch.InitialPassword}", ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (Exception ex) when (ex is StudentImportRaceException or DbUpdateException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            if (newSubject is not null && await db.Subjects.AsNoTracking().AnyAsync(s => s.Id != newSubject.Id
                    && (s.Name == newSubject.Name || (newSubject.Code != null && s.Code == newSubject.Code)), CancellationToken.None))
                return Result<StudentImportResponse>.Failure(new AppError(ErrorCodes.DuplicateSubject, "A subject with this name or code already exists."));
            logger.LogWarning("A student import into course {SubjectId} collided with another change ({Error}); nothing was imported.",
                subject.Id, ex.GetType().Name);
            return Result<StudentImportResponse>.Failure(new AppError(ErrorCodes.StudentImportConflict,
                "Another change to the same students happened at the same time. Nothing was imported; preview the file again and retry."));
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }

        // Phase 12 (Q14): newly enrolled students get the course's published exams and their notification.
        await courseExams.StudentsEnrolledAsync(subject.Id, rows
            .Where(r => r.StudentId is not null && r.Action is StudentImportOutcomes.Created or StudentImportOutcomes.Enrolled or StudentImportOutcomes.Linked)
            .Select(r => r.StudentId!.Value).ToList());

        var result = Summarize(rows);
        logger.LogInformation(
            "Admin {AdminId} imported {Rows} row(s) into course {SubjectId}: {Created} created, {Enrolled} enrolled, {Linked} linked, {Already} already enrolled, {Review} held for review.",
            currentUser.UserId, rows.Count, subject.Id, result.Created, result.Enrolled, result.Linked, result.AlreadyEnrolled, result.Review);
        return Result<StudentImportResponse>.Success(new StudentImportResponse(
            batch.Id, rows.Count, file.Enrollment, result, batch.InitialPassword, rows));
    }

    // GET /api/admin/subjects/{id}/student-imports: the course's imports, newest first (at most 200).
    public async Task<Result<IReadOnlyList<StudentImportBatchSummary>>> ListBatchesAsync(string subjectId, CancellationToken ct)
    {
        if (!Guid.TryParse(subjectId, out var id) || !await db.Subjects.AnyAsync(s => s.Id == id, ct))
            return Result<IReadOnlyList<StudentImportBatchSummary>>.Failure(new AppError(ErrorCodes.SubjectNotFound, "The course was not found."));
        var batches = await db.StudentImportBatches.AsNoTracking().Where(b => b.SubjectId == id)
            .OrderByDescending(b => b.CreatedAt).Take(200).ToListAsync(ct);
        return Result<IReadOnlyList<StudentImportBatchSummary>>.Success(await ToSummariesAsync(batches, ct));
    }

    // GET /api/admin/student-imports/{batchId}: one import with the outcome of every row.
    public async Task<Result<StudentImportBatchDetail>> GetBatchAsync(string batchId, CancellationToken ct)
    {
        var batch = Guid.TryParse(batchId, out var id) ? await db.StudentImportBatches.AsNoTracking().SingleOrDefaultAsync(b => b.Id == id, ct) : null;
        if (batch is null)
            return Result<StudentImportBatchDetail>.Failure(new AppError(ErrorCodes.StudentImportNotFound, "The import was not found."));
        var rows = await db.StudentImportRowResults.AsNoTracking().Where(r => r.BatchId == id).OrderBy(r => r.RowNumber)
            .Select(r => new StudentImportRowResultResponse(r.RowNumber, r.AcademicId, r.FullName, r.Outcome, r.StudentId, r.Reason))
            .ToListAsync(ct);
        return Result<StudentImportBatchDetail>.Success(new StudentImportBatchDetail((await ToSummariesAsync([batch], ct))[0], rows));
    }

    private async Task<List<StudentImportBatchSummary>> ToSummariesAsync(List<StudentImportBatch> batches, CancellationToken ct)
    {
        var adminIds = batches.Select(b => b.CreatedById).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => adminIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return batches.Select(b => new StudentImportBatchSummary(
            b.Id, b.SubjectId, b.GroupId, b.CreatedAt, b.CreatedById, names.GetValueOrDefault(b.CreatedById), b.TotalRows,
            new StudentImportSummary(b.CreatedCount, b.EnrolledCount, b.LinkedCount, b.AlreadyEnrolledCount, b.ReviewCount),
            b.InitialPassword, b.FileSha256)).ToList();
    }

    private sealed class StudentImportRaceException : Exception;

    private sealed record SheetRow(int RowNumber, string FullName, string AcademicId, string NationalId);

    private sealed record ImportFile(
        AppError? Error, Subject? Subject, StudyGroup? Group, StudentImportEnrollment Enrollment, string Sha256, List<SheetRow> Rows)
    {
        public static ImportFile Failed(AppError error) => new(error, null, null, new StudentImportEnrollment(null, null, null, null), string.Empty, []);
    }

    // Checks the settings, the course, the group and the file, and reads the rows. Never writes.
    private async Task<ImportFile> ReadAsync(StudentImportRequest request, CancellationToken ct, Subject? newSubject = null)
    {
        if (provisioner.ConfigurationError() is { } notConfigured)
            return ImportFile.Failed(notConfigured);

        var errors = new Dictionary<string, string[]>();
        Subject? subject = newSubject;
        StudyGroup? group = null;
        if (newSubject is not null)
        {
            // A course created with this file: it does not exist yet, so there is nothing to look up.
        }
        else if (string.IsNullOrWhiteSpace(request.SubjectId))
            errors["subjectId"] = ["Choose the course to import the students into."];
        else if (!Guid.TryParse(request.SubjectId, out var subjectId)
                 || (subject = await db.Subjects.AsNoTracking().SingleOrDefaultAsync(s => s.Id == subjectId, ct)) is null)
            errors["subjectId"] = ["The subject was not found."];
        else if (subject.Status == SubjectStatus.Archived)
            errors["subjectId"] = ["The subject is archived. Restore it before importing students into it."];

        if (!string.IsNullOrWhiteSpace(request.GroupId)
            && (!Guid.TryParse(request.GroupId, out var groupId) || (group = await db.Groups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == groupId, ct)) is null))
            errors["groupId"] = ["The group was not found."];

        if (request.File is null || request.File.Content.Length == 0)
            errors["file"] = ["Choose an Excel (.xlsx) file."];
        if (errors.Count > 0)
            return ImportFile.Failed(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors));

        if (request.File!.Content.Length > StudentImportRequest.MaxFileBytes)
            return ImportFile.Failed(FileError($"The file must be at most {StudentImportRequest.MaxFileBytes / (1024 * 1024)} MB."));
        if (!string.Equals(Path.GetExtension(request.File.FileName ?? string.Empty), ".xlsx", StringComparison.OrdinalIgnoreCase))
            return ImportFile.Failed(new AppError(ErrorCodes.ImportFileUnsupported, "Only Excel workbooks (.xlsx) are supported. Save the file as .xlsx and try again."));

        var table = spreadsheet.Read(request.File.Content, StudentImportRequest.MaxRows);
        if (table is null)
            return ImportFile.Failed(new AppError(ErrorCodes.ImportFileUnreadable, "The file could not be read as an Excel workbook."));
        if (table.TooManyRows)
            return ImportFile.Failed(FileError($"The file has more than {StudentImportRequest.MaxRows} student rows. Split it into smaller files."));

        var headers = table.Headers.Select(NormalizeHeader).ToList();
        var nameColumn = headers.FindIndex(h => NameHeaders.Contains(h));
        var academicColumn = headers.FindIndex(h => AcademicIdHeaders.Contains(h));
        var nationalColumn = headers.FindIndex(h => NationalIdHeaders.Contains(h));
        if (nameColumn < 0 || academicColumn < 0 || nationalColumn < 0)
            return ImportFile.Failed(FileError(
                "Row 1 must have the column headers \"Student Name\", \"Academic ID\" and \"National ID\". Download the template to see the layout."));

        var rows = table.Rows.Where(r => !r.IsBlank)
            .Select(r => new SheetRow(r.RowNumber, r.Cell(nameColumn).Trim(),
                AcademicIdentityRules.Normalize(r.Cell(academicColumn)), AcademicIdentityRules.Normalize(r.Cell(nationalColumn))))
            .ToList();
        var sha = Convert.ToHexStringLower(SHA256.HashData(request.File.Content));
        return new ImportFile(null, subject, group, new StudentImportEnrollment(subject!.Id, subject.Name, group?.Id, group?.Name), sha, rows);
    }

    private sealed record Account(Guid Id, string FullName, string? AcademicId, string? NationalIdHash, string? NormalizedEmail, bool EmailConfirmed);

    // Checks every row and decides what the import does with it (U-8). Reads only.
    private async Task<List<StudentImportRow>> AnalyzeAsync(ImportFile file, CancellationToken ct)
    {
        var options = provisioner.Options;
        var institution = options.EffectiveInstitutionCode;
        var subjectId = file.Subject!.Id;

        var academicIds = file.Rows.Where(r => r.AcademicId.Length > 0).Select(r => r.AcademicId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var hashes = file.Rows.Where(r => AcademicIdentityRules.NationalIdError(r.NationalId, options.NationalIdFormat) is null)
            .Select(r => provisioner.HashNationalId(r.NationalId)).Distinct().ToList();
        var emails = academicIds.Select(a => userManager.NormalizeEmail(provisioner.UniversityEmail(a))).Distinct().ToList();

        var candidates = await db.Users.AsNoTracking()
            .Where(u => (u.InstitutionCode == institution && u.AcademicId != null && academicIds.Contains(u.AcademicId))
                        || (u.NationalIdHash != null && hashes.Contains(u.NationalIdHash))
                        || emails.Contains(u.NormalizedEmail!))
            .Select(u => new Account(u.Id, u.FullName, u.InstitutionCode == institution ? u.AcademicId : null, u.NationalIdHash, u.NormalizedEmail, u.EmailConfirmed))
            .ToListAsync(ct);
        var candidateIds = candidates.Select(c => c.Id).ToList();
        var students = (await (from ur in db.UserRoles
                               join r in db.Roles on ur.RoleId equals r.Id
                               where candidateIds.Contains(ur.UserId) && r.Name == RoleNames.Student
                               select ur.UserId).ToListAsync(ct)).ToHashSet();
        var enrolled = (await db.SubjectStudents.Where(m => m.SubjectId == subjectId && candidateIds.Contains(m.StudentId))
            .Select(m => m.StudentId).ToListAsync(ct)).ToHashSet();

        // Possible duplicates for the Admin to check (M1): students with the same name and no Academic ID.
        var names = file.Rows.Select(r => r.FullName).Where(n => n.Length > 0).Distinct().ToList();
        var sameNameIds = (await (from u in db.Users.AsNoTracking()
                                  join ur in db.UserRoles on u.Id equals ur.UserId
                                  join r in db.Roles on ur.RoleId equals r.Id
                                  where r.Name == RoleNames.Student && u.AcademicId == null && names.Contains(u.FullName)
                                  select new { u.Id, u.FullName }).ToListAsync(ct))
            .ToLookup(x => AcademicIdentityRules.NameKey(x.FullName), x => x.Id);

        var byAcademicId = candidates.Where(c => c.AcademicId is not null).ToDictionary(c => c.AcademicId!, StringComparer.OrdinalIgnoreCase);
        var byHash = candidates.Where(c => c.NationalIdHash is not null).ToLookup(c => c.NationalIdHash!);
        var byEmail = candidates.Where(c => c.NormalizedEmail is not null).ToDictionary(c => c.NormalizedEmail!);

        var firstRowOfAcademicId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var firstRowOfNationalId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new List<StudentImportRow>();
        foreach (var row in file.Rows)
        {
            var errors = NameRules.Validate(row.FullName).Errors.Select(e => e.ErrorMessage).ToList();
            var email = string.Empty;
            if (AcademicIdentityRules.AcademicIdError(row.AcademicId, options) is { } academicError)
                errors.Add(academicError);
            else
            {
                email = provisioner.UniversityEmail(row.AcademicId);
                if (!AcademicIdentityRules.IsValidUniversityEmail(email))
                    errors.Add("The university email made from this Academic ID is not a valid email address.");
                if (firstRowOfAcademicId.TryGetValue(row.AcademicId, out var firstAcademic))
                    errors.Add($"The same Academic ID is already on row {firstAcademic}.");
                else
                    firstRowOfAcademicId[row.AcademicId] = row.RowNumber;
            }

            if (AcademicIdentityRules.NationalIdError(row.NationalId, options.NationalIdFormat) is { } nationalError)
                errors.Add(nationalError);
            else if (firstRowOfNationalId.TryGetValue(row.NationalId, out var firstNational))
                errors.Add($"The same National ID is already on row {firstNational}.");
            else
                firstRowOfNationalId[row.NationalId] = row.RowNumber;

            if (errors.Count > 0)
            {
                result.Add(new StudentImportRow(row.RowNumber, row.FullName, row.AcademicId, email, StudentImportRow.Invalid,
                    StudentImportOutcomes.Invalid, null, null, errors, []));
                continue;
            }

            var hash = provisioner.HashNationalId(row.NationalId);
            var warnings = new List<string>();
            (string Action, string? Reason, Guid? StudentId) decision;
            if (byAcademicId.TryGetValue(row.AcademicId, out var byId))
            {
                decision = !students.Contains(byId.Id) ? (StudentImportOutcomes.Review, StudentImportReasons.NotAStudent, byId.Id)
                    : AcademicIdentityRules.NameKey(byId.FullName) != AcademicIdentityRules.NameKey(row.FullName)
                        ? (StudentImportOutcomes.Review, StudentImportReasons.NameMismatch, byId.Id)
                    : byId.NationalIdHash is not null && byId.NationalIdHash != hash
                        ? (StudentImportOutcomes.Review, StudentImportReasons.NationalIdMismatch, byId.Id)
                    : byHash[hash].Any(other => other.Id != byId.Id)
                        ? (StudentImportOutcomes.Review, StudentImportReasons.NationalIdOnAnotherAccount, byId.Id)
                    : (enrolled.Contains(byId.Id) ? StudentImportOutcomes.AlreadyEnrolled : StudentImportOutcomes.Enrolled, null, byId.Id);
            }
            else if (byHash[hash].FirstOrDefault() is { } sameNationalId)
                decision = (StudentImportOutcomes.Review, StudentImportReasons.NationalIdOnAnotherAccount, sameNationalId.Id);
            else if (byEmail.TryGetValue(userManager.NormalizeEmail(email), out var byMail))
            {
                decision = !students.Contains(byMail.Id) || byMail.AcademicId is not null
                        ? (StudentImportOutcomes.Review, StudentImportReasons.EmailInUse, byMail.Id)
                    : !byMail.EmailConfirmed ? (StudentImportOutcomes.Review, StudentImportReasons.EmailNotConfirmed, byMail.Id)
                    : AcademicIdentityRules.NameKey(byMail.FullName) != AcademicIdentityRules.NameKey(row.FullName)
                        ? (StudentImportOutcomes.Review, StudentImportReasons.NameMismatch, byMail.Id)
                    : (StudentImportOutcomes.Linked, null, byMail.Id);
            }
            else
            {
                decision = (StudentImportOutcomes.Created, null, null);
                if (sameNameIds[AcademicIdentityRules.NameKey(row.FullName)].Any())
                    warnings.Add("A student account with the same name and no Academic ID already exists. Check that it is not the same person; accounts are never merged automatically.");
            }

            result.Add(new StudentImportRow(row.RowNumber, row.FullName, row.AcademicId, email, StudentImportRow.Valid,
                decision.Action, decision.Reason, decision.StudentId, [], warnings));
        }

        return result;
    }

    private static StudentImportSummary Summarize(IReadOnlyCollection<StudentImportRow> rows) => new(
        rows.Count(r => r.Action == StudentImportOutcomes.Created),
        rows.Count(r => r.Action == StudentImportOutcomes.Enrolled),
        rows.Count(r => r.Action == StudentImportOutcomes.Linked),
        rows.Count(r => r.Action == StudentImportOutcomes.AlreadyEnrolled),
        rows.Count(r => r.Action == StudentImportOutcomes.Review));

    private static string NormalizeHeader(string header) =>
        new(header.Trim().ToLowerInvariant().Where(c => !char.IsWhiteSpace(c) && c != '_' && c != '-').ToArray());

    private static AppError FileError(string message) =>
        new(ErrorCodes.ValidationFailed, "One or more fields are invalid.", new Dictionary<string, string[]> { ["file"] = [message] });

    private static AppError SubjectError(string message) =>
        new(ErrorCodes.ValidationFailed, "One or more fields are invalid.", new Dictionary<string, string[]> { ["subjectId"] = [message] });

    private sealed class NameValidator : AbstractValidator<string>
    {
        public NameValidator() => RuleFor(name => name).ValidFullName().OverridePropertyName("fullName");
    }
}
