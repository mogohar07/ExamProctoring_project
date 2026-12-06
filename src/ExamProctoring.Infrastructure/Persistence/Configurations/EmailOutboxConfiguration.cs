using ExamProctoring.Domain.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ExamProctoring.Infrastructure.Persistence.Configurations;

// The email outbox. No link to AspNetUsers: an email is addressed to an address, and deleting an account must not wait
// for its emails. Finished rows are deleted after Email:Outbox:RetentionDays.
public class EmailOutboxConfiguration : IEntityTypeConfiguration<EmailOutboxMessage>
{
    public void Configure(EntityTypeBuilder<EmailOutboxMessage> builder)
    {
        builder.ToTable("EmailOutbox");
        builder.Property(m => m.Kind).HasMaxLength(EmailOutboxMessage.KindMaxLength).IsUnicode(false).IsRequired();
        builder.Property(m => m.ToAddress).HasMaxLength(EmailOutboxMessage.ToAddressMaxLength).IsRequired();
        builder.Property(m => m.Subject).HasMaxLength(EmailOutboxMessage.SubjectMaxLength).IsRequired();
        builder.Property(m => m.Status).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(m => m.LastError).HasMaxLength(EmailOutboxMessage.LastErrorMaxLength).IsUnicode(false);

        // The worker's queue (pending emails that are due) and the clean-up of finished ones.
        builder.HasIndex(m => new { m.Status, m.NextAttemptAt });
        builder.HasIndex(m => m.CompletedAt);
    }
}
