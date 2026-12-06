namespace ExamProctoring.Application.Auth;

// Returned by login (and later by refresh and change-password) (§6.4, §6.6, decision D1).
// UsesInitialPassword (Phase 11, TL-B): the student still signs in with the initial password (their National ID); the
// client should recommend changing it. It does not block anything, unlike MustChangePassword.
// Tokens travel only in this JSON body; there are no cookies.
public sealed record TokenResponse(
    string TokenType,
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt,
    bool MustChangePassword,
    bool UsesInitialPassword,
    AuthUserResponse User)
{
    public const string BearerTokenType = "Bearer";

    // Keeps the tokens out of logs and debugger output.
    public override string ToString() =>
        $"TokenResponse {{ User = {User.Id}, MustChangePassword = {MustChangePassword}, AccessTokenExpiresAt = {AccessTokenExpiresAt:O} }}";
}

public sealed record AuthUserResponse(Guid Id, string FullName, string Email, string Role);
