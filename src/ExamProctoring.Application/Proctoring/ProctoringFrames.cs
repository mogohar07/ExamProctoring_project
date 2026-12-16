using System.Collections.Concurrent;
using ExamProctoring.Application.Identity;
using ExamProctoring.Domain.Proctoring;

namespace ExamProctoring.Application.Proctoring;

// Exam monitoring with the AI service (docs/AI_SERVICE_CONTRACT.md §4b): the exam page sends one webcam frame every few
// seconds to POST /api/attempts/{id}/frames; the server asks the AI service what the frame shows (faces, a phone, the
// gaze) and records an incident only when the same thing is seen in several frames in a row. No frame is ever stored.

// One frame analysed by the AI service, outside this process. Implementations: Disabled (FaceVerification:Provider is
// not AiService) and AiService (HTTP). Any failure throws FaceServiceUnavailableException; it is never an incident.
public interface IProctoringFrameAnalyzer
{
    bool IsEnabled { get; }

    Task<FrameAnalysis> AnalyzeFrameAsync(FaceImage frame, GazeBaseline? baseline, CancellationToken ct);
}

// What the AI service saw. Phone and Gaze are null when that model is not available on the service.
public sealed record FrameAnalysis(int FaceCount, PhoneFinding? Phone, GazeFinding? Gaze);

public sealed record PhoneFinding(bool Detected, decimal Confidence);

// Direction is null when no baseline was sent; otherwise CENTER, LEFT, RIGHT, DOWN, UP, AWAY, CLOSED or NO_FACE.
public sealed record GazeFinding(bool FaceFound, string? Direction, decimal HeadYaw, decimal IrisH, decimal HeadPitch, decimal EyeV);

// The student's own "looking at the screen" position, measured on the first frames of the attempt.
public sealed record GazeBaseline(decimal HeadYaw, decimal IrisH, decimal HeadPitch, decimal EyeV);

// "ProctoringFrames" in configuration.
public sealed class ProctoringFrameOptions
{
    public const string SectionName = "ProctoringFrames";

    // Off: the endpoint answers ai_not_configured and the exam page stops sending frames.
    public bool Enabled { get; set; } = true;

    // How often the exam page sends a frame (told to the page in every answer).
    public int FrameIntervalSeconds { get; set; } = 5;

    // Frames closer together than this are not analysed (one AI call per frame).
    public int MinIntervalSeconds { get; set; } = 2;

    // Consecutive frames needed before an incident (a single frame is never enough).
    public int NoFaceFrames { get; set; } = 2;

    public int MultipleFacesFrames { get; set; } = 2;

    public int LookingAwayFrames { get; set; } = 3;

    // A phone in PhoneHits of the last PhoneWindow frames.
    public int PhoneWindow { get; set; } = 3;

    public int PhoneHits { get; set; } = 2;

    // Frames used to measure the gaze baseline, and the largest head turn accepted while measuring it.
    public int CalibrationFrames { get; set; } = 3;

    public decimal CalibrationMaxYaw { get; set; } = 0.35m;

    // The same incident type is recorded at most once in this many seconds.
    public int EventCooldownSeconds { get; set; } = 60;

    // One random identity check in each interval of this many minutes (like the desktop proctoring program).
    public int IdentityCheckMinutes { get; set; } = 5;

    // Mismatches in a row (the next frames are checked at once) before IdentityMismatch is recorded.
    public int IdentityMismatchConfirmations { get; set; } = 2;
}

// What one frame added: the incidents to record (type, details, confidence).
public sealed record FrameIncident(ProctoringEventType Type, string Details, decimal? Confidence);

// The monitoring state of one attempt (counters, gaze baseline, identity check schedule). Pure: the caller passes the
// time and the random numbers, so it is tested without a clock. Callers lock the object while they use it.
public sealed class ProctoringFrameState(Guid attemptId, DateTimeOffset startedAt)
{
    private static readonly HashSet<string> AwayDirections = ["LEFT", "RIGHT", "DOWN", "AWAY"];

