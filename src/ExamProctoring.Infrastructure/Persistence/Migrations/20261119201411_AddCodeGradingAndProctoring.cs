using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ExamProctoring.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCodeGradingAndProctoring : Migration
    {
        /// <inheritdoc />
        // Additive only (reviewed 2026-11-19): new columns on ExamAttempts and AttemptAnswers (tables added by the previous
        // migration, nullable or defaulted to 0) and two new tables (ProctoringEvents, ProctoringConsents). No existing
        // column, table or row is changed or removed. Down drops only what Up adds.
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastHeartbeatAt",
                table: "ExamAttempts",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "WarningCount",
                table: "ExamAttempts",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "CodeGradingStatus",
                table: "AttemptAnswers",
                type: "varchar(20)",
                unicode: false,
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CodeTestsPassed",
                table: "AttemptAnswers",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CodeTestsTotal",
                table: "AttemptAnswers",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ProctoringConsents",
                columns: table => new
                {
                    ExamId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StudentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConsentedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProctoringConsents", x => new { x.ExamId, x.StudentId });
                    table.ForeignKey(
                        name: "FK_ProctoringConsents_AspNetUsers_StudentId",
                        column: x => x.StudentId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProctoringConsents_Exams_ExamId",
                        column: x => x.ExamId,
                        principalTable: "Exams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProctoringEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AttemptId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventType = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false),
                    Source = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    ClientOccurredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Weight = table.Column<int>(type: "int", nullable: false),
                    CountedAsWarning = table.Column<bool>(type: "bit", nullable: false),
                    Details = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Decision = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    DecidedById = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DecidedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    DecisionNote = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProctoringEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProctoringEvents_AspNetUsers_DecidedById",
                        column: x => x.DecidedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProctoringEvents_ExamAttempts_AttemptId",
                        column: x => x.AttemptId,
                        principalTable: "ExamAttempts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttemptAnswers_CodeGradingStatus",
                table: "AttemptAnswers",
                column: "CodeGradingStatus");

            migrationBuilder.CreateIndex(
                name: "IX_ProctoringConsents_StudentId",
                table: "ProctoringConsents",
                column: "StudentId");

            migrationBuilder.CreateIndex(
                name: "IX_ProctoringEvents_AttemptId_ReceivedAt",
                table: "ProctoringEvents",
                columns: new[] { "AttemptId", "ReceivedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ProctoringEvents_DecidedById",
                table: "ProctoringEvents",
                column: "DecidedById");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProctoringConsents");

            migrationBuilder.DropTable(
                name: "ProctoringEvents");

            migrationBuilder.DropIndex(
                name: "IX_AttemptAnswers_CodeGradingStatus",
                table: "AttemptAnswers");

            migrationBuilder.DropColumn(
                name: "LastHeartbeatAt",
                table: "ExamAttempts");

            migrationBuilder.DropColumn(
                name: "WarningCount",
                table: "ExamAttempts");

            migrationBuilder.DropColumn(
                name: "CodeGradingStatus",
                table: "AttemptAnswers");

            migrationBuilder.DropColumn(
                name: "CodeTestsPassed",
                table: "AttemptAnswers");

            migrationBuilder.DropColumn(
                name: "CodeTestsTotal",
                table: "AttemptAnswers");
        }
    }
}
