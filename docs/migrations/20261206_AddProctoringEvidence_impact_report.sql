-- Read-only impact report for migration 20261206150709_AddProctoringEvidence (Phase 13). Run it against a database
-- BEFORE applying the migration, to see what will change.
--
-- It only reads: every statement is a SELECT, and it runs inside a transaction that is rolled back at the end, so it
-- cannot change anything even by mistake. It never selects names, emails, identity numbers or event details: only
-- counts.
--
-- How to run (Windows, read-only):
--   sqlcmd -S localhost -E -d <YourDatabase> -I -i docs\migrations\20261206_AddProctoringEvidence_impact_report.sql
-- or open it in SQL Server Management Studio and press Execute.

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
BEGIN TRANSACTION;

-- 1. Migration state.
SELECT TOP (3) [MigrationId] AS [LastAppliedMigrations] FROM [__EFMigrationsHistory] ORDER BY [MigrationId] DESC;

SELECT
    CASE WHEN EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261206150709_AddProctoringEvidence')
         THEN 'already applied' ELSE 'not applied' END AS [AddProctoringEvidence],
    CASE WHEN EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261206141940_AddCourseExamDistribution')
         THEN 'yes' ELSE 'NO: apply AddCourseExamDistribution (Phase 12) first' END AS [PreviousMigrationPresent];

-- 2. The two columns: present or not yet.
SELECT
    CASE WHEN COL_LENGTH(N'ProctoringEvents', N'Confidence') IS NULL THEN 'will be added' ELSE 'already present' END AS [Confidence],
    CASE WHEN COL_LENGTH(N'ProctoringEvents', N'EvidenceReference') IS NULL THEN 'will be added' ELSE 'already present' END AS [EvidenceReference];

-- 3. Rows that get the new (empty) columns. No row changes value.
SELECT
    (SELECT COUNT(*) FROM [ProctoringEvents]) AS [ProctoringEvents],
    (SELECT COUNT(*) FROM [ExamAttempts]) AS [ExamAttempts],
    (SELECT COUNT(*) FROM [Notifications]) AS [Notifications];

ROLLBACK TRANSACTION;
