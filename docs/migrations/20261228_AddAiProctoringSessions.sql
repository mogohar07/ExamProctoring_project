-- Idempotent script for migration 20261228022226_AddAiProctoringSessions (the Examora AI service: live pre-exam check,
-- exam monitoring, warnings and evidence; docs/EXAMORA_AI_INTEGRATION.md). Generated with `dotnet ef migrations script
-- 20261206150709_AddProctoringEvidence 20261228022226_AddAiProctoringSessions --idempotent`.
--
-- Additive only: three new tables (AiSessions, AiWebhookDeliveries, AiEvidenceFiles) and four nullable columns on
-- ProctoringEvents (AiSessionId, AiViolationId, AiEventType, AiWarningNumber) with an index and a foreign key.
-- No data step, nothing is deleted or rewritten. Existing events keep NULL in the new columns.
-- Phase 13 (AddProctoringEvidence) must be applied first. Running it twice changes nothing the second time.
-- Run the read-only impact report (20261228_AddAiProctoringSessions_impact_report.sql) first.

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    ALTER TABLE [ProctoringEvents] ADD [AiEventType] varchar(40) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    ALTER TABLE [ProctoringEvents] ADD [AiSessionId] uniqueidentifier NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    ALTER TABLE [ProctoringEvents] ADD [AiViolationId] varchar(32) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    ALTER TABLE [ProctoringEvents] ADD [AiWarningNumber] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    CREATE TABLE [AiSessions] (
        [Id] uniqueidentifier NOT NULL,
        [SessionId] varchar(64) NOT NULL,
        [Kind] varchar(20) NOT NULL,
        [StudentId] uniqueidentifier NOT NULL,
        [ExamId] uniqueidentifier NOT NULL,
        [AttemptId] uniqueidentifier NULL,
        [PreExamSessionId] varchar(64) NULL,
        [InstanceUrl] nvarchar(300) NOT NULL,
        [WsUrl] nvarchar(300) NOT NULL,
        [ClientTokenProtected] varchar(2000) NULL,
        [Status] varchar(20) NOT NULL,
        [CreatedAt] datetimeoffset NOT NULL,
        [FinishedAt] datetimeoffset NULL,
        [FinalResult] nvarchar(max) NULL,
        [Attempts] int NULL,
        [StopRequestedAt] datetimeoffset NULL,
        [StopReason] nvarchar(200) NULL,
        [LastCheckedAt] datetimeoffset NULL,
        [ResetAt] datetimeoffset NULL,
        [ResetById] uniqueidentifier NULL,
        CONSTRAINT [PK_AiSessions] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_AiSessions_AspNetUsers_ResetById] FOREIGN KEY ([ResetById]) REFERENCES [AspNetUsers] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_AiSessions_AspNetUsers_StudentId] FOREIGN KEY ([StudentId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_AiSessions_ExamAttempts_AttemptId] FOREIGN KEY ([AttemptId]) REFERENCES [ExamAttempts] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_AiSessions_Exams_ExamId] FOREIGN KEY ([ExamId]) REFERENCES [Exams] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    CREATE TABLE [AiWebhookDeliveries] (
        [DeliveryId] varchar(64) NOT NULL,
        [Event] varchar(40) NOT NULL,
        [SessionId] varchar(64) NULL,
        [ReceivedAt] datetimeoffset NOT NULL,
        CONSTRAINT [PK_AiWebhookDeliveries] PRIMARY KEY ([DeliveryId])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    CREATE TABLE [AiEvidenceFiles] (
        [Id] uniqueidentifier NOT NULL,
        [ProctoringEventId] uniqueidentifier NOT NULL,
        [AiSessionId] uniqueidentifier NOT NULL,
        [ViolationId] varchar(32) NOT NULL,
        [Kind] varchar(20) NOT NULL,
        [Status] varchar(20) NOT NULL,
        [StorageKey] varchar(32) NULL,
        [ContentType] varchar(50) NULL,
        [SizeBytes] bigint NULL,
        [Tries] int NOT NULL,
        [QueuedAt] datetimeoffset NOT NULL,
        [NextAttemptAt] datetimeoffset NOT NULL,
        [SavedAt] datetimeoffset NULL,
        [LastError] nvarchar(200) NULL,
        CONSTRAINT [PK_AiEvidenceFiles] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_AiEvidenceFiles_AiSessions_AiSessionId] FOREIGN KEY ([AiSessionId]) REFERENCES [AiSessions] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_AiEvidenceFiles_ProctoringEvents_ProctoringEventId] FOREIGN KEY ([ProctoringEventId]) REFERENCES [ProctoringEvents] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_ProctoringEvents_AiSessionId_AiViolationId] ON [ProctoringEvents] ([AiSessionId], [AiViolationId]) WHERE [AiSessionId] IS NOT NULL AND [AiViolationId] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    CREATE INDEX [IX_AiEvidenceFiles_AiSessionId] ON [AiEvidenceFiles] ([AiSessionId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    CREATE UNIQUE INDEX [IX_AiEvidenceFiles_ProctoringEventId_Kind] ON [AiEvidenceFiles] ([ProctoringEventId], [Kind]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    CREATE INDEX [IX_AiEvidenceFiles_Status_NextAttemptAt] ON [AiEvidenceFiles] ([Status], [NextAttemptAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    CREATE INDEX [IX_AiSessions_AttemptId] ON [AiSessions] ([AttemptId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    CREATE INDEX [IX_AiSessions_ExamId] ON [AiSessions] ([ExamId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    CREATE INDEX [IX_AiSessions_ResetById] ON [AiSessions] ([ResetById]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    CREATE UNIQUE INDEX [IX_AiSessions_SessionId] ON [AiSessions] ([SessionId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    CREATE INDEX [IX_AiSessions_Status_LastCheckedAt] ON [AiSessions] ([Status], [LastCheckedAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    CREATE INDEX [IX_AiSessions_StudentId_ExamId_Kind_CreatedAt] ON [AiSessions] ([StudentId], [ExamId], [Kind], [CreatedAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    CREATE INDEX [IX_AiWebhookDeliveries_ReceivedAt] ON [AiWebhookDeliveries] ([ReceivedAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    ALTER TABLE [ProctoringEvents] ADD CONSTRAINT [FK_ProctoringEvents_AiSessions_AiSessionId] FOREIGN KEY ([AiSessionId]) REFERENCES [AiSessions] ([Id]) ON DELETE NO ACTION;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261228022226_AddAiProctoringSessions', N'10.0.13');
END;

COMMIT;
GO
