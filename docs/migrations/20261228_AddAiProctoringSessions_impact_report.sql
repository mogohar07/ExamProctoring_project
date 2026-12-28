-- Read-only impact report for migration 20261228022226_AddAiProctoringSessions (the Examora AI service). Run it against a
-- database BEFORE applying the migration, to see what will change.
--
-- It only reads: every statement is a SELECT, and it runs inside a transaction that is rolled back at the end, so it
-- cannot change anything even by mistake. It never selects names, emails, identity numbers or event details: only
-- counts.
--
-- How to run (Windows, read-only):
--   sqlcmd -S localhost -E -d <YourDatabase> -I -i docs\migrations\20261228_AddAiProctoringSessions_impact_report.sql
-- or open it in SQL Server Management Studio and press Execute.

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
BEGIN TRANSACTION;

-- 1. Migration state.
SELECT TOP (3) [MigrationId] AS [LastAppliedMigrations] FROM [__EFMigrationsHistory] ORDER BY [MigrationId] DESC;

SELECT
    CASE WHEN EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions')
         THEN 'already applied' ELSE 'not applied' END AS [AddAiProctoringSessions],
    CASE WHEN EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261206150709_AddProctoringEvidence')
         THEN 'yes' ELSE 'NO: apply AddProctoringEvidence (Phase 13) first' END AS [PreviousMigrationPresent];

-- 2. The three tables and the four columns: present or not yet.
SELECT
    CASE WHEN OBJECT_ID(N'AiSessions') IS NULL THEN 'will be created' ELSE 'already present' END AS [AiSessions],
    CASE WHEN OBJECT_ID(N'AiWebhookDeliveries') IS NULL THEN 'will be created' ELSE 'already present' END AS [AiWebhookDeliveries],
    CASE WHEN OBJECT_ID(N'AiEvidenceFiles') IS NULL THEN 'will be created' ELSE 'already present' END AS [AiEvidenceFiles],
    CASE WHEN COL_LENGTH(N'ProctoringEvents', N'AiSessionId') IS NULL THEN 'will be added' ELSE 'already present' END AS [AiSessionId],
    CASE WHEN COL_LENGTH(N'ProctoringEvents', N'AiViolationId') IS NULL THEN 'will be added' ELSE 'already present' END AS [AiViolationId],
    CASE WHEN COL_LENGTH(N'ProctoringEvents', N'AiEventType') IS NULL THEN 'will be added' ELSE 'already present' END AS [AiEventType],
    CASE WHEN COL_LENGTH(N'ProctoringEvents', N'AiWarningNumber') IS NULL THEN 'will be added' ELSE 'already present' END AS [AiWarningNumber];

-- 3. Rows that get the new (empty) columns. No row changes value.
SELECT
    (SELECT COUNT(*) FROM [ProctoringEvents]) AS [ProctoringEvents],
    (SELECT COUNT(*) FROM [ExamAttempts]) AS [ExamAttempts];

ROLLBACK TRANSACTION;
