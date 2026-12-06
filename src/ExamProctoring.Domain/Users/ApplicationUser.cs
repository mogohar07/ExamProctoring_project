using Microsoft.AspNetCore.Identity;

namespace ExamProctoring.Domain.Users;

// Every account (Admin, Instructor, Student) in AspNetUsers (§5.2). Email is the login and the UserName.
// ConfirmPassword is a request field only and has no column (D12). Imported students (Phase 11, TL-B, U-6) also carry
// their Academic ID, the institution it belongs to and a keyed hash of their National ID; self-registered students may
// have none of these (U-1).
public class ApplicationUser : IdentityUser<Guid>
{
    public string FullName { get; set; } = string.Empty;

    public AccountStatus AccountStatus { get; set; } = AccountStatus.Active;

    public DateTimeOffset CreatedAt { get; set; }

    // The admin who created an instructor; null for self-registered students and the seeded admin.
    public Guid? CreatedById { get; set; }

    // True while a temporary password is in use (§6.3); "PasswordChangeRequired" is not a separate status.
    public bool MustChangePassword { get; set; }

    public DateTimeOffset? TemporaryPasswordExpiresAt { get; set; }

    public DateTimeOffset? PasswordChangedAt { get; set; }

    public DateTimeOffset? StatusChangedAt { get; set; }

    public Guid? StatusChangedById { get; set; }

    public string? StatusReason { get; set; }

    public DateTimeOffset? LastLoginAt { get; set; }

    public const int AcademicIdMaxLength = 50;
    public const int InstitutionCodeMaxLength = 50;

    // The student's Academic ID ("University Account" in the sheet), kept as text so leading zeros stay. Unique per
    // institution. Null for accounts that were never imported.
    public string? AcademicId { get; set; }

    // The institution the Academic ID belongs to (StudentAccounts:InstitutionCode). Set together with AcademicId.
    public string? InstitutionCode { get; set; }

    // HMAC-SHA256 of the normalized National ID (64 hex characters), keyed with StudentAccounts:NationalIdHashKey. Used
    // only to detect the same person under two Academic IDs and conflicting re-imports. The National ID itself is
    // never stored on the account.
    public string? NationalIdHash { get; set; }

    // True while the student still signs in with the initial password set at import (the National ID, TL-B). Cleared
    // by any password change, reset or activation. Returned at sign-in so the apps can remind the student (P5).
    public bool UsesInitialPassword { get; set; }
}
