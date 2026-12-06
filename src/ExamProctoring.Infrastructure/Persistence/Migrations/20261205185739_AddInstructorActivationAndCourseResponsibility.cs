using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ExamProctoring.Infrastructure.Persistence.Migrations
{
    // Phase 10: instructor activation links (AccountActivationTokens, TL-A), each course's responsible instructor
    // (Subjects.ResponsibleInstructorId, TL-C, Q8, Q17) and each exam's current owner (Exams.OwnerId, U-21). Only adds a
    // table, two columns, indexes and foreign keys. Two data steps: every exam's owner becomes its creator
    // (Exams.InstructorId, which is not changed), and a course with exactly one instructor gets that instructor as
    // responsible; a course with none or with several is left empty for the Admin (M4). No row is deleted, and
    // SubjectInstructors, attempts, results and audit entries are not changed. The new account status PendingActivation is
    // a value of the existing text column (no schema change). Down turns pending accounts into Deactivated (an older
    // version cannot read the value, M12), then drops what Up added.
    /// <inheritdoc />
    public partial class AddInstructorActivationAndCourseResponsibility : Migration
    {
        // Each data step runs in its own EXEC so the idempotent script compiles before the new columns exist.
        public const string OwnersFromCreatorsSql = "EXEC(N'UPDATE [Exams] SET [OwnerId] = [InstructorId];');";

        // M4: exactly one instructor becomes the responsible one. Zero or several stay empty for the Admin to choose.
        // Public so a test can run the same statement against prepared courses.
        public const string BackfillResponsibleInstructorsSql = """
            EXEC(N'UPDATE s SET s.ResponsibleInstructorId = si.InstructorId
            FROM Subjects AS s
            JOIN SubjectInstructors AS si ON si.SubjectId = s.Id
            WHERE s.ResponsibleInstructorId IS NULL
              AND (SELECT COUNT(*) FROM SubjectInstructors AS x WHERE x.SubjectId = s.Id) = 1;');
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ResponsibleInstructorId",
                table: "Subjects",
                type: "uniqueidentifier",
                nullable: true);

            // U-21: added nullable, filled with each exam's creator, then made NOT NULL, so no default value is left behind.
            migrationBuilder.AddColumn<Guid>(
                name: "OwnerId",
                table: "Exams",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.Sql(OwnersFromCreatorsSql);

            migrationBuilder.AlterColumn<Guid>(
                name: "OwnerId",
                table: "Exams",
                type: "uniqueidentifier",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);

            migrationBuilder.CreateTable(
                name: "AccountActivationTokens",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TokenHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UsedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountActivationTokens", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AccountActivationTokens_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Subjects_ResponsibleInstructorId",
                table: "Subjects",
                column: "ResponsibleInstructorId");

            migrationBuilder.CreateIndex(
                name: "IX_Exams_OwnerId",
                table: "Exams",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_AccountActivationTokens_TokenHash",
                table: "AccountActivationTokens",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AccountActivationTokens_UserId_CreatedAt",
                table: "AccountActivationTokens",
                columns: new[] { "UserId", "CreatedAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_Exams_AspNetUsers_OwnerId",
                table: "Exams",
                column: "OwnerId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Subjects_AspNetUsers_ResponsibleInstructorId",
                table: "Subjects",
                column: "ResponsibleInstructorId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.Sql(BackfillResponsibleInstructorsSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // M12: the previous version knows only Active and Deactivated.
            migrationBuilder.Sql("UPDATE AspNetUsers SET AccountStatus = 'Deactivated' WHERE AccountStatus = 'PendingActivation';");

            migrationBuilder.DropForeignKey(
                name: "FK_Exams_AspNetUsers_OwnerId",
                table: "Exams");

            migrationBuilder.DropForeignKey(
                name: "FK_Subjects_AspNetUsers_ResponsibleInstructorId",
                table: "Subjects");

            migrationBuilder.DropTable(
                name: "AccountActivationTokens");

            migrationBuilder.DropIndex(
                name: "IX_Subjects_ResponsibleInstructorId",
                table: "Subjects");

            migrationBuilder.DropIndex(
                name: "IX_Exams_OwnerId",
                table: "Exams");

            migrationBuilder.DropColumn(
                name: "ResponsibleInstructorId",
                table: "Subjects");

            migrationBuilder.DropColumn(
                name: "OwnerId",
                table: "Exams");
        }
    }
}
