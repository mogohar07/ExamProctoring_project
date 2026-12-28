-- Idempotent script for migration 20261228225322_AddSystemSettings (the settings an Admin changes from the dashboard, first
-- the number of face verification attempts; docs/EXAMORA_AI_INTEGRATION.md). Generated with `dotnet ef migrations script
-- 20261228022226_AddAiProctoringSessions 20261228225322_AddSystemSettings --idempotent`.
--
-- Additive only: a new table SystemSettings (empty: a setting that was never changed has its default) and one column on
-- AiSessions (AttemptsBeforeReset, 0 for existing rows). Nothing is deleted or rewritten.
-- AddAiProctoringSessions must be applied first. Running it twice changes nothing the second time.
-- The running version of the site works with the changed database, so run it before publishing the new version.
-- Run the read-only impact report (20261228_AddSystemSettings_impact_report.sql) first.

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228225322_AddSystemSettings'
)
BEGIN
    ALTER TABLE [AiSessions] ADD [AttemptsBeforeReset] int NOT NULL DEFAULT 0;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228225322_AddSystemSettings'
)
BEGIN
    CREATE TABLE [SystemSettings] (
        [Key] varchar(100) NOT NULL,
        [Value] nvarchar(200) NOT NULL,
        [UpdatedAt] datetimeoffset NOT NULL,
        [UpdatedById] uniqueidentifier NOT NULL,
        CONSTRAINT [PK_SystemSettings] PRIMARY KEY ([Key]),
        CONSTRAINT [FK_SystemSettings_AspNetUsers_UpdatedById] FOREIGN KEY ([UpdatedById]) REFERENCES [AspNetUsers] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228225322_AddSystemSettings'
)
BEGIN
    CREATE INDEX [IX_SystemSettings_UpdatedById] ON [SystemSettings] ([UpdatedById]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261228225322_AddSystemSettings'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261228225322_AddSystemSettings', N'10.0.13');
END;

COMMIT;
GO
