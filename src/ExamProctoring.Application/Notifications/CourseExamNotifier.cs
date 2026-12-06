using ExamProctoring.Application.Abstractions;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ExamProctoring.Application.Notifications;

// Phase 12 (Q14): a student enrolled in a course after one of its exams was published gets that exam, and the same
// "new exam" notification the students enrolled at publication got. Called after the enrollment is saved, for the
// course's published CourseEnrollment exams that have not ended. A student who already has that notification (for
// example after being removed and enrolled again) does not get it twice. Like NotificationService, it never throws and
// never fails the enrollment: a failure is logged.
public sealed class CourseExamNotifier(IAppDbContext db, IClock clock, ILogger<CourseExamNotifier> logger)
{
    public async Task StudentsEnrolledAsync(Guid subjectId, IReadOnlyCollection<Guid> studentIds)
    {
        if (studentIds.Count == 0)
            return;

        List<Notification> list = [];
        try
        {
            var now = clock.UtcNow;
            var exams = await db.Exams.AsNoTracking()
                .Where(e => e.SubjectId == subjectId && e.Status == ExamStatus.Published
                    && e.AccessMode == ExamAccessMode.CourseEnrollment && e.StartsAt.AddMinutes(e.DurationMinutes) > now)
                .Select(e => new { e.Id, e.Title, e.StartsAt, e.DurationMinutes })
                .ToListAsync(CancellationToken.None);
            if (exams.Count == 0)
                return;

            var examIds = exams.Select(e => e.Id).ToList();
            var ids = studentIds.Distinct().ToList();
            var already = (await db.Notifications.AsNoTracking()
                    .Where(n => n.Type == NotificationTypes.ExamPublished && n.ExamId != null && examIds.Contains(n.ExamId.Value) && ids.Contains(n.UserId))
                    .Select(n => new { n.UserId, ExamId = n.ExamId!.Value })
                    .ToListAsync(CancellationToken.None))
                .Select(n => (n.UserId, n.ExamId)).ToHashSet();

            foreach (var exam in exams)
            foreach (var studentId in ids.Where(s => !already.Contains((s, exam.Id))))
            {
                list.Add(new Notification
                {
                    UserId = studentId,
                    Type = NotificationTypes.ExamPublished,
                    Title = Cut($"New exam: {exam.Title}", Notification.TitleMaxLength),
                    Body = Cut($"An exam was scheduled for you. It starts {exam.StartsAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC and lasts {exam.DurationMinutes} minutes. Take it on the Examora website.",
                        Notification.BodyMaxLength),
                    ExamId = exam.Id,
                    CreatedAt = now,
                });
            }

            if (list.Count == 0)
                return;
            db.Notifications.AddRange(list);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            foreach (var n in list)
                db.Notifications.Entry(n).State = EntityState.Detached;
            logger.LogError(exception, "Could not store {Count} exam notification(s) for students enrolled in course {SubjectId}.", list.Count, subjectId);
        }
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
