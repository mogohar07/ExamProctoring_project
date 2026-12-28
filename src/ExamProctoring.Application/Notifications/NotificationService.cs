using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Exams;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ExamProctoring.Application.Notifications;

public sealed record NotificationResponse(
    Guid Id, string Type, string Title, string Body, Guid? ExamId, Guid? AttemptId, DateTimeOffset CreatedAt, DateTimeOffset? ReadAt);

public sealed record NotificationListQuery(bool? UnreadOnly, int? Page, int? PageSize);

public sealed record NotificationListResponse(IReadOnlyList<NotificationResponse> Items, int Page, int PageSize, int TotalCount, int UnreadCount);

public sealed record UnreadCountResponse(int UnreadCount);

// In-app notifications: created by the server on exam events, read by their owner on any client. A failure to notify
// never fails the action that caused it (it is logged).
public sealed class NotificationService(
    IAppDbContext db, ExamAssignmentService assignments, IClock clock, ICurrentUser currentUser, ILogger<NotificationService> logger)
{
    public const int MaxPageSize = 100;

    // ---- The owner's inbox ----

    public async Task<Result<NotificationListResponse>> ListAsync(NotificationListQuery query, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (query.Page is < 1)
            errors["page"] = ["Page must be 1 or greater."];
        if (query.PageSize is < 1 or > MaxPageSize)
            errors["pageSize"] = [$"Page size must be between 1 and {MaxPageSize}."];
        if (errors.Count > 0)
            return Result<NotificationListResponse>.Failure(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors));

        var mine = Mine();
        var unread = await mine.CountAsync(n => n.ReadAt == null, ct);
        if (query.UnreadOnly == true)
            mine = mine.Where(n => n.ReadAt == null);
        var page = query.Page ?? 1;
        var size = query.PageSize ?? 20;
        var total = await mine.CountAsync(ct);
        var items = await mine.OrderByDescending(n => n.CreatedAt).ThenBy(n => n.Id).Skip((page - 1) * size).Take(size)
            .Select(n => new NotificationResponse(n.Id, n.Type, n.Title, n.Body, n.ExamId, n.AttemptId, n.CreatedAt, n.ReadAt)).ToListAsync(ct);
        return Result<NotificationListResponse>.Success(new NotificationListResponse(items, page, size, total, unread));
    }

    public async Task<UnreadCountResponse> UnreadCountAsync(CancellationToken ct) => new(await Mine().CountAsync(n => n.ReadAt == null, ct));

    public async Task<Result<NotificationResponse>> MarkReadAsync(string notificationId, CancellationToken ct)
    {
        if (!Guid.TryParse(notificationId, out var id) || await db.Notifications.SingleOrDefaultAsync(n => n.Id == id && n.UserId == currentUser.UserId, ct) is not { } n)
            return Result<NotificationResponse>.Failure(new AppError(ErrorCodes.NotificationNotFound, "The notification was not found."));
        n.ReadAt ??= clock.UtcNow;
        await db.SaveChangesAsync(ct);
        return Result<NotificationResponse>.Success(new NotificationResponse(n.Id, n.Type, n.Title, n.Body, n.ExamId, n.AttemptId, n.CreatedAt, n.ReadAt));
    }

    public async Task<UnreadCountResponse> MarkAllReadAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        await Mine().Where(n => n.ReadAt == null).ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), ct);
        return new UnreadCountResponse(0);
    }

    // ---- Created by the server ----
    // Called after the action that causes them has been committed. They never throw: a failure is logged and the action
    // still succeeds. They do not take the request's cancellation token, so a committed action always notifies.

    public Task ExamPublishedAsync(Exam exam) =>
        ToEligibleStudentsAsync(exam, NotificationTypes.ExamPublished, $"New exam: {exam.Title}",
            $"An exam was scheduled for you. It starts {exam.StartsAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC and lasts {exam.DurationMinutes} minutes. Take it on the Examora website.");

    public Task ExamCancelledAsync(Exam exam) =>
        ToEligibleStudentsAsync(exam, NotificationTypes.ExamCancelled, $"Exam cancelled: {exam.Title}",
            $"The exam scheduled for {exam.StartsAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC was cancelled.");

    public Task ResultsReleasedAsync(Exam exam) =>
        SafelyAsync(NotificationTypes.ResultsReleased, async () =>
        {
            var attempts = await db.ExamAttempts.AsNoTracking().Where(a => a.ExamId == exam.Id)
                .Select(a => new { a.Id, a.StudentId }).ToListAsync(CancellationToken.None);
            return attempts.Select(a => New(a.StudentId, NotificationTypes.ResultsReleased, $"Results released: {exam.Title}",
                "Your result for this exam is available.", exam.Id, a.Id)).ToList();
        });

    public Task AttemptTerminatedAsync(Guid attemptId) =>
        SafelyAsync(NotificationTypes.AttemptTerminated, async () =>
        {
            var row = await AttemptWithExamAsync(attemptId);
            return row is null ? [] :
            [
                New(row.StudentId, NotificationTypes.AttemptTerminated, $"Attempt ended: {row.Title}",
                    "Your attempt was ended because the proctoring warnings reached the exam's limit. Your saved answers were submitted.",
                    row.ExamId, attemptId),
            ];
        });

    // Phase 13, once per attempt: the attempt was terminated at the proctoring warning limit. Sent to every instructor
    // who manages the exam (the course's current instructors, or the owner of an exam with no course). Names the
    // number of warnings only: no student identity documents, images or scores.
    public Task ProctoringAlertAsync(Guid attemptId) =>
        SafelyAsync(NotificationTypes.ProctoringAlert, async () =>
        {
            if (await db.Notifications.AnyAsync(n => n.AttemptId == attemptId && n.Type == NotificationTypes.ProctoringAlert))
                return [];
            var row = await AttemptWithExamAsync(attemptId);
            if (row is null)
                return [];
            var warnings = await db.ExamAttempts.Where(a => a.Id == attemptId).Select(a => a.WarningCount).SingleAsync(CancellationToken.None);
            var instructors = await InstructorExamScope.InstructorsOf(db, row.ExamId).ToListAsync(CancellationToken.None);
            return instructors.Select(id => New(id, NotificationTypes.ProctoringAlert, $"Attempt terminated: {row.Title}",
                $"A student's attempt was ended after {warnings} proctoring warning(s). Review its incidents.", row.ExamId, attemptId)).ToList();
        });

    // The Examora AI service lost a student's exam monitoring (the camera stream did not come back, or the AI service
    // restarted). Sent to every instructor who manages the exam, at most once per attempt in 10 minutes.
    public Task AiMonitoringLostAsync(Guid attemptId) =>
        SafelyAsync(NotificationTypes.AiMonitoringLost, async () =>
        {
            var since = clock.UtcNow.AddMinutes(-10);
            if (await db.Notifications.AnyAsync(n => n.AttemptId == attemptId && n.Type == NotificationTypes.AiMonitoringLost && n.CreatedAt > since))
                return [];
            var row = await AttemptWithExamAsync(attemptId);
            if (row is null)
                return [];
            var instructors = await InstructorExamScope.InstructorsOf(db, row.ExamId).ToListAsync(CancellationToken.None);
            return instructors.Select(id => New(id, NotificationTypes.AiMonitoringLost, $"Exam monitoring lost: {row.Title}",
                "The AI camera monitoring of a student's attempt stopped (the camera did not reconnect, or the AI service restarted). Review the attempt's incidents.",
                row.ExamId, attemptId)).ToList();
        });

    // Once per attempt: a submitted attempt has answers that wait for the instructor (essays, or code answers that the
    // code-execution service cannot score). Sent to every instructor who may grade it: the course's current instructors,
    // or the creator of an exam with no course (Q8, Q17).
    public Task GradingNeededAsync(Guid attemptId, int answers) =>
        SafelyAsync(NotificationTypes.GradingNeeded, async () =>
        {
            if (answers <= 0 || await db.Notifications.AnyAsync(n => n.AttemptId == attemptId && n.Type == NotificationTypes.GradingNeeded))
                return [];
            var row = await AttemptWithExamAsync(attemptId);
            if (row is null)
                return [];
            var instructors = await InstructorExamScope.InstructorsOf(db, row.ExamId).ToListAsync(CancellationToken.None);
            return instructors.Select(id => New(id, NotificationTypes.GradingNeeded, $"Answers to mark: {row.Title}",
                $"A submitted attempt has {answers} answer(s) waiting for your marks.", row.ExamId, attemptId)).ToList();
        });

    private Task ToEligibleStudentsAsync(Exam exam, string type, string title, string body) =>
        SafelyAsync(type, async () =>
        {
            var ids = await (await assignments.EligibleActiveStudentIdsAsync(exam, CancellationToken.None)).ToListAsync(CancellationToken.None);
            return ids.Select(id => New(id, type, title, body, exam.Id, null)).ToList();
        });

    private async Task<AttemptExamRow?> AttemptWithExamAsync(Guid attemptId) =>
        await (from a in db.ExamAttempts.AsNoTracking()
               join e in db.Exams.AsNoTracking() on a.ExamId equals e.Id
               where a.Id == attemptId
               select new AttemptExamRow { StudentId = a.StudentId, ExamId = e.Id, InstructorId = e.InstructorId, Title = e.Title })
            .SingleOrDefaultAsync(CancellationToken.None);

    private async Task SafelyAsync(string type, Func<Task<List<Notification>>> build)
    {
        List<Notification> list = [];
        try
        {
            list = await build();
            if (list.Count == 0)
                return;
            db.Notifications.AddRange(list);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            foreach (var n in list)
                db.Notifications.Entry(n).State = EntityState.Detached;
            logger.LogError(exception, "Could not store {Count} notification(s) of type {Type}.", list.Count, type);
        }
    }

    private Notification New(Guid userId, string type, string title, string body, Guid? examId, Guid? attemptId) => new()
    {
        UserId = userId,
        Type = type,
        Title = Cut(title, Notification.TitleMaxLength),
        Body = Cut(body, Notification.BodyMaxLength),
        ExamId = examId,
        AttemptId = attemptId,
        CreatedAt = clock.UtcNow,
    };

    private IQueryable<Notification> Mine()
    {
        var me = currentUser.UserId;
        return db.Notifications.Where(n => n.UserId == me);
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    private sealed class AttemptExamRow
    {
        public Guid StudentId { get; init; }
        public Guid ExamId { get; init; }
        public Guid InstructorId { get; init; }
        public string Title { get; init; } = string.Empty;
    }
}
