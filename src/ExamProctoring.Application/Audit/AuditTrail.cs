using ExamProctoring.Application.Abstractions;
using ExamProctoring.Domain.Audit;

namespace ExamProctoring.Application.Audit;

// Writes audit log entries in the caller's unit of work (and transaction, when one is open).
public sealed class AuditTrail(IAppDbContext db, IClock clock, ICurrentUser currentUser)
{
    public async Task WriteAsync(string action, string targetType, string? targetId, string? details, CancellationToken cancellationToken,
        Guid? actorId = null, bool systemActor = false)
    {
        Stage(action, targetType, targetId, details, actorId, systemActor);
        await db.SaveChangesAsync(cancellationToken);
    }

    // Adds an entry without saving: it is saved by the caller's next SaveChangesAsync, together with the change it records.
    public void Stage(string action, string targetType, string? targetId, string? details, Guid? actorId = null, bool systemActor = false)
    {
        db.AuditLog.Add(new AuditLogEntry
        {
            ActorId = systemActor ? null : actorId ?? currentUser.UserId,
            Action = action,
            TargetType = targetType,
            TargetId = targetId,
            OccurredAt = clock.UtcNow,
            Details = details,
        });
    }
}
