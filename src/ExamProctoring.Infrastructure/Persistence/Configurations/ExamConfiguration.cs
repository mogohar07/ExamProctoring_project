using ExamProctoring.Domain.Academics;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ExamProctoring.Infrastructure.Persistence.Configurations;

// §5.1-§5.3. Enum values are checked by the application, not by the database.
public class ExamConfiguration : IEntityTypeConfiguration<Exam>
{
    public void Configure(EntityTypeBuilder<Exam> builder)
    {
        builder.ToTable(table =>
        {
            table.HasCheckConstraint("CK_Exams_DurationMinutes", "[DurationMinutes] > 0");
            table.HasCheckConstraint("CK_Exams_WarningLimit", "[WarningLimit] > 0");
        });

        builder.Property(e => e.Title).HasMaxLength(ExamFieldLimits.TitleMaxLength).IsRequired();
        builder.Property(e => e.Description).HasMaxLength(ExamFieldLimits.DescriptionMaxLength);
        builder.Property(e => e.Status).HasConversion<string>().HasMaxLength(30);
        builder.Property(e => e.AccessMode).HasConversion<string>().HasMaxLength(30).IsUnicode(false);
        builder.Property(e => e.RowVersion).IsRowVersion();

        builder.Property(e => e.Instructions).HasMaxLength(4000);
        builder.Property(e => e.CreationMethod).HasMaxLength(20).IsUnicode(false);
        builder.Property(e => e.PlannedTotalMarks).HasPrecision(8, 2);
        builder.Property(e => e.PassMarkPercent).HasPrecision(5, 2);

        // Calculated from StartsAt and DurationMinutes (§2.2); not a column.
        builder.Ignore(e => e.EndsAt);

        // Instructor exam lists.
        builder.HasIndex(e => new { e.InstructorId, e.StartsAt });

        // The owner; a user who owns exams cannot be deleted.
        builder.HasOne<ApplicationUser>()
            .WithMany()
            .HasForeignKey(e => e.InstructorId)
            .OnDelete(DeleteBehavior.Restrict);

        // The current owner (Phase 10); a user who owns exams cannot be deleted.
        builder.HasIndex(e => e.OwnerId);
        builder.HasOne<ApplicationUser>()
            .WithMany()
            .HasForeignKey(e => e.OwnerId)
            .OnDelete(DeleteBehavior.Restrict);

        // A subject used by exams cannot be deleted (the service answers 409 subject_in_use).
        builder.HasOne<Subject>()
            .WithMany()
            .HasForeignKey(e => e.SubjectId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
