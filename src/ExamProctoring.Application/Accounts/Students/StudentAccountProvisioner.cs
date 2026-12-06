using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Auth;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Notifications;
using ExamProctoring.Domain.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Application.Accounts.Students;

// Creates student accounts for the per-course import and for Admin student creation (Phase 11, TL-B, U-6), so both
// follow the same rules:
//  - the username and email are {AcademicId}@{UniversityDomain};
//  - the Academic ID, the institution and a keyed hash of the National ID are stored; the National ID itself is not;
//  - the first password follows StudentAccounts:InitialPassword:
//      NationalId: the National ID is hashed with Identity's password hasher in this dedicated path (the normal password
//        policy, which needs letters, would refuse it; every later password change keeps the full policy, S6/P1); the
//        account is Active, UsesInitialPassword is set, and the account email with the initial password is queued in
//        the encrypted outbox (TL-B, P4);
//      ActivationLink: the account waits in PendingActivation with no password and a single-use link is emailed.
// The caller owns the transaction and saves; the email and the account are saved together.
public sealed class StudentAccountProvisioner(
    UserManager<ApplicationUser> userManager,
    IEmailQueue emailQueue,
    AccountActivationService activations,
    IOptions<StudentAccountOptions> options)
{
    public StudentAccountOptions Options => options.Value;

    public string InitialPasswordName => Options.InitialPassword == InitialPasswordMode.NationalId ? "national_id" : "activation_link";

    // Null when the student account settings are complete; otherwise the error to return.
    public AppError? ConfigurationError() =>
        Options.IsConfigured
            ? null
            : new AppError(ErrorCodes.StudentAccountsNotConfigured,
                "Student accounts are not configured on this server: StudentAccounts:UniversityDomain and StudentAccounts:NationalIdHashKey are required.");

    public string HashNationalId(string nationalId) => AcademicIdentityRules.NationalIdHash(nationalId, Options.HashKeyBytes()!);

    public string UniversityEmail(string academicId) => AcademicIdentityRules.UniversityEmail(academicId, Options);

    // Creates the account and its role, sets the first password and queues its email. Returns null with nothing created
    // when the email or Academic ID is already taken (a concurrent request won); any other failure throws.
    public async Task<ApplicationUser?> CreateAsync(
        string fullName, string academicId, string nationalId, Guid? createdById, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var settings = Options;
        var email = UniversityEmail(academicId);
        var byNationalId = settings.InitialPassword == InitialPasswordMode.NationalId;
        var student = new ApplicationUser
        {
            UserName = email,
            Email = email,
            FullName = fullName,
            AccountStatus = byNationalId ? AccountStatus.Active : AccountStatus.PendingActivation,
            CreatedAt = now,
            CreatedById = createdById,
            MustChangePassword = false,
            AcademicId = academicId,
            InstitutionCode = settings.EffectiveInstitutionCode,
            NationalIdHash = HashNationalId(nationalId),
            UsesInitialPassword = byNationalId,
        };
        if (byNationalId)
        {
            student.PasswordHash = userManager.PasswordHasher.HashPassword(student, nationalId);
            student.PasswordChangedAt = now;
        }

        // Created without a password argument, so Identity's password validators do not run on the National ID.
        var created = await userManager.CreateAsync(student);
        if (!created.Succeeded)
        {
            if (created.Errors.Any(e => e.Code is nameof(IdentityErrorDescriber.DuplicateEmail) or nameof(IdentityErrorDescriber.DuplicateUserName)))
                return null;
            throw new InvalidOperationException($"Could not create the student account: {string.Join(", ", created.Errors.Select(e => e.Code))}");
        }

        var role = await userManager.AddToRoleAsync(student, RoleNames.Student);
        if (!role.Succeeded)
            throw new InvalidOperationException($"Could not assign the {RoleNames.Student} role: {string.Join(", ", role.Errors.Select(e => e.Code))}");

        if (byNationalId)
            emailQueue.Enqueue(EmailTemplates.StudentAccountCreated(email, fullName, nationalId));
        else
            _ = await activations.QueueActivationLinkAsync(student, cancellationToken, forStudent: true)
                ?? throw new InvalidOperationException("A new account cannot have reached the activation email limit.");

        return student;
    }
}
