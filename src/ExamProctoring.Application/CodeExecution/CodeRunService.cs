using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Attempts;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Exams;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Exams;
using Microsoft.EntityFrameworkCore;

namespace ExamProctoring.Application.CodeExecution;

public sealed record CodeRunRequestBody(string? Code, string? Language);

public sealed record CodeTestRunView(
    int Position, string Input, string ExpectedOutput, string? ActualOutput, bool Passed, string Outcome, string? Error, decimal? TimeSeconds)
{
    // Instructor runs only: whether the test is hidden from students.
    public bool? IsHidden { get; init; }
}

public sealed record CodeRunResponse(Guid QuestionId, string Language, int Passed, int Total, IReadOnlyList<CodeTestRunView> Tests);

public sealed record CodeExecutionStatusResponse(bool Enabled, string Provider, IReadOnlyList<string> Languages);

// Running code on demand: a student tries an answer against the question's visible example tests (website, open attempt
// only), and an instructor checks a question's tests, hidden ones included. The code runs in the code-execution service.
public sealed class CodeRunService(
    IAppDbContext db, CodeEvaluator evaluator, IExamSettings settings, IClock clock, ICurrentUser currentUser, Exams.ExamAssignmentService assignments)
{
    public CodeExecutionStatusResponse Status() =>
        new(evaluator.IsEnabled, evaluator.Provider, evaluator.IsEnabled ? CodeLanguages.All : []);

    // POST /api/attempts/{id}/answers/{questionId}/run
    public async Task<Result<CodeRunResponse>> RunForStudentAsync(string attemptId, string questionId, CodeRunRequestBody request, CancellationToken ct)
    {
        if (!Guid.TryParse(attemptId, out var aid)
            || await db.ExamAttempts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == aid && a.StudentId == currentUser.UserId
                && assignments.ExamsAssignedTo(currentUser.UserId).Any(e => e.Id == a.ExamId), ct) is not { } attempt)
            return Result<CodeRunResponse>.Failure(new AppError(ErrorCodes.AttemptNotFound, "The attempt was not found."));
        if (!Guid.TryParse(questionId, out var qid) || !AttemptService.ParseOrder(attempt.QuestionOrder).Contains(qid)
            || await db.Questions.AsNoTracking().SingleOrDefaultAsync(q => q.Id == qid && q.Type == QuestionType.Code, ct) is not { } question)
            return Result<CodeRunResponse>.Failure(new AppError(ErrorCodes.QuestionNotFound, "The code question is not part of this attempt."));
        if (!attempt.IsOpenAt(clock.UtcNow, TimeSpan.FromSeconds(settings.SubmissionGraceSeconds)))
            return Result<CodeRunResponse>.Failure(new AppError(ErrorCodes.AttemptClosed, "The attempt is closed: it was submitted or its time is over."));

        var tests = await db.CodeTestCases.AsNoTracking().Where(t => t.QuestionId == qid && !t.IsHidden).OrderBy(t => t.Position).ToListAsync(ct);
        return await RunAsync(question, request, tests, showHidden: false, ct);
    }

    // POST /api/questions/{id}/run (the exam's owner)
    public async Task<Result<CodeRunResponse>> RunForInstructorAsync(string questionId, CodeRunRequestBody request, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (!Guid.TryParse(questionId, out var qid)
            || await (from q in db.Questions.AsNoTracking()
                      join e in db.Exams.ManagedBy(db, me).AsNoTracking() on q.ExamId equals e.Id
                      where q.Id == qid
                      select q).SingleOrDefaultAsync(ct) is not { } question)
            return Result<CodeRunResponse>.Failure(new AppError(ErrorCodes.QuestionNotFound, "The question was not found."));
        if (question.Type != QuestionType.Code)
            return Result<CodeRunResponse>.Failure(Field("questionId", "Only code questions can be run."));

        var tests = await db.CodeTestCases.AsNoTracking().Where(t => t.QuestionId == qid).OrderBy(t => t.Position).ToListAsync(ct);
        return await RunAsync(question, request, tests, showHidden: true, ct);
    }

    private async Task<Result<CodeRunResponse>> RunAsync(Question question, CodeRunRequestBody request, List<CodeTestCase> tests, bool showHidden, CancellationToken ct)
    {
        var languages = QuestionResponse.SplitLanguages(question.CodeLanguages);
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Code))
            errors["code"] = ["Write some code to run."];
        else if (request.Code.Length > AttemptAnswer.CodeMaxLength)
            errors["code"] = [$"The code must be at most {AttemptAnswer.CodeMaxLength} characters."];
        if (request.Language is null || !languages.Contains(request.Language))
            errors["language"] = [$"Language must be one of: {string.Join(", ", languages)}."];
        if (errors.Count > 0)
            return Result<CodeRunResponse>.Failure(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors));
        if (!evaluator.IsEnabled)
            return Result<CodeRunResponse>.Failure(Unavailable());
        if (tests.Count == 0)
            return Result<CodeRunResponse>.Success(new CodeRunResponse(question.Id, request.Language!, 0, 0, []));

        IReadOnlyList<CodeEvaluator.TestRun> runs;
        try
        {
            runs = await evaluator.RunAsync(request.Language!, request.Code!, tests, question.CodeTimeLimitSeconds ?? settings.DefaultCodeTimeLimitSeconds, ct);
        }
        catch (Exception exception) when (exception is CodeRunnerUnavailableException or HttpRequestException
                                          || (exception is TaskCanceledException && !ct.IsCancellationRequested))
        {
            return Result<CodeRunResponse>.Failure(Unavailable());
        }

        var views = runs.Select(r => new CodeTestRunView(r.Test.Position, r.Test.Input, r.Test.ExpectedOutput, CodeEvaluator.Shorten(r.Result.Stdout), r.Passed,
            r.Result.Outcome.ToString(), CodeEvaluator.Shorten(r.Result.CompileOutput ?? r.Result.Stderr), r.Result.TimeSeconds)
        {
            IsHidden = showHidden ? r.Test.IsHidden : null,
        }).ToList();
        return Result<CodeRunResponse>.Success(new CodeRunResponse(question.Id, request.Language!, views.Count(v => v.Passed), views.Count, views));
    }

    private static AppError Unavailable() =>
        new(ErrorCodes.CodeExecutionUnavailable, "Running code is not available: no code-execution service is configured or it is not reachable.");

    private static AppError Field(string field, string message) =>
        new(ErrorCodes.ValidationFailed, "One or more fields are invalid.", new Dictionary<string, string[]> { [field] = [message] });
}
