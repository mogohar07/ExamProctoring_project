using System.Net;
using System.Net.Http.Headers;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;

namespace ExamProctoring.IntegrationTests;

// Sprint 2 pre-exam identity check: an exam that requires it cannot be started without a passed, unexpired check; failed
// checks and service failures never pass; every completed check is stored with its scores. Uses FakeFaceService.
public sealed partial class StudentExamTests
{
    [Fact]
    public async Task ExamRequiringIdentity_CannotStart_UntilALiveMatchingFaceIsVerified()
    {
        factory.Faces.Enabled = true;
        try
        {
            var student = await _api.CreateUserAsync(RoleNames.Student);
            var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
            var exam = NewOpenExam(instructor.Id);
            exam.RequireIdentityVerification = true;
            await SaveAsync(exam, student.Id, [McqQuestion(exam.Id, 1, 1, correct: [true, false])]);
            var token = (await WebLoginAsync(student)).AccessToken;
            var verify = $"/api/exams/{exam.Id}/identity-verification";

            var item = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/student/exams/{exam.Id}", token))).RootElement;
            Assert.True(item.GetProperty("requiresIdentityVerification").GetBoolean());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, item.GetProperty("identityVerifiedUntil").ValueKind);

            // No start without a check; no check without a registered face; website sessions only.
            using (await AssertProblemAsync(await StartAsync(exam.Id, token), HttpStatusCode.Conflict, ErrorCodes.IdentityVerificationRequired)) { }
            using (await AssertProblemAsync(await PhotoAsync(verify, token, TestImages.Face()), HttpStatusCode.Conflict, ErrorCodes.FaceNotRegistered)) { }
            var mobile = (await _api.LoginAsync(student)).AccessToken;
            Assert.Equal(HttpStatusCode.Created, (await PhotoAsync("/api/me/face", mobile, TestImages.Face(), web: false)).StatusCode);
            using (await AssertProblemAsync(await PhotoAsync(verify, mobile, TestImages.Face(), web: false), HttpStatusCode.Forbidden, ErrorCodes.WebClientRequired)) { }

            // Failed checks are normal outcomes (200, verified false) and do not allow the start.
            var spoof = (await JsonAsync(await PhotoAsync(verify, token, TestImages.Face("SPOOF")))).RootElement;
            Assert.False(spoof.GetProperty("verified").GetBoolean());
            Assert.Equal("spoof_suspected", spoof.GetProperty("problems")[0].GetString());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, spoof.GetProperty("expiresAt").ValueKind);
            Assert.False(spoof.TryGetProperty("matchDistance", out _));
            var other = (await JsonAsync(await PhotoAsync(verify, token, TestImages.Face("OTHER")))).RootElement;
            Assert.Equal("face_mismatch", other.GetProperty("problems")[0].GetString());
            using (await AssertProblemAsync(await StartAsync(exam.Id, token), HttpStatusCode.Conflict, ErrorCodes.IdentityVerificationRequired)) { }

            // The service failing is never a pass, and is not stored as a check.
            using (await AssertProblemAsync(await PhotoAsync(verify, token, TestImages.Face("DOWN")), HttpStatusCode.ServiceUnavailable, ErrorCodes.AiServiceUnavailable)) { }
            using (await AssertProblemAsync(await PhotoAsync(verify, token, TestImages.WebP()), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed)) { }

            // A passed check allows the start for 10 minutes.
            factory.Faces.ReferencesReceived.Clear();
            var passed = (await JsonAsync(await PhotoAsync(verify, token, TestImages.Face()))).RootElement;
            Assert.True(passed.GetProperty("verified").GetBoolean());
            Assert.Empty(passed.GetProperty("problems").EnumerateArray());
            var checkedAt = passed.GetProperty("checkedAt").GetDateTimeOffset();
            Assert.Equal(checkedAt.AddMinutes(10), passed.GetProperty("expiresAt").GetDateTimeOffset());

            // The service got the decrypted registered photo as the reference.
            var reference = Assert.Single(factory.Faces.ReferencesReceived);
            var admin = (await _api.AdminLoginAsync()).AccessToken;
            var adminClient = factory.CreateClient();
            adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", admin);
            Assert.Equal(await adminClient.GetByteArrayAsync($"/api/admin/accounts/{student.Id}/face/image", Ct), reference);