    private readonly Queue<(bool Hit, decimal Confidence)> _phone = new();
    private readonly List<GazeFinding> _calibration = [];
    private readonly Dictionary<ProctoringEventType, DateTimeOffset> _lastIncident = [];
    private int _scheduledInterval;

    public Guid AttemptId { get; } = attemptId;

    public DateTimeOffset StartedAt { get; } = startedAt;

    public DateTimeOffset? LastFrameAt { get; set; }

    public GazeBaseline? Baseline { get; private set; }

    public int NoFaceStreak { get; private set; }

    public int MultipleFacesStreak { get; private set; }

    public int AwayStreak { get; private set; }

    public int MismatchStreak { get; private set; }

    public DateTimeOffset? NextIdentityCheckAt { get; private set; }

    public IReadOnlyList<FrameIncident> Apply(FrameAnalysis frame, DateTimeOffset now, ProctoringFrameOptions o)
    {
        var incidents = new List<FrameIncident>();

        NoFaceStreak = frame.FaceCount == 0 ? NoFaceStreak + 1 : 0;
        if (NoFaceStreak >= o.NoFaceFrames && Due(ProctoringEventType.NoFaceDetected, now, o))
        {
            incidents.Add(new(ProctoringEventType.NoFaceDetected, $"No face in {NoFaceStreak} frames in a row.", null));
            NoFaceStreak = 0;
        }

        MultipleFacesStreak = frame.FaceCount >= 2 ? MultipleFacesStreak + 1 : 0;
        if (MultipleFacesStreak >= o.MultipleFacesFrames && Due(ProctoringEventType.MultipleFacesDetected, now, o))
        {
            incidents.Add(new(ProctoringEventType.MultipleFacesDetected, $"{frame.FaceCount} faces in {MultipleFacesStreak} frames in a row.", null));
            MultipleFacesStreak = 0;
        }

        if (frame.Phone is { } phone)
        {
            _phone.Enqueue((phone.Detected, phone.Confidence));
            while (_phone.Count > o.PhoneWindow)
                _phone.Dequeue();
            var hits = _phone.Where(p => p.Hit).ToList();
            if (hits.Count >= o.PhoneHits && Due(ProctoringEventType.PhoneDetected, now, o))
            {
                incidents.Add(new(ProctoringEventType.PhoneDetected, $"A phone in {hits.Count} of the last {_phone.Count} frames.",
                    hits.Max(h => h.Confidence)));
                _phone.Clear();
            }
        }

        if (frame.Gaze is { } gaze)
        {
            if (Baseline is null)
            {
                if (gaze.FaceFound && frame.FaceCount == 1 && Math.Abs(gaze.HeadYaw) <= o.CalibrationMaxYaw)
                    _calibration.Add(gaze);
                if (_calibration.Count >= o.CalibrationFrames)
                {
                    Baseline = new GazeBaseline(Median(g => g.HeadYaw), Median(g => g.IrisH), Median(g => g.HeadPitch), Median(g => g.EyeV));
                    _calibration.Clear();
                }
            }
            else
            {
                AwayStreak = gaze.Direction is { } direction && AwayDirections.Contains(direction) ? AwayStreak + 1 : 0;
                if (AwayStreak >= o.LookingAwayFrames && Due(ProctoringEventType.LookingAway, now, o))
                {
                    incidents.Add(new(ProctoringEventType.LookingAway, $"Looking {gaze.Direction!.ToLowerInvariant()} in {AwayStreak} frames in a row.", null));
                    AwayStreak = 0;
                }
            }
        }

        return incidents;
    }

    // Whether the identity check should run on this frame. random01: a number in [0, 1) for the first check's moment.
    public bool IdentityCheckDue(DateTimeOffset now, double random01, ProctoringFrameOptions o)
    {
        NextIdentityCheckAt ??= RandomMomentIn(0, random01, o);
        return now >= NextIdentityCheckAt;
    }

