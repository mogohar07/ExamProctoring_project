using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// Sprint 2 face registration: nothing works while face verification is disabled; a photo is stored (encrypted) only after
// the AI service accepted it; a student registers once; an admin can view, replace and remove it. Uses FakeFaceService.
[Collection(ApiCollection.Name)]
public sealed class FaceRegistrationTests(ApiFactory factory)
{
    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WhenDisabled_NothingIsRegistered_AndExamsCannotRequireTheCheck()
    {
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var token = (await _api.LoginAsync(student)).AccessToken;

        var status = (await JsonAsync(await Client(token).GetAsync("/api/me/face", Ct))).RootElement;
        Assert.False(status.GetProperty("registered").GetBoolean());
        Assert.False(status.GetProperty("serviceEnabled").GetBoolean());
        using (await AssertProblemAsync(await PostPhotoAsync(token, "/api/me/face", TestImages.Face()), HttpStatusCode.ServiceUnavailable, ErrorCodes.AiNotConfigured)) { }
        Assert.False(await HasRegistrationAsync(student.Id));

        var instructor = (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Instructor))).AccessToken;
        var created = await Client(instructor).PostAsync("/api/exams", Json(new
        {
            title = "Needs a face check", startsAt = DateTimeOffset.UtcNow.AddDays(2).ToString("yyyy-MM-ddTHH:mm:00Z"), durationMinutes = 60,
            settings = new { requireIdentityVerification = true },
        }), Ct);
        using var problem = await AssertProblemAsync(created, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("requireIdentityVerification", out _));
    }

    [Fact]
    public async Task Student_RegistersOnce_OnlyAnAcceptedPhotoIsStored_Encrypted()
    {
        using var on = FacesOn();
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var token = (await _api.LoginAsync(student)).AccessToken;

        // Refused by the service: nothing stored, the problems are listed.
        using (var refused = await AssertProblemAsync(await PostPhotoAsync(token, "/api/me/face", TestImages.Face("NOFACE")), (HttpStatusCode)422, ErrorCodes.FaceNotAccepted))
            Assert.Equal("no_face", refused.RootElement.GetProperty("errors").GetProperty("photo")[0].GetString());
        using (await AssertProblemAsync(await PostPhotoAsync(token, "/api/me/face", TestImages.Face("SPOOF")), (HttpStatusCode)422, ErrorCodes.FaceNotAccepted)) { }
        // Service down: not stored, never accepted.
        using (await AssertProblemAsync(await PostPhotoAsync(token, "/api/me/face", TestImages.Face("DOWN")), HttpStatusCode.ServiceUnavailable, ErrorCodes.AiServiceUnavailable)) { }
        // Not a JPG/PNG (WebP is not accepted by the AI service), too large, missing.
        using (await AssertProblemAsync(await PostPhotoAsync(token, "/api/me/face", TestImages.WebP()), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
        using (await AssertProblemAsync(await PostPhotoAsync(token, "/api/me/face", "%PDF-1.7 not an image"u8.ToArray()), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await PostPhotoAsync(token, "/api/me/face", TestImages.Jpeg(2 * 1024 * 1024))).StatusCode);
        using (await AssertProblemAsync(await Client(token).PostAsync("/api/me/face", new MultipartFormDataContent(), Ct), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }
        Assert.False(await HasRegistrationAsync(student.Id));

        var photo = TestImages.Face();
        var created = await PostPhotoAsync(token, "/api/me/face", photo);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = (await JsonAsync(created)).RootElement;
        Assert.True(body.GetProperty("registered").GetBoolean());
        Assert.False(body.TryGetProperty("qualityScore", out var score) && score.ValueKind != JsonValueKind.Null);

        // Stored encrypted, with the scores the service reported.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.FaceRegistrations.SingleAsync(f => f.UserId == student.Id, Ct);
            Assert.Equal("image/jpeg", row.ContentType);
            Assert.Equal(student.Id, row.RegisteredById);
            Assert.Equal(0.91m, row.QualityScore);
            var file = Directory.GetFiles(Path.Combine(ApiFactory.PrivateStorageRoot, "documents"), row.StorageKey + ".bin", SearchOption.AllDirectories).Single();
            var stored = await File.ReadAllBytesAsync(file, Ct);
            Assert.NotEqual(photo, stored);
            Assert.True(stored.AsSpan().IndexOf(photo.AsSpan(4, 20)) < 0);
            Assert.Contains(await db.AuditLog.Where(a => a.TargetId == student.Id.ToString()).Select(a => a.Action).ToListAsync(Ct), a => a == AuditActions.RegisterFace);
        }

        // Once only: changing it is an admin action.
        using (await AssertProblemAsync(await PostPhotoAsync(token, "/api/me/face", TestImages.Face()), HttpStatusCode.Conflict, ErrorCodes.FaceAlreadyRegistered)) { }
        var status = (await JsonAsync(await Client(token).GetAsync("/api/me/face", Ct))).RootElement;
        Assert.True(status.GetProperty("registered").GetBoolean());
        Assert.True(status.GetProperty("serviceEnabled").GetBoolean());

        // Students only.
        var instructor = (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Instructor))).AccessToken;
        Assert.Equal(HttpStatusCode.Forbidden, (await PostPhotoAsync(instructor, "/api/me/face", TestImages.Face())).StatusCode);
    }

    [Fact]
    public async Task Admin_ViewsReplacesAndRemovesAStudentsFace_Audited()
    {
        using var on = FacesOn();
        var student = await _api.CreateUserAsync(RoleNames.Student);
        var studentToken = (await _api.LoginAsync(student)).AccessToken;
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var path = $"/api/admin/accounts/{student.Id}/face";

        Assert.False((await JsonAsync(await Client(admin).GetAsync(path, Ct))).RootElement.GetProperty("registered").GetBoolean());
        using (await AssertProblemAsync(await Client(admin).GetAsync($"{path}/image", Ct), HttpStatusCode.NotFound, ErrorCodes.FaceNotFound)) { }

        var own = TestImages.Face();
        Assert.Equal(HttpStatusCode.Created, (await PostPhotoAsync(studentToken, "/api/me/face", own)).StatusCode);
        var details = (await JsonAsync(await Client(admin).GetAsync(path, Ct))).RootElement;
        Assert.True(details.GetProperty("registeredBySelf").GetBoolean());
        Assert.Equal(0.97m, details.GetProperty("livenessScore").GetDecimal());

        var image = await Client(admin).GetAsync($"{path}/image", Ct);
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("image/jpeg", image.Content.Headers.ContentType?.MediaType);
        Assert.Equal(own, await image.Content.ReadAsByteArrayAsync(Ct));

        // Replace: checked by the service like the student's own photo; the old file is removed.
        using (await AssertProblemAsync(await PostPhotoAsync(admin, path, TestImages.Face("TWOFACES")), (HttpStatusCode)422, ErrorCodes.FaceNotAccepted)) { }
        var oldKey = await StorageKeyAsync(student.Id);
        var replacement = TestImages.Face();
        var replaced = await PostPhotoAsync(admin, path, replacement);
        Assert.Equal(HttpStatusCode.Created, replaced.StatusCode);
        Assert.False((await JsonAsync(replaced)).RootElement.GetProperty("registeredBySelf").GetBoolean());
        Assert.Equal(replacement, await (await Client(admin).GetAsync($"{path}/image", Ct)).Content.ReadAsByteArrayAsync(Ct));
        Assert.Empty(Directory.GetFiles(Path.Combine(ApiFactory.PrivateStorageRoot, "documents"), oldKey + ".bin", SearchOption.AllDirectories));

        // Remove: the student can register again.
        var newKey = await StorageKeyAsync(student.Id);
        Assert.Equal(HttpStatusCode.NoContent, (await Client(admin).DeleteAsync(path, Ct)).StatusCode);
        Assert.False(await HasRegistrationAsync(student.Id));
        Assert.Empty(Directory.GetFiles(Path.Combine(ApiFactory.PrivateStorageRoot, "documents"), newKey + ".bin", SearchOption.AllDirectories));
        using (await AssertProblemAsync(await Client(admin).DeleteAsync(path, Ct), HttpStatusCode.NotFound, ErrorCodes.FaceNotFound)) { }
        Assert.Equal(HttpStatusCode.Created, (await PostPhotoAsync(studentToken, "/api/me/face", TestImages.Face())).StatusCode);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var actions = await db.AuditLog.Where(a => a.TargetId == student.Id.ToString()).Select(a => a.Action).ToListAsync(Ct);
            Assert.Equal(3, actions.Count(a => a == AuditActions.RegisterFace));
            Assert.Equal(2, actions.Count(a => a == AuditActions.ViewFaceImage));
            Assert.Single(actions, a => a == AuditActions.DeleteFace);
        }

        // Students only; other roles and unknown ids are not found. Admin endpoints are admin-only.
        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
        using (await AssertProblemAsync(await Client(admin).GetAsync($"/api/admin/accounts/{instructor.Id}/face", Ct), HttpStatusCode.NotFound, ErrorCodes.AccountNotFound)) { }
        using (await AssertProblemAsync(await PostPhotoAsync(admin, $"/api/admin/accounts/{Guid.NewGuid()}/face", TestImages.Face()), HttpStatusCode.NotFound, ErrorCodes.AccountNotFound)) { }
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(studentToken).GetAsync(path, Ct)).StatusCode);
    }

    private IDisposable FacesOn()
    {
        factory.Faces.Enabled = true;
        return new Off(factory.Faces);
    }

    private sealed class Off(FakeFaceService faces) : IDisposable
    {
        public void Dispose() => faces.Enabled = false;
    }

    private async Task<bool> HasRegistrationAsync(Guid userId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().FaceRegistrations.AnyAsync(f => f.UserId == userId, Ct);
    }

    private async Task<string> StorageKeyAsync(Guid userId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().FaceRegistrations
            .Where(f => f.UserId == userId).Select(f => f.StorageKey).SingleAsync(Ct);
    }

    private Task<HttpResponseMessage> PostPhotoAsync(string token, string path, byte[] photo)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(photo);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "photo", "face.jpg");
        return Client(token).PostAsync(path, form, Ct);
    }

    private HttpClient Client(string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static StringContent Json(object body) =>
        new(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json");

    private static async Task<JsonDocument> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
}
