using ExamProctoring.Application.Identity;
using ExamProctoring.Application.Proctoring;
using ExamProctoring.Domain.Proctoring;

namespace ExamProctoring.UnitTests.Proctoring;

// Exam monitoring: several frames make an incident, never one; the same incident waits for the cooldown; the gaze is
// judged only after the student's own baseline is measured; the identity check runs once per interval and a mismatch
// is recorded only when confirmed.
public sealed class ProctoringFrameStateTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 16, 9, 0, 0, TimeSpan.Zero);
    private static readonly ProctoringFrameOptions O = new();

    private static FrameAnalysis Faces(int count) => new(count, new PhoneFinding(false, 0.1m), null);

    private static FrameAnalysis Phone(bool seen, decimal confidence = 0.8m) => new(1, new PhoneFinding(seen, seen ? confidence : 0.1m), null);

    private static FrameAnalysis Gaze(string? direction, decimal yaw = 0.02m) =>
        new(1, null, new GazeFinding(true, direction, yaw, 0.01m, 0.6m, 0.1m));

    private static DateTimeOffset T(int seconds) => Start.AddSeconds(seconds);

    [Fact]
    public void OneFrameWithoutAFace_IsNotAnIncident_TwoInARowAre()
    {
        var state = new ProctoringFrameState(Guid.NewGuid(), Start);
        Assert.Empty(state.Apply(Faces(0), T(5), O));
        Assert.Empty(state.Apply(Faces(1), T(10), O));
        Assert.Empty(state.Apply(Faces(0), T(15), O));
        var incident = Assert.Single(state.Apply(Faces(0), T(20), O));
        Assert.Equal(ProctoringEventType.NoFaceDetected, incident.Type);

        // The same incident again only after the cooldown.
        Assert.Empty(state.Apply(Faces(0), T(25), O));
        Assert.Empty(state.Apply(Faces(0), T(30), O));
        Assert.Equal(ProctoringEventType.NoFaceDetected, Assert.Single(state.Apply(Faces(0), T(85), O)).Type);
    }

    [Fact]
    public void TwoPeople_InTwoFramesInARow_AreAnIncident()
    {
        var state = new ProctoringFrameState(Guid.NewGuid(), Start);
        Assert.Empty(state.Apply(Faces(2), T(5), O));
        var incident = Assert.Single(state.Apply(Faces(3), T(10), O));
        Assert.Equal(ProctoringEventType.MultipleFacesDetected, incident.Type);
        Assert.Contains("3 faces", incident.Details);
    }

    [Fact]
    public void APhone_InTwoOfTheLastThreeFrames_IsAnIncident_WithTheHighestConfidence()
    {
        var state = new ProctoringFrameState(Guid.NewGuid(), Start);
        Assert.Empty(state.Apply(Phone(true, 0.55m), T(5), O));
        Assert.Empty(state.Apply(Phone(false), T(10), O));
        var incident = Assert.Single(state.Apply(Phone(true, 0.72m), T(15), O));
        Assert.Equal(ProctoringEventType.PhoneDetected, incident.Type);
        Assert.Equal(0.72m, incident.Confidence);

        // One phone frame now and then is not enough.
        var other = new ProctoringFrameState(Guid.NewGuid(), Start);
        for (var i = 0; i < 9; i++)
            Assert.Empty(other.Apply(Phone(i % 3 == 0), T(5 * i), O));
    }

    [Fact]
    public void Gaze_IsJudgedAfterTheBaseline_AndThreeFramesAwayAreAnIncident()
    {
        var state = new ProctoringFrameState(Guid.NewGuid(), Start);
        // Calibration: a clearly turned head is not used for the baseline.
        Assert.Empty(state.Apply(Gaze(null, yaw: 0.9m), T(5), O));
        Assert.Empty(state.Apply(Gaze(null, yaw: 0.02m), T(10), O));
        Assert.Empty(state.Apply(Gaze(null, yaw: 0.04m), T(15), O));
        Assert.Null(state.Baseline);
        Assert.Empty(state.Apply(Gaze(null, yaw: 0.03m), T(20), O));
        Assert.Equal(0.03m, state.Baseline!.HeadYaw);

        // Looking away, back, then away three times in a row.
        Assert.Empty(state.Apply(Gaze("LEFT"), T(25), O));
        Assert.Empty(state.Apply(Gaze("LEFT"), T(30), O));
        Assert.Empty(state.Apply(Gaze("CENTER"), T(35), O));
        Assert.Empty(state.Apply(Gaze("DOWN"), T(40), O));
        Assert.Empty(state.Apply(Gaze("UP"), T(45), O));        // up is not flagged
        Assert.Empty(state.Apply(Gaze("RIGHT"), T(50), O));
        Assert.Empty(state.Apply(Gaze("AWAY"), T(55), O));
        var incident = Assert.Single(state.Apply(Gaze("RIGHT"), T(60), O));
        Assert.Equal(ProctoringEventType.LookingAway, incident.Type);
        Assert.Contains("right", incident.Details);
    }

    [Fact]
    public void IdentityCheck_RunsOncePerInterval_AtARandomMomentInside()
    {
        var state = new ProctoringFrameState(Guid.NewGuid(), Start);
        // random 0.5 -> the middle of the first 5-minute interval.
        Assert.False(state.IdentityCheckDue(T(60), 0.5, O));
        Assert.True(state.IdentityCheckDue(T(150), 0.5, O));
        Assert.Null(state.ApplyIdentity(Match(), T(150), 0.0, O));
        // The next one is inside the second interval (5:30 to 9:30 with the 10 % margins).
        Assert.False(state.IdentityCheckDue(T(320), 0.0, O));
        Assert.True(state.IdentityCheckDue(T(330), 0.0, O));
    }

    [Fact]
    public void IdentityMismatch_IsRecordedOnlyWhenConfirmed()
    {
        var state = new ProctoringFrameState(Guid.NewGuid(), Start);
        Assert.True(state.IdentityCheckDue(T(299), 0.0, O));
        Assert.Null(state.ApplyIdentity(Mismatch(), T(299), 0.0, O));
        // Confirmed on the next frame.
        Assert.True(state.IdentityCheckDue(T(304), 0.0, O));
        var incident = state.ApplyIdentity(Mismatch(), T(304), 0.0, O);
        Assert.Equal(ProctoringEventType.IdentityMismatch, incident!.Type);
        Assert.False(state.IdentityCheckDue(T(309), 0.0, O));

        // A mismatch followed by a match is not an incident.
        var other = new ProctoringFrameState(Guid.NewGuid(), Start);
        other.IdentityCheckDue(T(299), 0.0, O);
        Assert.Null(other.ApplyIdentity(Mismatch(), T(299), 0.0, O));
        Assert.Null(other.ApplyIdentity(Match(), T(304), 0.0, O));
        Assert.Equal(0, other.MismatchStreak);
    }

    [Fact]
    public void IdentityCheck_WithoutAComparison_IsRetriedInAMinute()
    {
        var state = new ProctoringFrameState(Guid.NewGuid(), Start);
        state.IdentityCheckDue(T(100), 0.0, O);
        Assert.Null(state.ApplyIdentity(new FaceComparison(false, 1, [FaceProblems.ReferenceUnusable], null, null, null, null, null), T(100), 0.0, O));
        Assert.False(state.IdentityCheckDue(T(150), 0.0, O));
        Assert.True(state.IdentityCheckDue(T(160), 0.0, O));
    }

    [Fact]
    public void Store_KeepsOneStatePerAttempt()
    {
        var store = new ProctoringFrameStateStore();
        var id = Guid.NewGuid();
        Assert.Same(store.Get(id, Start, T(1)), store.Get(id, Start, T(2)));
        Assert.NotSame(store.Get(id, Start, T(1)), store.Get(Guid.NewGuid(), Start, T(1)));
    }

    private static FaceComparison Match() => new(true, 1, [], 0.33m, 0.68m, "ArcFace", 0.97m, 0.95m);

    private static FaceComparison Mismatch() => new(false, 1, [FaceProblems.FaceMismatch], 0.91m, 0.68m, "ArcFace", 0.97m, 0.95m);
}
