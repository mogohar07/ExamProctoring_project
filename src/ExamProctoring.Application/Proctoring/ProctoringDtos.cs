namespace ExamProctoring.Application.Proctoring;

public sealed record ConsentRequest(bool? Accepted);

public sealed record ConsentResponse(Guid ExamId, DateTimeOffset ConsentedAt);

// POST /api/attempts/{id}/events. Type is one of ProctoringEventType except HeartbeatMissed (server only).
// Confidence (0 to 1) and EvidenceReference (Phase 13) are optional: the AI detection service's score and its reference
// to the evidence it keeps. The server never stores images, video or audio.
public sealed record ProctoringEventRequest(string? Type, DateTimeOffset? OccurredAt, string? Details)
{
    public decimal? Confidence { get; init; }

    public string? EvidenceReference { get; init; }
}

// What the exam page shows: the warning count against the limit, and whether the attempt was just terminated.
public sealed record ProctoringStateResponse(Guid AttemptId, int WarningCount, int WarningLimit, bool Terminated, string Status, DateTimeOffset ServerNow, int RemainingSeconds);

// ---- Instructor ----

public sealed record IncidentResponse(
    Guid Id,
    Guid AttemptId,
    Guid ExamId,
    Guid StudentId,
    string StudentName,
    string Type,
    string Source,
    DateTimeOffset? OccurredAt,
    DateTimeOffset ReceivedAt,
    int Weight,
    bool CountedAsWarning,
    string? Details,
    string Decision,
    DateTimeOffset? DecidedAt,
    string? DecisionNote)
{
    // Phase 13: the AI detection service's confidence (0 to 1) and evidence reference, when the client sent them.
    public decimal? Confidence { get; init; }

    public string? EvidenceReference { get; init; }
}

public sealed record IncidentListQuery(string? ExamId, string? AttemptId, string? Decision, int? Page, int? PageSize);

public sealed record IncidentListResponse(IReadOnlyList<IncidentResponse> Items, int Page, int PageSize, int TotalCount);

// PUT /api/incidents/{id}/decision. Decision: Dismissed (not counted in the integrity score) or Confirmed.
public sealed record IncidentDecisionRequest(string? Decision, string? Note);

public sealed record AttemptIntegrity(
    Guid AttemptId, Guid StudentId, string StudentName, string Status, int WarningCount, int Events, int PendingReview, int IntegrityScore, string RiskLevel);

// GET /api/exams/{id}/integrity. Advisory: never changes grades, never shown to students.
public sealed record ExamIntegrityResponse(Guid ExamId, string ExamTitle, int WarningLimit, IReadOnlyList<AttemptIntegrity> Attempts);
