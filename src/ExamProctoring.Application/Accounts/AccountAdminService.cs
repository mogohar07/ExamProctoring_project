using System.Linq.Expressions;
using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Accounts.Students;
using ExamProctoring.Application.Academics;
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
using Microsoft.Extensions.Options;

namespace ExamProctoring.Application.Accounts;

// Account administration by admins (§4.3, §6.4, §6.9, D18-D24). Admin endpoints manage only Students and
// Instructors; they never create or manage Admin accounts (D21): instructor creation, password reset emails (U-10),
// deactivation, reactivation, and the account list and detail.
public sealed class AccountAdminService(
    UserManager<ApplicationUser> userManager,
    IAppDbContext db,
    AccountSessions sessions,
    IValidator<CreateInstructorRequest> createInstructorValidator,
    IValidator<DeactivateAccountRequest> deactivateValidator,
    IValidator<ReactivateAccountRequest> reactivateValidator,
    IValidator<AccountListQuery> listValidator,
    IValidator<CreateStudentRequest> createStudentValidator,
    IValidator<UpdateAccountRequest> updateAccountValidator,
    ISecretProtector protector,
    IIdentityDocumentStore documentStore,
    AuditTrail audit,
    PasswordResetService passwordResets,
    AccountActivationService activations,
    EmailConfirmationService emailConfirmations,
    StudentAccountProvisioner provisioner,
    Notifications.CourseExamNotifier courseExams,
    AcademicService academics,
    IClock clock,
    ICurrentUser currentUser,
    ILogger<AccountAdminService> logger)
{
    // POST /api/admin/instructors (§6.4, TL-A). Creates the Instructor in PendingActivation with no password, assigns the
    // requested courses (a course with no other instructor gets them as its responsible instructor) and emails a single-use
    // activation link through the outbox. The account, its role, its courses, the link and the email are saved together.
    // No password is created or returned; the instructor chooses one through the link (POST /api/auth/activate).
    public async Task<Result<CreateInstructorResponse>> CreateInstructorAsync(
        CreateInstructorRequest request, CancellationToken cancellationToken)
    {
        if (await ValidationFailedAsync(createInstructorValidator, request, cancellationToken) is { } invalid)
            return Result<CreateInstructorResponse>.Failure(invalid);

        var fullName = request.FullName!.Trim();
        var email = request.Email!.Trim();
        var courseIds = (request.CourseIds ?? []).Select(id => Guid.Parse(id!)).Distinct().ToList();

        var courses = await db.Subjects.AsNoTracking().Where(s => courseIds.Contains(s.Id)).Select(s => new { s.Id, s.Status }).ToListAsync(cancellationToken);
        if (courses.Count != courseIds.Count)
            return Result<CreateInstructorResponse>.Failure(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.",
                new Dictionary<string, string[]> { ["courseIds"] = ["Every course id must belong to an existing course."] }));
        if (courses.Any(c => c.Status == SubjectStatus.Archived))
            return Result<CreateInstructorResponse>.Failure(new AppError(ErrorCodes.SubjectArchived,
                "An archived course takes no new instructors. Restore it first, or leave it out."));

        // Email is unique across every account, whatever its role or status (D12).
        if (await EmailIsTakenAsync(email))
            return DuplicateAccount<CreateInstructorResponse>();

        var now = clock.UtcNow;
        var instructor = new ApplicationUser
        {
            UserName = email,
            Email = email,
            FullName = fullName,
            AccountStatus = AccountStatus.PendingActivation,
            CreatedAt = now,
            CreatedById = currentUser.UserId,
            StatusChangedAt = now,
            StatusChangedById = currentUser.UserId,
        };

        DateTimeOffset linkExpiresAt;
        // Identity saves the user and the role separately; one transaction makes a failed creation leave nothing behind.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            // No password: the account cannot sign in until it is activated.
            var created = await userManager.CreateAsync(instructor);
            if (!created.Succeeded)
            {
                if (created.Errors.Any(IsDuplicate))
                    return DuplicateAccount<CreateInstructorResponse>();

                throw new InvalidOperationException(
                    $"Could not create the instructor account: {string.Join(", ", created.Errors.Select(e => e.Code))}");
            }

            var roleAdded = await userManager.AddToRoleAsync(instructor, RoleNames.Instructor);
            if (!roleAdded.Succeeded)
            {
                throw new InvalidOperationException(
                    $"Could not assign the {RoleNames.Instructor} role: {string.Join(", ", roleAdded.Errors.Select(e => e.Code))}");
            }

            academics.StageInstructorCourses(instructor.Id, courseIds);
            linkExpiresAt = await activations.QueueActivationLinkAsync(instructor, cancellationToken)
                ?? throw new InvalidOperationException("A new account cannot have reached the activation email limit.");
            audit.Stage(AuditActions.CreateInstructor, "account", instructor.Id.ToString(), $"courses={courseIds.Count}");
            audit.Stage(AuditActions.SendActivationEmail, "account", instructor.Id.ToString(), null);
            await db.SaveChangesAsync(cancellationToken);
            await academics.FillResponsibleInstructorsAsync(courseIds, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(CancellationToken.None);

            // Two requests with the same email at the same moment both passed the check above, and the unique
            // NormalizedEmail / NormalizedUserName index rejected the second insert (§6.4). Same answer as above.
            if (await EmailIsTakenAsync(email))
                return DuplicateAccount<CreateInstructorResponse>();

            throw;
        }

        logger.LogInformation("Admin {AdminId} created instructor account {InstructorId} pending activation.", currentUser.UserId, instructor.Id);

        return Result<CreateInstructorResponse>.Success(new CreateInstructorResponse(
            instructor.Id,
            instructor.FullName,
            instructor.Email!,
            RoleNames.Instructor,
            nameof(AccountStatus.PendingActivation),
            linkExpiresAt,
            courseIds));
    }

    // POST /api/admin/instructors/{id}/activation-email (TL-A) and, for students created with
    // StudentAccounts:InitialPassword = ActivationLink, POST /api/admin/students/{id}/activation-email (Phase 11). Emails
    // a new activation link to an account of that role that has not been activated yet; earlier links stop working. 404
    // for an account of another role, 409 account_not_pending for any other account status, and 429
    // activation_email_limit after AccountActivation:MaxEmailsPerHour emails in the last hour.
    public async Task<Result<ActivationEmailResponse>> SendActivationEmailAsync(string accountId, CancellationToken cancellationToken,
        string role = RoleNames.Instructor)
    {
        if (!TryParseManagedAccountId(accountId, out var targetId))
            return Result<ActivationEmailResponse>.Failure(AccountNotFound());

        var account = await userManager.FindByIdAsync(targetId.ToString());
        IList<string> roles = account is null ? [] : await userManager.GetRolesAsync(account);
        if (account is null || roles.Count != 1 || roles[0] != role || role is not (RoleNames.Instructor or RoleNames.Student))
            return Result<ActivationEmailResponse>.Failure(AccountNotFound());
        var forStudent = role == RoleNames.Student;
        if (account.AccountStatus != AccountStatus.PendingActivation)
            return Result<ActivationEmailResponse>.Failure(new AppError(ErrorCodes.AccountNotPending,
                account.AccountStatus == AccountStatus.Active
                    ? "This account is already active. Send a password reset email instead."
                    : "This account is deactivated. Reactivate it first; it then waits for activation again."));

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await activations.QueueActivationLinkAsync(account, cancellationToken, forStudent) is not { } linkExpiresAt)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Result<ActivationEmailResponse>.Failure(new AppError(ErrorCodes.ActivationEmailLimit,
                "This account has received the maximum number of activation emails for the last hour. Try again later."));
        }

        await audit.WriteAsync(AuditActions.SendActivationEmail, "account", account.Id.ToString(), "resent", cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation("Admin {AdminId} sent a new activation email to account {AccountId}.", currentUser.UserId, account.Id);
        return Result<ActivationEmailResponse>.Success(new ActivationEmailResponse(
            $"A new activation email was queued for the {(forStudent ? "student" : "instructor")}. Earlier links no longer work.", linkExpiresAt));
    }

    // POST /api/admin/accounts/{id}/password-reset (U-10, Q18). Emails the account owner a single-use password reset
    // link, the same link as forgot password. No password is created, shown or returned, and the account, its password
    // and its sessions are not changed until the owner uses the link (which then ends every session). Only an Active
    // Student or Instructor; the hourly limit of PasswordReset:MaxRequestsPerHour is shared with forgot password.
    public async Task<Result<PasswordResetEmailResponse>> SendPasswordResetEmailAsync(string accountId, CancellationToken cancellationToken)
    {
        if (!TryParseManagedAccountId(accountId, out var targetId))
            return Result<PasswordResetEmailResponse>.Failure(AccountNotFound());

        var account = await userManager.FindByIdAsync(targetId.ToString());
        if (account is null || await userManager.GetRolesAsync(account) is not [RoleNames.Student or RoleNames.Instructor])
            return Result<PasswordResetEmailResponse>.Failure(AccountNotFound());

        if (account.AccountStatus != AccountStatus.Active)
            return Result<PasswordResetEmailResponse>.Failure(new AppError(ErrorCodes.AccountNotActive,
                account.AccountStatus == AccountStatus.PendingActivation
                    ? "This account has not been activated yet. Send a new activation email instead."
                    : "Only an active account can be sent a password reset email. Reactivate the account first."));

        if (await passwordResets.QueueResetLinkAsync(account, sentByAdmin: true, cancellationToken) is not { } linkExpiresAt)
            return Result<PasswordResetEmailResponse>.Failure(new AppError(ErrorCodes.PasswordResetLimit,
                "This account has received the maximum number of password reset emails for the last hour. Try again later."));

        // The audit entry, the reset token and the outbox email are saved together.
        await audit.WriteAsync(AuditActions.SendPasswordResetEmail, "account", account.Id.ToString(), null, cancellationToken);

        logger.LogInformation("Admin {AdminId} sent a password reset email to account {AccountId}.", currentUser.UserId, account.Id);
        return Result<PasswordResetEmailResponse>.Success(new PasswordResetEmailResponse(
            "A password reset email was queued for the account owner.", linkExpiresAt));
    }

    // POST /api/admin/accounts/{id}/deactivate (§6.3, §6.4, D21, D22). The reason is required.
    public async Task<Result<bool>> DeactivateAsync(
        string accountId, DeactivateAccountRequest request, CancellationToken cancellationToken)
    {
        if (await ValidationFailedAsync(deactivateValidator, request, cancellationToken) is { } invalid)
            return Result<bool>.Failure(invalid);

        return await ChangeStatusAsync(accountId, AccountStatus.Deactivated, request.Reason!.Trim(),
            RefreshTokenRevocationReasons.AccountDeactivated, cancellationToken);
    }

    // POST /api/admin/accounts/{id}/reactivate (§6.3, §6.4, D21, D22). The reason is optional, and so is the body.
    public async Task<Result<bool>> ReactivateAsync(
        string accountId, ReactivateAccountRequest? request, CancellationToken cancellationToken)
    {
        request ??= new ReactivateAccountRequest(null);
        if (await ValidationFailedAsync(reactivateValidator, request, cancellationToken) is { } invalid)
            return Result<bool>.Failure(invalid);

        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        return await ChangeStatusAsync(accountId, AccountStatus.Active, reason,
            RefreshTokenRevocationReasons.AccountReactivated, cancellationToken);
    }

    // A status change (§6.3, D22): recorded with when, by whom and why, with a new security stamp and every session of
    // the user revoked, in one transaction under the account row lock. Asking for the current status again changes
    // nothing and is a conflict.
    private async Task<Result<bool>> ChangeStatusAsync(
        string accountId, AccountStatus newStatus, string? reason, string revocationReason, CancellationToken cancellationToken)
    {
        if (!TryParseManagedAccountId(accountId, out var targetId))
            return Result<bool>.Failure(AccountNotFound());

        var now = clock.UtcNow;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var account = await LockManagedAccountAsync(targetId, cancellationToken);
        if (account is null)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Result<bool>.Failure(AccountNotFound());
        }

        // TL-A: an account that never set a password (it was never activated) cannot be made Active by an Admin. Reactivating
        // it returns it to PendingActivation, and the Admin sends a new activation link.
        if (newStatus == AccountStatus.Active && account.PasswordHash is null)
            newStatus = AccountStatus.PendingActivation;

        if (account.AccountStatus == newStatus)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Result<bool>.Failure(new AppError(ErrorCodes.AccountStatusUnchanged, newStatus switch
            {
                AccountStatus.Deactivated => "The account is already deactivated.",
                AccountStatus.PendingActivation => "The account is already waiting for activation.",
                _ => "The account is already active.",
            }));
        }

        account.AccountStatus = newStatus;
        account.StatusChangedAt = now;
        account.StatusChangedById = currentUser.UserId;
        account.StatusReason = reason;

        // A deactivated account's activation links stop working.
        if (newStatus == AccountStatus.Deactivated)
            await activations.CancelLinksAsync(account.Id, now, cancellationToken);

        await SaveWithNewSecurityStampAsync(account, revocationReason, now, cancellationToken);
        await audit.WriteAsync(newStatus == AccountStatus.Deactivated ? AuditActions.Deactivate : AuditActions.Reactivate,
            "account", account.Id.ToString(), newStatus == AccountStatus.PendingActivation ? "pending_activation" : null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation("Admin {AdminId} set account {AccountId} to {AccountStatus}.", currentUser.UserId, account.Id, newStatus);

        return Result<bool>.Success(true);
    }

    // POST /api/admin/students (multipart, Phase 11, U-6). Creates a Student from name, Academic ID and National ID with
    // the same rules as a per-course import (StudentAccountProvisioner): generated university email, keyed National ID
    // hash, first password by StudentAccounts:InitialPassword, its email queued in the outbox. Optional identity photos
    // and the optional course enrollments are saved in the same transaction; if anything fails, no account is left behind
    // and every photo already written is deleted. No password is returned.
    public async Task<Result<CreateStudentResponse>> CreateStudentAsync(CreateStudentRequest request, CancellationToken cancellationToken)
    {
        if (provisioner.ConfigurationError() is { } notConfigured)
            return Result<CreateStudentResponse>.Failure(notConfigured);
        if (await ValidationFailedAsync(createStudentValidator, request, cancellationToken) is { } invalid)
            return Result<CreateStudentResponse>.Failure(invalid);

        var fullName = request.FullName!.Trim();
        var academicId = AcademicIdentityRules.Normalize(request.AcademicId);
        var nationalId = AcademicIdentityRules.Normalize(request.NationalIdNumber);
        var institution = provisioner.Options.EffectiveInstitutionCode;
        var nationalIdHash = provisioner.HashNationalId(nationalId);
        var email = provisioner.UniversityEmail(academicId);
        var subjectIds = (request.SubjectIds ?? []).Select(id => Guid.Parse(id!)).Distinct().ToList();

        if (subjectIds.Count > 0)
        {
            var statuses = await db.Subjects.AsNoTracking().Where(s => subjectIds.Contains(s.Id)).Select(s => s.Status).ToListAsync(cancellationToken);
            if (statuses.Count != subjectIds.Count)
                return Result<CreateStudentResponse>.Failure(new AppError(ErrorCodes.SubjectNotFound, "The course was not found."));
            if (statuses.Contains(SubjectStatus.Archived))
                return Result<CreateStudentResponse>.Failure(new AppError(ErrorCodes.SubjectArchived, "Students cannot be added to an archived course."));
        }

        if (await IdentityConflictAsync(institution, academicId, nationalIdHash, email, cancellationToken) is { } conflict)
            return Result<CreateStudentResponse>.Failure(conflict);

        var now = clock.UtcNow;
        var documents = new List<(IdentityDocumentKind Kind, string Number, UploadedFile Image)>();
        if (request.NationalIdImage is { } nationalImage)
            documents.Add((IdentityDocumentKind.NationalId, nationalId, nationalImage));
        if (request.CollegeIdImage is { } collegeImage)
            documents.Add((IdentityDocumentKind.CollegeId,
                string.IsNullOrWhiteSpace(request.CollegeStudentId) ? academicId : request.CollegeStudentId.Trim(), collegeImage));

        ApplicationUser? student;
        var writtenKeys = new List<string>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            student = await provisioner.CreateAsync(fullName, academicId, nationalId, currentUser.UserId, now, cancellationToken);
            if (student is null)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return DuplicateAccount<CreateStudentResponse>();
            }

            foreach (var (kind, number, image) in documents)
            {
                var key = Guid.NewGuid().ToString("N");
                await documentStore.SaveAsync(key, protector.Protect(image.Content), cancellationToken);
                writtenKeys.Add(key);
                db.IdentityDocuments.Add(new IdentityDocument
                {
                    UserId = student.Id,
                    Kind = kind,
                    ProtectedNumber = protector.Protect(number),
                    StorageKey = key,
                    ContentType = IdentityImageInspector.Detect(image.Content)!,
                    SizeBytes = image.Content.Length,
                    UploadedAt = now,
                    UploadedById = currentUser.UserId,
                });
            }

            foreach (var subjectId in subjectIds)
                db.SubjectStudents.Add(new SubjectStudent { SubjectId = subjectId, StudentId = student.Id, AssignedAt = now });

            await db.SaveChangesAsync(cancellationToken);
            await audit.WriteAsync(AuditActions.CreateStudent, "account", student.Id.ToString(),
                $"source=admin;initial_password={provisioner.InitialPasswordName};documents={string.Join(",", documents.Select(d => d.Kind))}"
                    + subjectIds.Count switch { 0 => string.Empty, 1 => $";subject={subjectIds[0]}", _ => $";courses={subjectIds.Count}" },
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            await DeleteFilesAsync(writtenKeys);
            // A concurrent request took the Academic ID, National ID or email after the checks above (unique indexes).
            if (await IdentityConflictAsync(institution, academicId, nationalIdHash, email, CancellationToken.None) is { } raced)
                return Result<CreateStudentResponse>.Failure(raced);
            throw;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            await DeleteFilesAsync(writtenKeys);
            throw;
        }

        logger.LogInformation("Admin {AdminId} created student account {StudentId} with {Count} identity document(s).",
            currentUser.UserId, student.Id, documents.Count);
        // Phase 12 (Q14): a student enrolled at creation gets each course's published exams and their notification.
        foreach (var subjectId in subjectIds)
            await courseExams.StudentsEnrolledAsync(subjectId, [student.Id]);

        return Result<CreateStudentResponse>.Success(new CreateStudentResponse(
            student.Id, student.FullName, student.Email!, RoleNames.Student, student.AcademicId!, student.AccountStatus.ToString(),
            provisioner.InitialPasswordName, subjectIds.Count == 0 ? null : subjectIds[0], subjectIds));
    }

    // 409 when another account already has this Academic ID or National ID in the institution, or the generated email.
    // The message never contains the National ID.
    private async Task<AppError?> IdentityConflictAsync(
        string institution, string academicId, string nationalIdHash, string email, CancellationToken cancellationToken)
    {
        if (await db.Users.AnyAsync(u => u.InstitutionCode == institution && u.AcademicId == academicId, cancellationToken))
            return new AppError(ErrorCodes.DuplicateAccount, "A student with this Academic ID already exists.");
        if (await db.Users.AnyAsync(u => u.InstitutionCode == institution && u.NationalIdHash == nationalIdHash, cancellationToken))
            return new AppError(ErrorCodes.DuplicateAccount, "A student with this National ID already exists.");
        if (await EmailIsTakenAsync(email))
            return new AppError(ErrorCodes.DuplicateAccount, "An account with this email already exists.");
        return null;
    }

    // PUT /api/admin/accounts/{id}: full name and email of a Student or Instructor. A changed email (the login) gets a new
    // security stamp and ends every session of the account.
    public async Task<Result<AccountSummaryResponse>> UpdateAccountAsync(string accountId, UpdateAccountRequest request, CancellationToken cancellationToken)
    {
        if (await ValidationFailedAsync(updateAccountValidator, request, cancellationToken) is { } invalid)
            return Result<AccountSummaryResponse>.Failure(invalid);
        if (!TryParseManagedAccountId(accountId, out var targetId))
            return Result<AccountSummaryResponse>.Failure(AccountNotFound());

        var fullName = request.FullName!.Trim();
        var email = request.Email!.Trim();
        var now = clock.UtcNow;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var account = await LockManagedAccountAsync(targetId, cancellationToken);
        if (account is null)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Result<AccountSummaryResponse>.Failure(AccountNotFound());
        }

        var emailChanged = !string.Equals(account.Email, email, StringComparison.OrdinalIgnoreCase);
        if (emailChanged && await userManager.FindByEmailAsync(email) is { } other && other.Id != account.Id)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Result<AccountSummaryResponse>.Failure(DuplicateAccount<AccountSummaryResponse>().Error!);
        }

        account.FullName = fullName;
        if (!string.Equals(account.Email, email, StringComparison.Ordinal))
        {
            account.Email = email;
            account.UserName = email;
            account.NormalizedEmail = userManager.NormalizeEmail(email);
            account.NormalizedUserName = userManager.NormalizeName(email);
        }

        // U-9: a new address is unconfirmed until its owner confirms it, and links sent to the old one stop working.
        if (emailChanged)
        {
            account.EmailConfirmed = false;
            await emailConfirmations.CancelLinksAsync(account.Id, now, cancellationToken);
        }

        try
        {
            if (emailChanged)
                await SaveWithNewSecurityStampAsync(account, RefreshTokenRevocationReasons.AdminRevoked, now, cancellationToken);
            else
            {
                var updated = await userManager.UpdateAsync(account);
                if (!updated.Succeeded)
                    throw new InvalidOperationException($"Could not update the account: {string.Join(", ", updated.Errors.Select(e => e.Code))}");
            }
            await audit.WriteAsync(AuditActions.UpdateAccount, "account", account.Id.ToString(), emailChanged ? "email_changed" : null, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            if (await userManager.FindByEmailAsync(email) is { } taken && taken.Id != targetId)
                return Result<AccountSummaryResponse>.Failure(DuplicateAccount<AccountSummaryResponse>().Error!);
            throw;
        }

        return await GetAccountAsync(accountId, cancellationToken);
    }

    // POST /api/admin/accounts/{id}/revoke-sessions: ends every session of a Student or Instructor (new security stamp).
    public async Task<Result<bool>> RevokeSessionsAsync(string accountId, CancellationToken cancellationToken)
    {
        if (!TryParseManagedAccountId(accountId, out var targetId))
            return Result<bool>.Failure(AccountNotFound());

        var now = clock.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var account = await LockManagedAccountAsync(targetId, cancellationToken);
        if (account is null)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Result<bool>.Failure(AccountNotFound());
        }

        await SaveWithNewSecurityStampAsync(account, RefreshTokenRevocationReasons.AdminRevoked, now, cancellationToken);
        await audit.WriteAsync(AuditActions.RevokeSessions, "account", account.Id.ToString(), null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Result<bool>.Success(true);
    }

    // GET /api/admin/accounts/{id}/identity-documents: the documents of a student, with their numbers. Audited.
    public async Task<Result<IReadOnlyList<IdentityDocumentResponse>>> ListIdentityDocumentsAsync(string accountId, CancellationToken cancellationToken)
    {
        if (!TryParseManagedAccountId(accountId, out var targetId) || !await ManagedAccounts().AnyAsync(a => a.User.Id == targetId, cancellationToken))
            return Result<IReadOnlyList<IdentityDocumentResponse>>.Failure(AccountNotFound());

        var documents = await db.IdentityDocuments.AsNoTracking()
            .Where(d => d.UserId == targetId).OrderBy(d => d.Kind).ToListAsync(cancellationToken);
        await audit.WriteAsync(AuditActions.ViewIdentityDocuments, "account", targetId.ToString(), null, cancellationToken);

        return Result<IReadOnlyList<IdentityDocumentResponse>>.Success(documents
            .Select(d => new IdentityDocumentResponse(d.Id, d.Kind.ToString(), protector.Unprotect(d.ProtectedNumber), d.ContentType, d.SizeBytes, d.UploadedAt))
            .ToList());
    }

    // POST /api/admin/accounts/{id}/identity-documents (multipart: kind, number, image). Adds a student's identity document
    // after the account exists (for example a student imported from Excel). A document of the same kind is replaced; the
    // old photo file is removed after the commit. Encrypted like documents given at creation; audited.
    public async Task<Result<IdentityDocumentResponse>> AddIdentityDocumentAsync(
        string accountId, AddIdentityDocumentRequest request, CancellationToken cancellationToken)
    {
        if (!TryParseManagedAccountId(accountId, out var targetId)
            || !await ManagedAccounts().AnyAsync(a => a.User.Id == targetId && a.Role == RoleNames.Student, cancellationToken))
            return Result<IdentityDocumentResponse>.Failure(AccountNotFound());

        var errors = new Dictionary<string, string[]>();
        if (!Enum.TryParse<IdentityDocumentKind>(request.Kind, ignoreCase: false, out var kind) || !Enum.IsDefined(kind))
            errors["kind"] = ["Use NationalId or CollegeId."];
        var number = request.Number?.Trim();
        if (string.IsNullOrEmpty(number))
            errors["number"] = ["The document number is required."];
        else if (number.Length > CreateStudentRequest.IdNumberMaxLength
            || number.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            errors["number"] = [$"The number must be at most {CreateStudentRequest.IdNumberMaxLength} characters, without control characters."];
        var contentType = request.Image is { Content.Length: > 0 } image && image.Content.Length <= IdentityImageInspector.MaxBytes
            ? IdentityImageInspector.Detect(image.Content)
            : null;
        if (request.Image is null || request.Image.Content.Length == 0)
            errors["image"] = ["The photo is required."];
        else if (request.Image.Content.Length > IdentityImageInspector.MaxBytes)
            errors["image"] = ["The photo must be at most 5 MB."];
        else if (contentType is null)
            errors["image"] = ["The photo must be a valid JPG, PNG or WebP image."];
        if (errors.Count > 0)
            return Result<IdentityDocumentResponse>.Failure(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors));

        var now = clock.UtcNow;
        var key = Guid.NewGuid().ToString("N");
        string? replacedKey = null;
        IdentityDocument document;
        await documentStore.SaveAsync(key, protector.Protect(request.Image!.Content), cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            if (await db.IdentityDocuments.SingleOrDefaultAsync(d => d.UserId == targetId && d.Kind == kind, cancellationToken) is { } existing)
            {
                replacedKey = existing.StorageKey;
                db.IdentityDocuments.Remove(existing);
                await db.SaveChangesAsync(cancellationToken);
            }

            document = new IdentityDocument
            {
                UserId = targetId,
                Kind = kind,
                ProtectedNumber = protector.Protect(number!),
                StorageKey = key,
                ContentType = contentType!,
                SizeBytes = request.Image.Content.Length,
                UploadedAt = now,
                UploadedById = currentUser.UserId,
            };
            db.IdentityDocuments.Add(document);
            await audit.WriteAsync(AuditActions.AddIdentityDocument, "account", targetId.ToString(),
                $"kind={kind};replaced={(replacedKey is not null).ToString().ToLowerInvariant()}", cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            await DeleteFilesAsync([key]);
            throw;
        }

        if (replacedKey is not null)
            await DeleteFilesAsync([replacedKey]);
        logger.LogInformation("Admin {AdminId} added a {Kind} identity document to account {AccountId}.", currentUser.UserId, kind, targetId);

        return Result<IdentityDocumentResponse>.Success(
            new IdentityDocumentResponse(document.Id, kind.ToString(), number!, document.ContentType, document.SizeBytes, now));
    }

    // GET /api/admin/accounts/{id}/identity-documents/{documentId}/image: the decrypted photo. Audited.
    public async Task<Result<IdentityDocumentImage>> GetIdentityDocumentImageAsync(string accountId, string documentId, CancellationToken cancellationToken)
    {
        if (!TryParseManagedAccountId(accountId, out var targetId) || !Guid.TryParse(documentId, out var docId))
            return Result<IdentityDocumentImage>.Failure(DocumentNotFound());

        var document = await db.IdentityDocuments.AsNoTracking()
            .SingleOrDefaultAsync(d => d.Id == docId && d.UserId == targetId, cancellationToken);
        if (document is null || !await ManagedAccounts().AnyAsync(a => a.User.Id == targetId, cancellationToken))
            return Result<IdentityDocumentImage>.Failure(DocumentNotFound());

        var stored = await documentStore.ReadAsync(document.StorageKey, cancellationToken);
        if (stored is null)
        {
            logger.LogError("Identity document {DocumentId} has no stored image.", document.Id);
            return Result<IdentityDocumentImage>.Failure(DocumentNotFound());
        }

        await audit.WriteAsync(AuditActions.ViewIdentityDocumentImage, "account", targetId.ToString(), $"document={document.Id}, kind={document.Kind}", cancellationToken);
        return Result<IdentityDocumentImage>.Success(new IdentityDocumentImage(protector.Unprotect(stored), document.ContentType));
    }

    private async Task DeleteFilesAsync(IEnumerable<string> keys)
    {
        foreach (var key in keys)
        {
            try
            {
                await documentStore.DeleteAsync(key, CancellationToken.None);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Could not delete identity document file {StorageKey} after a failed account creation.", key);
            }
        }
    }

    private static AppError DocumentNotFound() => new(ErrorCodes.DocumentNotFound, "The document was not found.");

    // GET /api/admin/accounts (§6.9, D23). Students and Instructors only, newest first, one page at a time. Invalid
    // parameters are rejected (400), never adjusted. Only the D23 fields are read and returned.
    public async Task<Result<AccountListResponse>> ListAccountsAsync(AccountListQuery query, CancellationToken cancellationToken)
    {
        if (await ValidationFailedAsync(listValidator, query, cancellationToken) is { } invalid)
            return Result<AccountListResponse>.Failure(invalid);

        var page = query.Page ?? 1;
        var pageSize = query.PageSize ?? AccountListQuery.DefaultPageSize;

        var accounts = ManagedAccounts();
        if (query.Role is not null)
        {
            var role = AccountListQuery.ParseRole(query.Role);
            accounts = accounts.Where(a => a.Role == role);
        }

        if (query.Status is not null)
        {
            var status = AccountListQuery.ParseStatus(query.Status);
            accounts = accounts.Where(a => a.User.AccountStatus == status);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            if (Guid.TryParse(search, out var searchId))
                accounts = accounts.Where(a => a.User.Id == searchId);
            else
            {
                var upper = search.ToUpperInvariant();
                accounts = accounts.Where(a => a.User.FullName.Contains(search) || a.User.NormalizedEmail!.Contains(upper));
            }
        }

        var totalCount = await accounts.CountAsync(cancellationToken);

        // A page that starts beyond the last account is empty; so is one too far out to compute an offset for.
        var skip = (long)(page - 1) * pageSize;
        IReadOnlyList<AccountSummaryResponse> items = skip >= totalCount
            ? []
            : await accounts
                // Newest first; the id breaks ties so that pages never overlap or skip an account.
                .OrderByDescending(a => a.User.CreatedAt)
                .ThenByDescending(a => a.User.Id)
                .Skip((int)skip)
                .Take(pageSize)
                .Select(ToSummary(clock.UtcNow))
                .ToListAsync(cancellationToken);

        return Result<AccountListResponse>.Success(new AccountListResponse(items, page, pageSize, totalCount));
    }

    // GET /api/admin/accounts/{id} (§6.9, D21, D23). The same fields as a list item. An Admin account, the caller's own
    // account, an unknown id and an id that is not a Guid are all 404 account_not_found.
    public async Task<Result<AccountSummaryResponse>> GetAccountAsync(string accountId, CancellationToken cancellationToken)
    {
        if (!TryParseManagedAccountId(accountId, out var targetId))
            return Result<AccountSummaryResponse>.Failure(AccountNotFound());

        var account = await ManagedAccounts()
            .Where(a => a.User.Id == targetId)
            .Select(ToSummary(clock.UtcNow))
            .SingleOrDefaultAsync(cancellationToken);

        return account is null
            ? Result<AccountSummaryResponse>.Failure(AccountNotFound())
            : Result<AccountSummaryResponse>.Success(account);
    }

    // Every Student and Instructor account with its role (each account has exactly one role, §2.2). Admin accounts are
    // never included (D21), so neither is the calling admin. Read-only.
    private IQueryable<ManagedAccount> ManagedAccounts() =>
        from user in db.Users.AsNoTracking()
        join userRole in db.UserRoles on user.Id equals userRole.UserId
        join role in db.Roles on userRole.RoleId equals role.Id
        where role.Name == RoleNames.Student || role.Name == RoleNames.Instructor
        select new ManagedAccount { User = user, Role = role.Name! };

    // Reads only the D23 fields. Locked out uses Identity's rule: lockout enabled and the lockout end not yet passed.
    private static Expression<Func<ManagedAccount, AccountSummaryResponse>> ToSummary(DateTimeOffset now) =>
        a => new AccountSummaryResponse(
            a.User.Id,
            a.User.FullName,
            a.User.Email!,
            a.Role,
            a.User.AccountStatus.ToString(),
            a.User.MustChangePassword,
            a.User.TemporaryPasswordExpiresAt,
            a.User.LockoutEnabled && a.User.LockoutEnd != null && a.User.LockoutEnd > now,
            a.User.CreatedAt,
            a.User.LastLoginAt,
            a.User.StatusChangedAt,
            a.User.StatusReason);

    private sealed class ManagedAccount
    {
        public required ApplicationUser User { get; init; }

        public required string Role { get; init; }
    }

    // D21: the caller's own account and an id that is not a Guid are answered like an unknown account.
    private bool TryParseManagedAccountId(string accountId, out Guid id) =>
        Guid.TryParse(accountId, out id) && id != currentUser.UserId;

    // Takes the account row lock (§6.3) as the first write of the transaction, then loads the account, so a login,
    // refresh or password change in progress finishes first and nothing changes it until the commit. Null unless the
    // account exists and is a Student or Instructor (D21).
    private async Task<ApplicationUser?> LockManagedAccountAsync(Guid accountId, CancellationToken cancellationToken)
    {
        if (!await sessions.LockAccountAsync(accountId, cancellationToken))
            return null;

        var account = await userManager.FindByIdAsync(accountId.ToString());
        if (account is null)
            return null;

        return await userManager.GetRolesAsync(account) is [RoleNames.Student or RoleNames.Instructor] ? account : null;
    }

    // §6.3: a new security stamp, saved together with the other changes to the account, always comes with revoking every
    // session of the user in the same transaction. Existing access tokens then stop working on their next request.
    private async Task SaveWithNewSecurityStampAsync(
        ApplicationUser account, string revocationReason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var updated = await userManager.UpdateSecurityStampAsync(account);
        if (!updated.Succeeded)
            throw new InvalidOperationException($"Could not update the account: {string.Join(", ", updated.Errors.Select(e => e.Code))}");

        await sessions.RevokeAllForUserAsync(account.Id, revocationReason, now, cancellationToken);
    }

    private static async Task<AppError?> ValidationFailedAsync<T>(
        IValidator<T> fieldValidator, T request, CancellationToken cancellationToken)
    {
        var fieldErrors = (await fieldValidator.ValidateAsync(request, cancellationToken)).Errors
            .GroupBy(e => e.PropertyName)
            .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());

        return fieldErrors.Count > 0
            ? new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.", fieldErrors)
            : null;
    }

    private async Task<bool> EmailIsTakenAsync(string email) =>
        await userManager.FindByEmailAsync(email) is not null;

    private static bool IsDuplicate(IdentityError error) =>
        error.Code is nameof(IdentityErrorDescriber.DuplicateEmail) or nameof(IdentityErrorDescriber.DuplicateUserName);

    private static Result<T> DuplicateAccount<T>() =>
        Result<T>.Failure(new AppError(ErrorCodes.DuplicateAccount, "An account with this email already exists."));

    private static AppError AccountNotFound() => new(ErrorCodes.AccountNotFound, "The account was not found.");
}
