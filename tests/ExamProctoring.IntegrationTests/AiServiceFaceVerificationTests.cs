using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExamProctoring.Application.Identity;
using ExamProctoring.Infrastructure.Ai;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ExamProctoring.IntegrationTests;

// The HTTP client of the AI team's face service against docs/AI_SERVICE_CONTRACT.md §1, §3, §4, with a stub handler (no
// network): what is sent, and that any answer outside the contract (or a failure) is never read as a pass.
public sealed class AiServiceFaceVerificationTests
{
    private const string Key = "test-key-not-a-secret";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly FaceImage Photo = new("image/jpeg", [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9]);
    private static readonly FaceImage Reference = new("image/png", [0x89, 0x50, 0x4E, 0x47, 9, 9]);

    [Fact]
    public async Task Analyze_SendsTheContractRequest_AndReadsAnAcceptedFace()
    {
        var stub = new Stub(body => Ok(body, """{"faceCount":1,"face":{"box":{"x":1,"y":2,"width":3,"height":4},"qualityScore":0.91},"liveness":{"isLive":true,"score":0.97,"threshold":0.80,"model":"MiniFASNet"},"accepted":true,"problems":[]}"""));
        var result = await Client(stub).AnalyzeAsync(Photo, Ct);

        Assert.True(result.Accepted);
        Assert.Equal(1, result.FaceCount);
        Assert.Equal(0.91m, result.QualityScore);
        Assert.Equal(0.97m, result.LivenessScore);
        Assert.Equal("MiniFASNet", result.Model);

        var request = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://ai.test/v1/faces/analyze", request.Uri);
        Assert.Equal($"Bearer {Key}", request.Authorization);
        var json = JsonNode.Parse(request.Body)!;
        Assert.True(Guid.TryParse(json["requestId"]!.GetValue<string>(), out _));
        Assert.Equal("image/jpeg", json["image"]!["contentType"]!.GetValue<string>());
        Assert.Equal(Convert.ToBase64String(Photo.Content), json["image"]!["data"]!.GetValue<string>());
        Assert.Equal(["face", "quality", "liveness"], json["checks"]!.AsArray().Select(c => c!.GetValue<string>()));
    }

    [Fact]
    public async Task Analyze_RefusedPhoto_IsANormalOutcome()
    {
        var stub = new Stub(body => Ok(body, """{"faceCount":0,"face":null,"liveness":null,"accepted":false,"problems":["no_face"]}"""));
        var result = await Client(stub).AnalyzeAsync(Photo, Ct);
        Assert.False(result.Accepted);
        Assert.Equal(["no_face"], result.Problems);
    }

    [Fact]
    public async Task Verify_SendsReferenceAndProbe_AndReadsTheScoresAndThresholds()
    {
        var stub = new Stub(body => Ok(body, """{"faceCount":1,"match":{"isMatch":true,"metric":"cosine","distance":0.41,"threshold":0.68,"model":"ArcFace"},"liveness":{"isLive":true,"score":0.95,"threshold":0.80,"model":"MiniFASNet"},"verified":true,"problems":[]}"""));
        var result = await Client(stub).VerifyAsync(Reference, Photo, Ct);

        Assert.True(result.Verified);
        Assert.Equal(0.41m, result.MatchDistance);
        Assert.Equal(0.68m, result.MatchThreshold);
        Assert.Equal("ArcFace", result.MatchModel);
        Assert.Equal(0.95m, result.LivenessScore);
        Assert.Equal(0.80m, result.LivenessThreshold);

        var request = Assert.Single(stub.Requests);
        Assert.Equal("https://ai.test/v1/faces/verify", request.Uri);
        var json = JsonNode.Parse(request.Body)!;
        Assert.Equal(Convert.ToBase64String(Reference.Content), json["reference"]!["data"]!.GetValue<string>());
        Assert.Equal("image/png", json["reference"]!["contentType"]!.GetValue<string>());
        Assert.Equal(Convert.ToBase64String(Photo.Content), json["probe"]!["data"]!.GetValue<string>());
        Assert.Equal(["match", "liveness"], json["checks"]!.AsArray().Select(c => c!.GetValue<string>()));
    }

    [Fact]
    public async Task Verify_Mismatch_IsANormalOutcome()
    {
        var stub = new Stub(body => Ok(body, """{"faceCount":1,"match":{"isMatch":false,"metric":"cosine","distance":0.93,"threshold":0.68,"model":"ArcFace"},"liveness":{"isLive":true,"score":0.95,"threshold":0.80},"verified":false,"problems":["face_mismatch"]}"""));
        var result = await Client(stub).VerifyAsync(Reference, Photo, Ct);
        Assert.False(result.Verified);
        Assert.Equal(["face_mismatch"], result.Problems);
        Assert.Equal(0.93m, result.MatchDistance);
    }

