using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Academics;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ExamProctoring.Domain.Notifications;
using Microsoft.AspNetCore.Hosting;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;
using static ExamProctoring.IntegrationTests.TestSupport.StudentIdentities;

namespace ExamProctoring.IntegrationTests;

// POST /api/admin/students (Phase 11: Academic ID, National ID, generated email, no password returned; optional identity
// photos and course), account edit, search, session revocation and the audited identity-document reads.
[Collection(ApiCollection.Name)]
public sealed class StudentAccountAdministrationTests(ApiFactory factory)
{
    private const string CollegeNumber = "CS-2024-0042";

    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Phase 11 (U-6, TL-B, K2): the email is generated from the Academic ID, no password is returned, the National ID is the
    // initial password (StudentAccounts:InitialPassword = NationalId in appsettings.json) and only its keyed hash is stored.
    [Fact]
    public async Task CreateStudent_Returns201_WithoutAnyPassword_AndStoresTheDocumentsEncrypted()
    {
        var admin = await _api.AdminLoginAsync();
        var academicId = NewAcademicId();
        var nationalId = NewNationalId();
        var png = TestImages.Png();

        var response = await PostStudentAsync(admin.AccessToken, Form(academicId, nationalId, png, CollegeNumber, TestImages.Jpeg()));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await response.Content.ReadAsStringAsync(Ct);
        using var json = JsonDocument.Parse(body);
        Assert.Equal(["id", "fullName", "email", "role", "academicId", "accountStatus", "initialPassword", "subjectId", "subjectIds"],
            json.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal("Student", json.RootElement.GetProperty("role").GetString());
        Assert.Equal(UniversityEmail(academicId), json.RootElement.GetProperty("email").GetString());
        Assert.Equal(academicId, json.RootElement.GetProperty("academicId").GetString());
        Assert.Equal("Active", json.RootElement.GetProperty("accountStatus").GetString());
        Assert.Equal("national_id", json.RootElement.GetProperty("initialPassword").GetString());
        Assert.DoesNotContain(nationalId, body);
        var id = json.RootElement.GetProperty("id").GetGuid();

        var stored = await _api.FindUserAsync(id);
        Assert.False(stored.MustChangePassword);
        Assert.True(stored.UsesInitialPassword);
        Assert.Equal(ApiFactory.UniversityDomain, stored.InstitutionCode);
        Assert.Equal(64, stored.NationalIdHash!.Length);
        Assert.DoesNotContain(nationalId, stored.NationalIdHash);

        // The account email tells the student to sign in with their National ID; it is queued in the encrypted outbox.
        var sent = Assert.Single(factory.Emails.To(UniversityEmail(academicId)));
        Assert.Equal(EmailKinds.StudentAccountCreated, sent.Kind);
        using (var login = JsonDocument.Parse(await (await _api.PostLoginAsync(UniversityEmail(academicId), nationalId)).Content.ReadAsStringAsync(Ct)))
            Assert.True(login.RootElement.GetProperty("usesInitialPassword").GetBoolean());

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var outbox = await db.EmailOutbox.AsNoTracking().SingleAsync(m => m.ToAddress == UniversityEmail(academicId), Ct);
        Assert.DoesNotContain(nationalId, outbox.ProtectedBody ?? string.Empty);
        var documents = (await db.IdentityDocuments.AsNoTracking().Where(d => d.UserId == id).ToListAsync(Ct)).OrderBy(d => (int)d.Kind).ToList();
        Assert.Equal([IdentityDocumentKind.NationalId, IdentityDocumentKind.CollegeId], documents.Select(d => d.Kind));
        Assert.Equal(["image/png", "image/jpeg"], documents.Select(d => d.ContentType));
        Assert.DoesNotContain(documents, d => d.ProtectedNumber.Contains(nationalId) || d.ProtectedNumber.Contains(CollegeNumber));

        // The file on disk is not the uploaded image (encrypted), and its name is the random key, not the upload name.
        var files = Directory.GetFiles(Path.Combine(ApiFactory.PrivateStorageRoot, "documents"), documents[0].StorageKey + ".bin", SearchOption.AllDirectories);
        var onDisk = await File.ReadAllBytesAsync(Assert.Single(files), Ct);
        Assert.NotEqual(png, onDisk);
        Assert.False(onDisk.AsSpan().IndexOf(png.AsSpan(0, 16)) >= 0);

        Assert.True(await db.AuditLog.AnyAsync(a => a.Action == AuditActions.CreateStudent && a.TargetId == id.ToString()
            && a.Details!.Contains("initial_password=national_id"), Ct));
        Assert.False(await db.AuditLog.AnyAsync(a => a.Details!.Contains(nationalId), Ct));
    }

    [Fact]
    public async Task CreateStudent_WithNoPhotos_AndACourse_EnrollsTheStudent()
    {
        var admin = await _api.AdminLoginAsync();
        var course = await CreateCourseAsync(admin.AccessToken);

        var response = await PostStudentAsync(admin.AccessToken, Form(NewAcademicId(), NewNationalId(), null, null, null, subjectId: course.ToString()));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(course, json.RootElement.GetProperty("subjectId").GetGuid());
        var id = json.RootElement.GetProperty("id").GetGuid();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var enrollment = await db.SubjectStudents.AsNoTracking().SingleAsync(m => m.SubjectId == course && m.StudentId == id, Ct);
        Assert.Null(enrollment.ImportBatchId);
        Assert.Empty(await db.IdentityDocuments.AsNoTracking().Where(d => d.UserId == id).ToListAsync(Ct));

        using (await AssertProblemAsync(await PostStudentAsync(admin.AccessToken, Form(NewAcademicId(), NewNationalId(), null, null, null, subjectId: Guid.NewGuid().ToString())),
            HttpStatusCode.NotFound, ErrorCodes.SubjectNotFound)) { }
    }

    // The form sends subjectId once for each course; the same course twice counts once. One bad course refuses everything.
    [Fact]
    public async Task CreateStudent_WithSeveralCourses_EnrollsTheStudentInAllOfThem_OrInNone()
    {
        var admin = await _api.AdminLoginAsync();
        var first = await CreateCourseAsync(admin.AccessToken);
        var second = await CreateCourseAsync(admin.AccessToken);
        var archived = await CreateCourseAsync(admin.AccessToken);
        await using (var arrange = factory.Services.CreateAsyncScope())
            await arrange.ServiceProvider.GetRequiredService<AppDbContext>().Subjects.Where(s => s.Id == archived)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, SubjectStatus.Archived), Ct);
        MultipartFormDataContent WithCourses(string academicId, params string[] courses)
        {
            var form = Form(academicId, NewNationalId(), null, null, null);
            foreach (var course in courses)
                form.Add(new StringContent(course), "subjectId");
            return form;
        }

