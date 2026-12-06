using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ExamProctoring.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Phase 12 (TL-E, U-4, U-7, Q14): exams go to every student actively enrolled in their course. Data only, no schema
    /// change (Exams.AccessMode is already a 30-character string). Every Draft exam switches to CourseEnrollment, so it
    /// uses the course when it is published. Published, Cancelled and ended exams keep the audience chosen before Phase 12
    /// (decision of 6 December 2026: no student gains or loses an exam that is already published). No row is deleted:
    /// direct and group assignments stay as they are.
    /// </summary>
    public partial class AddCourseExamDistribution : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "UPDATE [Exams] SET [AccessMode] = N'CourseEnrollment' " +
                "WHERE [Status] = N'Draft' AND ([AccessMode] IS NULL OR [AccessMode] <> N'CourseEnrollment');");
        }

        /// <summary>
        /// The pre-Phase 12 code does not know CourseEnrollment, so every exam with it goes back to "no audience chosen"
        /// (NULL). The modes the drafts had before Up are not restored; their direct and group assignments are still there.
        /// </summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE [Exams] SET [AccessMode] = NULL WHERE [AccessMode] = N'CourseEnrollment';");
        }
    }
}
