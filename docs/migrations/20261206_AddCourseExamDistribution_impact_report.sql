-- Read-only impact report for migration 20261206141940_AddCourseExamDistribution (Phase 12: exams go to every student
-- actively enrolled in their course; TL-E, U-4, U-7, Q14). Run it against a database BEFORE applying the migration, to
-- see what will change.
--
-- It only reads: every statement is a SELECT, and it runs inside a transaction that is rolled back at the end, so it
-- cannot change anything even by mistake. It never selects names, emails, identity numbers, questions or answers: only
-- counts and ids.
--
-- How to run (Windows, read-only):
--   sqlcmd -S localhost -E -d <YourDatabase> -I -i docs\migrations\20261206_AddCourseExamDistribution_impact_report.sql
-- or open it in SQL Server Management Studio and press Execute.

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
BEGIN TRANSACTION;

-- 1. Migration state.
SELECT TOP (3) [MigrationId] AS [LastAppliedMigrations] FROM [__EFMigrationsHistory] ORDER BY [MigrationId] DESC;

SELECT
    CASE WHEN EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261206141940_AddCourseExamDistribution')
         THEN 'already applied' ELSE 'not applied' END AS [AddCourseExamDistribution],
    CASE WHEN EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory')
         THEN 'yes' ELSE 'NO: apply AddAcademicIdentityAndImportHistory (Phase 11) first' END AS [PreviousMigrationPresent];

-- 2. Exams by status and current access mode. Only the Draft rows change (to CourseEnrollment).
SELECT
    [Status],
    ISNULL([AccessMode], '(none)') AS [AccessModeNow],
    CASE WHEN [Status] = N'Draft' THEN 'CourseEnrollment' ELSE ISNULL([AccessMode], '(none)') END AS [AccessModeAfter],
    COUNT(*) AS [Exams]
FROM [Exams]
GROUP BY [Status], [AccessMode]
ORDER BY [Status], [AccessModeNow];

-- 3. Drafts that will need a course before they can be published (publishing now requires a course with at least one
--    active enrolled student), and drafts whose course has no active enrolled student yet.
SELECT
    (SELECT COUNT(*) FROM [Exams] e WHERE e.[Status] = N'Draft' AND e.[SubjectId] IS NULL) AS [DraftsWithoutACourse],
    (SELECT COUNT(*) FROM [Exams] e WHERE e.[Status] = N'Draft' AND e.[SubjectId] IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM [SubjectStudents] m
            JOIN [AspNetUsers] u ON u.[Id] = m.[StudentId] AND u.[AccountStatus] = N'Active'
            WHERE m.[SubjectId] = e.[SubjectId] AND m.[Status] = N'Active')) AS [DraftsWhoseCourseHasNoActiveStudent];

-- 4. Published exams that keep their pre-Phase 12 audience until they end (not changed by the migration).
SELECT
    ISNULL([AccessMode], '(none)') AS [AccessMode],
    SUM(CASE WHEN DATEADD(MINUTE, [DurationMinutes], [StartsAt]) > SYSDATETIMEOFFSET() THEN 1 ELSE 0 END) AS [NotEndedYet],
    SUM(CASE WHEN DATEADD(MINUTE, [DurationMinutes], [StartsAt]) <= SYSDATETIMEOFFSET() THEN 1 ELSE 0 END) AS [Ended]
FROM [Exams]
WHERE [Status] = N'Published'
GROUP BY [AccessMode]
ORDER BY [AccessMode];

-- 5. Data that is NOT touched: assignments, groups, enrollments, attempts, practice exams (Phase 7), notifications.
SELECT
    (SELECT COUNT(*) FROM [ExamStudentAssignments]) AS [ExamStudentAssignments],
    (SELECT COUNT(*) FROM [ExamGroupAssignments]) AS [ExamGroupAssignments],
    (SELECT COUNT(*) FROM [SubjectStudents]) AS [Enrollments],
    (SELECT COUNT(*) FROM [ExamAttempts]) AS [ExamAttempts],
    (SELECT COUNT(*) FROM [PracticeExams]) AS [PracticeExams],
    (SELECT COUNT(*) FROM [Notifications]) AS [Notifications];

ROLLBACK TRANSACTION;
