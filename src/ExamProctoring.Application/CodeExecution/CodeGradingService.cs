using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Attempts;
using ExamProctoring.Application.Grading;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Exams;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ExamProctoring.Application.CodeExecution;

// Scores queued code answers by running every test (hidden ones too) in the code-execution service. Score = the
// question's marks x the passed tests' share of the total weight, rounded to 2 decimals. The instructor can still change
// it. Run by the background worker; never on a request thread.
public sealed class CodeGradingService(
    IAppDbContext db, CodeEvaluator evaluator, IExamSettings settings, Notifications.NotificationService notifications, IClock clock,
    ILogger<CodeGradingService> logger)
{
    // Grades up to `batch` queued answers. Returns how many were processed.
    public async Task<int> GradeQueuedAsync(int batch, CancellationToken ct)
    {
        if (!evaluator.IsEnabled)
            return 0;
        var queued = await db.AttemptAnswers.Where(a => a.CodeGradingStatus == CodeGradingStatuses.Queued && a.AwardedMarks == null)
            .OrderBy(a => a.SavedAt).Select(a => a.Id).Take(batch).ToListAsync(ct);
        foreach (var id in queued)
            await GradeAsync(id, ct);
        return queued.Count;
    }

    private async Task GradeAsync(Guid answerId, CancellationToken ct)
    {
        var answer = await db.AttemptAnswers.AsNoTracking().SingleAsync(a => a.Id == answerId, ct);
        var question = await db.Questions.AsNoTracking().SingleAsync(q => q.Id == answer.QuestionId, ct);
        var tests = await db.CodeTestCases.AsNoTracking().Where(t => t.QuestionId == question.Id).OrderBy(t => t.Position).ToListAsync(ct);

        // Run first (slow, outside any transaction), then apply under the attempt lock.
        Action<AttemptAnswer, DateTimeOffset> apply;
        if (tests.Count == 0)
        {
            // Nothing to run against: the instructor marks it.
            apply = (a, _) => a.CodeGradingStatus = CodeGradingStatuses.Manual;
        }
        else if (string.IsNullOrWhiteSpace(answer.Code) || answer.Language is null)
        {
            apply = (a, now) =>
            {
                a.CodeGradingStatus = CodeGradingStatuses.Graded;
                a.AutoScore = a.AwardedMarks = 0;
                a.CodeTestsPassed = 0;
                a.CodeTestsTotal = tests.Count;
                a.GradedAt = now;
            };
        }
        else
        {
            try
            {
                var runs = await evaluator.RunAsync(answer.Language, answer.Code, tests, question.CodeTimeLimitSeconds ?? settings.DefaultCodeTimeLimitSeconds, ct);
                if (runs.Any(r => r.Result.Outcome == CodeRunOutcome.InternalError))
                    throw new CodeRunnerUnavailableException("The code-execution service reported an internal error.");

                var totalWeight = tests.Sum(t => t.Weight);
                var passedWeight = runs.Where(r => r.Passed).Sum(r => r.Test.Weight);
                var marks = question.Marks ?? 0;
                var score = totalWeight == 0 ? 0 : Math.Round(marks * passedWeight / totalWeight, 2, MidpointRounding.AwayFromZero);
                var passed = runs.Count(r => r.Passed);
                apply = (a, now) =>
                {
                    a.AutoScore = score;
                    a.AwardedMarks = score;
                    a.GradedAt = now;
                    a.CodeTestsPassed = passed;
                    a.CodeTestsTotal = tests.Count;
                    a.CodeGradingStatus = CodeGradingStatuses.Graded;
                };
            }
            catch (Exception exception) when (exception is CodeRunnerUnavailableException or HttpRequestException
                                              || (exception is TaskCanceledException && !ct.IsCancellationRequested))
            {
                logger.LogWarning(exception, "Code grading of answer {AnswerId} failed; left for the instructor.", answerId);
                apply = (a, _) => a.CodeGradingStatus = CodeGradingStatuses.Failed;
            }
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.ExamAttempts.Where(a => a.Id == answer.AttemptId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.FurthestPosition, a => a.FurthestPosition), ct);
        var tracked = await db.AttemptAnswers.SingleAsync(a => a.Id == answerId, ct);
        // The instructor marked it while the tests ran: their mark stands.
        if (tracked.AwardedMarks is null && tracked.CodeGradingStatus == CodeGradingStatuses.Queued)
        {
            var now = clock.UtcNow;
            apply(tracked, now);
            await SaveAndTotalAsync(tracked, now, ct);
        }
        else if (tracked.CodeGradingStatus == CodeGradingStatuses.Queued)
        {
            tracked.CodeGradingStatus = CodeGradingStatuses.Manual;
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);

        // Left for the instructor (no tests, or the service failed): tell them, once per attempt.
        if (tracked.AwardedMarks is null && tracked.CodeGradingStatus is CodeGradingStatuses.Failed or CodeGradingStatuses.Manual)
            await notifications.GradingNeededAsync(tracked.AttemptId, 1);
    }

    private async Task SaveAndTotalAsync(AttemptAnswer answer, DateTimeOffset now, CancellationToken ct)
    {
        var attempt = await db.ExamAttempts.SingleAsync(a => a.Id == answer.AttemptId, ct);
        var order = AttemptService.ParseOrder(attempt.QuestionOrder);
        var questionIds = await db.Questions.Where(q => q.ExamId == attempt.ExamId).Select(q => q.Id).ToListAsync(ct);
        var answers = await db.AttemptAnswers.Where(a => a.AttemptId == attempt.Id).ToListAsync(ct);
        GradingService.UpdateTotal(attempt, order.Where(questionIds.Contains)
            .Select(id => answers.SingleOrDefault(a => a.QuestionId == id) ?? new AttemptAnswer()), now);
        await db.SaveChangesAsync(ct);
    }
}
