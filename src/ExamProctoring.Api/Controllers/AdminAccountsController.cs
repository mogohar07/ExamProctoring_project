using ExamProctoring.Api.Authorization;
using ExamProctoring.Api.Errors;
using ExamProctoring.Application.Accounts;
using ExamProctoring.Application.Academics;
using ExamProctoring.Application.Accounts.Import;
using ExamProctoring.Application.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace ExamProctoring.Api.Controllers;

// Account administration (§6.9). Admins only; Admin accounts are never created, listed or managed here (D21).
[ApiController]
[Route("api/admin")]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
public sealed class AdminAccountsController(
    AccountAdminService accountAdminService, StudentImportService studentImport, FaceRegistrationService faces, AcademicService academics)
    : ControllerBase
{
    // §6.9, D23. Lists other people's accounts, so the response is marked not cacheable.
    [HttpGet("accounts")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<AccountListResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    public async Task<IActionResult> ListAccounts([FromQuery] AccountListQuery query, CancellationToken cancellationToken)
    {
        var result = await accountAdminService.ListAccountsAsync(query, cancellationToken);

        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // §6.9, D21, D23. Same fields as a list item; marked not cacheable.
    [HttpGet("accounts/{id}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<AccountSummaryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> GetAccount(string id, CancellationToken cancellationToken)
    {
        var result = await accountAdminService.GetAccountAsync(id, cancellationToken);

        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // TL-A (Phase 10): the instructor is created pending activation, with no password, and receives an activation link by
    // email. Optional courseIds assigns their courses. The 201 response never contains a password.
    [HttpPost("instructors")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<CreateInstructorResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<IActionResult> CreateInstructor(CreateInstructorRequest request, CancellationToken cancellationToken)
    {
        var result = await accountAdminService.CreateInstructorAsync(request, cancellationToken);

        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : this.ToProblem(result.Error!);
    }

    // TL-A (Phase 10): emails a new single-use activation link to an instructor who has not activated the account (202);
    // earlier links stop working. 404 for an unknown or non-instructor account; 409 account_not_pending; 429
    // activation_email_limit.
    [HttpPost("instructors/{id}/activation-email")]
    [ProducesResponseType<ActivationEmailResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests, "application/problem+json")]
    public async Task<IActionResult> SendActivationEmail(string id, CancellationToken cancellationToken)
    {
        var result = await accountAdminService.SendActivationEmailAsync(id, cancellationToken);

        return result.IsSuccess ? StatusCode(StatusCodes.Status202Accepted, result.Value) : this.ToProblem(result.Error!);
    }

    // Phase 11: the same for a student created with StudentAccounts:InitialPassword = ActivationLink. 404 for an unknown
    // or non-student account.
    [HttpPost("students/{id}/activation-email")]
    [ProducesResponseType<ActivationEmailResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests, "application/problem+json")]
    public async Task<IActionResult> SendStudentActivationEmail(string id, CancellationToken cancellationToken)
    {
        var result = await accountAdminService.SendActivationEmailAsync(id, cancellationToken, Domain.Users.RoleNames.Student);

        return result.IsSuccess ? StatusCode(StatusCodes.Status202Accepted, result.Value) : this.ToProblem(result.Error!);
    }

    // U-10 (Q18): emails the account owner a single-use password reset link (202). It replaces the temporary-password
    // endpoint: no password is created or returned. 404 for an unknown, Admin or own account; 409 account_not_active;
    // 429 password_reset_limit (shared hourly limit with forgot password).
    [HttpPost("accounts/{id}/password-reset")]
    [ProducesResponseType<PasswordResetEmailResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests, "application/problem+json")]
    public async Task<IActionResult> SendPasswordResetEmail(string id, CancellationToken cancellationToken)
    {
        var result = await accountAdminService.SendPasswordResetEmailAsync(id, cancellationToken);

        return result.IsSuccess ? StatusCode(StatusCodes.Status202Accepted, result.Value) : this.ToProblem(result.Error!);
    }

    // §6.4, D22. The reason is required.
    [HttpPost("accounts/{id}/deactivate")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<IActionResult> Deactivate(string id, DeactivateAccountRequest request, CancellationToken cancellationToken)
    {
        var result = await accountAdminService.DeactivateAsync(id, request, cancellationToken);

        return result.IsSuccess ? NoContent() : this.ToProblem(result.Error!);
    }

    // §6.4, D22. The reason is optional, so the body may be left out.
    [HttpPost("accounts/{id}/reactivate")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<IActionResult> Reactivate(
        string id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReactivateAccountRequest? request,
        CancellationToken cancellationToken)
    {
        var result = await accountAdminService.ReactivateAsync(id, request, cancellationToken);

        return result.IsSuccess ? NoContent() : this.ToProblem(result.Error!);
    }

    // POST /api/admin/students (Phase 11, U-6): multipart form (fullName, academicId, nationalIdNumber, optional
    // nationalIdImage, optional collegeStudentId + collegeIdImage, optional subjectId, sent once for each course). The
    // email is generated from the Academic ID and no password is returned: the student gets the first one as
    // StudentAccounts:InitialPassword says.
    // Images are checked by content (JPG, PNG, WebP, at most 5 MB each), encrypted and stored privately. 409 when the
    // Academic ID, National ID or email is taken; 503 student_accounts_not_configured.
    [HttpPost("students")]
    [DisableFormValueBinding]
    [RequestSizeLimit(StudentFormMaxBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = StudentFormMaxBytes, MemoryBufferThreshold = (int)StudentFormMaxBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<CreateStudentResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> CreateStudent(CancellationToken cancellationToken)
    {
        if (!Request.HasFormContentType)
            return this.ToProblem(FormError("The request must be multipart/form-data."));

        IFormCollection form;
        try
        {
            form = await Request.ReadFormAsync(cancellationToken);
        }
        catch (InvalidDataException)
        {
            return this.ToProblem(FormError("The form could not be read."));
        }

        var nationalIdImage = await ReadImageAsync(form, "nationalIdImage", cancellationToken);
        var collegeIdImage = await ReadImageAsync(form, "collegeIdImage", cancellationToken);
        if (nationalIdImage is { tooLarge: true } || collegeIdImage is { tooLarge: true })
            return this.PayloadTooLarge("Each photo must be at most 5 MB.");

        var request = new CreateStudentRequest(
            Text(form, "fullName"), Text(form, "academicId"),
            Text(form, "nationalIdNumber"), nationalIdImage?.file,
            Text(form, "collegeStudentId"), collegeIdImage?.file,
            form["subjectId"].Where(id => !string.IsNullOrWhiteSpace(id)).ToList());
        var result = await accountAdminService.CreateStudentAsync(request, cancellationToken);

        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : this.ToProblem(result.Error!);
    }

    // Edits the name and email of an Instructor or Student. Changing the email ends the account's sessions.
    [HttpPut("accounts/{id}")]
    [ProducesResponseType<AccountSummaryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<IActionResult> UpdateAccount(string id, UpdateAccountRequest request, CancellationToken cancellationToken)
    {
        var result = await accountAdminService.UpdateAccountAsync(id, request, cancellationToken);

        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // Signs the account out everywhere (all refresh token families revoked; access tokens stop at the next request).
    [HttpPost("accounts/{id}/revoke-sessions")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> RevokeSessions(string id, CancellationToken cancellationToken)
    {
        var result = await accountAdminService.RevokeSessionsAsync(id, cancellationToken);

        return result.IsSuccess ? NoContent() : this.ToProblem(result.Error!);
    }

    // A student's identity documents with their numbers (decrypted). Every read is audited; never cached.
    [HttpGet("accounts/{id}/identity-documents")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<IReadOnlyList<IdentityDocumentResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> ListIdentityDocuments(string id, CancellationToken cancellationToken)
    {
        var result = await accountAdminService.ListIdentityDocumentsAsync(id, cancellationToken);

        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // The photo of one identity document. Every read is audited; never cached.
    [HttpGet("accounts/{id}/identity-documents/{documentId}/image")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> GetIdentityDocumentImage(string id, string documentId, CancellationToken cancellationToken)
    {
        var result = await accountAdminService.GetIdentityDocumentImageAsync(id, documentId, cancellationToken);
        if (!result.IsSuccess)
            return this.ToProblem(result.Error!);

        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        return File(result.Value!.Content, result.Value.ContentType);
    }

    // Phase 11 per-course student import (TL-B, U-7, U-8). GET the template (Student Name, Academic ID, National ID, all
    // text), POST the filled workbook to preview (no writes), then POST it again to import into the course. The import
    // refuses the whole file (422 student_import_has_errors) while any row is invalid; rows held for review do not block
    // it. The older /students/import routes stay and take the course as the subjectId form field (now required).
    [HttpGet("students/import/template")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult StudentImportTemplate() =>
        File(studentImport.Template(), SpreadsheetContentType, "examora-students-template.xlsx");

    [HttpPost("subjects/{subjectId}/students/import/preview")]
    [DisableFormValueBinding]
    [RequestSizeLimit(ImportFormMaxBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = ImportFormMaxBytes, MemoryBufferThreshold = (int)ImportFormMaxBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<StudentImportPreviewResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public Task<IActionResult> PreviewCourseStudentImport(string subjectId, CancellationToken cancellationToken) =>
        PreviewAsync(subjectId, cancellationToken);

    [HttpPost("subjects/{subjectId}/students/import")]
    [DisableFormValueBinding]
    [RequestSizeLimit(ImportFormMaxBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = ImportFormMaxBytes, MemoryBufferThreshold = (int)ImportFormMaxBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<StudentImportResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public Task<IActionResult> ImportCourseStudents(string subjectId, CancellationToken cancellationToken) =>
        ImportAsync(subjectId, cancellationToken);

    [HttpPost("students/import/preview")]
    [DisableFormValueBinding]
    [RequestSizeLimit(ImportFormMaxBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = ImportFormMaxBytes, MemoryBufferThreshold = (int)ImportFormMaxBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<StudentImportPreviewResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    public Task<IActionResult> PreviewStudentImport(CancellationToken cancellationToken) =>
        PreviewAsync(null, cancellationToken);

    [HttpPost("students/import")]
    [DisableFormValueBinding]
    [RequestSizeLimit(ImportFormMaxBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = ImportFormMaxBytes, MemoryBufferThreshold = (int)ImportFormMaxBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<StudentImportResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    public Task<IActionResult> ImportStudents(CancellationToken cancellationToken) =>
        ImportAsync(null, cancellationToken);

    // Import history of a course, newest first: who imported which file when, and the counts. No National IDs.
    [HttpGet("subjects/{subjectId}/student-imports")]
    [ProducesResponseType<IReadOnlyList<StudentImportBatchSummary>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> ListStudentImports(string subjectId, CancellationToken cancellationToken)
    {
        var result = await studentImport.ListBatchesAsync(subjectId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // One import with the outcome of every row.
    [HttpGet("student-imports/{batchId}")]
    [ProducesResponseType<StudentImportBatchDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> GetStudentImport(string batchId, CancellationToken cancellationToken)
    {
        var result = await studentImport.GetBatchAsync(batchId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    private async Task<IActionResult> PreviewAsync(string? routeSubjectId, CancellationToken cancellationToken)
    {
        var (request, problem) = await ReadImportFormAsync(routeSubjectId, cancellationToken);
        if (problem is not null)
            return problem;
        var result = await studentImport.PreviewAsync(request!, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    // New course with its students (Excel), in one step. multipart/form-data: name (required), code, description,
    // academicYear, semester and file (.xlsx, the student template). Preview checks everything and writes nothing; the
    // create endpoint saves the course and enrolls the students in one transaction, or saves nothing at all
    // (400 on the course fields, 409 duplicate_subject, 422 student_import_has_errors, 400 on file, 503 when student
    // accounts are not configured). 201 { subject, import }.
    [HttpPost("subjects/with-students/preview")]
    [DisableFormValueBinding]
    [RequestSizeLimit(ImportFormMaxBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = ImportFormMaxBytes, MemoryBufferThreshold = (int)ImportFormMaxBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<StudentImportPreviewResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    public async Task<IActionResult> PreviewCourseWithStudents(CancellationToken cancellationToken)
    {
        var (form, problem) = await ReadCourseFormAsync(cancellationToken);
        if (problem is not null)
            return problem;
        var subject = await academics.PrepareNewSubjectAsync(form!.Subject, cancellationToken);
        if (!subject.IsSuccess)
            return this.ToProblem(subject.Error!);
        var result = await studentImport.PreviewNewCourseAsync(subject.Value!, form.File, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpPost("subjects/with-students")]
    [DisableFormValueBinding]
    [RequestSizeLimit(ImportFormMaxBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = ImportFormMaxBytes, MemoryBufferThreshold = (int)ImportFormMaxBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<CourseWithStudentsResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    public async Task<IActionResult> CreateCourseWithStudents(CancellationToken cancellationToken)
    {
        var (form, problem) = await ReadCourseFormAsync(cancellationToken);
        if (problem is not null)
            return problem;
        var subject = await academics.PrepareNewSubjectAsync(form!.Subject, cancellationToken);
        if (!subject.IsSuccess)
            return this.ToProblem(subject.Error!);
        var result = await studentImport.CreateCourseWithStudentsAsync(subject.Value!, form.File, cancellationToken);
        if (!result.IsSuccess)
            return this.ToProblem(result.Error!);
        var detail = await academics.GetSubjectAsync(subject.Value!.Id.ToString(), cancellationToken);
        return StatusCode(StatusCodes.Status201Created, new CourseWithStudentsResponse(detail.Value!, result.Value!));
    }

    private sealed record CourseForm(SubjectRequest Subject, UploadedFile? File);

    private async Task<(CourseForm? Form, IActionResult? Problem)> ReadCourseFormAsync(CancellationToken cancellationToken)
    {
        if (!Request.HasFormContentType)
            return (null, this.ToProblem(ImportFormError("The request must be multipart/form-data.")));
        IFormCollection form;
        try
        {
            form = await Request.ReadFormAsync(cancellationToken);
        }
        catch (InvalidDataException)
        {
            return (null, this.ToProblem(ImportFormError("The form could not be read.")));
        }

        var file = form.Files.GetFile("file");
        if (file is not null && file.Length > StudentImportRequest.MaxFileBytes)
            return (null, this.PayloadTooLarge($"The file must be at most {StudentImportRequest.MaxFileBytes / (1024 * 1024)} MB."));
        UploadedFile? uploaded = null;
        if (file is not null)
        {
            using var buffer = new MemoryStream((int)file.Length);
            await using (var stream = file.OpenReadStream())
                await stream.CopyToAsync(buffer, cancellationToken);
            uploaded = new UploadedFile(file.FileName, buffer.ToArray());
        }

        var subject = new SubjectRequest(Text(form, "name"), Text(form, "code"), Text(form, "description"),
            Text(form, "academicYear"), Text(form, "semester"));
        return (new CourseForm(subject, uploaded), null);
    }

    private async Task<IActionResult> ImportAsync(string? routeSubjectId, CancellationToken cancellationToken)
    {
        var (request, problem) = await ReadImportFormAsync(routeSubjectId, cancellationToken);
        if (problem is not null)
            return problem;
        var result = await studentImport.ImportAsync(request!, cancellationToken);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : this.ToProblem(result.Error!);
    }

    // Adds (or replaces) a student's identity document: multipart kind (NationalId or CollegeId), number, image.
    [HttpPost("accounts/{id}/identity-documents")]
    [DisableFormValueBinding]
    [RequestSizeLimit(StudentFormMaxBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = StudentFormMaxBytes, MemoryBufferThreshold = (int)StudentFormMaxBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<IdentityDocumentResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> AddIdentityDocument(string id, CancellationToken cancellationToken)
    {
        if (!Request.HasFormContentType)
            return this.ToProblem(FormError("The request must be multipart/form-data."));
        IFormCollection form;
        try
        {
            form = await Request.ReadFormAsync(cancellationToken);
        }
        catch (InvalidDataException)
        {
            return this.ToProblem(FormError("The form could not be read."));
        }

        var image = await ReadImageAsync(form, "image", cancellationToken);
        if (image is { tooLarge: true })
            return this.PayloadTooLarge("The photo must be at most 5 MB.");
        var result = await accountAdminService.AddIdentityDocumentAsync(
            id, new AddIdentityDocumentRequest(Text(form, "kind"), Text(form, "number"), image?.file), cancellationToken);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : this.ToProblem(result.Error!);
    }

    // Sprint 2: a student's registered face. The admin can register or replace it (checked by the AI service like a
    // student's own registration), remove it so the student registers again, and view the photo. All audited.
    [HttpGet("accounts/{id}/face")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<FaceRegistrationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> GetFace(string id, CancellationToken cancellationToken)
    {
        var result = await faces.GetForStudentAsync(id, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToProblem(result.Error!);
    }

    [HttpPost("accounts/{id}/face")]
    [DisableFormValueBinding]
    [RequestSizeLimit(FaceController.PhotoFormMaxBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = FaceController.PhotoFormMaxBytes, MemoryBufferThreshold = (int)FaceController.PhotoFormMaxBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<FaceRegistrationResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> RegisterFace(string id, CancellationToken cancellationToken)
    {
        var (photo, problem) = await FacePhotoForm.ReadAsync(this, cancellationToken);
        if (problem is not null)
            return problem;
        var result = await faces.RegisterForStudentAsync(id, photo, cancellationToken);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : this.ToProblem(result.Error!);
    }

    [HttpDelete("accounts/{id}/face")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> DeleteFace(string id, CancellationToken cancellationToken)
    {
        var result = await faces.DeleteForStudentAsync(id, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToProblem(result.Error!);
    }

    [HttpGet("accounts/{id}/face/image")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> GetFaceImage(string id, CancellationToken cancellationToken)
    {
        var result = await faces.GetImageForStudentAsync(id, cancellationToken);
        if (!result.IsSuccess)
            return this.ToProblem(result.Error!);

        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        return File(result.Value!.Content, result.Value.ContentType);
    }

    private const string SpreadsheetContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    // The workbook (at most 2 MB) plus two ids.
    private const long ImportFormMaxBytes = StudentImportRequest.MaxFileBytes + 64 * 1024;

    // The course comes from the route on the per-course routes, otherwise from the subjectId form field.
    private async Task<(StudentImportRequest? Request, IActionResult? Problem)> ReadImportFormAsync(string? routeSubjectId, CancellationToken cancellationToken)
    {
        if (!Request.HasFormContentType)
            return (null, this.ToProblem(ImportFormError("The request must be multipart/form-data.")));
        IFormCollection form;
        try
        {
            form = await Request.ReadFormAsync(cancellationToken);
        }
        catch (InvalidDataException)
        {
            return (null, this.ToProblem(ImportFormError("The form could not be read.")));
        }

        var file = form.Files.GetFile("file");
        if (file is not null && file.Length > StudentImportRequest.MaxFileBytes)
            return (null, this.PayloadTooLarge($"The file must be at most {StudentImportRequest.MaxFileBytes / (1024 * 1024)} MB."));
        UploadedFile? uploaded = null;
        if (file is not null)
        {
            using var buffer = new MemoryStream((int)file.Length);
            await using (var stream = file.OpenReadStream())
                await stream.CopyToAsync(buffer, cancellationToken);
            uploaded = new UploadedFile(file.FileName, buffer.ToArray());
        }

        return (new StudentImportRequest(uploaded, routeSubjectId ?? Text(form, "subjectId"), Text(form, "groupId")), null);
    }

    private static Application.Common.AppError ImportFormError(string message) =>
        new(Application.Common.ErrorCodes.ValidationFailed, "One or more fields are invalid.",
            new Dictionary<string, string[]> { ["file"] = [message] });

    // Two photos of at most 5 MB plus the text fields.
    private const long StudentFormMaxBytes = 11 * 1024 * 1024;

    private static string? Text(IFormCollection form, string name) =>
        form.TryGetValue(name, out var value) ? value.ToString() : null;

    private static async Task<(UploadedFile? file, bool tooLarge)?> ReadImageAsync(
        IFormCollection form, string name, CancellationToken cancellationToken)
    {
        var file = form.Files.GetFile(name);
        if (file is null)
            return null;
        if (file.Length > IdentityImageInspector.MaxBytes)
            return (null, true);

        using var buffer = new MemoryStream((int)file.Length);
        await using (var stream = file.OpenReadStream())
            await stream.CopyToAsync(buffer, cancellationToken);
        return (new UploadedFile(file.FileName, buffer.ToArray()), false);
    }

    private static Application.Common.AppError FormError(string message) =>
        new(Application.Common.ErrorCodes.ValidationFailed, "One or more fields are invalid.",
            new Dictionary<string, string[]> { ["identity"] = [message] });
}
