using System.Text;
using System.Text.Json;
using ExamProctoring.Application.AiProctoring;
using ExamProctoring.Domain.Proctoring;

namespace ExamProctoring.UnitTests.AiProctoring;

// The rules of the Examora AI integration that need no database: ids, the webhook signature, reading results, the
// evidence retries and the settings check.
public sealed class AiRulesTests
{
    private const string Secret = "webhook-secret-for-tests";
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("""{"event":"violation","delivery_id":"d1","data":{}}""");

    private static readonly Guid Student = Guid.Parse("0b8a4c1e-6d2f-4a57-9c3b-1d2e3f4a5b6c");
    private static readonly Guid Exam = Guid.Parse("a1b2c3d4-e5f6-4789-8abc-def012345678");

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Signature_KnownVector_MatchesTheAiServicesHmac()
    {
        // python3 -c "import hmac,hashlib;print(hmac.new(b'key',b'The quick brown fox jumps over the lazy dog',hashlib.sha256).hexdigest())"
        Assert.Equal("sha256=f7bc83f430538424b13298e6aa6fb143ef4d59a14946175997479dbc2d1a3cd8",
            AiWebhookSignature.Compute("The quick brown fox jumps over the lazy dog"u8, "key"));
    }

    [Fact]
    public void Signature_ValidOnlyForTheExactBytesAndSecret()
    {
        var header = AiWebhookSignature.Compute(Body, Secret);
        Assert.True(AiWebhookSignature.IsValid(Body, header, Secret));
        Assert.False(AiWebhookSignature.IsValid(Body, header, Secret + "x"));
        Assert.False(AiWebhookSignature.IsValid([.. Body, (byte)' '], header, Secret));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sha256=")]
    [InlineData("sha256=zz")]
    [InlineData("sha1=0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000")]
    public void Signature_MissingOrMalformed_IsInvalid(string? header)
    {
        Assert.False(AiWebhookSignature.IsValid(Body, header, Secret));
        Assert.False(AiWebhookSignature.IsValid(Body, header, null));
        Assert.False(AiWebhookSignature.IsValid(Body, header, string.Empty));
    }

    [Fact]
    public void Ids_MatchTheAiServicesPattern_AndSessionIdsAreNeverReused()
    {
        Assert.Equal("0b8a4c1e6d2f4a579c3b1d2e3f4a5b6c", AiIds.For(Student));
        var ids = Enumerable.Range(0, 200).Select(_ => AiIds.NewSessionId(AiSessionKind.Monitoring)).ToList();
        Assert.Equal(200, ids.Distinct().Count());
        Assert.All(ids, id => Assert.True(AiIds.IsValid(id)));
        Assert.StartsWith("pre-", AiIds.NewSessionId(AiSessionKind.PreExam));
        Assert.False(AiIds.IsValid("../etc"));
        Assert.False(AiIds.IsValid("a b"));
        Assert.False(AiIds.IsValid("abc\n"));
        Assert.False(AiIds.IsValid(new string('a', 65)));
        Assert.False(AiIds.IsValid(null));
    }

    private static string Final(string status = "success", string granted = "true", string verified = "true",
        string? student = null, string? exam = null, int attempts = 1) => $$"""
        {"program":"pre_exam","status":"{{status}}","access_granted":{{granted}},"done":true,
         "result":{"verified":{{verified}},"attempts":{{attempts}},"identity_distance":0.312345678},
         "session_id":"pre-1","student_id":"{{student ?? AiIds.For(Student)}}","exam_id":"{{exam ?? AiIds.For(Exam)}}"}
        """;

    [Fact]
    public void PreExam_Passes_OnlyWhenEveryPartOfTheFinalResultSaysSo()
    {
        bool Passed(string json) => AiResults.IsPassedPreExam(Json(json), AiIds.For(Student), AiIds.For(Exam));
        Assert.True(Passed(Final()));
        Assert.False(Passed(Final(status: "failed")));
        Assert.False(Passed(Final(granted: "false")));
        Assert.False(Passed(Final(verified: "false")));
        // Another student's or exam's result, a string instead of a boolean, or a missing part is never a pass.
        Assert.False(Passed(Final(student: AiIds.For(Guid.NewGuid()))));
        Assert.False(Passed(Final(exam: AiIds.For(Guid.NewGuid()))));
        Assert.False(Passed(Final(granted: "\"true\"")));
        Assert.False(Passed("""{"status":"success","access_granted":true}"""));
        Assert.False(Passed("[]"));
        Assert.False(Passed("null"));
        Assert.Equal(0.3123m, AiResults.IdentityDistance(Json(Final())));
    }

    [Theory]
    [InlineData(false, 0, 3, AiSessionStatus.Failed)]
    [InlineData(false, 2, 3, AiSessionStatus.Failed)]
    [InlineData(false, 3, 3, AiSessionStatus.Blocked)]
    [InlineData(false, 1, 1, AiSessionStatus.Blocked)]
    [InlineData(false, 4, 5, AiSessionStatus.Failed)]
    [InlineData(false, 6, 5, AiSessionStatus.Blocked)]
    // The last allowed attempt may pass; one over the limit does not count.
    [InlineData(true, 1, 1, AiSessionStatus.Passed)]
    [InlineData(true, 5, 5, AiSessionStatus.Passed)]
    [InlineData(true, 3, 2, AiSessionStatus.Blocked)]
    public void PreExamOutcome_FollowsTheAttemptLimit(bool passed, int used, int limit, AiSessionStatus expected) =>
        Assert.Equal(expected, AiResults.PreExamOutcome(passed, used, limit));

    [Theory]
    [InlineData("phone_detection", ProctoringEventType.PhoneDetected)]
    [InlineData("multiple_faces", ProctoringEventType.MultipleFacesDetected)]
    [InlineData("exam_terminated", ProctoringEventType.MultipleFacesDetected)]
    [InlineData("eye_tracking", ProctoringEventType.LookingAway)]
    [InlineData("face_mismatch", ProctoringEventType.IdentityMismatch)]
    [InlineData("face_validation_failed", ProctoringEventType.SpoofSuspected)]
    [InlineData("face_missing", ProctoringEventType.NoFaceDetected)]
    [InlineData("a_new_type", ProctoringEventType.OtherAiWarning)]
    [InlineData(null, ProctoringEventType.OtherAiWarning)]
    public void ViolationTypes_MapToTheEventCatalog(string? type, ProctoringEventType expected) =>
        Assert.Equal(expected, AiResults.EventTypeFor(type));

    [Theory]
    [InlineData("""{"status":"stopped","terminated":false}""", AiSessionStatus.Stopped)]
    [InlineData("""{"status":"terminated","terminated":true}""", AiSessionStatus.Terminated)]
    [InlineData("""{"status":"stopped"}""", AiSessionStatus.Stopped)]
    public void MonitoringResult_IsStoppedOrTerminated(string json, AiSessionStatus expected) =>
        Assert.Equal(expected, AiResults.MonitoringStatus(Json(json)));

    [Fact]
    public void VideoNotReady_IsRetriedForAboutTwoMinutes_ThenGivenUp()
    {
        var options = new AiProctoringOptions { VideoRetrySeconds = 5, VideoMaxWaitSeconds = 120 };
        var queued = new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);
        var now = queued.AddSeconds(5);
        var tries = 1;
        while (AiResults.NextEvidenceAttempt(AiEvidenceKind.Video, AiEvidenceOutcome.NotReady, queued, now, options) is { } next)
        {
            Assert.Equal(now.AddSeconds(5), next);
            now = next;
            tries++;
        }
        Assert.Equal(24, tries);
        Assert.Equal(queued.AddSeconds(120), now);

        // Only a video that is not written yet is retried this way.
        Assert.Null(AiResults.NextEvidenceAttempt(AiEvidenceKind.Screenshot, AiEvidenceOutcome.NotReady, queued, queued, options));
        Assert.Null(AiResults.NextEvidenceAttempt(AiEvidenceKind.Video, AiEvidenceOutcome.NotFound, queued, queued, options));
    }

