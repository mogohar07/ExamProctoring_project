-- Read-only impact report for migration 20261228225322_AddSystemSettings (the settings an Admin changes from the
-- dashboard). Run it against a database BEFORE applying the migration, to see what will change.
--
-- It only reads: every statement is a SELECT, and it runs inside a transaction that is rolled back at the end, so it
-- cannot change anything even by mistake. It selects only counts.
--
-- How to run (Windows, read-only):
--   sqlcmd -S localhost -E -d <YourDatabase> -I -i docs\migrations\20261228_AddSystemSettings_impact_report.sql
-- or open it in SQL Server Management Studio and press Execute.

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
BEGIN TRANSACTION;

-- 1. Migration state.
SELECT TOP (3) [MigrationId] AS [LastAppliedMigrations] FROM [__EFMigrationsHistory] ORDER BY [MigrationId] DESC;

SELECT
    CASE WHEN EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261228225322_AddSystemSettings')
         THEN 'already applied' ELSE 'not applied' END AS [AddSystemSettings],
    CASE WHEN EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261228022226_AddAiProctoringSessions')
         THEN 'yes' ELSE 'NO: apply AddAiProctoringSessions first' END AS [PreviousMigrationPresent];

-- 2. The table and the column: present or not yet.
SELECT
    CASE WHEN OBJECT_ID(N'SystemSettings') IS NULL THEN 'will be created' ELSE 'already present' END AS [SystemSettings],
    CASE WHEN COL_LENGTH(N'AiSessions', N'AttemptsBeforeReset') IS NULL THEN 'will be added' ELSE 'already present' END AS [AttemptsBeforeReset];

-- 3. Rows that get the new column with the value 0. No other value changes.
SELECT (SELECT COUNT(*) FROM [AiSessions]) AS [AiSessions];

ROLLBACK TRANSACTION;
