using System.Globalization;
using System.Text;
using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Attempts;
using ExamProctoring.Application.Audit;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Exams;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Exams;
using Microsoft.EntityFrameworkCore;

namespace ExamProctoring.Application.Grading;

// The instructor's side of attempts: list, review, mark answers, release results, report. Only the exam's owner; another
// instructor's exam or attempt answers 404, as everywhere else.
public sealed class InstructorGradingService(
    IAppDbContext db,
    AttemptService attempts,
    ExamAssignmentService assignments,
    AuditTrail audit,
    IClock clock,
    ICurrentUser currentUser,
    Notifications.NotificationService notifications)
{
    // GET /api/exams/{id}/attempts
    public async Task<Result<InstructorAttemptListResponse>> ListAsync(string examId, CancellationToken ct)
    {
        if (await OwnExamAsync(examId, ct) is not { } exam)
            return Result<InstructorAttemptListResponse>.Failure(ExamNotFound());
        await attempts.CloseExpiredAttemptsAsync(ct);

        var maxScore = await MaxScoreAsync(exam.Id, ct);
        var rows = await (from a in db.ExamAttempts.AsNoTracking()
                          join u in db.Users.AsNoTracking() on a.StudentId equals u.Id
                          where a.ExamId == exam.Id
                          orderby u.FullName, a.Id
                          select new { Attempt = a, u.FullName, u.Email }).ToListAsync(ct);
        var ids = rows.Select(r => r.Attempt.Id).ToList();
        var toGrade = await db.AttemptAnswers.Where(x => ids.Contains(x.AttemptId) && x.AwardedMarks == null)
            .GroupBy(x => x.AttemptId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);

        var items = rows.Select(r => Summary(r.Attempt, r.FullName, r.Email ?? string.Empty, maxScore, toGrade.GetValueOrDefault(r.Attempt.Id))).ToList();
        return Result<InstructorAttemptListResponse>.Success(new InstructorAttemptListResponse(exam.Id, exam.Title, exam.ResultsPublishedAt, items));
    }

    // GET /api/attempts/{id}/review: every question with the correct options, the student's answer and its score.
    public async Task<Result<AttemptReviewResponse>> ReviewAsync(string attemptId, CancellationToken ct)
    {
        if (await OwnAttemptAsync(attemptId, ct) is not { } found)
            return Result<AttemptReviewResponse>.Failure(AttemptNotFound());
        var (attempt, exam) = found;

        var order = AttemptService.ParseOrder(attempt.QuestionOrder);
        var questions = await db.Questions.AsNoTracking().Where(q => q.ExamId == exam.Id).ToDictionaryAsync(q => q.Id, ct);
        var options = await db.QuestionOptions.AsNoTracking().Where(o => questions.Keys.Contains(o.QuestionId)).ToListAsync(ct);
        var tests = await db.CodeTestCases.AsNoTracking().Where(t => questions.Keys.Contains(t.QuestionId)).ToListAsync(ct);
        var answers = await db.AttemptAnswers.AsNoTracking().Where(a => a.AttemptId == attempt.Id).ToDictionaryAsync(a => a.QuestionId, ct);
        var student = await db.Users.AsNoTracking().Where(u => u.Id == attempt.StudentId).Select(u => new { u.FullName, u.Email }).SingleAsync(ct);

        var list = new List<ReviewAnswer>();
        foreach (var (questionId, index) in order.Select((id, i) => (id, i)))
        {
            if (!questions.TryGetValue(questionId, out var q))
                continue;
            answers.TryGetValue(q.Id, out var answer);
            var selected = ParseIds(answer?.SelectedOptionIds);
            list.Add(new ReviewAnswer(
                q.Id, index + 1, q.Type.ToString(), q.Text, q.Marks ?? 0, q.ModelAnswer,
                [.. options.Where(o => o.QuestionId == q.Id).OrderBy(o => o.Position).Select(o => new ReviewOption(o.Id, o.Text, o.IsCorrect, selected.Contains(o.Id)))],
                answer?.TextAnswer, answer?.Code, answer?.Language, answer?.SavedAt, answer?.AutoScore, answer?.AwardedMarks, answer?.Feedback, answer?.GradedAt,
                attempt.Status != AttemptStatus.InProgress && answer?.AwardedMarks is null)
            {
                Tests = q.Type == QuestionType.Code
                    ? [.. tests.Where(t => t.QuestionId == q.Id).OrderBy(t => t.Position).Select(t => new ReviewTestCase(t.Input, t.ExpectedOutput, t.IsHidden, t.Weight))]
                    : null,
                CodeGradingStatus = answer?.CodeGradingStatus,
                CodeTestsPassed = answer?.CodeTestsPassed,
                CodeTestsTotal = answer?.CodeTestsTotal,
            });
        }

        var summary = Summary(attempt, student.FullName, student.Email ?? string.Empty, list.Sum(a => a.Marks), list.Count(a => a.NeedsGrading));
        return Result<AttemptReviewResponse>.Success(new AttemptReviewResponse(summary, exam.Id, exam.Title, list));
    }

    // PUT /api/attempts/{id}/answers/{questionId}/marks: the instructor's score (and feedback) for one answer. Replaces an
    // automatic score too, so a wrongly keyed MCQ can be corrected. Audited.
    public async Task<Result<MarkAnswerResponse>> MarkAsync(string attemptId, string questionId, MarkAnswerRequest request, CancellationToken ct)
    {
        if (await OwnAttemptAsync(attemptId, ct) is not { } found)
            return Result<MarkAnswerResponse>.Failure(AttemptNotFound());
        var (attempt, _) = found;
        var order = AttemptService.ParseOrder(attempt.QuestionOrder);
        if (!Guid.TryParse(questionId, out var qid) || !order.Contains(qid)
            || await db.Questions.AsNoTracking().SingleOrDefaultAsync(q => q.Id == qid, ct) is not { } question)
            return Result<MarkAnswerResponse>.Failure(new AppError(ErrorCodes.QuestionNotFound, "The question is not part of this attempt."));
        if (attempt.Status == AttemptStatus.InProgress)
            return Result<MarkAnswerResponse>.Failure(new AppError(ErrorCodes.AttemptNotSubmitted, "The attempt has not been submitted yet."));

        var max = question.Marks ?? 0;
        var errors = new Dictionary<string, string[]>();
        if (request.Marks is not { } marks || marks < 0 || marks > max || decimal.Round(marks, 2) != marks)
            errors["marks"] = [$"Marks must be between 0 and {max.ToString(CultureInfo.InvariantCulture)}, with at most 2 decimals."];
        if (request.Feedback is { Length: > AttemptAnswer.FeedbackMaxLength })
            errors["feedback"] = [$"Feedback must be at most {AttemptAnswer.FeedbackMaxLength} characters."];
        if (errors.Count > 0)
            return Result<MarkAnswerResponse>.Failure(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors));

        var now = clock.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serializes marking of one attempt (two instructors' tabs) so the total is always the sum of the answers.
        await db.ExamAttempts.Where(a => a.Id == attempt.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.FurthestPosition, a => a.FurthestPosition), ct);
        var tracked = await db.ExamAttempts.SingleAsync(a => a.Id == attempt.Id, ct);
        var answers = await db.AttemptAnswers.Where(a => a.AttemptId == attempt.Id).ToListAsync(ct);
        var answer = answers.SingleOrDefault(a => a.QuestionId == qid);
        if (answer is null)
        {
            answer = new AttemptAnswer { AttemptId = attempt.Id, QuestionId = qid, SavedAt = tracked.SubmittedAt ?? now };
            db.AttemptAnswers.Add(answer);
            answers.Add(answer);
        }

        var previous = answer.AwardedMarks;
        answer.AwardedMarks = request.Marks!.Value;
        answer.Feedback = string.IsNullOrWhiteSpace(request.Feedback) ? null : request.Feedback.Trim();
        answer.GradedById = currentUser.UserId;
        answer.GradedAt = now;

        var questionIds = await db.Questions.Where(q => q.ExamId == tracked.ExamId).Select(q => q.Id).ToListAsync(ct);
        GradingService.UpdateTotal(tracked, answers.Where(a => order.Contains(a.QuestionId) && questionIds.Contains(a.QuestionId))
            .Concat(order.Where(id => questionIds.Contains(id) && answers.All(a => a.QuestionId != id)).Select(_ => new AttemptAnswer())), now);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(AuditActions.GradeAnswer, "attempt", tracked.Id.ToString(),
            $"question={qid}, marks={Format(previous)}->{Format(answer.AwardedMarks)}", ct);
        await transaction.CommitAsync(ct);

        return Result<MarkAnswerResponse>.Success(new MarkAnswerResponse(tracked.Id, qid, answer.AwardedMarks!.Value, answer.Feedback,
            tracked.GradingStatus.ToString(), tracked.TotalScore));
    }

    // POST /api/exams/{id}/results/release: students can see their results. Only after the exam has ended and every attempt
    // is fully graded. Releasing again changes nothing.
    public async Task<Result<ResultsReleaseResponse>> ReleaseAsync(string examId, CancellationToken ct)
    {
        if (await OwnExamAsync(examId, ct) is not { } exam)
            return Result<ResultsReleaseResponse>.Failure(ExamNotFound());
        var now = clock.UtcNow;
        if (exam.Status != ExamStatus.Published || now < exam.EndsAt)
            return Result<ResultsReleaseResponse>.Failure(new AppError(ErrorCodes.ResultsNotReady, "Results can be released only after a published exam has ended."));

        await attempts.CloseExpiredAttemptsAsync(ct);
        var notGraded = await db.ExamAttempts.CountAsync(a => a.ExamId == exam.Id && a.GradingStatus != GradingStatus.Graded, ct);
        if (notGraded > 0)
            return Result<ResultsReleaseResponse>.Failure(new AppError(ErrorCodes.ResultsNotReady,
                $"{notGraded} attempt(s) still have answers to grade (or are still open)."));

        var released = exam.ResultsPublishedAt ?? now;
        if (exam.ResultsPublishedAt is null)
        {
            // Only the request that sets it audits and notifies (two concurrent releases set it once).
            var first = await db.Exams.Where(e => e.Id == exam.Id && e.ResultsPublishedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.ResultsPublishedAt, now), ct) > 0;
            released = await db.Exams.Where(e => e.Id == exam.Id).Select(e => e.ResultsPublishedAt!.Value).SingleAsync(ct);
            if (first)
            {
                await audit.WriteAsync(AuditActions.ReleaseResults, "exam", exam.Id.ToString(), null, ct);
                await notifications.ResultsReleasedAsync(exam);
            }
        }

        var count = await db.ExamAttempts.CountAsync(a => a.ExamId == exam.Id, ct);
        return Result<ResultsReleaseResponse>.Success(new ResultsReleaseResponse(exam.Id, released, count));
    }

    // GET /api/exams/{id}/report
    public async Task<Result<ExamReportResponse>> ReportAsync(string examId, CancellationToken ct)
    {
        if (await OwnExamAsync(examId, ct) is not { } exam)
            return Result<ExamReportResponse>.Failure(ExamNotFound());
        await attempts.CloseExpiredAttemptsAsync(ct);

        var questions = await db.Questions.AsNoTracking().Where(q => q.ExamId == exam.Id).OrderBy(q => q.Position).ToListAsync(ct);
        var maxScore = questions.Sum(q => q.Marks ?? 0);
        var rows = await db.ExamAttempts.AsNoTracking().Where(a => a.ExamId == exam.Id).ToListAsync(ct);
        var closedIds = rows.Where(a => a.Status != AttemptStatus.InProgress).Select(a => a.Id).ToList();
        var answers = await db.AttemptAnswers.AsNoTracking().Where(a => closedIds.Contains(a.AttemptId)).ToListAsync(ct);
        var graded = rows.Where(a => a.GradingStatus == GradingStatus.Graded && a.TotalScore is not null).Select(a => a.TotalScore!.Value).ToList();

        int? passed = exam.PassMarkPercent is { } pass && maxScore > 0 ? graded.Count(s => s * 100 / maxScore >= pass) : null;
        var stats = questions.Select(q =>
        {
            var forQuestion = answers.Where(a => a.QuestionId == q.Id).ToList();
            var scored = forQuestion.Where(a => a.AwardedMarks is not null).Select(a => a.AwardedMarks!.Value).ToList();
            var answered = forQuestion.Count(a => !string.IsNullOrEmpty(a.SelectedOptionIds) || !string.IsNullOrWhiteSpace(a.TextAnswer) || !string.IsNullOrWhiteSpace(a.Code));
            return new QuestionStatistics(q.Id, q.Position, q.Type.ToString(), q.Text, q.Marks ?? 0, answered,
                scored.Count > 0 ? Math.Round(scored.Average(), 2) : null, scored.Count(s => s == (q.Marks ?? 0)));
        }).ToList();

        return Result<ExamReportResponse>.Success(new ExamReportResponse(
            exam.Id, exam.Title, exam.DisplayStatusAt(clock.UtcNow), exam.StartsAt, exam.EndsAt, maxScore, exam.PassMarkPercent,
            await assignments.EligibleCountAsync(exam, ct), rows.Count, rows.Count(a => a.Status == AttemptStatus.InProgress), closedIds.Count,
            graded.Count, graded.Count > 0 ? Math.Round(graded.Average(), 2) : null, graded.Count > 0 ? graded.Max() : null,
            graded.Count > 0 ? graded.Min() : null, passed, exam.ResultsPublishedAt, stats));
    }

    // GET /api/exams/{id}/report/attempts.csv: one row per attempt, for spreadsheets.
    public async Task<Result<(string FileName, byte[] Content)>> ExportCsvAsync(string examId, CancellationToken ct)
    {
        var list = await ListAsync(examId, ct);
        if (!list.IsSuccess)
            return Result<(string, byte[])>.Failure(list.Error!);
        var exam = await db.Exams.AsNoTracking().SingleAsync(e => e.Id == list.Value!.ExamId, ct);
        var csv = new StringBuilder();
        csv.AppendLine("Student,Email,Status,Grading,Started (UTC),Submitted (UTC),Score,Max,Percent,Passed");
        foreach (var a in list.Value!.Items)
        {
            var percent = a.TotalScore is { } s && a.MaxScore > 0 ? Math.Round(s * 100 / a.MaxScore, 2) : (decimal?)null;
            var passed = percent is { } p && exam.PassMarkPercent is { } pass ? (p >= pass ? "yes" : "no") : string.Empty;
            csv.AppendLine(string.Join(',', Cell(a.StudentName), Cell(a.StudentEmail), a.Status, a.GradingStatus,
                a.StartedAt.UtcDateTime.ToString("u", CultureInfo.InvariantCulture), a.SubmittedAt?.UtcDateTime.ToString("u", CultureInfo.InvariantCulture) ?? string.Empty,
                Format(a.TotalScore), Format(a.MaxScore), Format(percent), passed));
        }

        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
        return Result<(string, byte[])>.Success(($"exam-{exam.Id:N}-attempts.csv", bytes));
    }

    private static InstructorAttemptSummary Summary(ExamAttempt a, string name, string email, decimal maxScore, int toGrade) =>
        new(a.Id, a.StudentId, name, email, a.Status.ToString(), a.GradingStatus.ToString(), a.StartedAt, a.SubmittedAt, a.TotalScore, maxScore, toGrade);

    private async Task<decimal> MaxScoreAsync(Guid examId, CancellationToken ct) =>
        await db.Questions.Where(q => q.ExamId == examId).SumAsync(q => q.Marks ?? 0, ct);

    private async Task<Exam?> OwnExamAsync(string examId, CancellationToken ct) =>
        Guid.TryParse(examId, out var id)
            ? await db.Exams.ManagedBy(db, currentUser.UserId).AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct)
            : null;

    private async Task<(ExamAttempt Attempt, Exam Exam)?> OwnAttemptAsync(string attemptId, CancellationToken ct)
    {
        if (!Guid.TryParse(attemptId, out var id))
            return null;
        var row = await (from a in db.ExamAttempts.AsNoTracking()
                         join e in db.Exams.ManagedBy(db, currentUser.UserId).AsNoTracking() on a.ExamId equals e.Id
                         where a.Id == id
                         select new { a, e }).SingleOrDefaultAsync(ct);
        return row is null ? null : (row.a, row.e);
    }

    // Spreadsheet-safe text cell: quoted, and a leading = + - @ is neutralized (CSV formula injection).
    private static string Cell(string value)
    {
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0]))
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static string Format(decimal? value) => value?.ToString("0.##", CultureInfo.InvariantCulture) ?? string.Empty;

    private static List<Guid> ParseIds(string? csv) =>
        string.IsNullOrEmpty(csv) ? [] : [.. csv.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse)];

    private static AppError ExamNotFound() => new(ErrorCodes.ExamNotFound, "The exam was not found.");

    private static AppError AttemptNotFound() => new(ErrorCodes.AttemptNotFound, "The attempt was not found.");
}