    // The result of an identity check on this frame. Returns the incident to record, if any.
    public FrameIncident? ApplyIdentity(FaceComparison comparison, DateTimeOffset now, double random01, ProctoringFrameOptions o)
    {
        if (comparison.Problems.Contains(FaceProblems.FaceMismatch))
        {
            MismatchStreak++;
            if (MismatchStreak < o.IdentityMismatchConfirmations)
            {
                NextIdentityCheckAt = now;          // confirm on the next frame
                return null;
            }

            MismatchStreak = 0;
            NextIdentityCheckAt = NextInterval(now, random01, o);
            return new FrameIncident(ProctoringEventType.IdentityMismatch,
                $"Another person than the registered student (ArcFace distance {comparison.MatchDistance} > {comparison.MatchThreshold}).", null);
        }

        if (comparison.MatchDistance is not null)
        {
            // Compared and matched (liveness problems on one frame are not judged here).
            MismatchStreak = 0;
            NextIdentityCheckAt = NextInterval(now, random01, o);
            return null;
        }

        // Not compared (no usable face, reference unusable): try again in a minute, in the same interval.
        NextIdentityCheckAt = now.AddMinutes(1);
        return null;
    }

    // The check of the next interval (every interval gets its own check, even when this one ran late), at least 30 s away.
    private DateTimeOffset NextInterval(DateTimeOffset now, double random01, ProctoringFrameOptions o)
    {
        var next = RandomMomentIn(_scheduledInterval + 1, random01, o);
        return next > now.AddSeconds(30) ? next : now.AddSeconds(30);
    }

    private DateTimeOffset RandomMomentIn(int intervalIndex, double random01, ProctoringFrameOptions o)
    {
        _scheduledInterval = intervalIndex;
        var interval = Interval(o);
        // Not in the first or last 10 % of the interval, so two checks are never back to back.
        return StartedAt + interval * intervalIndex + interval * (0.1 + 0.8 * Math.Clamp(random01, 0, 1));
    }

    private static TimeSpan Interval(ProctoringFrameOptions o) => TimeSpan.FromMinutes(o.IdentityCheckMinutes);

    private bool Due(ProctoringEventType type, DateTimeOffset now, ProctoringFrameOptions o)
    {
        if (_lastIncident.TryGetValue(type, out var last) && now - last < TimeSpan.FromSeconds(o.EventCooldownSeconds))
            return false;
        _lastIncident[type] = now;
        return true;
    }

    private decimal Median(Func<GazeFinding, decimal> value)
    {
        var sorted = _calibration.Select(value).Order().ToList();
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }
}

// The monitoring state of every open attempt, in memory (lost on a restart: the counters then start again, which can
// only delay an incident, never invent one). Old states are removed after MaxAge.
public sealed class ProctoringFrameStateStore
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(12);

    private readonly ConcurrentDictionary<Guid, ProctoringFrameState> _states = new();
    private DateTimeOffset _lastCleanup = DateTimeOffset.MinValue;

    public ProctoringFrameState Get(Guid attemptId, DateTimeOffset startedAt, DateTimeOffset now)
    {
        if (now - _lastCleanup > TimeSpan.FromMinutes(10))
        {
            _lastCleanup = now;
            foreach (var (id, state) in _states)
                if (now - (state.LastFrameAt ?? state.StartedAt) > MaxAge)
                    _states.TryRemove(id, out _);
        }

        return _states.GetOrAdd(attemptId, id => new ProctoringFrameState(id, startedAt));
    }
}

// POST /api/attempts/{id}/frames. Analyzed is false when the frame came too soon after the previous one. Incidents: the
// types recorded because of this frame. NextFrameSeconds: when the page should send the next frame.
public sealed record ProctoringFrameResponse(bool Analyzed, IReadOnlyList<string> Incidents, int NextFrameSeconds, ProctoringStateResponse State);
