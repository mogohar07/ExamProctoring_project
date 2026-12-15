namespace ExamProctoring.Application.Identity;

// Face analysis and comparison by the AI team's service (docs/AI_SERVICE_CONTRACT.md §3-4), outside this process.
// Implementations: Disabled (default: IsEnabled is false and nothing is ever accepted or verified) and AiService (HTTP).
// A failure of the service (not configured, timeout, error, a response that does not match the contract) throws
// FaceServiceUnavailableException; callers report it as ai_service_unavailable and never treat it as a pass.
public interface IFaceVerificationService
{
    bool IsEnabled { get; }

    // "Disabled" or "AiService".
    string Provider { get; }

    // Registration check: exactly one live face of usable quality. fromDocument: the photo is of an identity card (the
    // student's Academic ID card), so it is checked for one usable face only; a printed card photo is never "live".
    Task<FaceAnalysis> AnalyzeAsync(FaceImage image, CancellationToken ct, bool fromDocument = false);

    // Pre-exam check: the probe (a live photo) shows the same person as the reference, and is live.
    Task<FaceComparison> VerifyAsync(FaceImage reference, FaceImage probe, CancellationToken ct);
}

// A JPEG or PNG photo. ToString never prints the bytes.
public sealed record FaceImage(string ContentType, byte[] Content)
{
    public override string ToString() => $"FaceImage {{ ContentType = {ContentType}, Length = {Content.Length} }}";
}

public sealed record FaceAnalysis(
    bool Accepted,
    int FaceCount,
    IReadOnlyList<string> Problems,
    decimal? QualityScore,
    decimal? LivenessScore,
    decimal? LivenessThreshold,
    string? Model);

public sealed record FaceComparison(
    bool Verified,
    int FaceCount,
    IReadOnlyList<string> Problems,
    decimal? MatchDistance,
    decimal? MatchThreshold,
    string? MatchModel,
    decimal? LivenessScore,
    decimal? LivenessThreshold);

// The problem codes of the contract. A newer service may add codes; they are kept as given (lowercase, a-z and _).
public static class FaceProblems
{
    public const string NoFace = "no_face";
    public const string MultipleFaces = "multiple_faces";
    public const string FaceTooSmall = "face_too_small";
    public const string LowQuality = "low_quality";
    public const string SpoofSuspected = "spoof_suspected";
    public const string FaceMismatch = "face_mismatch";
    public const string ReferenceUnusable = "reference_unusable";
}

public sealed class FaceServiceUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
