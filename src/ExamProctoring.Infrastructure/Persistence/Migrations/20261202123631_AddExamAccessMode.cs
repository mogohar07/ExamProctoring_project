using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ExamProctoring.Infrastructure.Persistence.Migrations
{
    // Exam access chosen by the instructor (2026-12-02). Additive: one new nullable column, then a data step that gives
    // every existing exam the mode matching who could take it before, without removing any assignment:
    //  1. An exam that targeted groups together with students or its subject: the group members are copied into direct
    //     student assignments (a snapshot), so SpecificStudents keeps all of them.
    //  2. An exam with AssignSubjectStudents: the subject's students are copied into direct assignments (a snapshot).
    //  3. Mode: direct students (after 1-2) or the subject flag -> SpecificStudents; otherwise groups -> SpecificGroups;
    //     otherwise a Published exam with nobody targeted was open to every active student (the old default setting)
    //     -> AllActiveStudents; otherwise (Draft or Cancelled with nobody targeted) -> no mode (the instructor chooses).
    //  4. AssignSubjectStudents is cleared; it no longer gives access.
    // Group assignments are kept in every case. Each data statement runs through EXEC, so it is compiled only when it runs:
    // an idempotent script (dotnet ef migrations script --idempotent) puts the whole migration in one batch, and a direct
    // reference to the new column would fail to compile before the column exists. Down drops the column only; the copied direct assignments stay (they
    // match who was eligible at migration time).
    /// <inheritdoc />
    public partial class AddExamAccessMode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AccessMode",
                table: "Exams",
                type: "varchar(30)",
                unicode: false,
                maxLength: 30,
                nullable: true);

            migrationBuilder.Sql("""
                EXEC(N'
                INSERT INTO ExamStudentAssignments (ExamId, StudentId, AssignedAt)
                SELECT DISTINCT e.Id, gs.StudentId, SYSDATETIMEOFFSET()
                FROM Exams e
                JOIN ExamGroupAssignments ga ON ga.ExamId = e.Id
                JOIN GroupStudents gs ON gs.GroupId = ga.GroupId
                WHERE (e.AssignSubjectStudents = 1 OR EXISTS (SELECT 1 FROM ExamStudentAssignments x WHERE x.ExamId = e.Id))
                  AND NOT EXISTS (SELECT 1 FROM ExamStudentAssignments x WHERE x.ExamId = e.Id AND x.StudentId = gs.StudentId);
                ');
                """);

            migrationBuilder.Sql("""
                EXEC(N'
                INSERT INTO ExamStudentAssignments (ExamId, StudentId, AssignedAt)
                SELECT DISTINCT e.Id, ss.StudentId, SYSDATETIMEOFFSET()
                FROM Exams e
                JOIN SubjectStudents ss ON ss.SubjectId = e.SubjectId
                WHERE e.AssignSubjectStudents = 1
                  AND NOT EXISTS (SELECT 1 FROM ExamStudentAssignments x WHERE x.ExamId = e.Id AND x.StudentId = ss.StudentId);
                ');
                """);

            migrationBuilder.Sql("""
                EXEC(N'
                UPDATE e SET AccessMode = CASE
                    WHEN e.AssignSubjectStudents = 1 OR EXISTS (SELECT 1 FROM ExamStudentAssignments x WHERE x.ExamId = e.Id) THEN ''SpecificStudents''
                    WHEN EXISTS (SELECT 1 FROM ExamGroupAssignments g WHERE g.ExamId = e.Id) THEN ''SpecificGroups''
                    WHEN e.Status = ''Published'' THEN ''AllActiveStudents''
                    ELSE NULL END,
                    AssignSubjectStudents = 0
                FROM Exams e;
                ');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AccessMode",
                table: "Exams");
        }
    }
}
