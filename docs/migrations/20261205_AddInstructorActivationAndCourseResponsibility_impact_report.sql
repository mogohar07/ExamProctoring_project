-- Read-only impact report for migration 20261205185739_AddInstructorActivationAndCourseResponsibility (Phase 10:
-- instructor activation, TL-A; course responsible instructor and co-instructors, TL-C, Q8, Q17). Run it against a
-- database BEFORE applying the migration, to see what will change.
--
-- It only reads: every statement is a SELECT, and it runs inside a transaction that is rolled back at the end, so it
-- cannot change anything even by mistake. It reads only columns that exist before the migration, and it never selects
-- names, emails, identity numbers, answers or other personal data: only counts and ids.
--
-- How to run (Windows, read-only):
--   sqlcmd -S localhost -E -d <YourDatabase> -I -i docs\migrations\20261205_AddInstructorActivationAndCourseResponsibility_impact_report.sql
-- or open it in SQL Server Management Studio and press Execute.

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
BEGIN TRANSACTION;

-- 1. Migration state: the last applied migrations and whether this one is already applied.
SELECT TOP (3) [MigrationId] AS [LastAppliedMigrations] FROM [__EFMigrationsHistory] ORDER BY [MigrationId] DESC;

SELECT
    CASE WHEN EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261205185739_AddInstructorActivationAndCourseResponsibility')
         THEN 'already applied' ELSE 'not applied' END AS [AddInstructorActivationAndCourseResponsibility],
    CASE WHEN EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261204220512_AddEmailOutboxAndCourseDetails')
         THEN 'yes' ELSE 'NO: apply AddEmailOutboxAndCourseDetails (Phase 8) first' END AS [PreviousMigrationPresent];

-- 2. Objects the migration creates must not exist yet (any "EXISTS" here means a manual change was made before).
SELECT
    CASE WHEN OBJECT_ID(N'[dbo].[AccountActivationTokens]', N'U') IS NULL THEN 'absent (will be created)' ELSE 'EXISTS' END AS [AccountActivationTokensTable],
    CASE WHEN COL_LENGTH(N'dbo.Subjects', N'ResponsibleInstructorId') IS NULL THEN 'absent (will be added)' ELSE 'EXISTS' END AS [Subjects_ResponsibleInstructorId],
    CASE WHEN COL_LENGTH(N'dbo.Exams', N'OwnerId') IS NULL THEN 'absent (will be added)' ELSE 'EXISTS' END AS [Exams_OwnerId];

-- 3. Data step (M4): courses by number of instructors. Exactly one: that instructor becomes responsible. None or
--    several: left empty; the Admin chooses with PUT /api/admin/subjects/{id}/responsible-instructor. SubjectInstructors
--    rows are kept as they are; every instructor of a course becomes a co-instructor with access to its exams (Q8).
WITH [Counts] AS (
    SELECT s.[Id], (SELECT COUNT(*) FROM [SubjectInstructors] si WHERE si.[SubjectId] = s.[Id]) AS [Instructors]
    FROM [Subjects] s
)
SELECT
    ISNULL(SUM(CASE WHEN [Instructors] = 1 THEN 1 ELSE 0 END), 0) AS [CoursesThatGetTheirOnlyInstructorAsResponsible],
    ISNULL(SUM(CASE WHEN [Instructors] = 0 THEN 1 ELSE 0 END), 0) AS [CoursesWithNoInstructor_LeftEmpty],
    ISNULL(SUM(CASE WHEN [Instructors] > 1 THEN 1 ELSE 0 END), 0) AS [CoursesWithSeveralInstructors_AdminMustChoose],
    COUNT(*) AS [AllCourses]
FROM [Counts];

-- The courses the Admin must choose for (ids only).
SELECT s.[Id] AS [CourseIdWithSeveralInstructors], (SELECT COUNT(*) FROM [SubjectInstructors] si WHERE si.[SubjectId] = s.[Id]) AS [Instructors]
FROM [Subjects] s
WHERE (SELECT COUNT(*) FROM [SubjectInstructors] si WHERE si.[SubjectId] = s.[Id]) > 1
ORDER BY s.[Id];

