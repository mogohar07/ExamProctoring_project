using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ExamProctoring.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAiProctoringSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AiEventType",
                table: "ProctoringEvents",
                type: "varchar(40)",
                unicode: false,
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AiSessionId",
                table: "ProctoringEvents",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiViolationId",
                table: "ProctoringEvents",
                type: "varchar(32)",
                unicode: false,
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AiWarningNumber",
                table: "ProctoringEvents",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AiSessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SessionId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Kind = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    StudentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExamId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AttemptId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PreExamSessionId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    InstanceUrl = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    WsUrl = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    ClientTokenProtected = table.Column<string>(type: "varchar(2000)", unicode: false, maxLength: 2000, nullable: true),
                    Status = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    FinalResult = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Attempts = table.Column<int>(type: "int", nullable: true),
                    StopRequestedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    StopReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    LastCheckedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ResetAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ResetById = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiSessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AiSessions_AspNetUsers_ResetById",
                        column: x => x.ResetById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AiSessions_AspNetUsers_StudentId",
                        column: x => x.StudentId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AiSessions_ExamAttempts_AttemptId",
                        column: x => x.AttemptId,
                        principalTable: "ExamAttempts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AiSessions_Exams_ExamId",
                        column: x => x.ExamId,
                        principalTable: "Exams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AiWebhookDeliveries",
                columns: table => new
                {
                    DeliveryId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Event = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false),
                    SessionId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiWebhookDeliveries", x => x.DeliveryId);
                });

            migrationBuilder.CreateTable(
                name: "AiEvidenceFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProctoringEventId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AiSessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ViolationId = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    Kind = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    StorageKey = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: true),
                    ContentType = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: true),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: true),
                    Tries = table.Column<int>(type: "int", nullable: false),
                    QueuedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    SavedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiEvidenceFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AiEvidenceFiles_AiSessions_AiSessionId",
                        column: x => x.AiSessionId,
                        principalTable: "AiSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AiEvidenceFiles_ProctoringEvents_ProctoringEventId",
                        column: x => x.ProctoringEventId,
                        principalTable: "ProctoringEvents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProctoringEvents_AiSessionId_AiViolationId",
                table: "ProctoringEvents",
                columns: new[] { "AiSessionId", "AiViolationId" },
                unique: true,
                filter: "[AiSessionId] IS NOT NULL AND [AiViolationId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AiEvidenceFiles_AiSessionId",
                table: "AiEvidenceFiles",
                column: "AiSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_AiEvidenceFiles_ProctoringEventId_Kind",
                table: "AiEvidenceFiles",
                columns: new[] { "ProctoringEventId", "Kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiEvidenceFiles_Status_NextAttemptAt",
                table: "AiEvidenceFiles",
                columns: new[] { "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AiSessions_AttemptId",
                table: "AiSessions",
                column: "AttemptId");

            migrationBuilder.CreateIndex(
                name: "IX_AiSessions_ExamId",
                table: "AiSessions",
                column: "ExamId");

            migrationBuilder.CreateIndex(
                name: "IX_AiSessions_ResetById",
                table: "AiSessions",
                column: "ResetById");

            migrationBuilder.CreateIndex(
                name: "IX_AiSessions_SessionId",
                table: "AiSessions",
                column: "SessionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiSessions_Status_LastCheckedAt",
                table: "AiSessions",
                columns: new[] { "Status", "LastCheckedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AiSessions_StudentId_ExamId_Kind_CreatedAt",
                table: "AiSessions",
                columns: new[] { "StudentId", "ExamId", "Kind", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AiWebhookDeliveries_ReceivedAt",
                table: "AiWebhookDeliveries",
                column: "ReceivedAt");

            migrationBuilder.AddForeignKey(
                name: "FK_ProctoringEvents_AiSessions_AiSessionId",
                table: "ProctoringEvents",
                column: "AiSessionId",
                principalTable: "AiSessions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ProctoringEvents_AiSessions_AiSessionId",
                table: "ProctoringEvents");

            migrationBuilder.DropTable(
                name: "AiEvidenceFiles");

            migrationBuilder.DropTable(
                name: "AiWebhookDeliveries");

            migrationBuilder.DropTable(
                name: "AiSessions");

            migrationBuilder.DropIndex(
                name: "IX_ProctoringEvents_AiSessionId_AiViolationId",
                table: "ProctoringEvents");

            migrationBuilder.DropColumn(
                name: "AiEventType",
                table: "ProctoringEvents");

            migrationBuilder.DropColumn(
                name: "AiSessionId",
                table: "ProctoringEvents");

            migrationBuilder.DropColumn(
                name: "AiViolationId",
                table: "ProctoringEvents");

            migrationBuilder.DropColumn(
                name: "AiWarningNumber",
                table: "ProctoringEvents");
        }
    }
}
