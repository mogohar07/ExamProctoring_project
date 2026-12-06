using ExamProctoring.Domain.Academics;
using ExamProctoring.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ExamProctoring.Infrastructure.Persistence.Configurations;

public class SubjectConfiguration : IEntityTypeConfiguration<Subject>
{
    public void Configure(EntityTypeBuilder<Subject> builder)
    {
        builder.Property(s => s.Name).HasMaxLength(Subject.NameMaxLength).IsRequired();
        builder.Property(s => s.Code).HasMaxLength(Subject.CodeMaxLength);
        builder.Property(s => s.Description).HasMaxLength(Subject.DescriptionMaxLength);
        builder.Property(s => s.AcademicYear).HasMaxLength(Subject.AcademicYearMaxLength);
        builder.Property(s => s.Semester).HasMaxLength(Subject.SemesterMaxLength);
        // Existing subjects become Active when the column is added (migration AddEmailOutboxAndCourseDetails).
        builder.Property(s => s.Status).HasConversion<string>().HasMaxLength(20).IsUnicode(false)
            .HasDefaultValue(SubjectStatus.Active).HasSentinel(SubjectStatus.Active);

        builder.HasIndex(s => s.Name).IsUnique();
        builder.HasIndex(s => s.Code).IsUnique().HasFilter("[Code] IS NOT NULL");
        builder.HasIndex(s => s.Status);

        // The responsible instructor (TL-C). The service keeps it one of the subject's instructors; if the account itself
        // were ever deleted, the subject keeps its other instructors and waits for the Admin to choose again.
        builder.HasIndex(s => s.ResponsibleInstructorId);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(s => s.ResponsibleInstructorId).OnDelete(DeleteBehavior.SetNull);
    }
}

public class SubjectInstructorConfiguration : IEntityTypeConfiguration<SubjectInstructor>
{
    public void Configure(EntityTypeBuilder<SubjectInstructor> builder)
    {
        builder.HasKey(m => new { m.SubjectId, m.InstructorId });
        builder.HasIndex(m => m.InstructorId);
        builder.HasOne<Subject>().WithMany().HasForeignKey(m => m.SubjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(m => m.InstructorId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class SubjectStudentConfiguration : IEntityTypeConfiguration<SubjectStudent>
{
    public void Configure(EntityTypeBuilder<SubjectStudent> builder)
    {
        builder.HasKey(m => new { m.SubjectId, m.StudentId });
        builder.HasIndex(m => m.StudentId);
        // Phase 11: existing rows become Active. Withdrawn keeps the history without deleting the row.
        builder.Property(m => m.Status).HasConversion<string>().HasMaxLength(20).HasDefaultValue(EnrollmentStatus.Active);
        // The import that enrolled the student, if any. A plain value so import history can be pruned independently.
        builder.HasIndex(m => m.ImportBatchId);
        builder.HasOne<Subject>().WithMany().HasForeignKey(m => m.SubjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(m => m.StudentId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class StudyGroupConfiguration : IEntityTypeConfiguration<StudyGroup>
{
    public void Configure(EntityTypeBuilder<StudyGroup> builder)
    {
        builder.ToTable("Groups");
        builder.Property(g => g.Name).HasMaxLength(StudyGroup.NameMaxLength).IsRequired();
        builder.HasIndex(g => g.Name);
        // Deleting a subject is refused while exams use it; groups lose the subject (the service clears it first).
        builder.HasOne<Subject>().WithMany().HasForeignKey(g => g.SubjectId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class GroupInstructorConfiguration : IEntityTypeConfiguration<GroupInstructor>
{
    public void Configure(EntityTypeBuilder<GroupInstructor> builder)
    {
        builder.HasKey(m => new { m.GroupId, m.InstructorId });
        builder.HasIndex(m => m.InstructorId);
        builder.HasOne<StudyGroup>().WithMany().HasForeignKey(m => m.GroupId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(m => m.InstructorId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class GroupStudentConfiguration : IEntityTypeConfiguration<GroupStudent>
{
    public void Configure(EntityTypeBuilder<GroupStudent> builder)
    {
        builder.HasKey(m => new { m.GroupId, m.StudentId });
        builder.HasIndex(m => m.StudentId);
        builder.HasOne<StudyGroup>().WithMany().HasForeignKey(m => m.GroupId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(m => m.StudentId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class StudentImportBatchConfiguration : IEntityTypeConfiguration<StudentImportBatch>
{
    public void Configure(EntityTypeBuilder<StudentImportBatch> builder)
    {
        builder.Property(b => b.FileSha256).HasMaxLength(StudentImportBatch.FileHashLength).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(b => b.InitialPassword).HasMaxLength(StudentImportBatch.InitialPasswordMaxLength).IsUnicode(false).IsRequired();
        builder.HasIndex(b => new { b.SubjectId, b.CreatedAt });
        builder.HasIndex(b => new { b.SubjectId, b.FileSha256 });
        // Import history goes with the course; the Admin who ran it cannot be deleted while it exists.
        builder.HasOne<Subject>().WithMany().HasForeignKey(b => b.SubjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(b => b.CreatedById).OnDelete(DeleteBehavior.Restrict);
    }
}

public class StudentImportRowResultConfiguration : IEntityTypeConfiguration<StudentImportRowResult>
{
    public void Configure(EntityTypeBuilder<StudentImportRowResult> builder)
    {
        builder.Property(r => r.AcademicId).HasMaxLength(ApplicationUser.AcademicIdMaxLength).IsRequired();
        builder.Property(r => r.FullName).HasMaxLength(150).IsRequired();
        builder.Property(r => r.Outcome).HasMaxLength(StudentImportRowResult.OutcomeMaxLength).IsUnicode(false).IsRequired();
        builder.Property(r => r.Reason).HasMaxLength(StudentImportRowResult.ReasonMaxLength);
        builder.HasIndex(r => new { r.BatchId, r.RowNumber }).IsUnique();
        builder.HasOne<StudentImportBatch>().WithMany().HasForeignKey(r => r.BatchId).OnDelete(DeleteBehavior.Cascade);
        // Kept as a plain value: deleting an account must not be blocked by, or rewrite, import history.
        builder.HasIndex(r => r.StudentId);
    }
}
