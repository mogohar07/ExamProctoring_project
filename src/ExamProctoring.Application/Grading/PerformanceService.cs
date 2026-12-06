using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Attempts;
using ExamProctoring.Application.Common;
using Microsoft.EntityFrameworkCore;

namespace ExamProctoring.Application.Grading;

public sealed record PerformancePoint(
    Guid AttemptId, Guid ExamId, string ExamTitle, string? SubjectName, DateTimeOffset? Date, decimal Percent, bool? Passed, string ReleaseMode);

public sealed record SubjectPerformance(string? SubjectName, int Results, decimal AveragePercent, decimal BestPercent, decimal LatestPercent);

public sealed record PerformanceSummary(
    int Results,
    decimal? AveragePercent,
    decimal? BestPercent,
    decimal? LatestPercent,
    // Change between the average of the last three results and the three before them (null with fewer than four).
    decimal? RecentChange,
    int Passed,
    // Results of exams that have a pass mark.
    int WithPassMark);

// The student's own practice (AI self-assessment), kept apart from the official results.
public sealed record PracticePerformance(
    int PracticeExams,
    int Attempts,
    decimal? AveragePercent,
    decimal? BestPercent,
    decimal? LatestPercent,
    // The latest attempts, newest first (at most 20).
    IReadOnlyList<PracticePerformancePoint> Recent);

public sealed record PracticePerformancePoint(Guid AttemptId, Guid PracticeExamId, string Title, DateTimeOffset SubmittedAt, decimal Percent);

// GET /api/me/performance: the student's scores over time, from the same visible results as GET /api/me/results (an
// instructor-released result; U-11). Nothing hidden is used, so nothing new is exposed.
// Practice is the student's AI self-assessment, reported separately and never mixed into the official figures.
public sealed record StudentPerformanceResponse(
    PerformanceSummary Official,
    IReadOnlyList<PerformancePoint> Timeline,
    IReadOnlyList<SubjectPerformance> BySubject,
    int MissedExams,
    DateTimeOffset ServerNow)
{
    public PracticePerformance? Practice { get; init; }
}

// Student performance tracking (Sprint 3): official exam results over time and per subject.
public sealed class PerformanceService(
    StudentResultService results, StudentExamService studentExams, IAppDbContext db, IClock clock, ICurrentUser currentUser)
{
    public const int RecentPracticeAttempts = 20;

    public async Task<Result<StudentPerformanceResponse>> GetAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        var items = (await results.ListAsync(ct)).Value!.Items
            .OrderBy(r => r.SubmittedAt ?? r.ReleasedAt).ThenBy(r => r.AttemptId).ToList();

        var timeline = items.Select(r => new PerformancePoint(
            r.AttemptId, r.ExamId, r.ExamTitle, r.SubjectName, r.SubmittedAt, r.Percent, r.Passed, r.ReleaseMode)).ToList();
        var bySubject = items.GroupBy(r => r.SubjectName)
            .Select(g => new SubjectPerformance(g.Key, g.Count(), Round(g.Average(r => r.Percent)), g.Max(r => r.Percent), g.Last().Percent))
            .OrderBy(s => s.SubjectName ?? "￿").ToList();
        var missed = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(
            studentExams.Filtered(currentUser.UserId, "missed", now), ct);

        return Result<StudentPerformanceResponse>.Success(new StudentPerformanceResponse(Summary(items), timeline, bySubject, missed, now)
        {
            Practice = await PracticeAsync(ct),
        });
    }

    // Attempts of practice exams the student has not deleted.
    private async Task<PracticePerformance> PracticeAsync(CancellationToken ct)
    {
        var me = currentUser.UserId;
        var attempts = db.PracticeAttempts.AsNoTracking()
            .Where(a => a.OwnerId == me)
            .Join(db.PracticeExams.Where(e => e.OwnerId == me && e.DeletedAt == null), a => a.PracticeExamId, e => e.Id, (a, e) => new { a, e.Title });
        var stats = await attempts.GroupBy(_ => 1).Select(g => new
        {
            Count = g.Count(),
            Exams = g.Select(x => x.a.PracticeExamId).Distinct().Count(),
            Average = g.Average(x => x.a.Percent),
            Best = g.Max(x => x.a.Percent),
        }).SingleOrDefaultAsync(ct);
        var recent = await attempts.OrderByDescending(x => x.a.SubmittedAt).ThenBy(x => x.a.Id).Take(RecentPracticeAttempts)
            .Select(x => new PracticePerformancePoint(x.a.Id, x.a.PracticeExamId, x.Title, x.a.SubmittedAt, x.a.Percent))
            .ToListAsync(ct);
        return stats is null
            ? new PracticePerformance(0, 0, null, null, null, [])
            : new PracticePerformance(stats.Exams, stats.Count, Round(stats.Average), stats.Best, recent[0].Percent, recent);
    }

    internal static PerformanceSummary Summary(IReadOnlyList<StudentResultSummary> chronological)
    {
        if (chronological.Count == 0)
            return new PerformanceSummary(0, null, null, null, null, 0, 0);

        decimal? change = null;
        if (chronological.Count >= 4)
        {
            var last = chronological.TakeLast(3).Average(r => r.Percent);
            var before = chronological.SkipLast(3).TakeLast(3).Average(r => r.Percent);
            change = Round(last - before);
        }

        return new PerformanceSummary(
            chronological.Count,
            Round(chronological.Average(r => r.Percent)),
            chronological.Max(r => r.Percent),
            chronological[^1].Percent,
            change,
            chronological.Count(r => r.Passed == true),
            chronological.Count(r => r.Passed is not null));
    }

    private static decimal Round(decimal value) => Math.Round(value, 2);
}
