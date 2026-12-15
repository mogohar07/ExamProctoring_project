using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Attempts;
using ExamProctoring.Application.Exams;
using ExamProctoring.Application.Grading;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Proctoring;
using ExamProctoring.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace ExamProctoring.Application.Dashboards;

// PendingActivation (Phase 10, TL-A): instructors created by an Admin who have not used their activation link yet. Total
// counts every status.
public sealed record RoleCount(string Role, int Total, int Active, int Deactivated, int PendingActivation = 0);

// Exams by the status clients see (Published means not yet ended; Finished means published and ended).
public sealed record ExamStatusCounts(int Draft, int Published, int Finished, int Cancelled, int Total);

public sealed record DashboardExam(
    Guid Id, string Title, string? SubjectName, DateTimeOffset StartsAt, DateTimeOffset EndsAt, int DurationMinutes, string Status, string Phase);

public sealed record AdminDashboardResponse(
    IReadOnlyList<RoleCount> Users,
    ExamStatusCounts Exams,
    int ExamsOpenNow,
    int AttemptsInProgress,
    int Subjects,
    int Groups,
    int PendingIncidents,
    DateTimeOffset ServerNow)
{
    // Excel imports of students into courses (one per successful import), all time and in the last 30 days.
    public int StudentImports { get; init; }

    public int StudentImportsLast30Days { get; init; }

    // The latest administrative actions from the audit log, newest first (at most RecentActivityCount).
    public IReadOnlyList<AdminActivity> RecentActivity { get; init; } = [];
}

// One audit-log entry for the admin home screen. Details are never returned (they are for the audit log only).
public sealed record AdminActivity(long Id, string Action, string TargetType, string? TargetId, Guid? ActorId, string? ActorName, DateTimeOffset OccurredAt);

public sealed record InstructorDashboardResponse(
    ExamStatusCounts Exams,
    int ExamsOpenNow,
    IReadOnlyList<DashboardExam> NextExams,
    int AttemptsInProgress,
    int AttemptsToGrade,
    int AnswersToGrade,
    int ExamsAwaitingRelease,
    int ExamsReadyToRelease,
    int PendingIncidents,
    int UnreadNotifications,
    DateTimeOffset ServerNow);

public sealed record StudentDashboardResponse(
    int UpcomingExams,
    int AvailableExams,
    int CompletedExams,
    IReadOnlyList<StudentExamResponse> NextExams,
    int ResultsReleased,
    decimal? AveragePercent,
    int ResultsPassed,
    int UnreadNotifications,
    DateTimeOffset ServerNow)
{
    // Exams that ended without the student starting them (same as the "missed" list filter).
    public int MissedExams { get; init; }

    // Phase 13: attempts ended at the proctoring warning limit (also counted in CompletedExams).
    public int TerminatedExams { get; init; }
}

