using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Attempts;
using ExamProctoring.Application.Audit;
using ExamProctoring.Application.Common;
using ExamProctoring.Application.Exams;
using ExamProctoring.Application.Identity;
using ExamProctoring.Application.Proctoring;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Proctoring;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExamProctoring.Application.AiProctoring;

// The Examora AI service for students and staff (docs/EXAMORA_AI_INTEGRATION.md). The student's browser streams its
// camera straight to the AI service; this backend creates the sessions, gives the browser only {aiServerUrl,
// websocketPath, clientToken} of its own session, reads the results itself and decides. A student acts only on their
// own exam and attempt; staff only on the exams they manage.
public sealed class AiProctoringService(
    IAppDbContext db,
    IAiProctoringClient client,
    AiIngestService ingest,
    PreExamAttempts preExamAttempts,
    StudentExamService studentExams,
    ProctoringService proctoring,
    ISecretProtector protector,
    IIdentityDocumentStore store,
    IOptions<AiProctoringOptions> options,
    IOptions<FaceVerificationOptions> faceOptions,
    AuditTrail audit,
    IClock clock,
    ICurrentUser currentUser,
    ILogger<AiProctoringService> logger)
{
    private AiProctoringOptions Options => options.Value;

    // ---- Student (website) ----

    // POST /api/exams/{id}/pre-exam: Program 1 (anti-spoofing, head turn, face recognition against the registered photo).
    // An active session is returned again (a reloaded page reconnects); a blocked one needs a staff reset first.
    public async Task<Result<AiConnectionResponse>> StartPreExamAsync(string examId, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (!Guid.TryParse(examId, out var id) || await studentExams.Visible(me).AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct) is not { } exam)
            return Failure(ExamNotFound());
        if (!client.IsEnabled)
            return Failure(NotConfigured());

        var now = clock.UtcNow;
        var opensBefore = TimeSpan.FromMinutes(faceOptions.Value.VerificationValidMinutes);
        if (now >= exam.EndsAt)
            return Failure(new AppError(ErrorCodes.ExamNotAvailable, "The exam has ended."));
        if (exam.StartsAt - now > opensBefore)
            return Failure(new AppError(ErrorCodes.ExamNotAvailable,
                $"Identity verification opens {faceOptions.Value.VerificationValidMinutes} minutes before the exam starts."));
        if (await db.ExamAttempts.AnyAsync(a => a.ExamId == id && a.StudentId == me && a.Status != AttemptStatus.InProgress, ct))
            return Failure(new AppError(ErrorCodes.ExamNotAvailable, "You have already submitted this exam."));
        if (!await proctoring.HasConsentAsync(id, me, ct))
            return Failure(new AppError(ErrorCodes.ConsentRequired,
                "Consent to proctoring is required before the camera check (POST /api/exams/{id}/consent)."));

        var latest = await LatestPreExamAsync(me, id, ct);
        if (latest is { Status: AiSessionStatus.Active })
        {
            var current = await RefreshAsync(latest, ct);
            if (current is null)
                return Failure(Unavailable());
            if (current.Status == AiSessionStatus.Active && Connection(current) is { } again)
                return Result<AiConnectionResponse>.Success(again);
            latest = current;
        }
        if (latest is not null && (await CountAsync(latest, ct)).Blocked)
            return Failure(new AppError(ErrorCodes.PreExamBlocked,
                "The identity verification is blocked: every attempt was used. Ask the exam supervisor to allow new attempts."));

        var since = now.AddHours(-1);
        if (await db.AiSessions.CountAsync(s => s.StudentId == me && s.ExamId == id && s.Kind == AiSessionKind.PreExam && s.CreatedAt > since, ct)
            >= faceOptions.Value.MaxChecksPerHour)
            return Failure(new AppError(ErrorCodes.IdentityVerificationLimit,
                "Too many identity checks for this exam. Wait a while, or ask the exam supervisor for help."));

        var registration = await db.FaceRegistrations.AsNoTracking().SingleOrDefaultAsync(f => f.UserId == me, ct);
        if (registration is null)
            return Failure(new AppError(ErrorCodes.FaceNotRegistered, "Register your identity first: upload your Academic ID card (POST /api/me/identity-card)."));
        var stored = await store.ReadAsync(registration.StorageKey, ct);
        if (stored is null)
        {
            logger.LogError("The registered face {RegistrationId} has no stored photo.", registration.Id);
            return Failure(new AppError(ErrorCodes.FaceNotRegistered, "Your registered face is missing. Ask an administrator to register it again."));
        }
        var reference = protector.Unprotect(stored);

        var created = await CreateOnFreeInstanceAsync(AiSessionKind.PreExam, (url, sessionId) =>
            client.CreatePreExamAsync(url, new AiSessionIds(AiIds.For(me), AiIds.For(id), sessionId), reference, ct), ct);
        if (!created.IsSuccess)
            return Failure(created.Error!);
        var (instance, session) = created.Value;
        return Result<AiConnectionResponse>.Success(await SaveAsync(AiSessionKind.PreExam, me, id, null, null, instance, session, ct));
    }

    // GET /api/exams/{id}/pre-exam: the backend reads the AI service itself and decides; a passed verification is stored
    // (IdentityVerification) and lets the student start the exam. Nothing the browser reports is used.
    public async Task<Result<PreExamStatusResponse>> PreExamStatusAsync(string examId, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (!Guid.TryParse(examId, out var id) || !await studentExams.Visible(me).AnyAsync(e => e.Id == id, ct))
            return Result<PreExamStatusResponse>.Failure(ExamNotFound());
        if (!client.IsEnabled)
            return Result<PreExamStatusResponse>.Failure(NotConfigured());

        var session = await LatestPreExamAsync(me, id, ct);
        if (session is { Status: AiSessionStatus.Active } && await RefreshAsync(session, ct) is null)
            return Result<PreExamStatusResponse>.Failure(Unavailable());
        var (used, limit, blocked) = session is null ? (0, await preExamAttempts.LimitAsync(ct), false) : await CountAsync(session, ct);

        var now = clock.UtcNow;
        var verifiedUntil = await db.IdentityVerifications
            .Where(v => v.ExamId == id && v.StudentId == me && v.Verified && v.ExpiresAt > now)
            .MaxAsync(v => v.ExpiresAt, ct);
        var status = session?.Status switch
        {
            null => "none",
            AiSessionStatus.Active => "active",
            AiSessionStatus.Passed => "passed",
            _ when blocked => "blocked",
            AiSessionStatus.Lost => "lost",
            // The registered photo needs exactly one clear face: the student uploads the card again (POST /api/me/identity-card).
            AiSessionStatus.Failed when AiResults.IsReferenceUnusable(session.FinalResult) => "photo_unusable",
            AiSessionStatus.Failed when AiResults.IsSetupError(session.FinalResult) => "setup_error",
            _ => "failed",
        };
        return Result<PreExamStatusResponse>.Success(
            new PreExamStatusResponse(status, verifiedUntil is not null, verifiedUntil, used, limit));
    }

    // POST /api/attempts/{id}/monitoring: Program 2 for an open attempt, only after a passed pre-exam of the same student
    // and exam. An active session of the attempt is returned again (a reloaded page reconnects).
    public async Task<Result<AiConnectionResponse>> StartMonitoringAsync(string attemptId, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (!Guid.TryParse(attemptId, out var id)
            || await db.ExamAttempts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id && a.StudentId == me, ct) is not { } attempt)
            return Failure(new AppError(ErrorCodes.AttemptNotFound, "The attempt was not found."));
        if (!client.IsEnabled)
            return Failure(NotConfigured());
        if (attempt.Status != AttemptStatus.InProgress || clock.UtcNow > attempt.Deadline)
            return Failure(new AppError(ErrorCodes.AttemptClosed, "The attempt is closed: it was submitted or its time is over."));

        var active = await db.AiSessions
            .Where(s => s.AttemptId == attempt.Id && s.Kind == AiSessionKind.Monitoring && s.Status == AiSessionStatus.Active)
            .OrderByDescending(s => s.CreatedAt).FirstOrDefaultAsync(ct);
        if (active is not null)
        {
            var current = await RefreshAsync(active, ct);
            if (current is null)
                return Failure(Unavailable());
            if (current.Status == AiSessionStatus.Active && current.StopRequestedAt is null && Connection(current) is { } again)
                return Result<AiConnectionResponse>.Success(again);
        }

        var preExam = await db.AiSessions.AsNoTracking()
            .Where(s => s.StudentId == me && s.ExamId == attempt.ExamId && s.Kind == AiSessionKind.PreExam && s.Status == AiSessionStatus.Passed)
            .OrderByDescending(s => s.FinishedAt).FirstOrDefaultAsync(ct);
        if (preExam is null)
            return Failure(PreExamRequired());

        // The pre-exam result lives on the instance that ran it, so monitoring starts there too.
        var instance = Options.Instances.FirstOrDefault(i => SameUrl(i.Url, preExam.InstanceUrl));
        if (instance is null)
            return Failure(PreExamRequired());
        var monitoring = new AiMonitoringOptions(Options.PhoneDetection, Options.EyeTracking, Options.Evidence, Options.TestModeIntervalSeconds);
        AiCreatedSession? session = null;
        for (var tries = 0; tries < 2 && session is null; tries++)
        {
            var sessionId = AiIds.NewSessionId(AiSessionKind.Monitoring);
            try
            {
                session = await client.CreateMonitoringAsync(instance.Url,
                    new AiSessionIds(AiIds.For(me), AiIds.For(attempt.ExamId), sessionId), preExam.SessionId, monitoring, ct);
            }
            catch (AiServiceException exception) when (exception.Code == AiErrorCodes.SessionExists)
            {
            }
            catch (AiServiceException exception)
            {
                return Failure(Map(exception, "monitoring"));
            }
        }
        if (session is null)
            return Failure(Unavailable());
        return Result<AiConnectionResponse>.Success(
            await SaveAsync(AiSessionKind.Monitoring, me, attempt.ExamId, attempt.Id, preExam.SessionId, instance, session, ct));
    }

    // ---- Staff (the exam's instructors) ----

    // POST /api/exams/{examId}/students/{studentId}/pre-exam/reset: new attempts after a blocked verification. The student
    // may then start a new session, and the count starts from 0.
    public async Task<Result<PreExamResetResponse>> ResetPreExamAsync(string examId, string studentId, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (!Guid.TryParse(examId, out var id) || !await db.Exams.ManagedBy(db, me).AnyAsync(e => e.Id == id, ct))
            return Result<PreExamResetResponse>.Failure(ExamNotFound());
        if (!Guid.TryParse(studentId, out var student)
            || await LatestPreExamAsync(student, id, ct) is not { } session)
            return Result<PreExamResetResponse>.Failure(new AppError(ErrorCodes.AiSessionNotFound, "This student has no identity verification for this exam."));
        if (!client.IsEnabled)
            return Result<PreExamResetResponse>.Failure(NotConfigured());

        // Read first: the student may have used the last attempt a moment ago.
        if (session.Status == AiSessionStatus.Active && await RefreshAsync(session, ct) is null)
            return Result<PreExamResetResponse>.Failure(Unavailable());
        var reset = false;
        if ((await CountAsync(session, ct)).Blocked || session is { Status: AiSessionStatus.Blocked, ResetAt: null })
        {
            var now = clock.UtcNow;
            reset = await db.AiSessions.Where(s => s.Id == session.Id && s.ResetAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ResetAt, now).SetProperty(x => x.ResetById, me), ct) > 0;
        }

        if (reset)
        {
            await audit.WriteAsync(AuditActions.ResetPreExam, "ai_session", session.SessionId, $"exam={id};student={student}", ct);
            logger.LogInformation("Pre-exam verification of student {StudentId} for exam {ExamId} reset by {UserId}.", student, id, me);
        }
        return Result<PreExamResetResponse>.Success(new PreExamResetResponse(reset, session.SessionId));
    }

    // GET /api/exams/{id}/ai-sessions?studentId=: every AI session of the exam (or of one student), newest first.
    public async Task<Result<AiSessionListResponse>> ListSessionsAsync(string examId, string? studentId, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (!Guid.TryParse(examId, out var id) || !await db.Exams.ManagedBy(db, me).AnyAsync(e => e.Id == id, ct))
            return Result<AiSessionListResponse>.Failure(ExamNotFound());
        Guid? student = null;
        if (studentId is not null)
        {
            if (!Guid.TryParse(studentId, out var s))
                return Result<AiSessionListResponse>.Failure(new AppError(ErrorCodes.ValidationFailed, "One or more fields are invalid.",
                    new Dictionary<string, string[]> { ["studentId"] = ["studentId must be a student id."] }));
            student = s;
        }

        var rows = await (from s in db.AiSessions.AsNoTracking()
                          join u in db.Users.AsNoTracking() on s.StudentId equals u.Id
                          where s.ExamId == id && (student == null || s.StudentId == student)
                          orderby s.CreatedAt descending
                          select new { Session = s, u.FullName }).Take(500).ToListAsync(ct);
        var ids = rows.Select(r => r.Session.Id).ToList();
        var warnings = await db.ProctoringEvents.AsNoTracking().Where(e => e.AiSessionId != null && ids.Contains(e.AiSessionId.Value))
            .GroupBy(e => e.AiSessionId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return Result<AiSessionListResponse>.Success(new AiSessionListResponse(id, [.. rows.Select(r => new AiSessionSummary(
            r.Session.SessionId, r.Session.Kind.ToString(), r.Session.StudentId, r.FullName, r.Session.AttemptId, r.Session.Status.ToString(),
            r.Session.CreatedAt, r.Session.FinishedAt, r.Session.Attempts, r.Session.StopReason,
            warnings.GetValueOrDefault(r.Session.Id), r.Session.ResetAt))]));
    }

    // GET /api/incidents/{id}/evidence/{kind}: a copied screenshot (JPEG) or clip (MP4) of the instructor's own exam.
    public async Task<Result<AiEvidenceContent>> EvidenceAsync(string incidentId, string kind, CancellationToken ct)
    {
        if (!Guid.TryParse(incidentId, out var id) || !await proctoring.IsOwnIncidentAsync(id, ct))
            return Result<AiEvidenceContent>.Failure(new AppError(ErrorCodes.IncidentNotFound, "The incident was not found."));
        if (!Enum.TryParse<AiEvidenceKind>(kind, ignoreCase: true, out var evidenceKind) || !Enum.IsDefined(evidenceKind) || int.TryParse(kind, out _))
            return Result<AiEvidenceContent>.Failure(EvidenceNotFound());
        var file = await db.AiEvidenceFiles.AsNoTracking()
            .SingleOrDefaultAsync(f => f.ProctoringEventId == id && f.Kind == evidenceKind && f.Status == AiEvidenceStatus.Saved, ct);
        if (file?.StorageKey is null || await store.ReadAsync(file.StorageKey, ct) is not { } stored)
            return Result<AiEvidenceContent>.Failure(EvidenceNotFound());

        await audit.WriteAsync(AuditActions.ViewAiEvidence, "proctoring_event", id.ToString(), $"kind={evidenceKind}", ct);
        var contentType = file.ContentType ?? (evidenceKind == AiEvidenceKind.Video ? "video/mp4" : "image/jpeg");
        var extension = evidenceKind == AiEvidenceKind.Video ? "mp4" : "jpg";
        return Result<AiEvidenceContent>.Success(new AiEvidenceContent(protector.Unprotect(stored), contentType,
            $"incident-{id:N}-{file.ViolationId}-{evidenceKind.ToString().ToLowerInvariant()}.{extension}"));
    }

    // ---- Helpers ----

    private Task<AiSession?> LatestPreExamAsync(Guid studentId, Guid examId, CancellationToken ct) =>
        db.AiSessions.Where(s => s.StudentId == studentId && s.ExamId == examId && s.Kind == AiSessionKind.PreExam)
            .OrderByDescending(s => s.CreatedAt).FirstOrDefaultAsync(ct);

    // The attempts used and allowed at the face check, and whether the student needs a staff reset. The setting may have
    // changed since the student's latest session ended: raised, a blocked student goes on with the attempts that are left;
    // lowered, a session that failed with too many attempts becomes blocked, so that the instructor sees it.
    private async Task<(int Used, int Limit, bool Blocked)> CountAsync(AiSession latest, CancellationToken ct)
    {
        var limit = await preExamAttempts.LimitAsync(ct);
        var used = latest.Status == AiSessionStatus.Passed
            ? latest.Attempts ?? 0
            : await preExamAttempts.UsedAsync(latest.StudentId, latest.ExamId, null, ct);
        var blocked = latest.Status is AiSessionStatus.Failed or AiSessionStatus.Blocked or AiSessionStatus.Lost && used >= limit;
        if (blocked && latest.Status != AiSessionStatus.Blocked)
        {
            await db.AiSessions.Where(s => s.Id == latest.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, AiSessionStatus.Blocked), ct);
            latest.Status = AiSessionStatus.Blocked;
        }
        return (used, limit, blocked);
    }

    // Reads an active session from the AI service, applies the attempt limit and a final result. Null when the service
    // cannot be reached.
    private async Task<AiSession?> RefreshAsync(AiSession session, CancellationToken ct)
    {
        try
        {
            var state = await preExamAttempts.ReadAsync(session, ct);
            if (state.Final is { } final)
            {
                if (session.Kind == AiSessionKind.PreExam)
                    await ingest.ApplyPreExamFinalAsync(session, final, ct);
                else
                    await ingest.ApplyMonitoringFinalAsync(session, final, ct);
            }
            return session;
        }
        catch (AiServiceException exception) when (exception.Status == 404)
        {
            await ingest.MarkLostAsync(session, "the AI service no longer knows the session", ct);
            return session;
        }
        catch (AiServiceException exception)
        {
            logger.LogWarning("AI session {SessionId} could not be read: {Code}.", session.SessionId, exception.Code);
            return null;
        }
    }

    // GET /health on every instance; the session goes to the one with the most free places (one instance serves about 4
    // students). A 503 server_full there moves on to the next one.
    private async Task<Result<(AiInstanceOptions Instance, AiCreatedSession Session)>> CreateOnFreeInstanceAsync(
        AiSessionKind kind, Func<string, string, Task<AiCreatedSession>> create, CancellationToken ct)
    {
        var health = await Task.WhenAll(Options.Instances.Select(async i => (Instance: i, Health: await client.HealthAsync(i.Url, ct))));
        var reachable = health.Where(h => h.Health is { ModelsReady: true }).ToList();
        if (reachable.Count == 0)
            return Result<(AiInstanceOptions, AiCreatedSession)>.Failure(Unavailable());

        foreach (var (instance, _) in reachable.Where(h => h.Health!.FreeSlots > 0).OrderByDescending(h => h.Health!.FreeSlots))
        {
            for (var tries = 0; tries < 2; tries++)
            {
                try
                {
                    return Result<(AiInstanceOptions, AiCreatedSession)>.Success((instance, await create(instance.Url, AiIds.NewSessionId(kind))));
                }
                catch (AiServiceException exception) when (exception.Code == AiErrorCodes.SessionExists)
                {
                }
                catch (AiServiceException exception) when (exception.Code == AiErrorCodes.ServerFull)
                {
                    break;
                }
                catch (AiServiceException exception)
                {
                    return Result<(AiInstanceOptions, AiCreatedSession)>.Failure(Map(exception, kind.ToString()));
                }
            }
        }
        return Result<(AiInstanceOptions, AiCreatedSession)>.Failure(new AppError(ErrorCodes.AiServerFull,
            "Every exam camera server is full right now. Try again in a minute."));
    }

    private async Task<AiConnectionResponse> SaveAsync(AiSessionKind kind, Guid studentId, Guid examId, Guid? attemptId, string? preExamSessionId,
        AiInstanceOptions instance, AiCreatedSession created, CancellationToken ct)
    {
        var session = new AiSession
        {
            SessionId = created.SessionId,
            Kind = kind,
            StudentId = studentId,
            ExamId = examId,
            AttemptId = attemptId,
            PreExamSessionId = preExamSessionId,
            InstanceUrl = instance.Url,
            WsUrl = instance.WsUrl,
            ClientTokenProtected = protector.Protect(created.ClientToken),
            CreatedAt = clock.UtcNow,
        };
        db.AiSessions.Add(session);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("AI {Kind} session {SessionId} created for student {StudentId}, exam {ExamId}.", kind, session.SessionId, studentId, examId);
        return new AiConnectionResponse(instance.WsUrl, created.WebsocketPath, created.ClientToken);
    }

    private AiConnectionResponse? Connection(AiSession session) =>
        session.ClientTokenProtected is null
            ? null
            : new AiConnectionResponse(session.WsUrl, WebsocketPath(session), protector.Unprotect(session.ClientTokenProtected));

    private static string WebsocketPath(AiSession session) =>
        (session.Kind == AiSessionKind.PreExam ? "/ws/pre-exam/" : "/ws/exam-monitoring/") + session.SessionId;

    private AppError Map(AiServiceException exception, string what)
    {
        logger.LogWarning("The AI service refused the {What} request: {Status} {Code}.", what, exception.Status, exception.Code);
        return exception.Code switch
        {
            AiErrorCodes.ServerFull => new AppError(ErrorCodes.AiServerFull, "Every exam camera server is full right now. Try again in a minute."),
            AiErrorCodes.PreExamRequired or AiErrorCodes.PreExamNotPassed => PreExamRequired(),
            AiErrorCodes.ReferenceImageRequired or AiErrorCodes.InvalidFrame or AiErrorCodes.SetupError or "invalid_base64" =>
                new AppError(ErrorCodes.FaceReferenceUnusable,
                    "Your registered Academic ID photo cannot be used for the camera check. Ask an administrator to upload a clearer card photo."),
            _ => Unavailable(),
        };
    }

    private static bool SameUrl(string a, string b) => string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    private static AppError ExamNotFound() => new(ErrorCodes.ExamNotFound, "The exam was not found.");

    private static AppError NotConfigured() => new(ErrorCodes.AiNotConfigured, "The exam camera (AI proctoring) is not configured on this server.");

    private static AppError Unavailable() => new(ErrorCodes.AiServiceUnavailable, "The exam camera service is not available. Try again in a minute.");

    private static AppError PreExamRequired() => new(ErrorCodes.PreExamRequired,
        "A passed live identity verification is required first (POST /api/exams/{id}/pre-exam).");

    private static AppError EvidenceNotFound() => new(ErrorCodes.EvidenceNotFound, "This evidence is not available.");

    private static Result<AiConnectionResponse> Failure(AppError error) => Result<AiConnectionResponse>.Failure(error);
}
