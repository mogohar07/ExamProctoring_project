-- Read-only impact report for migration 20261206091823_AddAcademicIdentityAndImportHistory (Phase 11: per-course
-- student import, Academic ID and keyed National ID hash on accounts, import history, email confirmation; TL-B, U-6 to
-- U-9). Run it against a database BEFORE applying the migration, to see what will change.
--
-- It only reads: every statement is a SELECT, and it runs inside a transaction that is rolled back at the end, so it
-- cannot change anything even by mistake. It reads only columns that exist before the migration, and it never selects
-- names, emails, identity numbers, answers or other personal data: only counts and ids.
--
-- Optional: put your university domain (StudentAccounts:UniversityDomain, for example N'uni.edu.eg') in
-- @UniversityDomain to count the self-registered students that an import could later link (section 5).
--
-- How to run (Windows, read-only):
--   sqlcmd -S localhost -E -d <YourDatabase> -I -i docs\migrations\20261206_AddAcademicIdentityAndImportHistory_impact_report.sql
-- or open it in SQL Server Management Studio and press Execute.

SET NOCOUNT ON;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
BEGIN TRANSACTION;

DECLARE @UniversityDomain nvarchar(200) = N'';

-- 1. Migration state: the last applied migrations and whether this one is already applied.
SELECT TOP (3) [MigrationId] AS [LastAppliedMigrations] FROM [__EFMigrationsHistory] ORDER BY [MigrationId] DESC;

SELECT
    CASE WHEN EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory')
         THEN 'already applied' ELSE 'not applied' END AS [AddAcademicIdentityAndImportHistory],
    CASE WHEN EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20261205185739_AddInstructorActivationAndCourseResponsibility')
         THEN 'yes' ELSE 'NO: apply AddInstructorActivationAndCourseResponsibility (Phase 10) first' END AS [PreviousMigrationPresent];

-- 2. Objects the migration creates must not exist yet (any "EXISTS" here means a manual change was made before).
SELECT
    CASE WHEN COL_LENGTH(N'dbo.AspNetUsers', N'AcademicId') IS NULL THEN 'absent (will be added)' ELSE 'EXISTS' END AS [AspNetUsers_AcademicId],
    CASE WHEN COL_LENGTH(N'dbo.AspNetUsers', N'InstitutionCode') IS NULL THEN 'absent (will be added)' ELSE 'EXISTS' END AS [AspNetUsers_InstitutionCode],
    CASE WHEN COL_LENGTH(N'dbo.AspNetUsers', N'NationalIdHash') IS NULL THEN 'absent (will be added)' ELSE 'EXISTS' END AS [AspNetUsers_NationalIdHash],
    CASE WHEN COL_LENGTH(N'dbo.AspNetUsers', N'UsesInitialPassword') IS NULL THEN 'absent (will be added)' ELSE 'EXISTS' END AS [AspNetUsers_UsesInitialPassword],
    CASE WHEN COL_LENGTH(N'dbo.SubjectStudents', N'Status') IS NULL THEN 'absent (will be added)' ELSE 'EXISTS' END AS [SubjectStudents_Status],
    CASE WHEN COL_LENGTH(N'dbo.SubjectStudents', N'ImportBatchId') IS NULL THEN 'absent (will be added)' ELSE 'EXISTS' END AS [SubjectStudents_ImportBatchId],
    CASE WHEN OBJECT_ID(N'[dbo].[StudentImportBatches]', N'U') IS NULL THEN 'absent (will be created)' ELSE 'EXISTS' END AS [StudentImportBatchesTable],
    CASE WHEN OBJECT_ID(N'[dbo].[StudentImportRowResults]', N'U') IS NULL THEN 'absent (will be created)' ELSE 'EXISTS' END AS [StudentImportRowResultsTable],
    CASE WHEN OBJECT_ID(N'[dbo].[EmailConfirmationTokens]', N'U') IS NULL THEN 'absent (will be created)' ELSE 'EXISTS' END AS [EmailConfirmationTokensTable];

