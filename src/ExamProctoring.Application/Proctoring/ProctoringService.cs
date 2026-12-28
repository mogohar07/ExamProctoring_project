using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Attempts;
using ExamProctoring.Application.Audit;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Exams;
using ExamProctoring.Application.Grading;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Proctoring;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Application.Proctoring;

// Proctoring (architecture §5.4, FR-21/22/26-30): consent, browser events, heartbeats, warnings and termination at the
// exam's warning limit, and the instructor's incident review and integrity report. Integrity data is advisory: it never
// changes a grade and students never see it (only their own warning count against the limit).
public sealed class ProctoringService(
    IAppDbContext db,
    StudentExamService studentExams,
    GradingService grading,
    AuditTrail audit,
    IOptions<ProctoringOptions> options,
    IExamSettings examSettings,
    IClock clock,
    ICurrentUser currentUser,
    Notifications.NotificationService notifications,
    ILogger<ProctoringService> logger)
{
    public const int MaxPageSize = 100;

    // Recorded by the server only: a silent exam page, and the Examora AI service's own warnings.
    private static readonly HashSet<ProctoringEventType> ServerOnly =
        [ProctoringEventType.HeartbeatMissed, ProctoringEventType.IdentityMismatch, ProctoringEventType.OtherAiWarning];

    private ProctoringOptions Options => options.Value;

    private TimeSpan Grace => TimeSpan.FromSeconds(examSettings.SubmissionGraceSeconds);

    // ---- Student (website) ----

    // POST /api/exams/{id}/consent. Giving consent again keeps the first time.
    public async Task<Result<ConsentResponse>> ConsentAsync(string examId, ConsentRequest request, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (!Guid.TryParse(examId, out var id) || !await studentExams.Visible(me).AnyAsync(e => e.Id == id, ct))
            return Result<ConsentResponse>.Failure(new AppError(ErrorCodes.ExamNotFound, "The exam was not found."));
        if (request.Accepted != true)
            return Result<ConsentResponse>.Failure(Field("accepted", "Consent to proctoring is required to take this exam."));

        var existing = await db.ProctoringConsents.AsNoTracking().SingleOrDefaultAsync(c => c.ExamId == id && c.StudentId == me, ct);
        if (existing is not null)
            return Result<ConsentResponse>.Success(new ConsentResponse(id, existing.ConsentedAt));

        var consent = new ProctoringConsent { ExamId = id, StudentId = me, ConsentedAt = clock.UtcNow };
        db.ProctoringConsents.Add(consent);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two tabs consenting at once: the first one stands.
            db.ProctoringConsents.Entry(consent).State = EntityState.Detached;
            consent = await db.ProctoringConsents.AsNoTracking().SingleAsync(c => c.ExamId == id && c.StudentId == me, CancellationToken.None);
        }

        return Result<ConsentResponse>.Success(new ConsentResponse(id, consent.ConsentedAt));
    }

    public Task<bool> HasConsentAsync(Guid examId, Guid studentId, CancellationToken ct) =>
        Options.RequireConsent
            ? db.ProctoringConsents.AnyAsync(c => c.ExamId == examId && c.StudentId == studentId, ct)
            : Task.FromResult(true);

    // POST /api/attempts/{id}/events
    public async Task<Result<ProctoringStateResponse>> RecordEventAsync(string attemptId, ProctoringEventRequest request, CancellationToken ct)
    {
        if (await OwnAttemptAsync(attemptId, ct) is not { } attempt)
            return Result<ProctoringStateResponse>.Failure(AttemptNotFound());
        if (!Enum.TryParse<ProctoringEventType>(request.Type, ignoreCase: true, out var type) || !Enum.IsDefined(type)
            || ServerOnly.Contains(type) || int.TryParse(request.Type, out _))
            return Result<ProctoringStateResponse>.Failure(Field("type",
                $"Type must be one of: {string.Join(", ", Enum.GetValues<ProctoringEventType>().Where(t => !ServerOnly.Contains(t)))}."));
        if (request.Details is { Length: > ProctoringEvent.DetailsMaxLength })
            return Result<ProctoringStateResponse>.Failure(Field("details", $"Details must be at most {ProctoringEvent.DetailsMaxLength} characters."));
        if (request.Confidence is < 0m or > 1m)
            return Result<ProctoringStateResponse>.Failure(Field("confidence", "Confidence must be between 0 and 1."));
        var evidence = string.IsNullOrWhiteSpace(request.EvidenceReference) ? null : request.EvidenceReference.Trim();
        if (evidence is { Length: > ProctoringEvent.EvidenceReferenceMaxLength } || (evidence is not null && evidence.Any(char.IsControl)))
            return Result<ProctoringStateResponse>.Failure(Field("evidenceReference",
                $"Evidence reference must be at most {ProctoringEvent.EvidenceReferenceMaxLength} characters, without control characters."));

        return await RecordAsync(attempt, type, ProctoringEventSource.Browser, request.OccurredAt, request.Details, ct,
            request.Confidence is { } c ? Math.Round(c, 3, MidpointRounding.AwayFromZero) : null, evidence);
    }

    // POST /api/attempts/{id}/heartbeat: the exam page checks in. A long silence before it is recorded as HeartbeatMissed.
    public async Task<Result<ProctoringStateResponse>> HeartbeatAsync(string attemptId, CancellationToken ct)
    {
        if (await OwnAttemptAsync(attemptId, ct) is not { } attempt)
            return Result<ProctoringStateResponse>.Failure(AttemptNotFound());

        var now = clock.UtcNow;
        var silentFor = now - (attempt.LastHeartbeatAt ?? attempt.StartedAt);
        await db.ExamAttempts.Where(a => a.Id == attempt.Id && a.Status == AttemptStatus.InProgress)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LastHeartbeatAt, now), ct);
        if (attempt.Status == AttemptStatus.InProgress && silentFor > TimeSpan.FromSeconds(Options.HeartbeatGraceSeconds))
            return await RecordAsync(attempt, ProctoringEventType.HeartbeatMissed, ProctoringEventSource.Server, null,
                $"No heartbeat for {(int)silentFor.TotalSeconds} s.", ct);
        return await StateAsync(attempt.Id, terminated: false, ct);
    }

    // Background (AttemptAutoSubmitService): open attempts whose page has been silent longer than the grace get one
    // HeartbeatMissed event per grace period. Returns how many were flagged.
    public async Task<int> FlagSilentAttemptsAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        var silentSince = now - TimeSpan.FromSeconds(Options.HeartbeatGraceSeconds);
        var silent = await db.ExamAttempts.AsNoTracking()
            .Where(a => a.Status == AttemptStatus.InProgress && a.Deadline >= now && (a.LastHeartbeatAt ?? a.StartedAt) < silentSince)
            .Take(500).ToListAsync(ct);
        foreach (var attempt in silent)
        {
            var updated = await db.ExamAttempts
                .Where(a => a.Id == attempt.Id && a.Status == AttemptStatus.InProgress && (a.LastHeartbeatAt ?? a.StartedAt) < silentSince)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.LastHeartbeatAt, now), ct);
            if (updated > 0)
                await RecordAsync(attempt, ProctoringEventType.HeartbeatMissed, ProctoringEventSource.Server, null,
                    $"No heartbeat for {(int)(now - (attempt.LastHeartbeatAt ?? attempt.StartedAt)).TotalSeconds} s.", ct);
        }

        return silent.Count;
    }

    private async Task<Result<ProctoringStateResponse>> RecordAsync(
        ExamAttempt attempt, ProctoringEventType type, ProctoringEventSource source, DateTimeOffset? occurredAt, string? details, CancellationToken ct,
        decimal? confidence = null, string? evidenceReference = null)
    {
        var now = clock.UtcNow;
        var cutoff = now - Grace;
        var countsAsWarning = Options.CountsAsWarning(type);
        var warningLimit = await db.Exams.Where(e => e.Id == attempt.ExamId).Select(e => e.WarningLimit).SingleAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // The attempt lock, taken only while the attempt is open; raises the warning count in the same statement.
        var locked = await db.ExamAttempts
            .Where(a => a.Id == attempt.Id && a.Status == AttemptStatus.InProgress && a.Deadline >= cutoff)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.WarningCount, a => a.WarningCount + (countsAsWarning ? 1 : 0)), ct);
        if (locked == 0)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return Result<ProctoringStateResponse>.Failure(new AppError(ErrorCodes.AttemptClosed, "The attempt is closed: it was submitted or its time is over."));
        }

        if (await db.ProctoringEvents.CountAsync(e => e.AttemptId == attempt.Id, ct) < Options.MaxEventsPerAttempt)
        {
            db.ProctoringEvents.Add(new ProctoringEvent
            {
                AttemptId = attempt.Id,
                EventType = type,
                Source = source,
                ClientOccurredAt = occurredAt,
                ReceivedAt = now,
                Weight = Options.WeightOf(type),
                CountedAsWarning = countsAsWarning,
                Details = string.IsNullOrWhiteSpace(details) ? null : details.Trim(),
                Confidence = confidence,
                EvidenceReference = evidenceReference,
            });
            await db.SaveChangesAsync(ct);
        }

        var terminated = false;
        if (Options.TerminateAtWarningLimit && countsAsWarning)
        {
            terminated = await db.ExamAttempts
                .Where(a => a.Id == attempt.Id && a.Status == AttemptStatus.InProgress && a.WarningCount >= warningLimit)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.Status, AttemptStatus.Terminated)
                    .SetProperty(a => a.SubmittedAt, now)
                    .SetProperty(a => a.GradingStatus, GradingStatus.Pending), ct) > 0;
        }

        await transaction.CommitAsync(ct);
        if (terminated)
            await AfterTerminationAsync(attempt.Id, warningLimit, ct);

        return await StateAsync(attempt.Id, terminated, ct);
    }

    private async Task AfterTerminationAsync(Guid attemptId, int warningLimit, CancellationToken ct)
    {
        logger.LogInformation("Attempt {AttemptId} terminated at the warning limit ({WarningLimit}).", attemptId, warningLimit);
        await AiProctoring.AiSessionStops.RequestForAttemptAsync(db, attemptId, AiProctoring.AiSessionStops.WarningLimitReached, clock.UtcNow, ct);
        await grading.AutoGradeAsync(attemptId, ct);
        await notifications.AttemptTerminatedAsync(attemptId);
        await notifications.ProctoringAlertAsync(attemptId);
    }

    // ---- The Examora AI service (AiIngestService) ----

    // One warning of the AI service, stored once per (AI session, violation id) however often it arrives (webhook,
    // reconciliation, final result). It counts as a warning only while the attempt is open; a warning that arrives after
    // the attempt closed is kept for the instructor's review. At the exam's warning limit the attempt is terminated and
    // its monitoring stop is requested (idempotent: the attempt can be terminated only once).
    public async Task<AiWarningRecorded> RecordAiWarningAsync(AiWarningInput warning, CancellationToken ct)
    {
        if (await db.ProctoringEvents.AsNoTracking()
                .Where(e => e.AiSessionId == warning.AiSessionId && e.AiViolationId == warning.ViolationId)
                .Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct) is { } existing)
            return new AiWarningRecorded(existing, Duplicate: true, TerminatedAtLimit: false);

        var now = clock.UtcNow;
        var cutoff = now - Grace;
        var countsAsWarning = Options.CountsAsWarning(warning.Type);
        var attempt = await db.ExamAttempts.AsNoTracking().SingleAsync(a => a.Id == warning.AttemptId, ct);
        var warningLimit = await db.Exams.Where(e => e.Id == attempt.ExamId).Select(e => e.WarningLimit).SingleAsync(ct);

        var incident = new ProctoringEvent
        {
            AttemptId = attempt.Id,
            EventType = warning.Type,
            Source = ProctoringEventSource.Server,
            ClientOccurredAt = warning.OccurredAt,
            ReceivedAt = now,
            Weight = Options.WeightOf(warning.Type),
            Details = string.IsNullOrWhiteSpace(warning.Details) ? null : Truncate(warning.Details.Trim(), ProctoringEvent.DetailsMaxLength),
            Confidence = warning.Confidence,
            AiSessionId = warning.AiSessionId,
            AiViolationId = warning.ViolationId,
            AiEventType = warning.AiEventType is null ? null : Truncate(warning.AiEventType, 40),
            AiWarningNumber = warning.WarningNumber,
        };

        var terminated = false;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var open = await db.ExamAttempts
                .Where(a => a.Id == attempt.Id && a.Status == AttemptStatus.InProgress && a.Deadline >= cutoff)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.WarningCount, a => a.WarningCount + (countsAsWarning ? 1 : 0)), ct) > 0;
            incident.CountedAsWarning = open && countsAsWarning;
            db.ProctoringEvents.Add(incident);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // The same warning arrived twice at once (webhook and reconciliation): the unique index keeps one.
                await transaction.RollbackAsync(CancellationToken.None);
                db.ProctoringEvents.Entry(incident).State = EntityState.Detached;
                var id = await db.ProctoringEvents.AsNoTracking()
                    .Where(e => e.AiSessionId == warning.AiSessionId && e.AiViolationId == warning.ViolationId)
                    .Select(e => (Guid?)e.Id).FirstOrDefaultAsync(CancellationToken.None);
                return new AiWarningRecorded(id, Duplicate: true, TerminatedAtLimit: false);
            }

            if (open && countsAsWarning && Options.TerminateAtWarningLimit)
            {
                terminated = await db.ExamAttempts
                    .Where(a => a.Id == attempt.Id && a.Status == AttemptStatus.InProgress && a.WarningCount >= warningLimit)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(a => a.Status, AttemptStatus.Terminated)
                        .SetProperty(a => a.SubmittedAt, now)
                        .SetProperty(a => a.GradingStatus, GradingStatus.Pending), ct) > 0;
            }

            await transaction.CommitAsync(ct);
        }

        if (terminated)
            await AfterTerminationAsync(attempt.Id, warningLimit, ct);
        return new AiWarningRecorded(incident.Id, Duplicate: false, TerminatedAtLimit: terminated);
    }

    // exam.terminated from the AI service (more than one face for 10 s): the attempt ends like at the warning limit.
    // Returns false when the attempt was already closed (a repeated event changes nothing).
    public async Task<bool> TerminateByAiAsync(Guid attemptId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var terminated = await db.ExamAttempts
            .Where(a => a.Id == attemptId && a.Status == AttemptStatus.InProgress)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Status, AttemptStatus.Terminated)
                .SetProperty(a => a.SubmittedAt, now)
                .SetProperty(a => a.GradingStatus, GradingStatus.Pending), ct) > 0;
        if (!terminated)
            return false;
        logger.LogInformation("Attempt {AttemptId} terminated by the AI service (more than one face).", attemptId);
        await grading.AutoGradeAsync(attemptId, ct);
        await notifications.AttemptTerminatedAsync(attemptId);
        await notifications.ProctoringAlertAsync(attemptId);
        return true;
    }

    // A server-detected event on an open attempt (the AI service lost the camera stream). False when the attempt is closed.
    public async Task<bool> RecordServerEventAsync(Guid attemptId, ProctoringEventType type, string details, CancellationToken ct)
    {
        var attempt = await db.ExamAttempts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == attemptId, ct);
        if (attempt is null || attempt.Status != AttemptStatus.InProgress)
            return false;
        return (await RecordAsync(attempt, type, ProctoringEventSource.Server, null, details, ct)).IsSuccess;
    }

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];

    private async Task<Result<ProctoringStateResponse>> StateAsync(Guid attemptId, bool terminated, CancellationToken ct)
    {
        var attempt = await db.ExamAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId, ct);
        var limit = await db.Exams.Where(e => e.Id == attempt.ExamId).Select(e => e.WarningLimit).SingleAsync(ct);
        var now = clock.UtcNow;
        var remaining = attempt.Status == AttemptStatus.InProgress ? Math.Max(0, (int)Math.Ceiling((attempt.Deadline - now).TotalSeconds)) : 0;
        return Result<ProctoringStateResponse>.Success(new ProctoringStateResponse(attempt.Id, attempt.WarningCount, limit,
            terminated || attempt.Status == AttemptStatus.Terminated, attempt.Status.ToString(), now, remaining));
    }

    // ---- Instructor ----

    // GET /api/incidents
    public async Task<Result<IncidentListResponse>> ListIncidentsAsync(IncidentListQuery query, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        Guid? examId = null, attemptId = null, studentId = null;
        IncidentDecision? decision = null;
        if (query.ExamId is not null)
        {
            if (Guid.TryParse(query.ExamId, out var e)) examId = e;
            else errors["examId"] = ["examId must be an exam id."];
        }
        if (query.AttemptId is not null)
        {
            if (Guid.TryParse(query.AttemptId, out var a)) attemptId = a;
            else errors["attemptId"] = ["attemptId must be an attempt id."];
        }
        if (query.StudentId is not null)
        {
            if (Guid.TryParse(query.StudentId, out var st)) studentId = st;
            else errors["studentId"] = ["studentId must be a student id."];
        }
        if (query.Decision is not null)
        {
            if (Enum.TryParse<IncidentDecision>(query.Decision, true, out var d) && Enum.IsDefined(d) && !int.TryParse(query.Decision, out _)) decision = d;
            else errors["decision"] = ["Decision must be Pending, Dismissed or Confirmed."];
        }
        if (query.Page is < 1)
            errors["page"] = ["Page must be 1 or greater."];
        if (query.PageSize is < 1 or > MaxPageSize)
            errors["pageSize"] = [$"Page size must be between 1 and {MaxPageSize}."];
        if (errors.Count > 0)
            return Result<IncidentListResponse>.Failure(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors));

        var rows = OwnIncidents();
        if (examId is { } ex) rows = rows.Where(r => r.Attempt.ExamId == ex);
        if (attemptId is { } at) rows = rows.Where(r => r.Event.AttemptId == at);
        if (studentId is { } sd) rows = rows.Where(r => r.Attempt.StudentId == sd);
        if (decision is { } de) rows = rows.Where(r => r.Event.Decision == de);

        var page = query.Page ?? 1;
        var size = query.PageSize ?? 20;
        var total = await rows.CountAsync(ct);
        var items = await rows.OrderByDescending(r => r.Event.ReceivedAt).ThenBy(r => r.Event.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        var evidence = await EvidenceOfAsync([.. items.Select(i => i.Event.Id)], ct);
        return Result<IncidentListResponse>.Success(new IncidentListResponse([.. items.Select(i => ToResponse(i, evidence))], page, size, total));
    }

    // GET /api/incidents/{id}
    public async Task<Result<IncidentResponse>> GetIncidentAsync(string incidentId, CancellationToken ct)
    {
        if (!Guid.TryParse(incidentId, out var id) || await OwnIncidents().SingleOrDefaultAsync(r => r.Event.Id == id, ct) is not { } row)
            return Result<IncidentResponse>.Failure(IncidentNotFound());
        return Result<IncidentResponse>.Success(ToResponse(row, await EvidenceOfAsync([row.Event.Id], ct)));
    }

    // Whether the current instructor may see this incident (its exam is one they manage).
    public async Task<bool> IsOwnIncidentAsync(Guid incidentId, CancellationToken ct) =>
        await OwnIncidents().AnyAsync(r => r.Event.Id == incidentId, ct);

    private async Task<ILookup<Guid, AiProctoring.IncidentEvidence>> EvidenceOfAsync(List<Guid> incidentIds, CancellationToken ct) =>
        (await db.AiEvidenceFiles.AsNoTracking().Where(f => incidentIds.Contains(f.ProctoringEventId))
            .Select(f => new { f.ProctoringEventId, f.Kind, f.Status }).ToListAsync(ct))
        .OrderBy(f => f.Kind)
        .ToLookup(f => f.ProctoringEventId, f => new AiProctoring.IncidentEvidence(f.Kind.ToString(), f.Status.ToString()));

    // PUT /api/incidents/{id}/decision. Audited. A decision never changes a grade or reopens a terminated attempt.
    public async Task<Result<IncidentResponse>> DecideAsync(string incidentId, IncidentDecisionRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(incidentId, out var id) || !await OwnIncidents().AnyAsync(r => r.Event.Id == id, ct))
            return Result<IncidentResponse>.Failure(IncidentNotFound());
        var errors = new Dictionary<string, string[]>();
        if (!Enum.TryParse<IncidentDecision>(request.Decision, true, out var decision) || decision == IncidentDecision.Pending
            || !Enum.IsDefined(decision) || int.TryParse(request.Decision, out _))
            errors["decision"] = ["Decision must be Dismissed or Confirmed."];
        if (request.Note is { Length: > ProctoringEvent.NoteMaxLength })
            errors["note"] = [$"The note must be at most {ProctoringEvent.NoteMaxLength} characters."];
        if (errors.Count > 0)
            return Result<IncidentResponse>.Failure(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.", errors));

        var incident = await db.ProctoringEvents.SingleAsync(e => e.Id == id, ct);
        var previous = incident.Decision;
        incident.Decision = decision;
        incident.DecisionNote = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        incident.DecidedById = currentUser.UserId;
        incident.DecidedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(AuditActions.ReviewIncident, "proctoring_event", id.ToString(), $"decision={previous}->{decision}", ct);
        return await GetIncidentAsync(incidentId, ct);
    }

    // GET /api/exams/{id}/integrity
    public async Task<Result<ExamIntegrityResponse>> IntegrityAsync(string examId, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (!Guid.TryParse(examId, out var id) || await db.Exams.ManagedBy(db, me).AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct) is not { } exam)
            return Result<ExamIntegrityResponse>.Failure(new AppError(ErrorCodes.ExamNotFound, "The exam was not found."));

        var attempts = await (from a in db.ExamAttempts.AsNoTracking()
                              join u in db.Users.AsNoTracking() on a.StudentId equals u.Id
                              where a.ExamId == id
                              orderby u.FullName, a.Id
                              select new { a.Id, a.StudentId, u.FullName, a.Status, a.WarningCount }).ToListAsync(ct);
        var ids = attempts.Select(a => a.Id).ToList();
        var stats = await db.ProctoringEvents.AsNoTracking().Where(e => ids.Contains(e.AttemptId))
            .GroupBy(e => e.AttemptId)
            .Select(g => new
            {
                AttemptId = g.Key,
                Events = g.Count(),
                Pending = g.Count(e => e.Decision == IncidentDecision.Pending),
                Score = g.Where(e => e.Decision != IncidentDecision.Dismissed).Sum(e => e.Weight),
            }).ToDictionaryAsync(s => s.AttemptId, ct);

        var rows = attempts.Select(a =>
        {
            stats.TryGetValue(a.Id, out var s);
            var score = s?.Score ?? 0;
            return new AttemptIntegrity(a.Id, a.StudentId, a.FullName, a.Status.ToString(), a.WarningCount, s?.Events ?? 0, s?.Pending ?? 0, score, Options.RiskLevel(score));
        }).ToList();
        return Result<ExamIntegrityResponse>.Success(new ExamIntegrityResponse(exam.Id, exam.Title, exam.WarningLimit, rows));
    }

    private IQueryable<IncidentRow> OwnIncidents()
    {
        var me = currentUser.UserId;
        return from ev in db.ProctoringEvents.AsNoTracking()
               join a in db.ExamAttempts.AsNoTracking() on ev.AttemptId equals a.Id
               join e in db.Exams.ManagedBy(db, me).AsNoTracking() on a.ExamId equals e.Id
               join u in db.Users.AsNoTracking() on a.StudentId equals u.Id
               select new IncidentRow { Event = ev, Attempt = a, StudentName = u.FullName };
    }

    private static IncidentResponse ToResponse(IncidentRow r, ILookup<Guid, AiProctoring.IncidentEvidence> evidence) =>
        new(r.Event.Id, r.Event.AttemptId, r.Attempt.ExamId, r.Attempt.StudentId, r.StudentName, r.Event.EventType.ToString(), r.Event.Source.ToString(),
            r.Event.ClientOccurredAt, r.Event.ReceivedAt, r.Event.Weight, r.Event.CountedAsWarning, r.Event.Details, r.Event.Decision.ToString(),
            r.Event.DecidedAt, r.Event.DecisionNote)
        {
            Confidence = r.Event.Confidence,
            EvidenceReference = r.Event.EvidenceReference,
            AiViolationId = r.Event.AiViolationId,
            AiEventType = r.Event.AiEventType,
            AiWarningNumber = r.Event.AiWarningNumber,
            Evidence = [.. evidence[r.Event.Id]],
        };

    private async Task<ExamAttempt?> OwnAttemptAsync(string attemptId, CancellationToken ct) =>
        Guid.TryParse(attemptId, out var id)
            ? await db.ExamAttempts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id && a.StudentId == currentUser.UserId, ct)
            : null;

    private static AppError AttemptNotFound() => new(ErrorCodes.AttemptNotFound, "The attempt was not found.");

    private static AppError IncidentNotFound() => new(ErrorCodes.IncidentNotFound, "The incident was not found.");

    private static AppError Field(string field, string message) =>
        new(ErrorCodes.ValidationFailed, "One or more fields are invalid.", new Dictionary<string, string[]> { [field] = [message] });

    // A class (not a record with a constructor) so EF can filter and order on its members before materializing.
    private sealed class IncidentRow
    {
        public required ProctoringEvent Event { get; init; }

        public required ExamAttempt Attempt { get; init; }

        public required string StudentName { get; init; }
    }
}
