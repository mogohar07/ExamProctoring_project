using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExamProctoring.Domain.Proctoring;

namespace ExamProctoring.Application.AiProctoring;

// The ids sent to the AI service: ^[A-Za-z0-9._-]{1,64}$. Students and exams are sent as their GUID (32 hex digits);
// session ids are random, unique and never reused.
public static partial class AiIds
{
    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static bool IsValid(string? value) => value is not null && Pattern().IsMatch(value);

    public static string For(Guid id) => id.ToString("N");

    public static string NewSessionId(AiSessionKind kind) =>
        (kind == AiSessionKind.PreExam ? "pre-" : "mon-") + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
}

// X-Examora-Signature: "sha256=" + hex HMAC-SHA256 of the raw request body, keyed with AiProctoring:WebhookSecret.
public static class AiWebhookSignature
{
    public const string Prefix = "sha256=";

    public static string Compute(ReadOnlySpan<byte> body, string secret) =>
        Prefix + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));

    // Checked on the raw bytes before anything is parsed, in constant time. A missing or malformed header is invalid.
    public static bool IsValid(ReadOnlySpan<byte> body, string? header, string? secret)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(header) || header.Length != Prefix.Length + 64)
            return false;
        var expected = Encoding.ASCII.GetBytes(Compute(body, secret));
        var given = Encoding.ASCII.GetBytes(header.Trim().ToLowerInvariant());
        return given.Length == expected.Length && CryptographicOperations.FixedTimeEquals(given, expected);
    }
}

// How the AI service's results are read. The backend decides: a value reported by the browser is never used.
public static class AiResults
{
    // A passed pre-exam (docs/EXAMORA_AI_INTEGRATION.md §6): final.status "success", final.access_granted true,
    // final.result.verified true, and the session's own student and exam.
    public static bool IsPassedPreExam(JsonElement final, string studentId, string examId) =>
        final.ValueKind == JsonValueKind.Object
        && Text(final, "status") == "success"
        && Flag(final, "access_granted") == true
        && final.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object
        && Flag(result, "verified") == true
        && Text(final, "student_id") == studentId
        && Text(final, "exam_id") == examId;

    // Pre-exam attempts used, from the final result: all of the session's, also those before a proctor reset.
    public static int? Attempts(JsonElement final) =>
        final.ValueKind == JsonValueKind.Object && final.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object
            && result.TryGetProperty("attempts", out var a) && a.ValueKind == JsonValueKind.Number && a.TryGetInt32(out var n)
                ? n
                : null;

    public static decimal? IdentityDistance(JsonElement final) =>
        final.ValueKind == JsonValueKind.Object && final.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object
            && result.TryGetProperty("identity_distance", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetDecimal(out var v)
                ? Math.Round(v, 4)
                : null;

    // How a finished pre-exam counts, with every attempt used so far. A pass counts only within the limit. Without one it
    // is blocked when every attempt was used (a new verification then needs a staff reset), otherwise failed (the student
    // may try again with a new session).
    public static AiSessionStatus PreExamOutcome(bool passed, int used, int limit) =>
        passed && used <= limit ? AiSessionStatus.Passed : used >= limit ? AiSessionStatus.Blocked : AiSessionStatus.Failed;

    // A stored final result with status "setup_error": the check could not run (for example, no usable face in the
    // registered photo), so trying again does not help until the photo or the AI service is fixed.
    public static bool IsSetupError(string? finalJson)
    {
        if (finalJson is null)
            return false;
        using var document = JsonDocument.Parse(finalJson);
        return Text(document.RootElement, "status") == "setup_error";
    }

    // Of these, only a problem of the registered photo itself (no face, or not exactly one): the student may then upload
    // another card photo. A missing file or a model that did not load is not the photo's fault. The text is the AI
    // service's (examora/identity.py); if it ever changes, an administrator replaces the photo as before.
    public static bool IsReferenceUnusable(string? finalJson)
    {
        if (!IsSetupError(finalJson))
            return false;
        using var document = JsonDocument.Parse(finalJson!);
        return document.RootElement.TryGetProperty("result", out var result) && Text(result, "reason") is { } reason
            && (reason.Contains("registered photo must contain exactly one face", StringComparison.Ordinal)
                || reason.Contains("registered photo unusable", StringComparison.Ordinal));
    }

    // The monitoring final result: terminated by the AI service (more than one face for 10 s) or stopped.
    public static AiSessionStatus MonitoringStatus(JsonElement final) =>
        Flag(final, "terminated") == true || Text(final, "status") == "terminated" ? AiSessionStatus.Terminated : AiSessionStatus.Stopped;

    // The AI service's violation_type → the event catalog. Unknown types are kept as OtherAiWarning.
    public static ProctoringEventType EventTypeFor(string? violationType) => violationType switch
    {
        "phone_detection" => ProctoringEventType.PhoneDetected,
        "multiple_faces" or "exam_terminated" => ProctoringEventType.MultipleFacesDetected,
        "eye_tracking" => ProctoringEventType.LookingAway,
        "face_mismatch" => ProctoringEventType.IdentityMismatch,
        "face_validation_failed" => ProctoringEventType.SpoofSuspected,
        "face_missing" => ProctoringEventType.NoFaceDetected,
        _ => ProctoringEventType.OtherAiWarning,
    };

    // The next copy attempt of one evidence file, or null to give up (Failed). A screenshot is copied at once; a video
    // that is not written yet (409 video_not_ready) is retried every VideoRetrySeconds up to VideoMaxWaitSeconds.
    public static DateTimeOffset? NextEvidenceAttempt(AiEvidenceKind kind, AiEvidenceOutcome outcome, DateTimeOffset queuedAt,
        DateTimeOffset now, AiProctoringOptions options)
    {
        if (kind != AiEvidenceKind.Video || outcome != AiEvidenceOutcome.NotReady)
            return null;
        var next = now.AddSeconds(options.VideoRetrySeconds);
        return next - queuedAt <= TimeSpan.FromSeconds(options.VideoMaxWaitSeconds) ? next : null;
    }

    // Reading JSON fields without trusting their type.
    public static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static bool? Flag(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null }
            : null;

    public static int? Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var n)
                ? n
                : null;

    public static decimal? Decimal(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetDecimal(out var n)
                ? n
                : null;
}
