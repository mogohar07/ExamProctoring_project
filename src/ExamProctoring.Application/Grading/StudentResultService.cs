using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Attempts;
using ExamProctoring.Application.Common;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Exams;
using Microsoft.EntityFrameworkCore;

namespace ExamProctoring.Application.Grading;

// The student's own results. Works from any client (web and mobile). Never shows correct options, model answers or tests:
// only the student's answer, the marks and the instructor's feedback.
// When a result is visible (TL-F, U-3, U-11): only after the instructor releases the exam's results, for every exam,
// MCQ-only exams included. MCQ answers are still graded automatically on submit, but the score stays hidden until the
// release; results that were not released before this rule are hidden too, and none is released automatically.
// (Practice exams are separate and keep immediate results, U-12.)
public sealed class StudentResultService(IAppDbContext db, ICurrentUser currentUser)
{
    // GET /api/me/results
    public async Task<Result<StudentResultListResponse>> ListAsync(CancellationToken ct)
    {
        var rows = (await Released(null).ToListAsync(ct))
            .OrderByDescending(r => r.Exam.ResultsPublishedAt ?? r.Attempt.GradedAt).ThenBy(r => r.Attempt.Id).ToList();
        var items = new List<StudentResultSummary>();
        foreach (var row in rows)
            items.Add(await SummaryAsync(row.Attempt, row.Exam, ct));
        return Result<StudentResultListResponse>.Success(new StudentResultListResponse(items));
    }

    // GET /api/attempts/{id}/result
    public async Task<Result<StudentResultResponse>> GetAsync(string attemptId, CancellationToken ct)
    {
        if (!Guid.TryParse(attemptId, out var id) || await Released(id).SingleOrDefaultAsync(ct) is not { } row)
            return Result<StudentResultResponse>.Failure(new AppError(ErrorCodes.ResultNotAvailable,
                "The result is not available (the attempt was not found, is not graded yet, or results have not been released)."));

        var order = AttemptService.ParseOrder(row.Attempt.QuestionOrder);
        var questions = await db.Questions.AsNoTracking().Where(q => q.ExamId == row.Exam.Id).ToDictionaryAsync(q => q.Id, ct);
        var answers = await db.AttemptAnswers.AsNoTracking().Where(a => a.AttemptId == id).ToDictionaryAsync(a => a.QuestionId, ct);
        var list = new List<StudentResultQuestion>();
        foreach (var (questionId, index) in order.Select((q, i) => (q, i)))
        {
            if (!questions.TryGetValue(questionId, out var q))
                continue;
            answers.TryGetValue(q.Id, out var a);
            list.Add(new StudentResultQuestion(index + 1, q.Id, q.Type.ToString(), q.Text, q.Marks ?? 0, a?.AwardedMarks ?? 0, a?.Feedback,
                string.IsNullOrEmpty(a?.SelectedOptionIds) ? [] : [.. a.SelectedOptionIds.Split(',').Select(Guid.Parse)],
                a?.TextAnswer, a?.Code, a?.Language));
        }

        return Result<StudentResultResponse>.Success(new StudentResultResponse(await SummaryAsync(row.Attempt, row.Exam, ct), list));
    }

    // Filtered before the projection (EF cannot translate a filter on a projected record).
    private IQueryable<ReleasedRow> Released(Guid? attemptId)
    {
        var me = currentUser.UserId;
        return from a in db.ExamAttempts.AsNoTracking()
               join e in db.Exams.AsNoTracking() on a.ExamId equals e.Id
               where a.StudentId == me && a.GradingStatus == GradingStatus.Graded && a.Status != AttemptStatus.InProgress
                   && e.ResultsPublishedAt != null
                   && (attemptId == null || a.Id == attemptId)
               select new ReleasedRow(a, e);
    }

    private async Task<StudentResultSummary> SummaryAsync(ExamAttempt attempt, Exam exam, CancellationToken ct)
    {
        var max = await db.Questions.Where(q => q.ExamId == exam.Id).SumAsync(q => q.Marks ?? 0, ct);
        var subject = exam.SubjectId is { } subjectId ? await db.Subjects.Where(s => s.Id == subjectId).Select(s => s.Name).SingleOrDefaultAsync(ct) : null;
        var score = attempt.TotalScore ?? 0;
        var percent = max > 0 ? Math.Round(score * 100 / max, 2) : 0;
        // Only released results reach here (Released), so ResultsPublishedAt is set.
        return new StudentResultSummary(attempt.Id, exam.Id, exam.Title, subject, attempt.SubmittedAt, score, max, percent,
            exam.PassMarkPercent is { } pass ? percent >= pass : null, exam.ResultsPublishedAt!.Value);
    }

    private sealed record ReleasedRow(ExamAttempt Attempt, Exam Exam);
}
