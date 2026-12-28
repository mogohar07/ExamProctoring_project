namespace ExamProctoring.Domain.Settings;

// One value an Admin can change while the site runs (GET and PUT /api/admin/settings). A setting that was never changed
// has no row: its default applies. Never a secret: keys and passwords stay in configuration.
public class SystemSetting
{
    public const int KeyMaxLength = 100;
    public const int ValueMaxLength = 200;

    public string Key { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid UpdatedById { get; set; }
}

public static class SystemSettingKeys
{
    // How many failed attempts a student has at the live face check before an exam.
    public const string FaceVerificationMaxAttempts = "face_verification.max_attempts";
}
