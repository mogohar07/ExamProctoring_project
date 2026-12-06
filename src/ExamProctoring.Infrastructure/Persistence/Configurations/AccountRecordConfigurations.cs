using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Identity;
using ExamProctoring.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ExamProctoring.Infrastructure.Persistence.Configurations;

public class PasswordResetTokenConfiguration : IEntityTypeConfiguration<PasswordResetToken>
{
    public void Configure(EntityTypeBuilder<PasswordResetToken> builder)
    {
        builder.Property(t => t.TokenHash).HasMaxLength(64).IsFixedLength().IsUnicode(false).IsRequired();
        builder.HasIndex(t => t.TokenHash).IsUnique();
        builder.HasIndex(t => new { t.UserId, t.CreatedAt });

        builder.HasOne<ApplicationUser>()
            .WithMany()
            .HasForeignKey(t => t.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

// Instructor activation links (TL-A): the same shape and indexes as password reset tokens.
public class AccountActivationTokenConfiguration : IEntityTypeConfiguration<AccountActivationToken>
{
    public void Configure(EntityTypeBuilder<AccountActivationToken> builder)
    {
        builder.Property(t => t.TokenHash).HasMaxLength(64).IsFixedLength().IsUnicode(false).IsRequired();
        builder.HasIndex(t => t.TokenHash).IsUnique();
        builder.HasIndex(t => new { t.UserId, t.CreatedAt });

        builder.HasOne<ApplicationUser>()
            .WithMany()
            .HasForeignKey(t => t.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class EmailConfirmationTokenConfiguration : IEntityTypeConfiguration<EmailConfirmationToken>
{
    public void Configure(EntityTypeBuilder<EmailConfirmationToken> builder)
    {
        builder.Property(t => t.TokenHash).HasMaxLength(64).IsFixedLength().IsUnicode(false).IsRequired();
        builder.HasIndex(t => t.TokenHash).IsUnique();
        builder.HasIndex(t => new { t.UserId, t.CreatedAt });

        builder.HasOne<ApplicationUser>()
            .WithMany()
            .HasForeignKey(t => t.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class IdentityDocumentConfiguration : IEntityTypeConfiguration<IdentityDocument>
{
    public void Configure(EntityTypeBuilder<IdentityDocument> builder)
    {
        builder.Property(d => d.Kind).HasConversion<string>().HasMaxLength(30);
        // Data protection output for a number of up to 30 characters is well under 1000 characters.
        builder.Property(d => d.ProtectedNumber).HasMaxLength(1000).IsUnicode(false).IsRequired();
        builder.Property(d => d.StorageKey).HasMaxLength(32).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(d => d.ContentType).HasMaxLength(50).IsUnicode(false).IsRequired();

        // One document of each kind per student.
        builder.HasIndex(d => new { d.UserId, d.Kind }).IsUnique();
        builder.HasIndex(d => d.StorageKey).IsUnique();

        builder.HasOne<ApplicationUser>()
            .WithMany()
            .HasForeignKey(d => d.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<ApplicationUser>()
            .WithMany()
            .HasForeignKey(d => d.UploadedById)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public class FaceRegistrationConfiguration : IEntityTypeConfiguration<FaceRegistration>
{
    public void Configure(EntityTypeBuilder<FaceRegistration> builder)
    {
        builder.Property(f => f.StorageKey).HasMaxLength(32).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(f => f.ContentType).HasMaxLength(50).IsUnicode(false).IsRequired();
        builder.Property(f => f.QualityScore).HasPrecision(6, 4);
        builder.Property(f => f.LivenessScore).HasPrecision(6, 4);
        builder.Property(f => f.Model).HasMaxLength(100);

        // One reference face per student.
        builder.HasIndex(f => f.UserId).IsUnique();
        builder.HasIndex(f => f.StorageKey).IsUnique();

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(f => f.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(f => f.RegisteredById).OnDelete(DeleteBehavior.Restrict);
    }
}

public class IdentityVerificationConfiguration : IEntityTypeConfiguration<IdentityVerification>
{
    public void Configure(EntityTypeBuilder<IdentityVerification> builder)
    {
        builder.Property(v => v.Problems).HasMaxLength(500).IsUnicode(false);
        builder.Property(v => v.MatchDistance).HasPrecision(8, 4);
        builder.Property(v => v.MatchThreshold).HasPrecision(8, 4);
        builder.Property(v => v.LivenessScore).HasPrecision(6, 4);
        builder.Property(v => v.LivenessThreshold).HasPrecision(6, 4);
        builder.Property(v => v.Model).HasMaxLength(100);

        // The latest checks of a student for an exam (start check, hourly limit).
        builder.HasIndex(v => new { v.StudentId, v.ExamId, v.CheckedAt });
        builder.HasIndex(v => v.ExamId);

        // A check can exist before the start time; if the exam is then unpublished and deleted (Drafts only), its checks go too.
        builder.HasOne<Exam>().WithMany().HasForeignKey(v => v.ExamId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(v => v.StudentId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class AuditLogEntryConfiguration : IEntityTypeConfiguration<AuditLogEntry>
{
    public void Configure(EntityTypeBuilder<AuditLogEntry> builder)
    {
        builder.ToTable("AuditLog");
        builder.Property(a => a.Action).HasMaxLength(100).IsUnicode(false).IsRequired();
        builder.Property(a => a.TargetType).HasMaxLength(50).IsUnicode(false).IsRequired();
        builder.Property(a => a.TargetId).HasMaxLength(100);
        builder.Property(a => a.Details).HasMaxLength(1000);

        builder.HasIndex(a => a.OccurredAt);
        builder.HasIndex(a => new { a.TargetType, a.TargetId });

        // No FK to the actor: the audit trail outlives accounts.
    }
}