-- 4. Exam access after the change (no exam row changes; the access rule is in the code, InstructorExamScope):
--    - every exam gets OwnerId = its creator (Exams.InstructorId, which is not changed);
--    - exams with no course stay with their creator only;
--    - exams in a course become manageable by every instructor of that course (co-instructors gain access);
--    - exams whose creator is no longer an instructor of their course: the creator LOSES access (Q17), the course's
--      instructors have it. If such a course has no instructor at all, nobody can manage the exam until the Admin adds one.
SELECT
    (SELECT COUNT(*) FROM [Exams]) AS [ExamsGettingOwnerEqualToCreator],
    (SELECT COUNT(*) FROM [Exams] WHERE [SubjectId] IS NULL) AS [ExamsWithoutCourse_CreatorOnly_Unchanged],
    (SELECT COUNT(*) FROM [Exams] e WHERE e.[SubjectId] IS NOT NULL) AS [ExamsInACourse],
    (SELECT COUNT(*) FROM [Exams] e
      WHERE e.[SubjectId] IS NOT NULL
        AND EXISTS (SELECT 1 FROM [SubjectInstructors] si WHERE si.[SubjectId] = e.[SubjectId] AND si.[InstructorId] <> e.[InstructorId])) AS [CourseExamsCoInstructorsWillSee],
    (SELECT COUNT(*) FROM [Exams] e
      WHERE e.[SubjectId] IS NOT NULL
        AND NOT EXISTS (SELECT 1 FROM [SubjectInstructors] si WHERE si.[SubjectId] = e.[SubjectId] AND si.[InstructorId] = e.[InstructorId])) AS [CourseExamsWhoseCreatorLosesAccess],
    (SELECT COUNT(*) FROM [Exams] e
      WHERE e.[SubjectId] IS NOT NULL
        AND NOT EXISTS (SELECT 1 FROM [SubjectInstructors] si WHERE si.[SubjectId] = e.[SubjectId])) AS [CourseExamsWithNoInstructor_NobodyCanManage];

-- The exams whose creator loses access (ids only), for review.
SELECT e.[Id] AS [ExamIdCreatorLosesAccess], e.[SubjectId], e.[Status]
FROM [Exams] e
WHERE e.[SubjectId] IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM [SubjectInstructors] si WHERE si.[SubjectId] = e.[SubjectId] AND si.[InstructorId] = e.[InstructorId])
ORDER BY e.[Id];

-- 5. Instructor accounts (TL-A, M3): existing instructors stay as they are. Only new instructors start pending.
--    MustChangePassword = 1 means an Admin-issued temporary password is still in use; such an instructor may never have
--    signed in. They keep signing in as before; the Admin can send a password reset email (U-10).
SELECT
    u.[AccountStatus],
    COUNT(*) AS [Instructors],
    SUM(CASE WHEN u.[MustChangePassword] = 1 THEN 1 ELSE 0 END) AS [WithTemporaryPassword],
    SUM(CASE WHEN u.[LastLoginAt] IS NULL THEN 1 ELSE 0 END) AS [NeverSignedIn]
FROM [AspNetUsers] u
JOIN [AspNetUserRoles] ur ON ur.[UserId] = u.[Id]
JOIN [AspNetRoles] r ON r.[Id] = ur.[RoleId]
WHERE r.[Name] = 'Instructor'
GROUP BY u.[AccountStatus];

-- 6. Nothing else is touched: these counts are the same after the migration.
SELECT
    (SELECT COUNT(*) FROM [SubjectInstructors]) AS [SubjectInstructorLinks_Unchanged],
    (SELECT COUNT(*) FROM [SubjectStudents])    AS [Enrollments_Unchanged],
    (SELECT COUNT(*) FROM [Exams])              AS [Exams_RowCountUnchanged],
    (SELECT COUNT(*) FROM [ExamAttempts])       AS [Attempts_Unchanged],
    (SELECT COUNT(*) FROM [AuditLog])           AS [AuditEntries_Unchanged],
    (SELECT COUNT(*) FROM [PracticeExams])      AS [PracticeExams_Unchanged_Phase7];

ROLLBACK TRANSACTION;
