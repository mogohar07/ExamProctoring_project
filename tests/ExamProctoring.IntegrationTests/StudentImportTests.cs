using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Users;
using ExamProctoring.Infrastructure.Persistence;
using ExamProctoring.IntegrationTests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ExamProctoring.Domain.Academics;
using ExamProctoring.Domain.Notifications;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using static ExamProctoring.IntegrationTests.TestSupport.AuthApi;
using static ExamProctoring.IntegrationTests.TestSupport.StudentIdentities;

namespace ExamProctoring.IntegrationTests;

// Phase 11 per-course student import (TL-B, U-6 to U-8, Dec-D3): template, preview, all-or-nothing import into a course
// (optional group), matching existing accounts, import history, concurrency, and identity documents added later.
[Collection(ApiCollection.Name)]
public sealed class StudentImportTests(ApiFactory factory)
{
    private const string Base = "/api/admin/students/import";

    private readonly AuthApi _api = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Template_HasTheThreeTextColumns_AndIsAdminOnly()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var response = await Client(admin).GetAsync($"{Base}/template", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", response.Content.Headers.ContentType?.MediaType);
        var template = await response.Content.ReadAsByteArrayAsync(Ct);

        using (var stream = new MemoryStream(template))
        using (var document = SpreadsheetDocument.Open(stream, false))
        {
            var sheet = document.WorkbookPart!.Workbook!.Sheets!.Elements<Sheet>().First();
            Assert.Equal("Students", sheet.Name?.Value);
            var part = (WorksheetPart)document.WorkbookPart.GetPartById(sheet.Id!.Value!);
            var header = part.Worksheet!.Descendants<Row>().First().Elements<Cell>().Select(c => c.InnerText).ToList();
            Assert.Equal(["Student Name", "Academic ID", "National ID"], header);

            // The three columns use the Text format (number format 49), so Excel keeps leading zeros and long numbers.
            var column = Assert.Single(part.Worksheet!.Descendants<Column>());
            Assert.Equal(1u, column.Min!.Value);
            Assert.Equal(3u, column.Max!.Value);
            var format = document.WorkbookPart.WorkbookStylesPart!.Stylesheet!.CellFormats!.Elements<CellFormat>().ElementAt((int)column.Style!.Value);
            Assert.Equal(49u, format.NumberFormatId!.Value);
        }

        // The template itself previews as a file without student rows.
        var course = await CreateCourseAsync(admin);
        using (var preview = await JsonAsync(await PostFileAsync(admin, course, "preview", template)))
        {
            Assert.Equal(0, preview.RootElement.GetProperty("totalRows").GetInt32());
            Assert.False(preview.RootElement.GetProperty("canImport").GetBoolean());
        }

        var instructor = (await _api.LoginAsync(await _api.CreateUserAsync(RoleNames.Instructor))).AccessToken;
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(instructor).GetAsync($"{Base}/template", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostFileAsync(instructor, course, "preview", Sheet(("X", NewAcademicId(), NewNationalId())))).StatusCode);
    }

    [Fact]
    public async Task Preview_ReportsEveryRowError_AndWritesNothing()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var course = await CreateCourseAsync(admin);
        var (a1, a2, a3) = (NewAcademicId(), NewAcademicId(), NewAcademicId());
        var (n1, n2, n3) = (NewNationalId(), NewNationalId(), NewNationalId());
        var file = XlsxBuilder.Build(
            ["National ID", "Notes", "Academic ID", "Student Name"],
            [n1, "x", a1, "Valid One"],
            [NewNationalId(), null, "bad-id!", "Bad Academic"],
            [NewNationalId(), null, NewAcademicId(), null],
            [NewNationalId(), null, a1.ToLowerInvariant(), "Duplicate Academic"],
            ["12345", null, NewAcademicId(), "Bad National"],
            [n1, null, NewAcademicId(), "Duplicate National"],
            [null, null, null, null],
            [n2, null, $"  {a2} ", "  Valid Two  "],
            // Excel turned the National ID into a number in scientific notation; it is read back as its digits.
            [$"{n3[0]}.{n3[1..]}E+13", null, a3, "Scientific Notation"]);

        var response = await PostFileAsync(admin, course, "preview", file);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Ct);
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert.Equal(8, root.GetProperty("totalRows").GetInt32());
        Assert.Equal(3, root.GetProperty("validRows").GetInt32());
        Assert.Equal(5, root.GetProperty("invalidRows").GetInt32());
        Assert.False(root.GetProperty("canImport").GetBoolean());
        Assert.Equal("national_id", root.GetProperty("initialPassword").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("sameFileImportedAt").ValueKind);

        var rows = root.GetProperty("rows").EnumerateArray().ToDictionary(r => r.GetProperty("rowNumber").GetInt32());
        Assert.Equal("valid", rows[2].GetProperty("status").GetString());
        Assert.Equal("created", rows[2].GetProperty("action").GetString());
        Assert.Equal(UniversityEmail(a1), rows[2].GetProperty("email").GetString());
        Assert.Equal("Academic ID has an invalid format.", Errors(rows[3]).Single());
        Assert.Equal("Full name is required.", Errors(rows[4]).Single());
        Assert.Equal("The same Academic ID is already on row 2.", Errors(rows[5]).Single());
        Assert.Equal("National ID must be a valid 14-digit Egyptian National ID number.", Errors(rows[6]).Single());
        Assert.Equal("The same National ID is already on row 2.", Errors(rows[7]).Single());
        Assert.False(rows.ContainsKey(8)); // blank row skipped
        Assert.Equal("Valid Two", rows[9].GetProperty("fullName").GetString());
        Assert.Equal(a2, rows[9].GetProperty("academicId").GetString());
        Assert.Equal("valid", rows[10].GetProperty("status").GetString());

        // National IDs are never echoed back.
        Assert.DoesNotContain(n1, body);
        Assert.DoesNotContain(n3, body);
        Assert.False(await EmailExistsAsync(UniversityEmail(a1)));
    }

    [Fact]
    public async Task Import_WithAnyInvalidRow_ImportsNothing()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var course = await CreateCourseAsync(admin);
        var good = NewAcademicId();
        var file = Sheet(("Good", good, NewNationalId()), ("", NewAcademicId(), NewNationalId()));

        using var problem = await AssertProblemAsync(await PostFileAsync(admin, course, "", file), HttpStatusCode.UnprocessableEntity, ErrorCodes.StudentImportHasErrors);
        Assert.Equal(["Full name is required."], problem.RootElement.GetProperty("errors").GetProperty("row 3").EnumerateArray().Select(e => e.GetString()));
        Assert.False(await EmailExistsAsync(UniversityEmail(good)));
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<AppDbContext>().StudentImportBatches.AnyAsync(b => b.SubjectId == course, Ct));
    }

    // TL-B: new accounts get {AcademicId}@{UniversityDomain}, the National ID as the initial password (only its keyed hash
    // is stored), the account email in the outbox, and the course (and optional group) enrollment, in one import that is
    // recorded as history. Importing the same sheet again changes nothing.
    [Fact]
    public async Task Import_CreatesAccounts_EnrollsThem_RecordsHistory_AndIsIdempotent()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var course = await CreateCourseAsync(admin);
        var group = await CreateAsync(admin, "/api/admin/groups", new { name = $"Import {Guid.NewGuid():N}"[..20] });
        var (a, b) = (NewAcademicId(), NewAcademicId());
        var (na, nb) = (NewNationalId(), NewNationalId());
        var file = Sheet(("Student A", a, na), ("Student B", b, nb));

        var response = await PostFileAsync(admin, course, "", file, group);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(na, body);
        using var json = JsonDocument.Parse(body);
        var batchId = json.RootElement.GetProperty("batchId").GetGuid();
        Assert.Equal(course, json.RootElement.GetProperty("enrollment").GetProperty("subjectId").GetGuid());
        Assert.Equal(2, json.RootElement.GetProperty("summary").GetProperty("created").GetInt32());
        var rows = json.RootElement.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal([2, 3], rows.Select(r => r.GetProperty("rowNumber").GetInt32()));
        Assert.All(rows, r => Assert.Equal("created", r.GetProperty("action").GetString()));
        var ids = rows.Select(r => r.GetProperty("studentId").GetGuid()).ToList();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var users = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).OrderBy(u => u.Email).ToListAsync(Ct);
            Assert.Equal(new[] { UniversityEmail(a), UniversityEmail(b) }.Order(), users.Select(u => u.Email));
            Assert.All(users, u =>
            {
                Assert.Equal(AccountStatus.Active, u.AccountStatus);
                Assert.True(u.UsesInitialPassword);
                Assert.False(u.MustChangePassword);
                Assert.Equal(ApiFactory.UniversityDomain, u.InstitutionCode);
                Assert.Equal(64, u.NationalIdHash!.Length);
            });
            Assert.DoesNotContain(users, u => u.NationalIdHash!.Contains(na) || u.NationalIdHash.Contains(nb));
            var enrollments = await db.SubjectStudents.AsNoTracking().Where(s => s.SubjectId == course).ToListAsync(Ct);
            Assert.Equal(ids.Order(), enrollments.Select(e => e.StudentId).Order());
            Assert.All(enrollments, e => Assert.Equal(batchId, e.ImportBatchId));
            Assert.All(enrollments, e => Assert.Equal(EnrollmentStatus.Active, e.Status));
            Assert.Equal(2, await db.GroupStudents.CountAsync(g => g.GroupId == group && ids.Contains(g.StudentId), Ct));
            Assert.Equal(2, await db.AuditLog.CountAsync(x => x.Action == AuditActions.CreateStudent && ids.Select(i => i.ToString()).Contains(x.TargetId!)
                && x.Details!.Contains($"batch={batchId}"), Ct));
            Assert.True(await db.AuditLog.AnyAsync(x => x.Action == AuditActions.ImportStudentsToCourse && x.TargetId == course.ToString()
                && x.Details!.Contains("created=2"), Ct));
            var batch = await db.StudentImportBatches.AsNoTracking().SingleAsync(x => x.Id == batchId, Ct);
            Assert.Equal((2, 2, "national_id"), (batch.TotalRows, batch.CreatedCount, batch.InitialPassword));
            Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(file)), batch.FileSha256);
            var results = await db.StudentImportRowResults.AsNoTracking().Where(r => r.BatchId == batchId).OrderBy(r => r.RowNumber).ToListAsync(Ct);
            Assert.Equal([a, b], results.Select(r => r.AcademicId));
            Assert.DoesNotContain(await db.AuditLog.AsNoTracking().Select(x => x.Details).ToListAsync(Ct), d => d != null && (d.Contains(na) || d.Contains(nb)));
        }

        foreach (var (academicId, nationalId) in new[] { (a, na), (b, nb) })
            Assert.Equal(EmailKinds.StudentAccountCreated, Assert.Single(factory.Emails.To(UniversityEmail(academicId))).Kind);

        // The National ID signs the student in, and the session says the initial password is still in use.
        var login = await _api.PostLoginAsync(UniversityEmail(a), na);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var session = await SessionFromAsync(login);
        using (var me = await JsonAsync(await _api.GetAsync("/api/auth/me", session.AccessToken)))
            Assert.True(me.RootElement.GetProperty("usesInitialPassword").GetBoolean());

        // History of the course and of the import.
        using (var history = await JsonAsync(await _api.GetAsync($"/api/admin/subjects/{course}/student-imports", admin)))
        {
            var item = Assert.Single(history.RootElement.EnumerateArray());
            Assert.Equal(batchId, item.GetProperty("id").GetGuid());
            Assert.Equal(2, item.GetProperty("summary").GetProperty("created").GetInt32());
        }
        using (var detail = await JsonAsync(await _api.GetAsync($"/api/admin/student-imports/{batchId}", admin)))
            Assert.Equal(["created", "created"], detail.RootElement.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("outcome").GetString()));
        using (await AssertProblemAsync(await _api.GetAsync($"/api/admin/student-imports/{Guid.NewGuid()}", admin), HttpStatusCode.NotFound, ErrorCodes.StudentImportNotFound)) { }

        // The same file again: the preview says it was imported before, and the import changes nothing.
        using (var preview = await JsonAsync(await PostFileAsync(admin, course, "preview", file)))
        {
            Assert.NotEqual(JsonValueKind.Null, preview.RootElement.GetProperty("sameFileImportedAt").ValueKind);
            Assert.Equal(2, preview.RootElement.GetProperty("summary").GetProperty("alreadyEnrolled").GetInt32());
        }
        var again = await PostFileAsync(admin, course, "", file, group);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        using (var second = await JsonAsync(again))
        {
            Assert.Equal(0, second.RootElement.GetProperty("summary").GetProperty("created").GetInt32());
            Assert.Equal(2, second.RootElement.GetProperty("summary").GetProperty("alreadyEnrolled").GetInt32());
        }
        Assert.Single(factory.Emails.To(UniversityEmail(a)));

        // Changing the password ends the initial password.
        Assert.Equal(HttpStatusCode.OK, (await _api.ChangePasswordAsync(session.AccessToken, na, "Changed-Pass1")).StatusCode);
        Assert.False((await _api.FindUserAsync(ids[0])).UsesInitialPassword);
    }

    // U-8: existing accounts are matched by Academic ID first, then by the university email; anything that does not match
    // safely is held for review and changes nothing, and accounts are never merged. Review rows do not block the import.
    [Fact]
    public async Task Import_MatchesExistingAccounts_AndHoldsConflictsForReview()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var first = await CreateCourseAsync(admin);
        var second = await CreateCourseAsync(admin);

        // Students who already have accounts from an import into another course.
        var (known, renamed, otherNid, owner) = (NewAcademicId(), NewAcademicId(), NewAcademicId(), NewAcademicId());
        var (nKnown, nRenamed, nOther, nOwner) = (NewNationalId(), NewNationalId(), NewNationalId(), NewNationalId());
        Assert.Equal(HttpStatusCode.Created, (await PostFileAsync(admin, first, "",
            Sheet(("Known Student", known, nKnown), ("Original Name", renamed, nRenamed), ("Other Nid", otherNid, nOther), ("Hash Owner", owner, nOwner)))).StatusCode);
        var knownId = (await FindByEmailAsync(UniversityEmail(known)))!.Id;
        var knownHash = (await FindByEmailAsync(UniversityEmail(known)))!.PasswordHash;

        // Self-registered students and an instructor who already use university emails.
        var (linked, unconfirmed, instructorMail, sameName) = (NewAcademicId(), NewAcademicId(), NewAcademicId(), NewAcademicId());
        var linkedUser = await AccountWithEmailAsync(RoleNames.Student, UniversityEmail(linked), "Linked Student", confirmed: true);
        var unconfirmedUser = await AccountWithEmailAsync(RoleNames.Student, UniversityEmail(unconfirmed), "Unconfirmed Student", confirmed: false);
        await AccountWithEmailAsync(RoleNames.Instructor, UniversityEmail(instructorMail), "Teaching Person", confirmed: true);
        var lookalike = await AccountWithEmailAsync(RoleNames.Student, $"lookalike.{Guid.NewGuid():N}@example.com", $"Same Name {sameName}", confirmed: true);

        var file = Sheet(
            ("  known   STUDENT ", known, nKnown),                   // 2: enrolled (name compared without case or extra spaces)
            ("Someone Else", renamed, nRenamed),                    // 3: review, name_mismatch
            ("Other Nid", otherNid, NewNationalId()),               // 4: review, national_id_mismatch
            ("New Person", NewAcademicId(), nOwner),                // 5: review, national_id_on_another_account
            ("Linked Student", linked, NewNationalId()),            // 6: linked
            ("Unconfirmed Student", unconfirmed, NewNationalId()),  // 7: review, email_not_confirmed
            ("Teaching Person", instructorMail, NewNationalId()),   // 8: review, email_in_use
            ($"Same Name {sameName}", sameName, NewNationalId()));  // 9: created, with a possible-duplicate warning

        using (var preview = await JsonAsync(await PostFileAsync(admin, second, "preview", file)))
            Assert.True(preview.RootElement.GetProperty("canImport").GetBoolean(), preview.RootElement.GetRawText());
        var response = await PostFileAsync(admin, second, "", file);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await JsonAsync(response);
        var rows = json.RootElement.GetProperty("rows").EnumerateArray().ToDictionary(r => r.GetProperty("rowNumber").GetInt32());
        Assert.Equal(("enrolled", null), Decision(rows[2]));
        Assert.Equal(("review", "name_mismatch"), Decision(rows[3]));
        Assert.Equal(("review", "national_id_mismatch"), Decision(rows[4]));
        Assert.Equal(("review", "national_id_on_another_account"), Decision(rows[5]));
        Assert.Equal(("linked", null), Decision(rows[6]));
        Assert.Equal(("review", "email_not_confirmed"), Decision(rows[7]));
        Assert.Equal(("review", "email_in_use"), Decision(rows[8]));
        Assert.Equal(("created", null), Decision(rows[9]));
        Assert.Single(rows[9].GetProperty("warnings").EnumerateArray());
        var summary = json.RootElement.GetProperty("summary");
        Assert.Equal((1, 1, 1, 0, 5), (summary.GetProperty("created").GetInt32(), summary.GetProperty("enrolled").GetInt32(),
            summary.GetProperty("linked").GetInt32(), summary.GetProperty("alreadyEnrolled").GetInt32(), summary.GetProperty("review").GetInt32()));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var enrolled = await db.SubjectStudents.AsNoTracking().Where(s => s.SubjectId == second).Select(s => s.StudentId).ToListAsync(Ct);
        Assert.Equal(3, enrolled.Count);
        Assert.Contains(knownId, enrolled);
        Assert.Contains(linkedUser.Id, enrolled);
        Assert.DoesNotContain(unconfirmedUser.Id, enrolled);
        Assert.DoesNotContain(lookalike.Id, enrolled);

        // Enrolling or linking never touches the password; linking stores the Academic ID and the National ID hash.
        var knownAfter = await db.Users.AsNoTracking().SingleAsync(u => u.Id == knownId, Ct);
        Assert.Equal(knownHash, knownAfter.PasswordHash);
        Assert.Equal("Known Student", knownAfter.FullName);
        var linkedAfter = await db.Users.AsNoTracking().SingleAsync(u => u.Id == linkedUser.Id, Ct);
        Assert.Equal((linked, ApiFactory.UniversityDomain), (linkedAfter.AcademicId, linkedAfter.InstitutionCode));
        Assert.NotNull(linkedAfter.NationalIdHash);
        Assert.Equal(linkedUser.PasswordHash, linkedAfter.PasswordHash);
        Assert.False(linkedAfter.UsesInitialPassword);
        Assert.True(await db.AuditLog.AnyAsync(a => a.Action == AuditActions.LinkStudentAccount && a.TargetId == linkedUser.Id.ToString(), Ct));
        var unconfirmedAfter = await db.Users.AsNoTracking().SingleAsync(u => u.Id == unconfirmedUser.Id, Ct);
        Assert.Null(unconfirmedAfter.AcademicId);
        Assert.Equal(1, await db.Users.CountAsync(u => u.AcademicId == sameName, Ct));
    }

    // Two imports of the same sheet into the same course at the same time: the course lock lets one finish first, so every
    // student is created and enrolled exactly once.
    [Fact]
    public async Task ConcurrentImports_OfTheSameSheet_CreateEachStudentOnce()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var course = await CreateCourseAsync(admin);
        var academicIds = Enumerable.Range(0, 5).Select(_ => NewAcademicId()).ToList();
        var file = Sheet([.. academicIds.Select(id => ($"Parallel {id}", id, NewNationalId()))]);

        var responses = await Task.WhenAll(PostFileAsync(admin, course, "", file), PostFileAsync(admin, course, "", file));

        Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }));
        Assert.Contains(responses, r => r.StatusCode == HttpStatusCode.Created);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(5, await db.Users.CountAsync(u => academicIds.Contains(u.AcademicId!), Ct));
        Assert.Equal(5, await db.SubjectStudents.CountAsync(s => s.SubjectId == course, Ct));
        foreach (var id in academicIds)
            Assert.Single(factory.Emails.To(UniversityEmail(id)));
    }

    [Fact]
    public async Task Import_RejectsWrongFiles_AndUnknownTargets()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var course = await CreateCourseAsync(admin);
        var valid = Sheet(("X Y", NewAcademicId(), NewNationalId()));

        using (await AssertProblemAsync(await PostFileAsync(admin, course, "preview", valid, fileName: "students.csv"), HttpStatusCode.BadRequest, ErrorCodes.ImportFileUnsupported)) { }
        using (await AssertProblemAsync(await PostFileAsync(admin, course, "preview", "not a workbook"u8.ToArray()), HttpStatusCode.BadRequest, ErrorCodes.ImportFileUnreadable)) { }
        // The Sprint 1 layout (Full name, Email) has no Academic ID or National ID column.
        using (var problem = await AssertProblemAsync(await PostFileAsync(admin, course, "preview", XlsxBuilder.Build(["Full name", "Email"], ["X", "x@example.com"])),
            HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))
            Assert.Contains("Academic ID", problem.RootElement.GetProperty("errors").GetProperty("file")[0].GetString());
        using (var problem = await AssertProblemAsync(await PostFileAsync(admin, Guid.NewGuid(), "preview", valid, Guid.NewGuid()), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))
        {
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("subjectId", out _));
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("groupId", out _));
        }

        // The older route needs the course as a form field.
        using (var problem = await AssertProblemAsync(await PostFileAsync(admin, null, "preview", valid), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("subjectId", out _));
        using (var legacy = await JsonAsync(await PostLegacyAsync(admin, course, valid)))
            Assert.Equal(1, legacy.RootElement.GetProperty("validRows").GetInt32());

        var tooMany = new List<(string, string, string)>();
        tooMany.AddRange(Enumerable.Range(0, 501).Select(i => ($"S {i}", $"A{i:0000}", NewNationalId())));
        using (var problem = await AssertProblemAsync(await PostFileAsync(admin, course, "preview", Sheet([.. tooMany])), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))
            Assert.Contains("more than 500", problem.RootElement.GetProperty("errors").GetProperty("file")[0].GetString());

        using (await AssertProblemAsync(await _api.GetAsync($"/api/admin/subjects/{Guid.NewGuid()}/student-imports", admin), HttpStatusCode.NotFound, ErrorCodes.SubjectNotFound)) { }
    }

    [Fact]
    public async Task Import_WithoutTheUniversitySettings_Returns503()
    {
        await using var host = factory.WithWebHostBuilder(builder => builder.UseSetting("StudentAccounts:NationalIdHashKey", ""));
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var course = await CreateCourseAsync(admin);
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", admin);

        using (await AssertProblemAsync(await client.PostAsync($"/api/admin/subjects/{course}/students/import/preview",
            FileForm(Sheet(("X Y", NewAcademicId(), NewNationalId())), null), Ct), HttpStatusCode.ServiceUnavailable, ErrorCodes.StudentAccountsNotConfigured)) { }
    }

    [Fact]
    public async Task NationalIds_NeverAppearInResponsesOrLogs()
    {
        var capture = new CapturingLoggerProvider();
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureLogging(logging =>
        {
            logging.AddProvider(capture);
            logging.AddFilter<CapturingLoggerProvider>(null, LogLevel.Trace);
        }));
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var course = await CreateCourseAsync(admin);
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", admin);
        var nationalIds = new[] { NewNationalId(), NewNationalId() };
        var file = Sheet(("Logged One", NewAcademicId(), nationalIds[0]), ("Logged Two", NewAcademicId(), nationalIds[1]));
        var bodies = new List<string>();

        foreach (var action in new[] { "/preview", "" })
        {
            var response = await client.PostAsync($"/api/admin/subjects/{course}/students/import{action}", FileForm(file, null), Ct);
            Assert.True(response.IsSuccessStatusCode);
            bodies.Add(await response.Content.ReadAsStringAsync(Ct));
        }
        bodies.Add(await (await client.GetAsync($"/api/admin/subjects/{course}/student-imports", Ct)).Content.ReadAsStringAsync(Ct));

        foreach (var nationalId in nationalIds)
        {
            Assert.DoesNotContain(bodies, b => b.Contains(nationalId));
            Assert.DoesNotContain(capture.Entries, e => e.Contains(nationalId));
        }
    }

    [Fact]
    public async Task Admin_AddsAndReplacesAnIdentityDocumentLater()
    {
        var admin = (await _api.AdminLoginAsync()).AccessToken;
        var student = await _api.CreateUserAsync(RoleNames.Student);

        var added = await PostDocumentAsync(admin, student.Id, "CollegeId", "C-123", TestImages.Jpeg());
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var replaced = await PostDocumentAsync(admin, student.Id, "CollegeId", "C-456", TestImages.Png());
        Assert.Equal(HttpStatusCode.Created, replaced.StatusCode);

        using (var list = await JsonAsync(await _api.GetAsync($"/api/admin/accounts/{student.Id}/identity-documents", admin)))
        {
            var doc = Assert.Single(list.RootElement.EnumerateArray());
            Assert.Equal("CollegeId", doc.GetProperty("kind").GetString());
            Assert.Equal("C-456", doc.GetProperty("number").GetString());
            Assert.Equal("image/png", doc.GetProperty("contentType").GetString());
        }

        using (var problem = await AssertProblemAsync(await PostDocumentAsync(admin, student.Id, "Passport", "", "not an image"u8.ToArray()), HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed))
        {
            var errors = problem.RootElement.GetProperty("errors");
            Assert.True(errors.TryGetProperty("kind", out _) && errors.TryGetProperty("number", out _) && errors.TryGetProperty("image", out _));
        }

        var instructor = await _api.CreateUserAsync(RoleNames.Instructor);
        using (await AssertProblemAsync(await PostDocumentAsync(admin, instructor.Id, "NationalId", "1", TestImages.Jpeg()), HttpStatusCode.NotFound, ErrorCodes.AccountNotFound)) { }
    }

    // ---- helpers ----

    private static byte[] Sheet(params (string Name, string AcademicId, string NationalId)[] rows) =>
        XlsxBuilder.Build([["Student Name", "Academic ID", "National ID"], .. rows.Select(r => new string?[] { r.Name, r.AcademicId, r.NationalId })]);

    private static (string?, string?) Decision(JsonElement row) =>
        (row.GetProperty("action").GetString(), row.GetProperty("reason").GetString());

    private static MultipartFormDataContent FileForm(byte[] content, Guid? groupId, string fileName = "students.xlsx", Guid? subjectId = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        form.Add(file, "file", fileName);
        if (subjectId is { } s)
            form.Add(new StringContent(s.ToString()), "subjectId");
        if (groupId is { } g)
            form.Add(new StringContent(g.ToString()), "groupId");
        return form;
    }

    // The per-course routes; with no course, the older route without a subjectId field.
    private Task<HttpResponseMessage> PostFileAsync(string token, Guid? subjectId, string action, byte[] content, Guid? groupId = null, string fileName = "students.xlsx")
    {
        var path = subjectId is { } course ? $"/api/admin/subjects/{course}/students/import" : Base;
        return Client(token).PostAsync(action.Length == 0 ? path : $"{path}/{action}", FileForm(content, groupId, fileName), Ct);
    }

    // The older route with the course as a form field.
    private Task<HttpResponseMessage> PostLegacyAsync(string token, Guid subjectId, byte[] content) =>
        Client(token).PostAsync($"{Base}/preview", FileForm(content, null, subjectId: subjectId), Ct);

    private Task<Guid> CreateCourseAsync(string token) =>
        CreateAsync(token, "/api/admin/subjects", new { name = $"Course {Guid.NewGuid():N}"[..30] });

    private async Task<ApplicationUser> AccountWithEmailAsync(string role, string email, string fullName, bool confirmed)
    {
        var user = await _api.CreateUserAsync(role);
        await _api.UpdateUserAsync(user.Id, u =>
        {
            u.Email = u.UserName = email;
            u.NormalizedEmail = u.NormalizedUserName = email.ToUpperInvariant();
            u.FullName = fullName;
            u.EmailConfirmed = confirmed;
        });
        return await _api.FindUserAsync(user.Id);
    }

    private async Task<ApplicationUser?> FindByEmailAsync(string email)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var normalized = email.ToUpperInvariant();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.AsNoTracking().SingleOrDefaultAsync(u => u.NormalizedEmail == normalized, Ct);
    }

    private Task<HttpResponseMessage> PostDocumentAsync(string token, Guid accountId, string kind, string number, byte[] image)
    {
        var form = new MultipartFormDataContent { { new StringContent(kind), "kind" }, { new StringContent(number), "number" } };
        form.Add(new ByteArrayContent(image), "image", "photo.jpg");
        return Client(token).PostAsync($"/api/admin/accounts/{accountId}/identity-documents", form, Ct);
    }

    private async Task<Guid> CreateAsync(string token, string path, object body)
    {
        var response = await Client(token).PostAsJsonAsync(path, body, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).RootElement.GetProperty("id").GetGuid();
    }

    private async Task<bool> EmailExistsAsync(string email)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var normalized = email.ToUpperInvariant();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.AnyAsync(u => u.NormalizedEmail == normalized, Ct);
    }

    private static IEnumerable<string?> Errors(JsonElement row) => row.GetProperty("errors").EnumerateArray().Select(e => e.GetString());

    private HttpClient Client(string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<JsonDocument> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
}
