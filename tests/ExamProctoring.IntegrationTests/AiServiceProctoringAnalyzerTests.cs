using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ExamProctoring.Application.Identity;
using ExamProctoring.Application.Proctoring;
using ExamProctoring.Infrastructure.Ai;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ExamProctoring.IntegrationTests;

// The HTTP client of the AI service's exam monitoring endpoint (contract §4b), with a stub handler (no network): what is
// sent, and that an answer outside the contract (or a failure) is never read as a finding.
public sealed class AiServiceProctoringAnalyzerTests
{
    private const string Key = "test-key-not-a-secret";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly FaceImage Frame = new("image/jpeg", [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9]);

    [Fact]
    public async Task SendsTheFrameAndBaseline_AndReadsTheFindings()
    {
        var stub = new Stub(body => Ok(body, """{"faceCount":1,"phone":{"detected":true,"confidence":0.71,"threshold":0.4,"model":"YOLO11"},"gaze":{"faceFound":true,"direction":"LEFT","headYaw":0.31,"irisH":0.05,"headPitch":0.6,"eyeV":0.1,"blink":0.02}}"""));
        var result = await Client(stub).AnalyzeFrameAsync(Frame, new GazeBaseline(0.01m, -0.02m, 0.62m, 0.09m), Ct);

        Assert.Equal(1, result.FaceCount);
        Assert.Equal(new PhoneFinding(true, 0.71m), result.Phone);
        Assert.Equal(new GazeFinding(true, "LEFT", 0.31m, 0.05m, 0.6m, 0.1m), result.Gaze);
        var request = Assert.Single(stub.Requests);
        Assert.Equal("https://ai.test/v1/proctoring/frame", request.Uri);
        Assert.Equal($"Bearer {Key}", request.Authorization);
        var json = JsonNode.Parse(request.Body)!;
        Assert.Equal(Convert.ToBase64String(Frame.Content), json["image"]!["data"]!.GetValue<string>());
        Assert.Equal(0.62m, json["gazeBaseline"]!["headPitch"]!.GetValue<decimal>());
    }

    [Fact]
    public async Task WithoutBaseline_NoBaselineIsSent_AndMissingModelsAreNull()
    {
        var stub = new Stub(body => Ok(body, """{"faceCount":0,"phone":null,"gaze":null}"""));
        var result = await Client(stub).AnalyzeFrameAsync(Frame, null, Ct);
        Assert.Equal(new FrameAnalysis(0, null, null), result);
        Assert.Null(JsonNode.Parse(Assert.Single(stub.Requests).Body)!["gazeBaseline"]);
    }

    [Theory]
    [InlineData("""{"phone":null,"gaze":null}""")]
    [InlineData("""{"faceCount":-1}""")]
    [InlineData("""{"faceCount":1,"phone":{"detected":true,"confidence":0.2,"threshold":0.4}}""")]
    [InlineData("""{"faceCount":1,"phone":{"detected":false,"confidence":1.4,"threshold":0.4}}""")]
    [InlineData("""{"faceCount":1,"gaze":{"faceFound":true,"direction":"SIDEWAYS","headYaw":0,"irisH":0,"headPitch":0,"eyeV":0}}""")]
    [InlineData("""{"faceCount":1,"gaze":{"faceFound":true,"headYaw":"0.1","irisH":0,"headPitch":0,"eyeV":0}}""")]
    [InlineData("""not json""")]
    public async Task AnAnswerOutsideTheContract_IsUnavailable(string answer)
    {
        var stub = new Stub(body => answer.StartsWith('{') ? Ok(body, answer) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer) });
        await Assert.ThrowsAsync<FaceServiceUnavailableException>(() => Client(stub).AnalyzeFrameAsync(Frame, null, Ct));
    }

    [Fact]
    public async Task ErrorsTimeoutsAndOtherRequestIds_AreUnavailable()
    {
        await Assert.ThrowsAsync<FaceServiceUnavailableException>(() =>
            Client(new Stub(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized))).AnalyzeFrameAsync(Frame, null, Ct));
        await Assert.ThrowsAsync<FaceServiceUnavailableException>(() =>
            Client(new Stub(_ => throw new TaskCanceledException("timed out"))).AnalyzeFrameAsync(Frame, null, Ct));
        await Assert.ThrowsAsync<FaceServiceUnavailableException>(() =>
            Client(new Stub(_ => Json("""{"requestId":"other","faceCount":1}"""))).AnalyzeFrameAsync(Frame, null, Ct));
        await Assert.ThrowsAsync<FaceServiceUnavailableException>(() =>
            new DisabledProctoringAnalyzer().AnalyzeFrameAsync(Frame, null, Ct));
    }

    private static AiServiceProctoringAnalyzer Client(Stub stub) =>
        new(new HttpClient(stub) { BaseAddress = new Uri("https://ai.test/") },
            Options.Create(new AiServiceOptions { BaseUrl = "https://ai.test/", ApiKey = Key }),
            NullLogger<AiServiceProctoringAnalyzer>.Instance);

    private static HttpResponseMessage Ok(string requestBody, string answer)
    {
        var node = JsonNode.Parse(answer)!.AsObject();
        node["requestId"] = JsonNode.Parse(requestBody)!["requestId"]!.GetValue<string>();
        return Json(node.ToJsonString());
    }

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed record SentRequest(string Uri, string? Authorization, string Body);

    private sealed class Stub(Func<string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<SentRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new SentRequest(request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), body));
            return answer(body);
        }
    }
}