// Counts for the three home screens, computed from the database on every call (nothing is cached or estimated). Each
// role sees only its own scope: the instructor their own exams, the student their own exams and results.
public sealed class DashboardService(
    IAppDbContext db, StudentExamService studentExams, StudentResultService results, IClock clock, ICurrentUser currentUser)
{
    public const int NextExamsCount = 5;

    public const int RecentActivityCount = 10;

    // GET /api/admin/dashboard
    public async Task<AdminDashboardResponse> AdminAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        var users = await (from u in db.Users
                           join ur in db.UserRoles on u.Id equals ur.UserId
                           join r in db.Roles on ur.RoleId equals r.Id
                           group u by new { r.Name, u.AccountStatus } into g
                           select new { Role = g.Key.Name, Status = g.Key.AccountStatus, Count = g.Count() }).ToListAsync(ct);
        var roles = RoleNames.All.Select(role =>
        {
            var active = users.Where(u => u.Role == role && u.Status == AccountStatus.Active).Sum(u => u.Count);
            var deactivated = users.Where(u => u.Role == role && u.Status == AccountStatus.Deactivated).Sum(u => u.Count);
            var pending = users.Where(u => u.Role == role && u.Status == AccountStatus.PendingActivation).Sum(u => u.Count);
            return new RoleCount(role, active + deactivated + pending, active, deactivated, pending);
        }).ToList();

        var recent = await (from a in db.AuditLog
                            join u in db.Users on a.ActorId equals (Guid?)u.Id into actors
                            from actor in actors.DefaultIfEmpty()
                            orderby a.OccurredAt descending, a.Id descending
                            select new AdminActivity(a.Id, a.Action, a.TargetType, a.TargetId, a.ActorId, actor == null ? null : actor.FullName, a.OccurredAt))
            .Take(RecentActivityCount).ToListAsync(ct);
        var since = now.AddDays(-30);

        return new AdminDashboardResponse(
            roles,
            await CountExamsAsync(db.Exams, now, ct),
            await OpenNow(db.Exams, now).CountAsync(ct),
            await db.ExamAttempts.CountAsync(a => a.Status == AttemptStatus.InProgress, ct),
            await db.Subjects.CountAsync(ct),
            await db.Groups.CountAsync(ct),
            await db.ProctoringEvents.CountAsync(e => e.Decision == IncidentDecision.Pending, ct),
            now)
        {
            StudentImports = await db.StudentImportBatches.CountAsync(ct),
            StudentImportsLast30Days = await db.StudentImportBatches.CountAsync(b => b.CreatedAt >= since, ct),
            RecentActivity = recent,
        };
    }

    // GET /api/instructor/dashboard
    public async Task<InstructorDashboardResponse> InstructorAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        var me = currentUser.UserId;
        // Every exam the instructor may manage: their courses' exams and their own exams with no course (Q8, Q17).
        var exams = db.Exams.ManagedBy(db, me);
        var attempts = db.ExamAttempts.Where(a => exams.Any(e => e.Id == a.ExamId));
        var submitted = attempts.Where(a => a.Status != AttemptStatus.InProgress);

        // Answers the instructor has to mark: no marks yet and not waiting for the code-execution worker.
        var toGrade = db.AttemptAnswers.Where(x => x.AwardedMarks == null && x.CodeGradingStatus != CodeGradingStatuses.Queued
            && submitted.Any(a => a.Id == x.AttemptId));
        // Every ended exam needs the instructor's release, MCQ-only exams included (U-11).
        var awaitingRelease = exams.Where(e => e.Status == ExamStatus.Published && e.StartsAt.AddMinutes(e.DurationMinutes) <= now
            && e.ResultsPublishedAt == null);

        var next = await exams.Where(e => e.Status == ExamStatus.Published && e.StartsAt.AddMinutes(e.DurationMinutes) > now)
            .OrderBy(e => e.StartsAt).ThenBy(e => e.Id).Take(NextExamsCount).AsNoTracking().ToListAsync(ct);
        var subjectIds = next.Where(e => e.SubjectId != null).Select(e => e.SubjectId!.Value).Distinct().ToList();
        var subjects = await db.Subjects.Where(s => subjectIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);

        return new InstructorDashboardResponse(
            await CountExamsAsync(exams, now, ct),
            await OpenNow(exams, now).CountAsync(ct),
            next.Select(e => new DashboardExam(e.Id, e.Title, e.SubjectId is { } s && subjects.TryGetValue(s, out var name) ? name : null,
                e.StartsAt, e.EndsAt, e.DurationMinutes, e.DisplayStatusAt(now), e.PhaseAt(now).ToString())).ToList(),
            await attempts.CountAsync(a => a.Status == AttemptStatus.InProgress, ct),
            await submitted.CountAsync(a => toGrade.Any(x => x.AttemptId == a.Id), ct),
            await toGrade.CountAsync(ct),
            await awaitingRelease.CountAsync(ct),
            await awaitingRelease.CountAsync(e => !attempts.Any(a => a.ExamId == e.Id && a.GradingStatus != GradingStatus.Graded), ct),
            await db.ProctoringEvents.CountAsync(p => p.Decision == IncidentDecision.Pending && attempts.Any(a => a.Id == p.AttemptId), ct),
            await UnreadAsync(me, ct),
            now);
    }

    // GET /api/student/dashboard
    public async Task<StudentDashboardResponse> StudentAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        var me = currentUser.UserId;

        // The exams still ahead: open ones the student has not finished, then upcoming ones.
        var available = await studentExams.Filtered(me, "available", now).OrderBy(e => e.StartsAt).ThenBy(e => e.Id)
            .Take(NextExamsCount).AsNoTracking().ToListAsync(ct);
        var upcoming = await studentExams.Filtered(me, "upcoming", now).OrderBy(e => e.StartsAt).ThenBy(e => e.Id)
            .Take(NextExamsCount).AsNoTracking().ToListAsync(ct);
        var next = await studentExams.DescribeAsync([.. available.Concat(upcoming).Take(NextExamsCount)], me, now, ct);

        var released = (await results.ListAsync(ct)).Value!.Items;
        return new StudentDashboardResponse(
            await studentExams.Filtered(me, "upcoming", now).CountAsync(ct),
            await studentExams.Filtered(me, "available", now).CountAsync(ct),
            await studentExams.Filtered(me, "completed", now).CountAsync(ct),
            next,
            released.Count,
            released.Count == 0 ? null : Math.Round(released.Average(r => r.Percent), 2),
            released.Count(r => r.Passed == true),
            await UnreadAsync(me, ct),
            now)
        {
            MissedExams = await studentExams.Filtered(me, "missed", now).CountAsync(ct),
            TerminatedExams = await studentExams.Filtered(me, "terminated", now).CountAsync(ct),
        };
    }

    private static IQueryable<Exam> OpenNow(IQueryable<Exam> exams, DateTimeOffset now) =>
        exams.Where(e => e.Status == ExamStatus.Published && e.StartsAt <= now && e.StartsAt.AddMinutes(e.DurationMinutes) > now);

    private static async Task<ExamStatusCounts> CountExamsAsync(IQueryable<Exam> exams, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await exams.GroupBy(e => e.Status)
            .Select(g => new { Status = g.Key, Total = g.Count(), Ended = g.Count(e => e.StartsAt.AddMinutes(e.DurationMinutes) <= now) })
            .ToListAsync(ct);
        int Of(ExamStatus status) => rows.Where(r => r.Status == status).Sum(r => r.Total);
        var finished = rows.Where(r => r.Status == ExamStatus.Published).Sum(r => r.Ended);
        return new ExamStatusCounts(Of(ExamStatus.Draft), Of(ExamStatus.Published) - finished, finished, Of(ExamStatus.Cancelled), rows.Sum(r => r.Total));
    }

    private Task<int> UnreadAsync(Guid me, CancellationToken ct) => db.Notifications.CountAsync(n => n.UserId == me && n.ReadAt == null, ct);
}
