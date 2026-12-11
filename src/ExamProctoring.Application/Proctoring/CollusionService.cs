using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Exams;
using ExamProctoring.Domain.Exams;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Application.Proctoring;

// The collusion report (FR-31, FR-12). Calculated on request, like the integrity report: nothing is stored, so there is
// no migration and the report always reflects the current answers and settings. Only the instructors who manage the exam,
// and only after it has ended (answers can still change before). Students never see it (architecture §6.9).
public sealed class CollusionService(IAppDbContext db, IOptions<CollusionOptions> options, IClock clock, ICurrentUser currentUser)
{
    private CollusionOptions Options => options.Value;

    public async Task<Result<ExamCollusionResponse>> ReportAsync(string examId, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (!Guid.TryParse(examId, out var id) || await db.Exams.ManagedBy(db, me).AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct) is not { } exam)
            return Result<ExamCollusionResponse>.Failure(new AppError(ErrorCodes.ExamNotFound, "The exam was not found."));
        if (exam.Status != ExamStatus.Published || clock.UtcNow < exam.EndsAt)
            return Result<ExamCollusionResponse>.Failure(new AppError(ErrorCodes.ExamNotEnded, "The collusion report is available only after a published exam has ended."));

        var questions = await db.Questions.AsNoTracking()
            .Where(q => q.ExamId == id && (q.Type == QuestionType.Essay || q.Type == QuestionType.Code))
            .OrderBy(q => q.Position)
            .Select(q => new { q.Id, q.Position, q.Type, q.Text })
            .ToListAsync(ct);

        var attempts = await (from a in db.ExamAttempts.AsNoTracking()
                              join u in db.Users.AsNoTracking() on a.StudentId equals u.Id
                              where a.ExamId == id
                              select new { a.Id, a.StudentId, u.FullName }).ToDictionaryAsync(a => a.Id, ct);

        var questionIds = questions.Select(q => q.Id).ToList();
        var attemptIds = attempts.Keys.ToList();
        var answers = await db.AttemptAnswers.AsNoTracking()
            .Where(a => attemptIds.Contains(a.AttemptId) && questionIds.Contains(a.QuestionId))
            .Select(a => new { a.AttemptId, a.QuestionId, a.TextAnswer, a.Code })
            .ToListAsync(ct);
        var byQuestion = answers.ToLookup(a => a.QuestionId);

        var rows = new List<CollusionQuestion>();
        foreach (var question in questions)
        {
            var texts = byQuestion[question.Id]
                .Select(a => new CollusionAnalyzer.Answer(a.AttemptId, (question.Type == QuestionType.Code ? a.Code : a.TextAnswer) ?? string.Empty))
                .OrderBy(a => a.AttemptId)
                .ToList();
            var pairs = CollusionAnalyzer.FindPairs(texts, Options.ThresholdPercent, Options.MinWords, Options.ShingleSize)
                .Select(p =>
                {
                    var first = attempts[p.AttemptAId];
                    var second = attempts[p.AttemptBId];
                    return new CollusionPair(first.Id, first.StudentId, first.FullName, second.Id, second.StudentId, second.FullName, p.SimilarityPercent);
                })
                .ToList();
            rows.Add(new CollusionQuestion(question.Id, question.Position, question.Type.ToString(), question.Text,
                CollusionAnalyzer.ComparableCount(texts, Options.MinWords), pairs));
        }

        return Result<ExamCollusionResponse>.Success(new ExamCollusionResponse(
            exam.Id, exam.Title, Options.ThresholdPercent, Options.MinWords, attempts.Count, rows.Sum(r => r.Pairs.Count), rows));
    }
}
