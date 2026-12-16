using System.Text;
using ExamProctoring.Application.Identity;
using ExamProctoring.Application.Proctoring;

namespace ExamProctoring.IntegrationTests.TestSupport;

// Stands in for the AI service's exam monitoring endpoint (contract §4b). Off unless a test turns it on. The answer is
// chosen by a marker inside the frame bytes (TestImages.Face): NOFACE, TWOFACES, PHONE, LEFT (looking left, once a
// baseline is known), DOWN (the service fails). Anything else is one face looking at the screen. It records the gaze
// baselines it received.
public sealed class FakeFrameAnalyzer : IProctoringFrameAnalyzer
{
    public bool Enabled { get; set; }

    public bool IsEnabled => Enabled;

    public List<GazeBaseline?> BaselinesReceived { get; } = [];

    public Task<FrameAnalysis> AnalyzeFrameAsync(FaceImage frame, GazeBaseline? baseline, CancellationToken ct)
    {
        BaselinesReceived.Add(baseline);
        if (Has(frame, "DOWN"))
            throw new FaceServiceUnavailableException("timeout");
        var faces = Has(frame, "NOFACE") ? 0 : Has(frame, "TWOFACES") ? 2 : 1;
        var phone = Has(frame, "PHONE") ? new PhoneFinding(true, 0.83m) : new PhoneFinding(false, 0.05m);
        var direction = baseline is null ? null : faces == 0 ? "NO_FACE" : Has(frame, "LEFT") ? "LEFT" : "CENTER";
        var gaze = new GazeFinding(faces > 0, direction, Has(frame, "LEFT") ? 0.4m : 0.02m, 0.01m, 0.6m, 0.1m);
        return Task.FromResult(new FrameAnalysis(faces, phone, gaze));
    }

    private static bool Has(FaceImage image, string marker) =>
        image.Content.AsSpan().IndexOf(Encoding.ASCII.GetBytes(marker)) >= 0;
}
