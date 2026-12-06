-- Read-only impact report for migration 20261204220512_AddEmailOutboxAndCourseDetails (Phase 8) and the Phase 9
-- result-release change. Run it against a database BEFORE applying the migration, to see what will change.
--
-- It only reads: every statement is a SELECT, and it runs inside a transaction that is rolled back at the end, so it
-- cannot change anything even by mistake. It reads only columns that exist before the migration, and it never selects
-- names, emails, identity numbers, answers or other personal data: only counts and ids.
--
-- How to run (Windows, read-only):
--   sqlcmd -S localhost -E -d <YourDatabase> -I -i docs\migrations\20261204_AddEmailOutboxAndCourseDetails_impact_report.sql
-- or open it in SQL Server Management Studio and press Execute.

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
BEGIN TRANSACTION;

-- 1. Migration state: the last applied migrations and whether this one is already applied.
SELECT TOP (3) [MigrationId] AS [LastAppliedMigrations] FROM [__EFMigrationsHistory] ORDER BY [MigrationId] DESC;

SELECT
    CASE WHEN EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261204220512_AddEmailOutboxAndCourseDetails')
         THEN 'already applied' ELSE 'not applied' END AS [AddEmailOutboxAndCourseDetails],
    CASE WHEN EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261202133815_AddPracticeAssessments')
         THEN 'yes' ELSE 'NO: apply the earlier migrations first' END AS [PreviousMigrationPresent];

-- 2. Objects the migration creates must not exist yet (any "exists" here means a manual change was made before).
SELECT
    CASE WHEN OBJECT_ID(N'[dbo].[EmailOutbox]', N'U') IS NULL THEN 'absent (will be created)' ELSE 'EXISTS' END AS [EmailOutboxTable],
    (SELECT COUNT(*) FROM sys.columns
      WHERE object_id = OBJECT_ID(N'[dbo].[Subjects]')
        AND name IN (N'AcademicYear', N'Semester', N'Status', N'UpdatedAt', N'ArchivedAt')) AS [NewSubjectColumnsAlreadyPresent_ExpectZero],
    CASE WHEN EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Subjects_Status') THEN 'EXISTS' ELSE 'absent (will be created)' END AS [IX_Subjects_Status];

-- 3. Courses (Subjects): every existing course becomes Active, gets UpdatedAt = CreatedAt and empty academic year and
--    semester. Nothing is deleted; members, groups and exams are not touched.
SELECT
    COUNT(*) AS [SubjectsThatBecomeActive],
    MIN([CreatedAt]) AS [OldestCreatedAt_CopiedToUpdatedAt],
    MAX([CreatedAt]) AS [NewestCreatedAt_CopiedToUpdatedAt]
FROM [Subjects];

SELECT
    (SELECT COUNT(*) FROM [SubjectInstructors]) AS [SubjectInstructorLinks_Unchanged],
    (SELECT COUNT(*) FROM [SubjectStudents])    AS [Enrollments_Unchanged],
    (SELECT COUNT(*) FROM [Groups])             AS [Groups_Unchanged],
    (SELECT COUNT(*) FROM [Exams] WHERE [SubjectId] IS NOT NULL) AS [ExamsInASubject_Unchanged],
    (SELECT COUNT(*) FROM [Exams] WHERE [SubjectId] IS NULL)     AS [ExamsWithoutSubject_Unchanged];

-- 4. Email: the in-memory email queue is replaced by the EmailOutbox table. Emails still waiting in memory at the moment
--    the API is stopped for the update are lost (the same as any restart before); users can ask for a new reset link.
--    Reset tokens already issued stay valid until they expire.
SELECT
    COUNT(*) AS [UnusedUnexpiredResetTokens_StayValid]
FROM [PasswordResetTokens]
WHERE [UsedAt] IS NULL AND [ExpiresAt] > SYSDATETIMEOFFSET();

-- 5. Q18 (U-10): the Admin temporary-password endpoint is removed. Temporary passwords already issued keep working until
--    they expire or are changed; nothing is reset. These accounts must still change their password at the next login.
SELECT
    COUNT(*) AS [AccountsWithAnOutstandingTemporaryPassword],
    ISNULL(SUM(CASE WHEN [TemporaryPasswordExpiresAt] <= SYSDATETIMEOFFSET() THEN 1 ELSE 0 END), 0) AS [OfWhichAlreadyExpired]
FROM [AspNetUsers]
WHERE [MustChangePassword] = 1;

-- 6. Phase 9 (U-11): results are shown to students only after the instructor releases them. Submitted attempts of
--    exams with only MCQ questions and no release are visible to students today and will be hidden until the instructor
--    releases the exam's results. None is released automatically. No database change is made for this.
WITH [McqOnlyExams] AS (
    SELECT q.[ExamId]
    FROM [Questions] q
    GROUP BY q.[ExamId]
    HAVING COUNT(*) > 0 AND SUM(CASE WHEN q.[Type] = 'Mcq' THEN 0 ELSE 1 END) = 0
)
SELECT
    COUNT(DISTINCT e.[Id]) AS [McqOnlyExamsNotReleased],
    COUNT(a.[Id])          AS [SubmittedAttemptsThatBecomeHidden],
    COUNT(DISTINCT a.[StudentId]) AS [StudentsAffected]
FROM [Exams] e
JOIN [McqOnlyExams] m ON m.[ExamId] = e.[Id]
LEFT JOIN [ExamAttempts] a ON a.[ExamId] = e.[Id] AND a.[Status] IN ('Submitted', 'AutoSubmitted', 'Terminated')
WHERE e.[Status] = 'Published' AND e.[ResultsPublishedAt] IS NULL;

-- The affected exams, by id only (give these to the instructors so they can release the results when they are ready).
WITH [McqOnlyExams] AS (
    SELECT q.[ExamId]
    FROM [Questions] q
    GROUP BY q.[ExamId]
    HAVING COUNT(*) > 0 AND SUM(CASE WHEN q.[Type] = 'Mcq' THEN 0 ELSE 1 END) = 0
)
SELECT e.[Id] AS [ExamId], e.[InstructorId], COUNT(a.[Id]) AS [SubmittedAttempts]
FROM [Exams] e
JOIN [McqOnlyExams] m ON m.[ExamId] = e.[Id]
LEFT JOIN [ExamAttempts] a ON a.[ExamId] = e.[Id] AND a.[Status] IN ('Submitted', 'AutoSubmitted', 'Terminated')
WHERE e.[Status] = 'Published' AND e.[ResultsPublishedAt] IS NULL
GROUP BY e.[Id], e.[InstructorId]
HAVING COUNT(a.[Id]) > 0
ORDER BY COUNT(a.[Id]) DESC;

ROLLBACK TRANSACTION;
