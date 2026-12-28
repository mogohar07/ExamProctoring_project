using System.Security.Cryptography;
using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Exams;
using ExamProctoring.Application.Grading;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Exams;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ExamProctoring.Application.Attempts;

// Taking an exam (students, web app only): start or resume, read, autosave answers, submit. The server clock decides
// everything: the deadline is the exam's end time, answers arriving after deadline + grace are refused and the attempt
// is closed (AutoSubmitted). Writes to one attempt are serialized by a row lock on the attempt.
public sealed class AttemptService(
    IAppDbContext db,
    StudentExamService studentExams,
    GradingService grading,
    Proctoring.ProctoringService proctoring,
    Identity.IdentityVerificationService identityVerification,
    AiProctoring.IAiProctoringClient aiProctoring,
    Microsoft.Extensions.Options.IOptions<Proctoring.ProctoringOptions> proctoringOptions,
    IExamSettings settings,
    IClock clock,
    ICurrentUser currentUser,
    ILogger<AttemptService> logger)
{
    private TimeSpan Grace => TimeSpan.FromSeconds(settings.SubmissionGraceSeconds);

    // POST /api/exams/{examId}/attempts. Starts the attempt, or returns the one already in progress.
    public async Task<Result<StudentAttemptResponse>> StartAsync(string examId, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (!Guid.TryParse(examId, out var id) || await studentExams.Visible(me).AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct) is not { } exam)
            return Failure(ExamNotFound());

        var existing = await db.ExamAttempts.AsNoTracking().SingleOrDefaultAsync(a => a.ExamId == id && a.StudentId == me, ct);
        if (existing is not null)
            return await GetAsync(existing.Id.ToString(), ct);

        var now = clock.UtcNow;
        if (exam.PhaseAt(now) == ExamPhase.Open && !await proctoring.HasConsentAsync(id, me, ct))
            return Failure(new AppError(ErrorCodes.ConsentRequired,
                "Consent to proctoring is required before starting this exam (POST /api/exams/{id}/consent)."));
        if (exam.PhaseAt(now) != ExamPhase.Open)
            return Failure(new AppError(ErrorCodes.ExamNotAvailable,
                now < exam.StartsAt ? "The exam has not started yet." : "The exam has ended."));
        // Sprint 2: a passed, unexpired identity check is required to start (not to resume an attempt already started).
        if (studentExams.RequiresIdentityCheck(exam) && !await identityVerification.HasValidVerificationAsync(id, me, now, ct))
            return Failure(new AppError(ErrorCodes.IdentityVerificationRequired,
                aiProctoring.IsEnabled
                    ? "The camera identity check is required before starting this exam (POST /api/exams/{id}/pre-exam)."
                    : "Identity verification is required before starting this exam (POST /api/exams/{id}/identity-verification)."));

        var questions = await db.Questions.AsNoTracking().Where(q => q.ExamId == id).OrderBy(q => q.Position).ToListAsync(ct);
        if (questions.Count == 0)
            return Failure(new AppError(ErrorCodes.ExamNotAvailable, "The exam has no questions."));
        var order = questions.Select(q => q.Id).ToList();
        if (exam.RandomizeQuestions)
            Shuffle(order);

        string? optionOrder = null;
        if (exam.RandomizeOptions)
        {
            var questionIds = questions.Where(q => q.Type == QuestionType.Mcq).Select(q => q.Id).ToList();
            var options = await db.QuestionOptions.AsNoTracking().Where(o => questionIds.Contains(o.QuestionId)).ToListAsync(ct);
            optionOrder = string.Join(';', questionIds.Select(q =>
            {
                var ids = options.Where(o => o.QuestionId == q).OrderBy(o => o.Position).Select(o => o.Id).ToList();
                Shuffle(ids);
                return $"{q}:{string.Join(',', ids)}";
            }));
        }

        var attempt = new ExamAttempt
        {
            ExamId = id,
            StudentId = me,
            StartedAt = now,
            LastHeartbeatAt = now,
            Deadline = exam.EndsAt,
            QuestionOrder = string.Join(',', order),
            OptionOrder = optionOrder,
            ClientKind = currentUser.ClientKind ?? string.Empty,
        };
        db.ExamAttempts.Add(attempt);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // A concurrent start of the same exam won the unique (ExamId, StudentId) index: resume that attempt.
            var winner = await db.ExamAttempts.AsNoTracking().SingleOrDefaultAsync(a => a.ExamId == id && a.StudentId == me, CancellationToken.None);
            if (winner is null)
                throw;
            return await GetAsync(winner.Id.ToString(), ct);
        }

        logger.LogInformation("Student {StudentId} started attempt {AttemptId} of exam {ExamId}.", me, attempt.Id, id);
        return await GetAsync(attempt.Id.ToString(), ct);
    }

    // GET /api/attempts/{id}: the questions in this attempt's order, the saved answers and the server time.
    public async Task<Result<StudentAttemptResponse>> GetAsync(string attemptId, CancellationToken ct)
    {
        if (await OwnAttemptAsync(attemptId, ct) is not { } attempt)
            return Failure(AttemptNotFound());
        attempt = await CloseIfExpiredAsync(attempt, ct);

        var exam = await db.Exams.AsNoTracking().SingleAsync(e => e.Id == attempt.ExamId, ct);
        var order = ParseOrder(attempt.QuestionOrder);
        var questions = await db.Questions.AsNoTracking().Where(q => q.ExamId == exam.Id).ToDictionaryAsync(q => q.Id, ct);
        var options = await db.QuestionOptions.AsNoTracking().Where(o => questions.Keys.Contains(o.QuestionId)).ToListAsync(ct);
        var tests = await db.CodeTestCases.AsNoTracking().Where(t => questions.Keys.Contains(t.QuestionId) && !t.IsHidden).ToListAsync(ct);
        var answers = await db.AttemptAnswers.AsNoTracking().Where(a => a.AttemptId == attempt.Id).ToDictionaryAsync(a => a.QuestionId, ct);
        var optionOrder = ParseOptionOrder(attempt.OptionOrder);

        var views = new List<StudentQuestionView>();
        for (var position = 0; position < order.Count; position++)
        {
            if (!questions.TryGetValue(order[position], out var q))
                continue;
            var questionOptions = options.Where(o => o.QuestionId == q.Id).OrderBy(o => o.Position).ToList();
            if (optionOrder.TryGetValue(q.Id, out var shuffled))
                questionOptions = [.. questionOptions.OrderBy(o => shuffled.IndexOf(o.Id) is var i && i < 0 ? int.MaxValue : i)];
            answers.TryGetValue(q.Id, out var answer);
            var isCode = q.Type == QuestionType.Code;
            views.Add(new StudentQuestionView(
                q.Id, position + 1, q.Type.ToString(), q.Text, q.Marks ?? 0,
                q.Type == QuestionType.Mcq && QuestionRules.AllowsMultipleAnswers(questionOptions),
                [.. questionOptions.Select(o => new StudentOptionView(o.Id, o.Text))],
                !exam.AllowBackNavigation && position < attempt.FurthestPosition,
                answer is null ? null : new StudentAnswerView(ParseIds(answer.SelectedOptionIds), answer.TextAnswer, answer.Code, answer.Language, answer.Revision, answer.SavedAt))
            {
                Languages = isCode ? QuestionResponse.SplitLanguages(q.CodeLanguages) : null,
                DefaultLanguage = isCode ? q.DefaultLanguage : null,
                AutoCompletionEnabled = isCode ? q.AutoCompletionEnabled : null,
                StarterCode = isCode ? q.StarterCode : null,
                TimeLimitSeconds = isCode ? q.CodeTimeLimitSeconds ?? settings.DefaultCodeTimeLimitSeconds : null,
                ExampleTests = isCode ? [.. tests.Where(t => t.QuestionId == q.Id).OrderBy(t => t.Position).Select(t => new StudentTestCaseView(t.Input, t.ExpectedOutput))] : null,
            });
        }

        var now = clock.UtcNow;
        return Result<StudentAttemptResponse>.Success(new StudentAttemptResponse(
            attempt.Id, exam.Id, exam.Title, exam.Instructions, attempt.Status.ToString(), attempt.StartedAt, attempt.Deadline, now,
            Remaining(attempt, now), attempt.SubmittedAt, exam.AllowBackNavigation, attempt.CurrentPosition + 1, views)
        {
            WarningCount = attempt.WarningCount,
            WarningLimit = exam.WarningLimit,
            HeartbeatIntervalSeconds = proctoringOptions.Value.HeartbeatIntervalSeconds,
            AiMonitoring = aiProctoring.IsEnabled && attempt.Status == AttemptStatus.InProgress,
        });
    }

    // GET /api/attempts/{id}/time: a cheap call for the countdown to stay in sync with the server.
    public async Task<Result<AttemptTimeResponse>> GetTimeAsync(string attemptId, CancellationToken ct)
    {
        if (await OwnAttemptAsync(attemptId, ct) is not { } attempt)
            return Result<AttemptTimeResponse>.Failure(AttemptNotFound());
        attempt = await CloseIfExpiredAsync(attempt, ct);
        var now = clock.UtcNow;
        return Result<AttemptTimeResponse>.Success(new AttemptTimeResponse(attempt.Id, attempt.Status.ToString(), now, attempt.Deadline, Remaining(attempt, now), attempt.SubmittedAt));
    }

    // PUT /api/attempts/{id}/answers/{questionId}: saves (replaces) one answer. Used for autosave.
    public async Task<Result<SaveAnswerResponse>> SaveAnswerAsync(string attemptId, string questionId, SaveAnswerRequest request, CancellationToken ct)
    {
        if (await OwnAttemptAsync(attemptId, ct) is not { } attempt)
            return Result<SaveAnswerResponse>.Failure(AttemptNotFound());
        if (!Guid.TryParse(questionId, out var qid))
            return Result<SaveAnswerResponse>.Failure(QuestionNotFound());

        var order = ParseOrder(attempt.QuestionOrder);
        var position = order.IndexOf(qid);
        if (position < 0)
            return Result<SaveAnswerResponse>.Failure(QuestionNotFound());

        var question = await db.Questions.AsNoTracking().SingleAsync(q => q.Id == qid, ct);
        var options = await db.QuestionOptions.AsNoTracking().Where(o => o.QuestionId == qid).ToListAsync(ct);
        var (problem, selected) = ValidateAnswer(question, options, request);
        if (problem is not null)
            return Result<SaveAnswerResponse>.Failure(problem);

        var now = clock.UtcNow;
        var exam = await db.Exams.AsNoTracking().SingleAsync(e => e.Id == attempt.ExamId, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockOpenAttemptAsync(attempt.Id, now, ct))
        {
            await transaction.RollbackAsync(CancellationToken.None);
            await CloseIfExpiredAsync(attempt, ct);
            return Result<SaveAnswerResponse>.Failure(AttemptClosed());
        }

        var locked = await db.ExamAttempts.SingleAsync(a => a.Id == attempt.Id, ct);
        if (!exam.AllowBackNavigation && position < locked.FurthestPosition)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Result<SaveAnswerResponse>.Failure(new AppError(ErrorCodes.BackNavigationDisabled,
                "This exam does not allow going back to earlier questions."));
        }

        var answer = await db.AttemptAnswers.SingleOrDefaultAsync(a => a.AttemptId == attempt.Id && a.QuestionId == qid, ct);
        if (answer is not null && request.Revision is { } revision && revision < answer.Revision)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Result<SaveAnswerResponse>.Success(new SaveAnswerResponse(qid, answer.Revision, answer.SavedAt, Stale: true, Remaining(locked, now)));
        }

        if (answer is null)
        {
            answer = new AttemptAnswer { AttemptId = attempt.Id, QuestionId = qid };
            db.AttemptAnswers.Add(answer);
        }

        answer.SelectedOptionIds = question.Type == QuestionType.Mcq ? string.Join(',', selected) : null;
        answer.TextAnswer = question.Type == QuestionType.Essay ? request.Text : null;
        answer.Code = question.Type == QuestionType.Code ? request.Code : null;
        answer.Language = question.Type == QuestionType.Code ? request.Language : null;
        answer.SavedAt = now;
        answer.Revision = request.Revision ?? answer.Revision + 1;
        locked.FurthestPosition = Math.Max(locked.FurthestPosition, position);
        locked.CurrentPosition = position;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return Result<SaveAnswerResponse>.Success(new SaveAnswerResponse(qid, answer.Revision, now, Stale: false, Remaining(locked, now)));
    }

    // PUT /api/attempts/{id}/progress: the question the student is on now.
    public async Task<Result<AttemptTimeResponse>> SaveProgressAsync(string attemptId, SaveProgressRequest request, CancellationToken ct)
    {
        if (await OwnAttemptAsync(attemptId, ct) is not { } attempt)
            return Result<AttemptTimeResponse>.Failure(AttemptNotFound());
        var count = ParseOrder(attempt.QuestionOrder).Count;
        if (request.Position is not { } oneBased || oneBased < 1 || oneBased > count)
            return Result<AttemptTimeResponse>.Failure(Field("position", $"Position must be between 1 and {count}."));
        var position = oneBased - 1;

        var now = clock.UtcNow;
        var allowBack = await db.Exams.Where(e => e.Id == attempt.ExamId).Select(e => e.AllowBackNavigation).SingleAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockOpenAttemptAsync(attempt.Id, now, ct))
        {
            await transaction.RollbackAsync(CancellationToken.None);
            await CloseIfExpiredAsync(attempt, ct);
            return Result<AttemptTimeResponse>.Failure(AttemptClosed());
        }

        var locked = await db.ExamAttempts.SingleAsync(a => a.Id == attempt.Id, ct);
        if (!allowBack && position < locked.FurthestPosition)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Result<AttemptTimeResponse>.Failure(new AppError(ErrorCodes.BackNavigationDisabled,
                "This exam does not allow going back to earlier questions."));
        }

        locked.CurrentPosition = position;
        locked.FurthestPosition = Math.Max(locked.FurthestPosition, position);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Result<AttemptTimeResponse>.Success(new AttemptTimeResponse(locked.Id, locked.Status.ToString(), now, locked.Deadline, Remaining(locked, now), locked.SubmittedAt));
    }

    // POST /api/attempts/{id}/submit. Submitting twice is harmless (the first submission stands).
    public async Task<Result<AttemptTimeResponse>> SubmitAsync(string attemptId, CancellationToken ct)
    {
        if (await OwnAttemptAsync(attemptId, ct) is not { } attempt)
            return Result<AttemptTimeResponse>.Failure(AttemptNotFound());

        var now = clock.UtcNow;
        var cutoff = now - Grace;
        var submitted = await db.ExamAttempts
            .Where(a => a.Id == attempt.Id && a.Status == AttemptStatus.InProgress && a.Deadline >= cutoff)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Status, AttemptStatus.Submitted)
                .SetProperty(a => a.SubmittedAt, now)
                .SetProperty(a => a.GradingStatus, GradingStatus.Pending), ct);
        if (submitted > 0)
        {
            logger.LogInformation("Student {StudentId} submitted attempt {AttemptId}.", currentUser.UserId, attempt.Id);
            await AiProctoring.AiSessionStops.RequestForAttemptAsync(db, attempt.Id, AiProctoring.AiSessionStops.ExamSubmitted, now, ct);
            await grading.AutoGradeAsync(attempt.Id, ct);
        }
        else
        {
            await CloseIfExpiredAsync(attempt, ct);
        }

        var time = await GetTimeAsync(attempt.Id.ToString(), ct);
        if (!time.IsSuccess)
            return time;
        // Results are visible only after the instructor's release (U-11), so on submit this is false unless the exam's results
        // were already released and the attempt is graded.
        var available = await db.Exams.AnyAsync(e => e.Id == attempt.ExamId && e.ResultsPublishedAt != null, ct)
            && await db.ExamAttempts.AnyAsync(a => a.Id == attempt.Id && a.Status != AttemptStatus.InProgress && a.GradingStatus == GradingStatus.Graded, ct);
        return Result<AttemptTimeResponse>.Success(time.Value! with { ResultAvailable = available });
    }

    // Closes every attempt whose deadline + grace has passed (background job). Returns how many were closed.
    public async Task<int> CloseExpiredAttemptsAsync(CancellationToken ct)
    {
        var cutoff = clock.UtcNow - Grace;
        var expired = await db.ExamAttempts.Where(a => a.Status == AttemptStatus.InProgress && a.Deadline < cutoff)
            .Select(a => a.Id).Take(500).ToListAsync(ct);
        foreach (var id in expired)
        {
            if (await AutoSubmitAsync(id, ct))
                await grading.AutoGradeAsync(id, ct);
        }

        return expired.Count;
    }

    private async Task<ExamAttempt> CloseIfExpiredAsync(ExamAttempt attempt, CancellationToken ct)
    {
        if (attempt.Status != AttemptStatus.InProgress || clock.UtcNow <= attempt.Deadline + Grace)
            return attempt;
        if (await AutoSubmitAsync(attempt.Id, ct))
            await grading.AutoGradeAsync(attempt.Id, ct);
        return await db.ExamAttempts.AsNoTracking().SingleAsync(a => a.Id == attempt.Id, ct);
    }

    private async Task<bool> AutoSubmitAsync(Guid attemptId, CancellationToken ct)
    {
        var closed = await db.ExamAttempts.Where(a => a.Id == attemptId && a.Status == AttemptStatus.InProgress)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Status, AttemptStatus.AutoSubmitted)
                .SetProperty(a => a.SubmittedAt, a => a.Deadline)
                .SetProperty(a => a.GradingStatus, GradingStatus.Pending), ct) > 0;
        // The exam camera stops too (the background job calls the AI service).
        if (closed)
            await AiProctoring.AiSessionStops.RequestForAttemptAsync(db, attemptId, AiProctoring.AiSessionStops.TimeUp, clock.UtcNow, ct);
        return closed;
    }

    // The attempt row lock, taken only while the attempt still accepts answers.
    private async Task<bool> LockOpenAttemptAsync(Guid attemptId, DateTimeOffset now, CancellationToken ct)
    {
        var cutoff = now - Grace;
        return await db.ExamAttempts
            .Where(a => a.Id == attemptId && a.Status == AttemptStatus.InProgress && a.Deadline >= cutoff)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.FurthestPosition, a => a.FurthestPosition), ct) > 0;
    }

    private (AppError? Problem, List<Guid> Selected) ValidateAnswer(Question question, List<QuestionOption> options, SaveAnswerRequest request)
    {
        var selected = new List<Guid>();
        switch (question.Type)
        {
            case QuestionType.Mcq:
                foreach (var raw in request.SelectedOptionIds ?? [])
                {
                    if (!Guid.TryParse(raw, out var optionId) || options.All(o => o.Id != optionId))
                        return (Field("selectedOptionIds", "Every selected option must be an option of this question."), selected);
                    if (!selected.Contains(optionId))
                        selected.Add(optionId);
                }
                if (!QuestionRules.AllowsMultipleAnswers(options) && selected.Count > 1)
                    return (Field("selectedOptionIds", "Choose one option."), selected);
                break;
            case QuestionType.Essay:
                if (request.Text is { Length: > AttemptAnswer.TextMaxLength })
                    return (Field("text", $"The answer must be at most {AttemptAnswer.TextMaxLength} characters."), selected);
                break;
            case QuestionType.Code:
                if (request.Code is { Length: > AttemptAnswer.CodeMaxLength })
                    return (Field("code", $"The code must be at most {AttemptAnswer.CodeMaxLength} characters."), selected);
                var languages = QuestionResponse.SplitLanguages(question.CodeLanguages);
                if (request.Code is not null && (request.Language is null || !languages.Contains(request.Language)))
                    return (Field("language", $"Language must be one of: {string.Join(", ", languages)}."), selected);
                break;
        }

        if (request.Revision is < 0)
            return (Field("revision", "Revision must be 0 or greater."), selected);
        return (null, selected);
    }

    // The caller's attempt, only while the exam is still in their audience (the exam's access mode): a student removed
    // from the audience can no longer resume, answer or submit. Released results stay readable (GradingService).
    private async Task<ExamAttempt?> OwnAttemptAsync(string attemptId, CancellationToken ct)
    {
        if (!Guid.TryParse(attemptId, out var id))
            return null;
        var me = currentUser.UserId;
        var visible = studentExams.Visible(me);
        return await db.ExamAttempts.AsNoTracking()
            .SingleOrDefaultAsync(a => a.Id == id && a.StudentId == me && visible.Any(e => e.Id == a.ExamId), ct);
    }

    private int Remaining(ExamAttempt attempt, DateTimeOffset now) =>
        attempt.Status == AttemptStatus.InProgress ? Math.Max(0, (int)Math.Ceiling((attempt.Deadline - now).TotalSeconds)) : 0;

    internal static List<Guid> ParseOrder(string order) => ParseIds(order);

    private static List<Guid> ParseIds(string? csv) =>
        string.IsNullOrEmpty(csv) ? [] : [.. csv.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse)];

    private static Dictionary<Guid, List<Guid>> ParseOptionOrder(string? value)
    {
        var result = new Dictionary<Guid, List<Guid>>();
        if (string.IsNullOrEmpty(value))
            return result;
        foreach (var part in value.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var pieces = part.Split(':');
            result[Guid.Parse(pieces[0])] = ParseIds(pieces.Length > 1 ? pieces[1] : null);
        }

        return result;
    }

    private static void Shuffle(List<Guid> items)
    {
        for (var i = items.Count - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }

    private static Result<StudentAttemptResponse> Failure(AppError error) => Result<StudentAttemptResponse>.Failure(error);

    private static AppError Field(string field, string message) =>
        new(ErrorCodes.ValidationFailed, "One or more fields are invalid.", new Dictionary<string, string[]> { [field] = [message] });

    private static AppError ExamNotFound() => new(ErrorCodes.ExamNotFound, "The exam was not found.");

    private static AppError AttemptNotFound() => new(ErrorCodes.AttemptNotFound, "The attempt was not found.");

    private static AppError QuestionNotFound() => new(ErrorCodes.QuestionNotFound, "The question is not part of this attempt.");

    private static AppError AttemptClosed() => new(ErrorCodes.AttemptClosed, "The attempt is closed: it was submitted or its time is over.");
}