            item = (await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/student/exams/{exam.Id}", token))).RootElement;
            Assert.Equal(passed.GetProperty("expiresAt").GetDateTimeOffset(), item.GetProperty("identityVerifiedUntil").GetDateTimeOffset());
            Assert.Equal(HttpStatusCode.OK, (await StartAsync(exam.Id, token)).StatusCode);

            // Every completed check is stored with scores and thresholds; the service failure is not.
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var checks = await db.IdentityVerifications.Where(v => v.ExamId == exam.Id && v.StudentId == student.Id).OrderBy(v => v.CheckedAt).ToListAsync(Ct);
                Assert.Equal(3, checks.Count);
                Assert.Equal([false, false, true], checks.Select(c => c.Verified));
                Assert.Equal("spoof_suspected", checks[0].Problems);
                Assert.Equal(0.31m, checks[0].LivenessScore);
                Assert.Equal(0.8m, checks[0].LivenessThreshold);
                Assert.Equal(0.92m, checks[1].MatchDistance);
                Assert.Equal(0.68m, checks[1].MatchThreshold);
                Assert.Null(checks[0].ExpiresAt);
                Assert.NotNull(checks[2].ExpiresAt);
            }

            // Resuming the started attempt needs no new check.
            Assert.Equal(HttpStatusCode.OK, (await Web(HttpMethod.Post, $"/api/exams/{exam.Id}/attempts", token)).StatusCode);
        }
        finally
        {
            factory.Faces.Enabled = false;
        }
    }

    [Fact]
    public async Task IdentityCheck_Expires_IsLimitedPerHour_AndOnlyForExamsThatRequireIt()
    {
        factory.Faces.Enabled = true;
        try
        {
            var student = await _api.CreateUserAsync(RoleNames.Student);
            var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
            var exam = NewOpenExam(instructor.Id);
            exam.RequireIdentityVerification = true;
            await SaveAsync(exam, student.Id, [McqQuestion(exam.Id, 1, 1, correct: [true, false])]);
            var plain = NewOpenExam(instructor.Id);
            await SaveAsync(plain, student.Id, [McqQuestion(plain.Id, 1, 1, correct: [true, false])]);
            var token = (await WebLoginAsync(student)).AccessToken;
            Assert.Equal(HttpStatusCode.Created, (await PhotoAsync("/api/me/face", token, TestImages.Face())).StatusCode);
            var verify = $"/api/exams/{exam.Id}/identity-verification";

            using (await AssertProblemAsync(await PhotoAsync($"/api/exams/{plain.Id}/identity-verification", token, TestImages.Face()),
                HttpStatusCode.Conflict, ErrorCodes.IdentityVerificationNotRequired)) { }
            using (await AssertProblemAsync(await PhotoAsync($"/api/exams/{Guid.NewGuid()}/identity-verification", token, TestImages.Face()),
                HttpStatusCode.NotFound, ErrorCodes.ExamNotFound)) { }

            // A passed check that has expired does not allow the start.
            Assert.True((await JsonAsync(await PhotoAsync(verify, token, TestImages.Face()))).RootElement.GetProperty("verified").GetBoolean());
            using (factory.Clock.Advance(TimeSpan.FromMinutes(11)))
                using (await AssertProblemAsync(await StartAsync(exam.Id, token), HttpStatusCode.Conflict, ErrorCodes.IdentityVerificationRequired)) { }

            // At most 10 checks per exam per hour (the first one counts).
            for (var i = 0; i < 9; i++)
                Assert.Equal(HttpStatusCode.OK, (await PhotoAsync(verify, token, TestImages.Face("OTHER"))).StatusCode);
            using (await AssertProblemAsync(await PhotoAsync(verify, token, TestImages.Face()), HttpStatusCode.TooManyRequests, ErrorCodes.IdentityVerificationLimit)) { }

            // With the service turned off, no new check can be made (a check already passed stays valid until it expires).
            factory.Faces.Enabled = false;
            using (await AssertProblemAsync(await PhotoAsync(verify, token, TestImages.Face()), HttpStatusCode.ServiceUnavailable, ErrorCodes.AiNotConfigured)) { }
        }
        finally
        {
            factory.Faces.Enabled = false;
        }
    }

    private Task<HttpResponseMessage> PhotoAsync(string path, string token, byte[] photo, bool web = true)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(photo);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "photo", "face.jpg");
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = form };
        if (web)
            request.Headers.Add("Origin", ApiFactory.WebOrigin);
        return client.SendAsync(request, Ct);
    }
}
