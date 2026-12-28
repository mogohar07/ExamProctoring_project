using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Notifications;
using ExamProctoring.Domain.Proctoring;
using ExamProctoring.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ExamProctoring.Infrastructure.Persistence.Configurations;

public class ExamAttemptConfiguration : IEntityTypeConfiguration<ExamAttempt>
{
    public void Configure(EntityTypeBuilder<ExamAttempt> builder)
    {
        builder.Property(a => a.Status).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(a => a.GradingStatus).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(a => a.QuestionOrder).HasMaxLength(ExamAttempt.OrderMaxLength).IsUnicode(false).IsRequired();
        builder.Property(a => a.OptionOrder).IsUnicode(false);
        builder.Property(a => a.ClientKind).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(a => a.TotalScore).HasPrecision(10, 2);
        builder.Property(a => a.RowVersion).IsRowVersion();

        // One attempt per student and exam.
        builder.HasIndex(a => new { a.ExamId, a.StudentId }).IsUnique();
        builder.HasIndex(a => a.StudentId);
        // The auto-submit job looks for open attempts past their deadline.
        builder.HasIndex(a => new { a.Status, a.Deadline });

        // Restrict both ways: attempts are exam records and are never removed by deleting an exam or an account.
        builder.HasOne<Exam>().WithMany().HasForeignKey(a => a.ExamId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(a => a.StudentId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class AttemptAnswerConfiguration : IEntityTypeConfiguration<AttemptAnswer>
{
    public void Configure(EntityTypeBuilder<AttemptAnswer> builder)
    {
        builder.Property(a => a.SelectedOptionIds).HasMaxLength(4000).IsUnicode(false);
        builder.Property(a => a.TextAnswer).HasMaxLength(AttemptAnswer.TextMaxLength);
        builder.Property(a => a.Code).HasMaxLength(AttemptAnswer.CodeMaxLength);
        builder.Property(a => a.Language).HasMaxLength(20).IsUnicode(false);
        builder.Property(a => a.Feedback).HasMaxLength(AttemptAnswer.FeedbackMaxLength);
        builder.Property(a => a.AutoScore).HasPrecision(6, 2);
        builder.Property(a => a.AwardedMarks).HasPrecision(6, 2);
        builder.Property(a => a.CodeGradingStatus).HasMaxLength(20).IsUnicode(false);

        builder.HasIndex(a => new { a.AttemptId, a.QuestionId }).IsUnique();
        builder.HasIndex(a => a.QuestionId);
        // The code-grading worker looks for queued answers.
        builder.HasIndex(a => a.CodeGradingStatus);

        builder.HasOne<ExamAttempt>().WithMany().HasForeignKey(a => a.AttemptId).OnDelete(DeleteBehavior.Cascade);
        // Questions cannot change once the exam has started, so an answered question is never deleted.
        builder.HasOne<Question>().WithMany().HasForeignKey(a => a.QuestionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(a => a.GradedById).OnDelete(DeleteBehavior.Restrict);
    }
}

public class ProctoringEventConfiguration : IEntityTypeConfiguration<ProctoringEvent>
{
    public void Configure(EntityTypeBuilder<ProctoringEvent> builder)
    {
        builder.Property(e => e.EventType).HasConversion<string>().HasMaxLength(40).IsUnicode(false);
        builder.Property(e => e.Source).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(e => e.Decision).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(e => e.Details).HasMaxLength(ProctoringEvent.DetailsMaxLength);
        builder.Property(e => e.DecisionNote).HasMaxLength(ProctoringEvent.NoteMaxLength);
        builder.Property(e => e.Confidence).HasPrecision(4, 3);
        builder.Property(e => e.EvidenceReference).HasMaxLength(ProctoringEvent.EvidenceReferenceMaxLength);
        builder.Property(e => e.AiViolationId).HasMaxLength(AiEvidenceFile.ViolationIdMaxLength).IsUnicode(false);
        builder.Property(e => e.AiEventType).HasMaxLength(40).IsUnicode(false);
        builder.HasIndex(e => new { e.AttemptId, e.ReceivedAt });
        // An AI warning is stored once, however often it arrives (webhook, reconciliation, final result).
        builder.HasIndex(e => new { e.AiSessionId, e.AiViolationId }).IsUnique().HasFilter("[AiSessionId] IS NOT NULL AND [AiViolationId] IS NOT NULL");
        builder.HasOne<AiSession>().WithMany().HasForeignKey(e => e.AiSessionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ExamAttempt>().WithMany().HasForeignKey(e => e.AttemptId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(e => e.DecidedById).OnDelete(DeleteBehavior.Restrict);
    }
}

public class ProctoringConsentConfiguration : IEntityTypeConfiguration<ProctoringConsent>
{
    public void Configure(EntityTypeBuilder<ProctoringConsent> builder)
    {
        builder.HasKey(c => new { c.ExamId, c.StudentId });
        builder.HasIndex(c => c.StudentId);
        builder.HasOne<Exam>().WithMany().HasForeignKey(c => c.ExamId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(c => c.StudentId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.Property(n => n.Type).HasMaxLength(40).IsUnicode(false).IsRequired();
        builder.Property(n => n.Title).HasMaxLength(Notification.TitleMaxLength).IsRequired();
        builder.Property(n => n.Body).HasMaxLength(Notification.BodyMaxLength).IsRequired();
        // The inbox: newest first, unread count.
        builder.HasIndex(n => new { n.UserId, n.CreatedAt });
        builder.HasIndex(n => new { n.UserId, n.ReadAt });
        // Deleting an account removes its notifications (they are only the owner's inbox).
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(n => n.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