-- 3. Accounts (AspNetUsers): every row gets AcademicId, InstitutionCode and NationalIdHash = NULL and
--    UsesInitialPassword = 0. No password, email, status or role changes. The two new unique indexes only cover rows
--    where those columns are set, so they cannot fail on existing data (every row is NULL there).
SELECT
    ISNULL(r.[Name], '(no role)') AS [Role],
    COUNT(*) AS [AccountsGettingEmptyAcademicIdentity],
    SUM(CASE WHEN u.[MustChangePassword] = 1 THEN 1 ELSE 0 END) AS [WithASprint1TemporaryPassword_Unchanged],
    SUM(CASE WHEN u.[EmailConfirmed] = 0 THEN 1 ELSE 0 END) AS [EmailNotConfirmed]
FROM [AspNetUsers] u
LEFT JOIN [AspNetUserRoles] ur ON ur.[UserId] = u.[Id]
LEFT JOIN [AspNetRoles] r ON r.[Id] = ur.[RoleId]
GROUP BY r.[Name]
ORDER BY [Role];

-- 4. Enrollments (SubjectStudents): every existing row gets Status = 'Active' and ImportBatchId = NULL (enrolled by
--    hand). Nothing is removed and no student loses a course.
SELECT
    COUNT(*) AS [EnrollmentsBecomingActive],
    COUNT(DISTINCT [SubjectId]) AS [Courses],
    COUNT(DISTINCT [StudentId]) AS [Students]
FROM [SubjectStudents];

-- 5. Students and the new matching rules (U-8, U-9). Existing students have no Academic ID yet:
--    - a per-course import that lists them finds them only through the university email {AcademicId}@{domain}, and
--      links them only if that email is confirmed and the name matches; otherwise the row is held for Admin review and
--      a new account is NOT created for it;
--    - self-registered students with an unconfirmed email are asked to confirm it (POST /api/auth/confirm-email/resend).
SELECT
    SUM(CASE WHEN u.[CreatedById] IS NULL THEN 1 ELSE 0 END) AS [SelfRegisteredStudents],
    SUM(CASE WHEN u.[CreatedById] IS NULL AND u.[EmailConfirmed] = 0 THEN 1 ELSE 0 END) AS [SelfRegistered_EmailNotConfirmed],
    SUM(CASE WHEN u.[CreatedById] IS NOT NULL THEN 1 ELSE 0 END) AS [StudentsCreatedByAnAdminOrSprint1Import],
    SUM(CASE WHEN @UniversityDomain <> N'' AND u.[NormalizedEmail] LIKE N'%@' + UPPER(@UniversityDomain) THEN 1 ELSE 0 END) AS [StudentsAlreadyOnTheUniversityDomain],
    SUM(CASE WHEN @UniversityDomain <> N'' AND u.[NormalizedEmail] LIKE N'%@' + UPPER(@UniversityDomain) AND u.[EmailConfirmed] = 1 THEN 1 ELSE 0 END) AS [OnTheDomain_Confirmed_Linkable]
FROM [AspNetUsers] u
JOIN [AspNetUserRoles] ur ON ur.[UserId] = u.[Id]
JOIN [AspNetRoles] r ON r.[Id] = ur.[RoleId] AND r.[Name] = N'Student';

-- 6. Data that is NOT touched: exams, attempts, answers, proctoring, practice exams (Phase 7), identity documents,
--    outbox, activation tokens and audit log. Counts for comparison after the migration.
SELECT
    (SELECT COUNT(*) FROM [Exams]) AS [Exams],
    (SELECT COUNT(*) FROM [ExamAttempts]) AS [ExamAttempts],
    (SELECT COUNT(*) FROM [PracticeExams]) AS [PracticeExams],
    (SELECT COUNT(*) FROM [IdentityDocuments]) AS [IdentityDocuments],
    (SELECT COUNT(*) FROM [AuditLog]) AS [AuditLogEntries];

ROLLBACK TRANSACTION;
