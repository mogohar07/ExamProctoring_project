using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Exams;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Exams;
using Microsoft.EntityFrameworkCore;

namespace ExamProctoring.Application.Attempts;

// The exams a student may see: Published exams assigned to them (directly, through a group or a subject, or open to all).
// Drafts and cancelled exams are never shown. Correct answers are never part of these responses.
public sealed class StudentExamService(
    IAppDbContext db, ExamAssignmentService assignments, Identity.IFaceVerificationService faces, AiProctoring.IAiProctoringClient aiProctoring,
    IClock clock, ICurrentUser currentUser)
{
    // Whether the student must pass the face check before starting the exam: every exam once face verification is on
    // (AiProctoring:Enabled: the live camera check of the AI service; or FaceVerification:Provider=AiService: one photo),
    // and an exam the instructor marked. While both are off, no exam can require it (publishing such an exam is refused),
    // so exams still start.
    public bool RequiresIdentityCheck(Domain.Exams.Exam exam) => exam.RequireIdentityVerification || aiProctoring.IsEnabled || faces.IsEnabled;

    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    public async Task<Result<StudentExamListResponse>> ListAsync(StudentExamListQuery query, CancellationToken ct)
    {
        var filter = (query.Filter ?? "all").Trim().ToLowerInvariant();
        var errors = new Dictionary<string, string[]>();
        if (!StudentExamListQuery.Filters.Contains(filter))
            errors["filter"] = ["Filter must be all, upcoming, available, completed, missed or terminated."];
        if (query.Page is < 1)
            errors["page"] = ["Page must be 1 or greater."];
        if (query.PageSize is < 1 or > MaxPageSize)
            errors["pageSize"] = [$"Page size must be between 1 and {MaxPageSize}."];
        if (errors.Count > 0)
            return Result<StudentExamListResponse>.Failure(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors));

        var me = currentUser.UserId;
        var now = clock.UtcNow;
        var exams = Filtered(me, filter, now);

        var page = query.Page ?? 1;
        var size = query.PageSize ?? DefaultPageSize;
        var total = await exams.CountAsync(ct);
        var rows = await exams.OrderBy(e => e.StartsAt).ThenBy(e => e.Id).Skip((page - 1) * size).Take(size).AsNoTracking().ToListAsync(ct);
        var items = await DescribeAsync(rows, me, now, ct);
        return Result<StudentExamListResponse>.Success(new StudentExamListResponse(items, page, size, total));
    }

    public async Task<Result<StudentExamResponse>> GetAsync(string examId, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (!Guid.TryParse(examId, out var id) || await Visible(me).AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct) is not { } exam)
            return Result<StudentExamResponse>.Failure(ExamNotFound());

        var now = clock.UtcNow;
        var item = (await DescribeAsync([exam], me, now, ct))[0];
        var consented = await db.ProctoringConsents.AnyAsync(c => c.ExamId == id && c.StudentId == me, ct);
        var verifiedUntil = RequiresIdentityCheck(exam)
            ? await db.IdentityVerifications.Where(v => v.ExamId == id && v.StudentId == me && v.Verified && v.ExpiresAt > now).MaxAsync(v => v.ExpiresAt, ct)
            : null;
        return Result<StudentExamResponse>.Success(item with
        {
            Instructions = exam.Instructions,
            ProctoringConsentGiven = consented,
            IdentityVerifiedUntil = verifiedUntil,
        });
    }

    // Published exams assigned to the student.
    public IQueryable<Exam> Visible(Guid studentId) =>
        assignments.ExamsAssignedTo(studentId).Where(e => e.Status == ExamStatus.Published);

    // The student's exams for one list filter (all, upcoming, available, completed, missed, terminated). Also used by the student dashboard,
    // so its counts match the lists.
    public IQueryable<Exam> Filtered(Guid studentId, string filter, DateTimeOffset now)
    {
        var exams = Visible(studentId);
        var mine = db.ExamAttempts.Where(a => a.StudentId == studentId);
        return filter switch
        {
            "upcoming" => exams.Where(e => e.StartsAt > now),
            "available" => exams.Where(e => e.StartsAt <= now && e.StartsAt.AddMinutes(e.DurationMinutes) > now
                && !mine.Any(a => a.ExamId == e.Id && a.Status != AttemptStatus.InProgress)),
            "completed" => exams.Where(e => mine.Any(a => a.ExamId == e.Id
                && (a.Status != AttemptStatus.InProgress || e.StartsAt.AddMinutes(e.DurationMinutes) <= now))),
            "missed" => exams.Where(e => e.StartsAt.AddMinutes(e.DurationMinutes) <= now && !mine.Any(a => a.ExamId == e.Id)),
            // Phase 13: attempts ended at the proctoring warning limit (also listed under "completed").
            "terminated" => exams.Where(e => mine.Any(a => a.ExamId == e.Id && a.Status == AttemptStatus.Terminated)),
            _ => exams,
        };
    }

    internal async Task<List<StudentExamResponse>> DescribeAsync(List<Exam> exams, Guid me, DateTimeOffset now, CancellationToken ct)
    {
        var ids = exams.Select(e => e.Id).ToList();
        var stats = await db.Questions.Where(q => ids.Contains(q.ExamId)).GroupBy(q => q.ExamId)
            .Select(g => new { ExamId = g.Key, Count = g.Count(), Total = g.Sum(q => q.Marks ?? 0) })
            .ToListAsync(ct);
        var attempts = await db.ExamAttempts.AsNoTracking().Where(a => a.StudentId == me && ids.Contains(a.ExamId)).ToListAsync(ct);
        var subjectIds = exams.Where(e => e.SubjectId != null).Select(e => e.SubjectId!.Value).Distinct().ToList();
        var subjects = await db.Subjects.Where(s => subjectIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);

        return exams.Select(e =>
        {
            var stat = stats.SingleOrDefault(s => s.ExamId == e.Id);
            var attempt = attempts.SingleOrDefault(a => a.ExamId == e.Id);
            var open = e.PhaseAt(now) == ExamPhase.Open;
            return new StudentExamResponse(
                e.Id, e.Title, e.Description, e.SubjectId is { } s && subjects.TryGetValue(s, out var name) ? name : null,
                e.StartsAt, e.DurationMinutes, e.EndsAt, e.PhaseAt(now).ToString(), e.DisplayStatusAt(now),
                stat?.Count ?? 0, stat?.Total ?? 0, e.AllowBackNavigation,
                attempt is null ? null : new StudentAttemptSummary(attempt.Id, attempt.Status.ToString(), attempt.StartedAt, attempt.SubmittedAt),
                open && (attempt is null || attempt.Status == AttemptStatus.InProgress),
                // Only after the instructor's release, MCQ-only exams included (U-11).
                attempt is not null && attempt.Status != AttemptStatus.InProgress && attempt.GradingStatus == GradingStatus.Graded
                    && e.ResultsPublishedAt is not null)
            {
                RequiresIdentityVerification = RequiresIdentityCheck(e),
                LiveIdentityCheck = aiProctoring.IsEnabled,
            };
        }).ToList();
    }

    private static AppError ExamNotFound() => new(ErrorCodes.ExamNotFound, "The exam was not found.");
}
