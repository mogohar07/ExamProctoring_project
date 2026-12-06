namespace ExamProctoring.Domain.Users;

// Stored as a string (§5.1). Accounts are not approved (§2.2). PendingActivation (TL-A): an instructor created by an Admin
// who has not yet set a password through the emailed activation link; such an account has no password and cannot sign in.
public enum AccountStatus
{
    Active,
    Deactivated,
    PendingActivation
}