    [Fact]
    public void SetupError_IsReadFromTheStoredResult()
    {
        Assert.True(AiResults.IsSetupError(Final("setup_error", "false", "false")));
        Assert.False(AiResults.IsSetupError(Final()));
        Assert.False(AiResults.IsSetupError(null));

        // Only a problem of the photo itself lets the student upload another one.
        string Setup(string reason) => $$$"""{"status":"setup_error","access_granted":false,"result":{"verified":false,"reason":"{{{reason}}}"}}""";
        Assert.True(AiResults.IsReferenceUnusable(Setup("setup error: registered photo must contain exactly one face (found 2)")));
        Assert.True(AiResults.IsReferenceUnusable(Setup("setup error: registered photo unusable: no face")));
        Assert.False(AiResults.IsReferenceUnusable(Setup("setup error: registered photo not found: reference.jpg")));
        Assert.False(AiResults.IsReferenceUnusable(Setup("setup error: ArcFace could not be loaded")));
        Assert.False(AiResults.IsReferenceUnusable(Final("failed", "false", "false")));
        Assert.False(AiResults.IsReferenceUnusable(null));
    }

    [Fact]
    public void Options_AreCheckedStrictlyOutsideDevelopment()
    {
        AiProctoringOptions Options(string url, string ws, string key = "0123456789abcdef01234567", string secret = "0123456789abcdef01234567") => new()
        {
            Enabled = true,
            Instances = [new AiInstanceOptions { Url = url, WsUrl = ws }],
            ApiKey = key,
            WebhookSecret = secret,
        };

        Assert.Empty(new AiProctoringOptions().Problems(development: false));
        Assert.False(new AiProctoringOptions { Enabled = true }.IsEnabled);
        Assert.NotEmpty(new AiProctoringOptions { Enabled = true }.Problems(development: true));

        Assert.Empty(Options("https://ai1.example", "wss://ai1.example").Problems(development: false));
        Assert.NotEmpty(Options("http://ai1.example", "wss://ai1.example").Problems(development: false));
        Assert.NotEmpty(Options("https://ai1.example", "ws://ai1.example").Problems(development: false));
        Assert.NotEmpty(Options("https://user:pw@ai1.example", "wss://ai1.example").Problems(development: false));
        Assert.NotEmpty(Options("https://ai1.example/path", "wss://ai1.example").Problems(development: false));
        Assert.NotEmpty(Options("https://ai1.example", "wss://ai1.example", key: "dev-key").Problems(development: false));
        // The AI team's local set-up: EXAMORA_DEV_MODE=1, http://127.0.0.1:8000, "dev-key".
        Assert.Empty(Options("http://127.0.0.1:8000", "ws://127.0.0.1:8000", "dev-key", "dev-secret").Problems(development: true));
    }

    [Fact]
    public void Secrets_AreNeverPrinted()
    {
        Assert.DoesNotContain("tok-123", new AiConnectionResponse("wss://a", "/ws/pre-exam/x", "tok-123").ToString());
        Assert.DoesNotContain("tok-123", new AiCreatedSession("x", "pre_exam", "/ws/pre-exam/x", "tok-123", 900).ToString());
    }
}
