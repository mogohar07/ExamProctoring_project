using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static ExamProctoring.IntegrationTests.TestSupport.StudentIdentities;

namespace ExamProctoring.IntegrationTests;

// A new course created together with its students (Excel), in one transaction, and the Admin dashboard counts and
// recent activity that come with it.
[Collection(ApiCollection.Name)]
public sealed class CourseWithStudentsTests(ApiFactory factory)
{
    private const string Path = "/api/admin/subjects/with-students";

    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CreatesTheCourse_CreatesNewStudents_AndEnrollsExistingOnes()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var dashboardBefore = await DashboardAsync(admin);

        // A student who already has an account (imported into another course first).
        var (existingAcademic, existingNational) = (NewAcademicId(), NewNationalId());
        var other = await CreateAsync(admin, "/api/admin/subjects", new { name = $"Other {Guid.NewGuid():N}"[..30] });
        var first = await Client(admin).PostAsync($"/api/admin/subjects/{other}/students/import",
            Form(Sheet(("Existing Student", existingAcademic, existingNational)), null), Ct);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var (newAcademic, newNational) = (NewAcademicId(), NewNationalId());
        var name = $"Embedded {Guid.NewGuid():N}"[..30];
        var file = Sheet(("Existing Student", existingAcademic, existingNational), ("New Student", newAcademic, newNational));

        // Preview checks everything and writes nothing.
        var preview = await Client(admin).PostAsync($"{Path}/preview", Form(file, name), Ct);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        using (var json = await JsonAsync(preview))
        {
            Assert.True(json.RootElement.GetProperty("canImport").GetBoolean());
            Assert.Equal(1, json.RootElement.GetProperty("summary").GetProperty("created").GetInt32());
            Assert.Equal(1, json.RootElement.GetProperty("summary").GetProperty("enrolled").GetInt32());
        }
        Assert.False(await SubjectExistsAsync(name));

        var response = await Client(admin).PostAsync(Path, Form(file, name, code: $"C{Guid.NewGuid():N}"[..8], semester: "Fall"), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        using var created = await JsonAsync(response);
        var subject = created.RootElement.GetProperty("subject");
        Assert.Equal(name, subject.GetProperty("name").GetString());
        var subjectId = subject.GetProperty("id").GetGuid();
        var summary = created.RootElement.GetProperty("import").GetProperty("summary");
        Assert.Equal(1, summary.GetProperty("created").GetInt32());
        Assert.Equal(1, summary.GetProperty("enrolled").GetInt32());

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var enrolled = await db.SubjectStudents.Where(s => s.SubjectId == subjectId)
                .Join(db.Users, s => s.StudentId, u => u.Id, (s, u) => u.AcademicId).ToListAsync(Ct);
            Assert.Equal(new[] { existingAcademic, newAcademic }.Order(StringComparer.OrdinalIgnoreCase), enrolled.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
            // The existing student was not created again.
            Assert.Equal(1, await db.Users.CountAsync(u => u.AcademicId == existingAcademic, Ct));
            Assert.Equal("Fall", (await db.Subjects.SingleAsync(s => s.Id == subjectId, Ct)).Semester);
            var actions = await db.AuditLog.Where(a => a.TargetType == "subject" && a.TargetId == subjectId.ToString())
                .Select(a => a.Action).ToListAsync(Ct);
            Assert.Contains(AuditActions.CreateSubject, actions);
            Assert.Contains(AuditActions.ImportStudentsToCourse, actions);
        }

        // Importing the same sheet into the new course again changes nothing (no duplicate enrollment).
        var again = await Client(admin).PostAsync($"/api/admin/subjects/{subjectId}/students/import", Form(file, null), Ct);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        using (var json = await JsonAsync(again))
            Assert.Equal(2, json.RootElement.GetProperty("summary").GetProperty("alreadyEnrolled").GetInt32());

        // The dashboard counts the imports and shows the latest administrative actions, newest first.
        // Other test classes share the database and run at the same time, so the checks are "at least" checks.
        var dashboard = await DashboardAsync(admin);
        Assert.True(dashboard.GetProperty("studentImports").GetInt32() >= dashboardBefore.GetProperty("studentImports").GetInt32() + 3);
        Assert.True(dashboard.GetProperty("studentImportsLast30Days").GetInt32() >= 3);
        var recent = dashboard.GetProperty("recentActivity").EnumerateArray().ToList();
        Assert.InRange(recent.Count, 1, 10);
        Assert.All(recent, r => Assert.False(r.TryGetProperty("details", out _)));
        var mine = recent.Where(r => r.GetProperty("targetId").GetString() == subjectId.ToString()).ToList();
        Assert.All(mine, r => Assert.False(string.IsNullOrEmpty(r.GetProperty("actorName").GetString())));
        var times = recent.Select(r => r.GetProperty("occurredAt").GetDateTimeOffset()).ToList();
        Assert.Equal(times.OrderByDescending(t => t).ToList(), times);
    }

