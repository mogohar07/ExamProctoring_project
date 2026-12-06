using ExamProctoring.Domain.Practice;
using ExamProctoring.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ExamProctoring.Infrastructure.Persistence.Configurations;

// Sprint 3 AI self-assessment. Users are never hard-deleted (accounts are deactivated); the owner links are Restrict
// except for the lecture texts, so SQL Server sees a single cascade path to each table.
public class LectureSourceConfiguration : IEntityTypeConfiguration<LectureSource>
{
    public void Configure(EntityTypeBuilder<LectureSource> builder)
    {
        builder.Property(l => l.Title).HasMaxLength(LectureSource.TitleMaxLength).IsRequired();
        builder.Property(l => l.FileName).HasMaxLength(LectureSource.FileNameMaxLength).IsRequired();
        builder.Property(l => l.FileType).HasMaxLength(10).IsUnicode(false).IsRequired();
        builder.Property(l => l.ContentSha256).HasMaxLength(64).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(l => l.Text).IsRequired();

        builder.HasIndex(l => new { l.OwnerId, l.UploadedAt });
        builder.HasIndex(l => new { l.OwnerId, l.ContentSha256 });

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(l => l.OwnerId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class PracticeExamConfiguration : IEntityTypeConfiguration<PracticeExam>
{
    public void Configure(EntityTypeBuilder<PracticeExam> builder)
    {
        builder.Property(e => e.Title).HasMaxLength(LectureSource.TitleMaxLength).IsRequired();
        builder.Property(e => e.Status).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        builder.Property(e => e.Difficulty).HasMaxLength(10).IsUnicode(false).IsRequired();
        builder.Property(e => e.Language).HasMaxLength(5).IsUnicode(false).IsRequired();
        builder.Property(e => e.Provider).HasMaxLength(20).IsUnicode(false);
        builder.Property(e => e.Model).HasMaxLength(PracticeExam.ModelMaxLength);
        builder.Property(e => e.FailureCode).HasMaxLength(PracticeExam.FailureCodeMaxLength).IsUnicode(false);

        // The student's history and daily limit; the generation queue.
        builder.HasIndex(e => new { e.OwnerId, e.CreatedAt });
        builder.HasIndex(e => new { e.Status, e.CreatedAt });

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(e => e.OwnerId).OnDelete(DeleteBehavior.Restrict);
        // Deleting a lecture keeps its practice exams.
        builder.HasOne<LectureSource>().WithMany().HasForeignKey(e => e.LectureSourceId).OnDelete(DeleteBehavior.SetNull);
    }
}

public class PracticeAttemptConfiguration : IEntityTypeConfiguration<PracticeAttempt>
{
    public void Configure(EntityTypeBuilder<PracticeAttempt> builder)
    {
        builder.Property(a => a.Percent).HasPrecision(5, 2);
        builder.Property(a => a.AnswersJson).IsRequired();

        builder.HasIndex(a => new { a.PracticeExamId, a.SubmittedAt });
        builder.HasIndex(a => new { a.OwnerId, a.SubmittedAt });

        builder.HasOne<PracticeExam>().WithMany().HasForeignKey(a => a.PracticeExamId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(a => a.OwnerId).OnDelete(DeleteBehavior.Restrict);
    }
}
