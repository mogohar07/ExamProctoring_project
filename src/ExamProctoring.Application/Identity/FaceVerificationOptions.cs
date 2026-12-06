namespace ExamProctoring.Application.Identity;

// "FaceVerification" in configuration. Disabled by default: no face can be registered or verified, and an exam cannot
// be set to require identity verification. The AI service address and key are in the "AiService" section.
public sealed class FaceVerificationOptions
{
    public const string SectionName = "FaceVerification";

    public FaceVerificationProvider Provider { get; set; } = FaceVerificationProvider.Disabled;

    // How long a passed check lets the student start the exam. Checks are also accepted this long before the start time.
    public int VerificationValidMinutes { get; set; } = 10;

    // Checks a student may make for one exam per hour (each one is a call to the AI service).
    public int MaxChecksPerHour { get; set; } = 10;
}

public enum FaceVerificationProvider
{
    Disabled,
    AiService,
}