    [Fact]
    public async Task InvalidRows_MissingFile_OrMissingName_CreateNothing()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var name = $"Refused {Guid.NewGuid():N}"[..30];

        var invalid = Sheet(("Good Student", NewAcademicId(), NewNationalId()), ("Bad Student", NewAcademicId(), "123"));
        var response = await Client(admin).PostAsync(Path, Form(invalid, name), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        using (var json = await JsonAsync(response))
        {
            Assert.Equal("student_import_has_errors", json.RootElement.GetProperty("code").GetString());
            Assert.True(json.RootElement.GetProperty("errors").TryGetProperty("row 3", out _));
        }
        Assert.False(await SubjectExistsAsync(name));

        var noFile = new MultipartFormDataContent { { new StringContent(name), "name" } };
        var missingFile = await Client(admin).PostAsync(Path, noFile, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, missingFile.StatusCode);
        using (var json = await JsonAsync(missingFile))
            Assert.True(json.RootElement.GetProperty("errors").TryGetProperty("file", out _));

        var missingName = await Client(admin).PostAsync(Path, Form(Sheet(("A Student", NewAcademicId(), NewNationalId())), null), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, missingName.StatusCode);

        var notExcel = await Client(admin).PostAsync(Path, Form([1, 2, 3], name, fileName: "students.csv"), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, notExcel.StatusCode);
        Assert.False(await SubjectExistsAsync(name));
    }

    [Fact]
    public async Task DuplicateName_IsRefused_AndOnlyAdminsMayCreate()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var name = $"Taken {Guid.NewGuid():N}"[..30];
        await CreateAsync(admin, "/api/admin/subjects", new { name });

        var duplicate = await Client(admin).PostAsync(Path, Form(Sheet(("A Student", NewAcademicId(), NewNationalId())), name), Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using (var json = await JsonAsync(duplicate))
            Assert.Equal("duplicate_subject", json.RootElement.GetProperty("code").GetString());

        var instructor = (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Instructor))).AccessToken;
        var refused = await Client(instructor).PostAsync(Path, Form(Sheet(("A Student", NewAcademicId(), NewNationalId())), "Instructor Course"), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    private static byte[] Sheet(params (string Name, string AcademicId, string NationalId)[] rows) =>
        XlsxBuilder.Build([["Student Name", "Academic ID", "National ID"], .. rows.Select(r => new string?[] { r.Name, r.AcademicId, r.NationalId })]);

    private static MultipartFormDataContent Form(byte[] content, string? name, string? code = null, string? semester = null, string fileName = "students.xlsx")
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        form.Add(file, "file", fileName);
        if (name is not null)
            form.Add(new StringContent(name), "name");
        if (code is not null)
            form.Add(new StringContent(code), "code");
        if (semester is not null)
            form.Add(new StringContent(semester), "semester");
        return form;
    }

    private async Task<JsonElement> DashboardAsync(string token)
    {
        var response = await Client(token).GetAsync("/api/admin/dashboard", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonAsync(response)).RootElement.Clone();
    }

    private async Task<bool> SubjectExistsAsync(string name)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Subjects.AnyAsync(s => s.Name == name, Ct);
    }

    private async Task<Guid> CreateAsync(string token, string path, object body)
    {
        var response = await Client(token).PostAsJsonAsync(path, body, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).RootElement.GetProperty("id").GetGuid();
    }

    private HttpClient Client(string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<JsonDocument> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
}
