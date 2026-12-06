using ExamProctoring.Domain.Academics;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ExamProctoring.Infrastructure.Persistence.Configurations;

public class ExamStudentAssignmentConfiguration : IEntityTypeConfiguration<ExamStudentAssignment>
{
    public void Configure(EntityTypeBuilder<ExamStudentAssignment> builder)
    {
        builder.HasKey(a => new { a.ExamId, a.StudentId });
        builder.HasIndex(a => a.StudentId);
        builder.HasOne<Exam>().WithMany().HasForeignKey(a => a.ExamId).OnDelete(DeleteBehavior.Cascade);
        // Restrict: Exam already cascades from a user path (instructor is Restrict, but SQL Server rejects two cascade
        // paths to the same table through AspNetUsers).
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(a => a.StudentId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class ExamGroupAssignmentConfiguration : IEntityTypeConfiguration<ExamGroupAssignment>
{
    public void Configure(EntityTypeBuilder<ExamGroupAssignment> builder)
    {
        builder.HasKey(a => new { a.ExamId, a.GroupId });
        builder.HasIndex(a => a.GroupId);
        builder.HasOne<Exam>().WithMany().HasForeignKey(a => a.ExamId).OnDelete(DeleteBehavior.Cascade);
        // The service removes a group's exam assignments before deleting the group.
        builder.HasOne<StudyGroup>().WithMany().HasForeignKey(a => a.GroupId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class CodeTestCaseConfiguration : IEntityTypeConfiguration<CodeTestCase>
{
    public void Configure(EntityTypeBuilder<CodeTestCase> builder)
    {
        builder.ToTable(table => table.HasCheckConstraint("CK_CodeTestCases_Weight", "[Weight] > 0"));
        builder.Property(t => t.Input).HasMaxLength(CodeTestCase.InputMaxLength).IsRequired();
        builder.Property(t => t.ExpectedOutput).HasMaxLength(CodeTestCase.OutputMaxLength).IsRequired();
        builder.HasIndex(t => new { t.QuestionId, t.Position });
        builder.HasOne<Question>().WithMany().HasForeignKey(t => t.QuestionId).OnDelete(DeleteBehavior.Cascade);
    }
}
