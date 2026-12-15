using ExamProctoring.Application.Identity;

namespace ExamProctoring.Infrastructure.Ai;

// FaceVerification:Provider = Disabled (the default). Nothing is analysed or verified, and nothing ever passes: the
// services check IsEnabled first and answer ai_not_configured.
public sealed class DisabledFaceVerificationService : IFaceVerificationService
{
    public bool IsEnabled => false;

    public string Provider => "Disabled";

    public Task<FaceAnalysis> AnalyzeAsync(FaceImage image, CancellationToken ct, bool fromDocument = false) =>
        throw new FaceServiceUnavailableException("Face verification is not configured.");

    public Task<FaceComparison> VerifyAsync(FaceImage reference, FaceImage probe, CancellationToken ct) =>
        throw new FaceServiceUnavailableException("Face verification is not configured.");
}