    // Each answer is outside the contract or contradicts itself; none may be read as a pass.
    [Theory]
    [InlineData("""{"faceCount":1,"match":{"isMatch":true,"distance":0.41,"threshold":0.68},"liveness":{"isLive":false,"score":0.2,"threshold":0.8},"verified":true,"problems":[]}""")]
    [InlineData("""{"faceCount":2,"match":{"isMatch":true,"distance":0.41,"threshold":0.68},"liveness":{"isLive":true,"score":0.9,"threshold":0.8},"verified":true,"problems":[]}""")]
    [InlineData("""{"faceCount":1,"match":{"isMatch":true,"distance":0.95,"threshold":0.68},"liveness":{"isLive":true,"score":0.9,"threshold":0.8},"verified":true,"problems":[]}""")]
    [InlineData("""{"faceCount":1,"match":{"isMatch":true,"distance":0.41,"threshold":0.68},"liveness":{"isLive":true,"score":0.5,"threshold":0.8},"verified":true,"problems":[]}""")]
    [InlineData("""{"faceCount":1,"match":null,"liveness":{"isLive":true,"score":0.9,"threshold":0.8},"verified":true,"problems":[]}""")]
    [InlineData("""{"faceCount":1,"match":{"isMatch":true,"distance":0.41,"threshold":0.68},"liveness":{"isLive":true,"score":0.9,"threshold":0.8},"verified":true,"problems":["spoof_suspected"]}""")]
    [InlineData("""{"faceCount":1,"match":{"isMatch":true,"distance":"0.41","threshold":0.68},"liveness":{"isLive":true,"score":0.9,"threshold":0.8},"verified":true,"problems":[]}""")]
    [InlineData("""{"faceCount":1,"match":{"isMatch":true,"distance":0.41,"threshold":0.68},"liveness":{"isLive":true,"score":1.5,"threshold":0.8},"verified":true,"problems":[]}""")]
    [InlineData("""{"faceCount":1,"verified":true}""")]
    [InlineData("""{"faceCount":1,"match":null,"liveness":null,"verified":false,"problems":["Not A Code"]}""")]
    [InlineData("""{"faceCount":1,"match":null,"liveness":null,"problems":[]}""")]
    [InlineData("""not json""")]
    public async Task Verify_AnAnswerOutsideTheContract_IsUnavailable_NeverAPass(string answer)
    {
        var stub = new Stub(body => answer.StartsWith('{') ? Ok(body, answer) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer) });
        await Assert.ThrowsAsync<FaceServiceUnavailableException>(() => Client(stub).VerifyAsync(Reference, Photo, Ct));
    }

    [Fact]
    public async Task Verify_AnotherRequestId_IsUnavailable()
    {
        var stub = new Stub(_ => Json("""{"requestId":"00000000-0000-0000-0000-000000000001","faceCount":1,"match":{"isMatch":true,"distance":0.41,"threshold":0.68},"liveness":{"isLive":true,"score":0.9,"threshold":0.8},"verified":true,"problems":[]}"""));
        await Assert.ThrowsAsync<FaceServiceUnavailableException>(() => Client(stub).VerifyAsync(Reference, Photo, Ct));
    }

    [Fact]
    public async Task Analyze_AcceptedWithoutLiveness_IsUnavailable()
    {
        var stub = new Stub(body => Ok(body, """{"faceCount":1,"face":{"qualityScore":0.9},"liveness":null,"accepted":true,"problems":[]}"""));
        await Assert.ThrowsAsync<FaceServiceUnavailableException>(() => Client(stub).AnalyzeAsync(Photo, Ct));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task ErrorStatus_IsUnavailable(HttpStatusCode status)
    {
        var stub = new Stub(_ => new HttpResponseMessage(status) { Content = new StringContent("""{"code":"invalid_image","message":"x"}""", Encoding.UTF8, "application/json") });
        await Assert.ThrowsAsync<FaceServiceUnavailableException>(() => Client(stub).VerifyAsync(Reference, Photo, Ct));
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task Timeout_AndConnectionFailure_AreUnavailable()
    {
        var slow = new Stub(_ => throw new TaskCanceledException("timed out"));
        await Assert.ThrowsAsync<FaceServiceUnavailableException>(() => Client(slow).AnalyzeAsync(Photo, Ct));
        var down = new Stub(_ => throw new HttpRequestException("connection refused"));
        await Assert.ThrowsAsync<FaceServiceUnavailableException>(() => Client(down).VerifyAsync(Reference, Photo, Ct));
    }

    [Fact]
    public async Task DisabledProvider_NeverAnalysesOrVerifies()
    {
        var disabled = new DisabledFaceVerificationService();
        Assert.False(disabled.IsEnabled);
        await Assert.ThrowsAsync<FaceServiceUnavailableException>(() => disabled.AnalyzeAsync(Photo, Ct));
        await Assert.ThrowsAsync<FaceServiceUnavailableException>(() => disabled.VerifyAsync(Reference, Photo, Ct));
    }

    [Fact]
    public void ProviderValidation_NeedsAnAddressAndKey()
    {
        static IReadOnlyList<string> Problems(string url, string? key) =>
            new FaceVerificationProviderValidator(Options.Create(new AiServiceOptions { BaseUrl = url, ApiKey = key }))
                .Validate(null, new FaceVerificationOptions { Provider = FaceVerificationProvider.AiService }).Failures?.ToList() ?? [];

        Assert.Empty(Problems("https://ai.test/", "k"));
        Assert.Equal(2, Problems("", null).Count);
        Assert.Single(Problems("ftp://ai.test/", "k"));
        Assert.Empty(new FaceVerificationProviderValidator(Options.Create(new AiServiceOptions()))
            .Validate(null, new FaceVerificationOptions()).Failures ?? []);
    }

    private static AiServiceFaceVerification Client(Stub stub) =>
        new(new HttpClient(stub) { BaseAddress = new Uri("https://ai.test/") },
            Options.Create(new AiServiceOptions { BaseUrl = "https://ai.test/", ApiKey = Key }),
            NullLogger<AiServiceFaceVerification>.Instance);

    // Answers with the given JSON plus the requestId of the request (as the service must).
    private static HttpResponseMessage Ok(string requestBody, string answer)
    {
        var node = JsonNode.Parse(answer)!.AsObject();
        node["requestId"] = JsonNode.Parse(requestBody)!["requestId"]!.GetValue<string>();
        return Json(node.ToJsonString());
    }

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed record SentRequest(HttpMethod Method, string Uri, string? Authorization, string Body);

    private sealed class Stub(Func<string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<SentRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new SentRequest(request.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), body));
            return answer(body);
        }
    }
}
