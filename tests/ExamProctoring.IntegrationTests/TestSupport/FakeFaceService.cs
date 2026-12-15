using System.Text;
using ExamProctoring.Application.Identity;

namespace ExamProctoring.IntegrationTests.TestSupport;

// Stands in for the AI team's face service in tests. Off unless a test turns it on (then the API behaves as with
// FaceVerification:Provider=AiService). The outcome is chosen by a marker inside the photo bytes (TestImages.Face):
// NOFACE, TWOFACES, SPOOF (not live), OTHER (another person), DOWN (the service fails). Anything else is one live face of
// the registered person. It records the photos it received, so tests can check what the API sent.
public sealed class FakeFaceService : IFaceVerificationService
{
    public bool Enabled { get; set; }

    public bool IsEnabled => Enabled;

    public string Provider => "Fake";

    public List<byte[]> ReferencesReceived { get; } = [];

    public int Calls { get; private set; }

    // Whether the last analysis was of an identity card (no liveness check).
    public bool? LastAnalyzeFromDocument { get; private set; }

    public Task<FaceAnalysis> AnalyzeAsync(FaceImage image, CancellationToken ct, bool fromDocument = false)
    {
        Calls++;
        LastAnalyzeFromDocument = fromDocument;
        if (Has(image, "DOWN"))
            throw new FaceServiceUnavailableException("timeout");
        if (Has(image, "NOFACE"))
            return Task.FromResult(new FaceAnalysis(false, 0, [FaceProblems.NoFace], null, null, null, null));
        if (Has(image, "TWOFACES"))
            return Task.FromResult(new FaceAnalysis(false, 2, [FaceProblems.MultipleFaces], null, null, null, null));
        if (Has(image, "SPOOF") && !fromDocument)
            return Task.FromResult(new FaceAnalysis(false, 1, [FaceProblems.SpoofSuspected], 0.9m, 0.31m, 0.8m, "FakeLiveness"));
        if (fromDocument)
            return Task.FromResult(new FaceAnalysis(true, 1, [], 0.88m, null, null, null));
        return Task.FromResult(new FaceAnalysis(true, 1, [], 0.91m, 0.97m, 0.8m, "FakeLiveness"));
    }

    public Task<FaceComparison> VerifyAsync(FaceImage reference, FaceImage probe, CancellationToken ct)
    {
        Calls++;
        ReferencesReceived.Add(reference.Content);
        if (Has(probe, "DOWN"))
            throw new FaceServiceUnavailableException("timeout");
        if (Has(probe, "NOFACE"))
            return Task.FromResult(new FaceComparison(false, 0, [FaceProblems.NoFace], null, null, null, null, null));
        if (Has(probe, "SPOOF"))
            return Task.FromResult(new FaceComparison(false, 1, [FaceProblems.SpoofSuspected], 0.35m, 0.68m, "FakeArc", 0.31m, 0.8m));
        if (Has(probe, "OTHER"))
            return Task.FromResult(new FaceComparison(false, 1, [FaceProblems.FaceMismatch], 0.92m, 0.68m, "FakeArc", 0.95m, 0.8m));
        return Task.FromResult(new FaceComparison(true, 1, [], 0.33m, 0.68m, "FakeArc", 0.95m, 0.8m));
    }

    private static bool Has(FaceImage image, string marker) =>
        image.Content.AsSpan().IndexOf(Encoding.ASCII.GetBytes(marker)) >= 0;
}