        var response = await PostStudentAsync(admin.AccessToken, WithCourses(NewAcademicId(), $"{first}", $"{second}", $"{first}"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(first, json.RootElement.GetProperty("subjectId").GetGuid());
        Assert.Equal([first, second], json.RootElement.GetProperty("subjectIds").EnumerateArray().Select(e => e.GetGuid()));
        var id = json.RootElement.GetProperty("id").GetGuid();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(new[] { first, second }.Order(), (await db.SubjectStudents.AsNoTracking().Where(m => m.StudentId == id).Select(m => m.SubjectId).ToListAsync(Ct)).Order());

        var refused = NewAcademicId();
        using (await AssertProblemAsync(await PostStudentAsync(admin.AccessToken, WithCourses(refused, $"{first}", $"{Guid.NewGuid()}")),
            HttpStatusCode.NotFound, ErrorCodes.SubjectNotFound)) { }
        using (await AssertProblemAsync(await PostStudentAsync(admin.AccessToken, WithCourses(refused, $"{first}", $"{archived}")),
            HttpStatusCode.Conflict, ErrorCodes.SubjectArchived)) { }
        using (var problem = await AssertProblemAsync(await PostStudentAsync(admin.AccessToken, WithCourses(refused, $"{first}", "not-an-id")),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("subjectId", out _));
        Assert.False(await db.Users.AnyAsync(u => u.AcademicId == refused, Ct));
    }

    // StudentAccounts:InitialPassword = ActivationLink: the student waits in PendingActivation and gets a single-use link,
    // like instructors (TL-A). The Admin can send a new link from the student's own route.
    [Fact]
    public async Task CreateStudent_InActivationLinkMode_SendsAnActivationLink()
    {
        await using var host = factory.WithWebHostBuilder(builder => builder.UseSetting("StudentAccounts:InitialPassword", "ActivationLink"));
        var admin = await _api.AdminLoginAsync();
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", admin.AccessToken);
        var academicId = NewAcademicId();
        var nationalId = NewNationalId();

        var response = await client.PostAsync("/api/admin/students", Form(academicId, nationalId, null, null, null), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("PendingActivation", json.RootElement.GetProperty("accountStatus").GetString());
        Assert.Equal("activation_link", json.RootElement.GetProperty("initialPassword").GetString());
        var id = json.RootElement.GetProperty("id").GetGuid();
        var email = UniversityEmail(academicId);
        var sent = Assert.Single(factory.Emails.To(email));
        Assert.Equal(EmailKinds.StudentActivation, sent.Kind);
        Assert.DoesNotContain(nationalId, sent.TextBody);

        // The National ID is not a password in this mode.
        Assert.NotEqual(HttpStatusCode.OK, (await _api.PostLoginAsync(email, nationalId)).StatusCode);

        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync($"/api/admin/students/{id}/activation-email", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await ActivationLinks.ActivateAsync(_api, ActivationLinks.LatestToken(factory, email), "Student-Pass1")).StatusCode);
        var stored = await _api.FindUserAsync(id);
        Assert.Equal(AccountStatus.Active, stored.AccountStatus);
        Assert.False(stored.UsesInitialPassword);
        Assert.Equal(HttpStatusCode.OK, (await _api.PostLoginAsync(email, "Student-Pass1")).StatusCode);

        // An instructor cannot get a student activation email, and a student cannot get an instructor one.
        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
        using (await AssertProblemAsync(await client.PostAsync($"/api/admin/students/{instructor.Id}/activation-email", null, Ct),
            HttpStatusCode.NotFound, ErrorCodes.AccountNotFound)) { }
        using (await AssertProblemAsync(await client.PostAsync($"/api/admin/instructors/{id}/activation-email", null, Ct),
            HttpStatusCode.NotFound, ErrorCodes.AccountNotFound)) { }
    }

    [Fact]
    public async Task CreateStudent_WithoutTheUniversitySettings_Returns503()
    {
        await using var host = factory.WithWebHostBuilder(builder => builder.UseSetting("StudentAccounts:UniversityDomain", ""));
        var admin = await _api.AdminLoginAsync();
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", admin.AccessToken);

        using (await AssertProblemAsync(await client.PostAsync("/api/admin/students", Form(NewAcademicId(), NewNationalId(), null, null, null), Ct),
            HttpStatusCode.ServiceUnavailable, ErrorCodes.StudentAccountsNotConfigured)) { }
    }

    [Fact]
    public async Task IdentityDocuments_AreReadableByAdmins_Only_AndEveryReadIsAudited()
    {
        var admin = await _api.AdminLoginAsync();
        var png = TestImages.Png();
        var nationalNumber = NewNationalId();
        var id = await CreateStudentAsync(admin.AccessToken, Form(NewAcademicId(), nationalNumber, png, null, null));

        // The ordinary account endpoints never show numbers or document details.
        var summary = await (await _api.GetAsync($"/api/admin/accounts/{id}", admin.AccessToken)).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(nationalNumber, summary);
        Assert.DoesNotContain("storageKey", summary, StringComparison.OrdinalIgnoreCase);

        var list = await _api.GetAsync($"/api/admin/accounts/{id}/identity-documents", admin.AccessToken);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.True(list.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync(Ct));
        var document = Assert.Single(json.RootElement.EnumerateArray());
        Assert.Equal(nationalNumber, document.GetProperty("number").GetString());
        Assert.Equal("NationalId", document.GetProperty("kind").GetString());
        Assert.False(document.TryGetProperty("storageKey", out _));
        var documentId = document.GetProperty("id").GetGuid();

        var image = await _api.GetAsync($"/api/admin/accounts/{id}/identity-documents/{documentId}/image", admin.AccessToken);
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
        Assert.Equal(png, await image.Content.ReadAsByteArrayAsync(Ct));

        var instructor = await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Instructor));
        Assert.Equal(HttpStatusCode.Forbidden, (await _api.GetAsync($"/api/admin/accounts/{id}/identity-documents", instructor.AccessToken)).StatusCode);
        var student = await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Student));
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _api.GetAsync($"/api/admin/accounts/{id}/identity-documents/{documentId}/image", student.AccessToken)).StatusCode);
        using (await AssertProblemAsync(await _api.GetAsync($"/api/admin/accounts/{id}/identity-documents/{Guid.NewGuid()}/image", admin.AccessToken),
            HttpStatusCode.NotFound, ErrorCodes.DocumentNotFound)) { }

        await using var scope = factory.Services.CreateAsyncScope();
        var actions = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditLog.AsNoTracking()
            .Where(a => a.TargetId == id.ToString()).Select(a => a.Action).ToListAsync(Ct);
        Assert.Contains(AuditActions.ViewIdentityDocuments, actions);
        Assert.Contains(AuditActions.ViewIdentityDocumentImage, actions);
    }

    [Fact]
    public async Task CreateStudent_WithoutANationalId_FailsOnTheNumber()
    {
        var admin = await _api.AdminLoginAsync();

        var response = await PostStudentAsync(admin.AccessToken, Form(NewAcademicId(), null, null, CollegeNumber, TestImages.Png()));

        using var problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("nationalIdNumber", out _));
    }

    [Fact]
    public async Task CreateStudent_WithAFakeImage_IsRejected_AndCreatesNothing()
    {
        var admin = await _api.AdminLoginAsync();
        var academicId = NewAcademicId();
        var email = UniversityEmail(academicId);
        var fake = "<?php echo 'x'; ?>"u8.ToArray().Concat(new byte[100]).ToArray();

        var response = await PostStudentAsync(admin.AccessToken, Form(academicId, NewNationalId(), fake, null, null, imageName: "id.png"));

        using var problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        Assert.Equal("The photo must be a valid JPG, PNG or WebP image.",
            problem.RootElement.GetProperty("errors").GetProperty("nationalIdImage")[0].GetString());
        await _api.WithUserManagerAsync(async users => Assert.Null(await users.FindByEmailAsync(email)));
    }

    // One account per Academic ID, per National ID and per email (U-6). The message never repeats the National ID.
    [Fact]
    public async Task CreateStudent_WithATakenAcademicId_NationalId_OrEmail_Returns409()
    {
        var admin = await _api.AdminLoginAsync();
        var academicId = NewAcademicId();
        var nationalId = NewNationalId();
        await CreateStudentAsync(admin.AccessToken, Form(academicId, nationalId, null, null, null));

        using (var problem = await AssertProblemAsync(await PostStudentAsync(admin.AccessToken, Form(academicId, NewNationalId(), null, null, null)),
            HttpStatusCode.Conflict, ErrorCodes.DuplicateAccount))
            Assert.Contains("Academic ID", problem.RootElement.GetProperty("detail").GetString());
        using (var problem = await AssertProblemAsync(await PostStudentAsync(admin.AccessToken, Form(NewAcademicId(), nationalId, null, null, null)),
            HttpStatusCode.Conflict, ErrorCodes.DuplicateAccount))
        {
            Assert.Contains("National ID", problem.RootElement.GetProperty("detail").GetString());
            Assert.DoesNotContain(nationalId, problem.RootElement.GetRawText());
        }

        // A self-registered account already uses the university email that this Academic ID would get.
        var other = NewAcademicId();
        var existing = await _api.CreateUserAsync(RoleNames.Student);
        await _api.UpdateUserAsync(existing.Id, u =>
        {
            u.Email = u.UserName = UniversityEmail(other);
            u.NormalizedEmail = u.NormalizedUserName = UniversityEmail(other).ToUpperInvariant();
        });
        using (await AssertProblemAsync(await PostStudentAsync(admin.AccessToken, Form(other, NewNationalId(), null, null, null)),
            HttpStatusCode.Conflict, ErrorCodes.DuplicateAccount)) { }
    }

    [Fact]
    public async Task CreateStudent_IsForAdminsOnly()
    {
        var instructor = await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Instructor));

        var response = await PostStudentAsync(instructor.AccessToken, Form(NewAcademicId(), NewNationalId(), TestImages.Png(), null, null));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task UpdateAccount_ChangesNameAndEmail_AndAnEmailChangeEndsTheSessions()
    {
        var admin = await _api.AdminLoginAsync();
        var user = await _api.CreateUserAsync(RoleNames.Student);
        var session = await _api.LoginAsync(user);
        var newEmail = UniqueEmail();

        var response = await PutJsonAsync($"/api/admin/accounts/{user.Id}", new { fullName = "Renamed Student", email = newEmail }, admin.AccessToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await _api.FindUserAsync(user.Id);
        Assert.Equal("Renamed Student", stored.FullName);
        Assert.Equal(newEmail, stored.Email);
        // U-9: the new address is unconfirmed until its owner confirms it.
        Assert.False(stored.EmailConfirmed);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _api.RefreshAsync(session.RefreshToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _api.PostLoginAsync(newEmail, Password)).StatusCode);

        var other = await _api.CreateUserAsync(RoleNames.Student);
        using var _ = await AssertProblemAsync(
            await PutJsonAsync($"/api/admin/accounts/{user.Id}", new { fullName = "X Y", email = other.Email }, admin.AccessToken),
            HttpStatusCode.Conflict, ErrorCodes.DuplicateAccount);
    }

    [Fact]
    public async Task RevokeSessions_SignsTheAccountOutEverywhere()
    {
        var admin = await _api.AdminLoginAsync();
        var user = await _api.CreateUserAsync(RoleNames.Instructor);
        var first = await _api.LoginAsync(user);
        var second = await _api.LoginAsync(user);

        var response = await _api.PostWithoutBodyAsync($"/api/admin/accounts/{user.Id}/revoke-sessions", admin.AccessToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _api.RefreshAsync(first.RefreshToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _api.RefreshAsync(second.RefreshToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _api.GetAsync("/api/auth/me", first.AccessToken)).StatusCode);
    }

    [Fact]
    public async Task AccountList_Search_MatchesNameOrEmail()
    {
        var admin = await _api.AdminLoginAsync();
        var marker = Guid.NewGuid().ToString("N")[..10];
        var user = await _api.CreateUserAsync(RoleNames.Student);
        await _api.UpdateUserAsync(user.Id, u => u.FullName = $"Search {marker}");

        var byName = await _api.GetAsync($"/api/admin/accounts?search={marker}", admin.AccessToken);
        using var json = JsonDocument.Parse(await byName.Content.ReadAsStringAsync(Ct));
        var item = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(user.Id, item.GetProperty("id").GetGuid());

        var byEmail = await _api.GetAsync($"/api/admin/accounts?search={Uri.EscapeDataString(user.Email!.ToUpperInvariant())}", admin.AccessToken);
        using var emailJson = JsonDocument.Parse(await byEmail.Content.ReadAsStringAsync(Ct));
        Assert.Single(emailJson.RootElement.GetProperty("items").EnumerateArray());
    }

    private async Task<Guid> CreateStudentAsync(string token, MultipartFormDataContent form)
    {
        var response = await PostStudentAsync(token, form);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> PostStudentAsync(string token, MultipartFormDataContent form)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.PostAsync("/api/admin/students", form, Ct);
    }

    private Task<HttpResponseMessage> PutJsonAsync(string path, object body, string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.PutAsync(path, System.Net.Http.Json.JsonContent.Create(body), Ct);
    }

    private async Task<Guid> CreateCourseAsync(string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await client.PostAsync("/api/admin/subjects",
            System.Net.Http.Json.JsonContent.Create(new { name = $"Course {Guid.NewGuid():N}"[..30] }), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private static MultipartFormDataContent Form(
        string academicId, string? nationalNumber, byte[]? nationalImage, string? collegeNumber, byte[]? collegeImage,
        string imageName = "photo.jpg", string? subjectId = null)
    {
        var form = new MultipartFormDataContent { { new StringContent("New Student"), "fullName" }, { new StringContent(academicId), "academicId" } };
        if (subjectId is not null)
            form.Add(new StringContent(subjectId), "subjectId");
        if (nationalNumber is not null)
            form.Add(new StringContent(nationalNumber), "nationalIdNumber");
        if (nationalImage is not null)
            form.Add(Image(nationalImage), "nationalIdImage", imageName);
        if (collegeNumber is not null)
            form.Add(new StringContent(collegeNumber), "collegeStudentId");
        if (collegeImage is not null)
            form.Add(Image(collegeImage), "collegeIdImage", imageName);
        return form;
    }

    private static ByteArrayContent Image(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return content;
    }

    private static string UniqueEmail() => $"student.{Guid.NewGuid():N}@example.com";
}
