using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Proctoring;
using ExamProctoring.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ExamProctoring.Infrastructure.Persistence.Configurations;

// The Examora AI service (docs/EXAMORA_AI_INTEGRATION.md): sessions, received webhook deliveries and copied evidence.
public class AiSessionConfiguration : IEntityTypeConfiguration<AiSession>
{
    public void Configure(EntityTypeBuilder<AiSession> builder)
    {
        builder.Property(s => s.SessionId).HasMaxLength(AiSession.SessionIdMaxLength).IsUnicode(false).IsRequired();
        builder.HasIndex(s => s.SessionId).IsUnique();
        builder.Property(s => s.Kind).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(s => s.Status).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(s => s.PreExamSessionId).HasMaxLength(AiSession.SessionIdMaxLength).IsUnicode(false);
        builder.Property(s => s.InstanceUrl).HasMaxLength(AiSession.UrlMaxLength).IsRequired();
        builder.Property(s => s.WsUrl).HasMaxLength(AiSession.UrlMaxLength).IsRequired();
        builder.Property(s => s.ClientTokenProtected).HasMaxLength(2000).IsUnicode(false);
        builder.Property(s => s.StopReason).HasMaxLength(AiSession.ReasonMaxLength);

        // The student's latest pre-exam for an exam; the attempt's monitoring; the active sessions of the jobs.
        builder.HasIndex(s => new { s.StudentId, s.ExamId, s.Kind, s.CreatedAt });
        builder.HasIndex(s => s.AttemptId);
        builder.HasIndex(s => new { s.Status, s.LastCheckedAt });
        builder.HasIndex(s => s.ExamId);

        // As identity checks: a pre-exam session goes with an exam that was unpublished and deleted. (An exam with attempts,
        // so with monitoring sessions, cannot be deleted.)
        builder.HasOne<Exam>().WithMany().HasForeignKey(s => s.ExamId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(s => s.StudentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ExamAttempt>().WithMany().HasForeignKey(s => s.AttemptId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(s => s.ResetById).OnDelete(DeleteBehavior.Restrict);
    }
}

public class AiWebhookDeliveryConfiguration : IEntityTypeConfiguration<AiWebhookDelivery>
{
    public void Configure(EntityTypeBuilder<AiWebhookDelivery> builder)
    {
        builder.HasKey(d => d.DeliveryId);
        builder.Property(d => d.DeliveryId).HasMaxLength(AiWebhookDelivery.DeliveryIdMaxLength).IsUnicode(false);
        builder.Property(d => d.Event).HasMaxLength(AiWebhookDelivery.EventMaxLength).IsUnicode(false).IsRequired();
        builder.Property(d => d.SessionId).HasMaxLength(AiSession.SessionIdMaxLength).IsUnicode(false);
        builder.HasIndex(d => d.ReceivedAt);
    }
}

public class AiEvidenceFileConfiguration : IEntityTypeConfiguration<AiEvidenceFile>
{
    public void Configure(EntityTypeBuilder<AiEvidenceFile> builder)
    {
        builder.Property(f => f.ViolationId).HasMaxLength(AiEvidenceFile.ViolationIdMaxLength).IsUnicode(false).IsRequired();
        builder.Property(f => f.Kind).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(f => f.Status).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(f => f.StorageKey).HasMaxLength(32).IsUnicode(false);
        builder.Property(f => f.ContentType).HasMaxLength(50).IsUnicode(false);
        builder.Property(f => f.LastError).HasMaxLength(AiEvidenceFile.ErrorMaxLength);

        // One file of each kind per warning; the job's queue.
        builder.HasIndex(f => new { f.ProctoringEventId, f.Kind }).IsUnique();
        builder.HasIndex(f => new { f.Status, f.NextAttemptAt });

        builder.HasOne<ProctoringEvent>().WithMany().HasForeignKey(f => f.ProctoringEventId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AiSession>().WithMany().HasForeignKey(f => f.AiSessionId).OnDelete(DeleteBehavior.Restrict);
    }
}
