using ExamProctoring.Application.Abstractions;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Exams;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ExamProctoring.Application.Grading;

// Automatic grading of a submitted attempt, and the attempt total.
//  - MCQ: all-or-nothing. Full marks when the chosen options are exactly the correct ones, otherwise 0.
//  - An unanswered or empty answer of any type scores 0.
//  - Essay: waits for the instructor.
//  - Code: queued for the code-execution worker (CodeExecution/CodeGradingService), or left to the instructor when no
//    code-execution service is configured.
// The attempt becomes Graded, with TotalScore, once every question of the attempt has a score.
public sealed class GradingService(
    IAppDbContext db, CodeExecution.ICodeRunner codeRunner, Notifications.NotificationService notifications, IClock clock, ILogger<GradingService> logger)
{
    // Safe to call more than once: answers that already have a score are left as they are.
    public async Task AutoGradeAsync(Guid attemptId, CancellationToken ct)
    {
        var attempt = await db.ExamAttempts.SingleOrDefaultAsync(a => a.Id == attemptId, ct);
        if (attempt is null || attempt.Status == AttemptStatus.InProgress)
            return;

        var questionIds = ParseIds(attempt.QuestionOrder);
        var questions = await db.Questions.AsNoTracking().Where(q => q.ExamId == attempt.ExamId).ToDictionaryAsync(q => q.Id, ct);
        var correct = await db.QuestionOptions.AsNoTracking()
            .Where(o => questions.Keys.Contains(o.QuestionId) && o.IsCorrect)
            .Select(o => new { o.QuestionId, o.Id })
            .ToListAsync(ct);
        var answers = await db.AttemptAnswers.Where(a => a.AttemptId == attemptId).ToDictionaryAsync(a => a.QuestionId, ct);
        var now = clock.UtcNow;

        foreach (var questionId in questionIds)
        {
            if (!questions.TryGetValue(questionId, out var question))
                continue;
            if (!answers.TryGetValue(questionId, out var answer))
            {
                // Unanswered: recorded so the instructor sees every question, scored 0.
                answer = new AttemptAnswer { AttemptId = attemptId, QuestionId = questionId, SavedAt = attempt.SubmittedAt ?? now, Revision = 0 };
                db.AttemptAnswers.Add(answer);
                answers[questionId] = answer;
            }

            if (answer.AwardedMarks is not null)
                continue;

            var score = Score(question, answer, correct.Where(c => c.QuestionId == questionId).Select(c => c.Id).ToHashSet());
            if (score is null)
            {
                // A written code answer goes to the code-execution worker, or to the instructor when none is configured.
                if (question.Type == QuestionType.Code && answer.CodeGradingStatus is null)
                    answer.CodeGradingStatus = codeRunner.IsEnabled ? CodeGradingStatuses.Queued : CodeGradingStatuses.Manual;
                continue;
            }
            answer.AutoScore = score;
            answer.AwardedMarks = score;
            answer.GradedAt = now;
        }

        UpdateTotal(attempt, questionIds.Where(questions.ContainsKey).Select(id => answers[id]), now);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Attempt {AttemptId} auto-graded: {GradingStatus}.", attemptId, attempt.GradingStatus);

        // Essays, and code answers that no code-execution service will score, wait for the instructor.
        var waiting = questionIds.Where(questions.ContainsKey).Select(id => answers[id])
            .Count(a => a.AwardedMarks is null && a.CodeGradingStatus != CodeGradingStatuses.Queued);
        if (waiting > 0)
            await notifications.GradingNeededAsync(attemptId, waiting);
    }

    // Recomputes the attempt's grading status and total from its answers (after an instructor grades one).
    public static void UpdateTotal(ExamAttempt attempt, IEnumerable<AttemptAnswer> answers, DateTimeOffset now)
    {
        var list = answers.ToList();
        if (list.All(a => a.AwardedMarks is not null))
        {
            attempt.GradingStatus = GradingStatus.Graded;
            attempt.TotalScore = list.Sum(a => a.AwardedMarks!.Value);
            attempt.GradedAt = now;
        }
        else
        {
            attempt.GradingStatus = GradingStatus.Pending;
            attempt.TotalScore = null;
            attempt.GradedAt = null;
        }
    }

    // The automatic score, or null when the answer needs a person (essay) or the code runner (code).
    public static decimal? Score(Question question, AttemptAnswer answer, IReadOnlySet<Guid> correctOptionIds)
    {
        var marks = question.Marks ?? 0;
        switch (question.Type)
        {
            case QuestionType.Mcq:
                var chosen = ParseIds(answer.SelectedOptionIds).ToHashSet();
                return chosen.Count > 0 && chosen.SetEquals(correctOptionIds) ? marks : 0;
            case QuestionType.Essay:
                return string.IsNullOrWhiteSpace(answer.TextAnswer) ? 0 : null;
            case QuestionType.Code:
                return string.IsNullOrWhiteSpace(answer.Code) ? 0 : null;
            default:
                return null;
        }
    }

    private static List<Guid> ParseIds(string? csv) =>
        string.IsNullOrEmpty(csv) ? [] : [.. csv.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse)];
}
