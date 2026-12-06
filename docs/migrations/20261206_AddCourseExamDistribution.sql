-- Idempotent script for migration 20261206141940_AddCourseExamDistribution (Phase 12: exams go to every student
-- actively enrolled in their course; TL-E, U-4, U-7, Q14). Generated with `dotnet ef migrations script
-- 20261206091823_AddAcademicIdentityAndImportHistory 20261206141940_AddCourseExamDistribution --idempotent`.
--
-- Data only, no schema change: every Draft exam gets AccessMode = 'CourseEnrollment'. Published, Cancelled and ended
-- exams keep the audience chosen before Phase 12 (decision of 6 December 2026). Nothing is deleted.
-- Phase 11 (AddAcademicIdentityAndImportHistory) must be applied first. Running it twice changes nothing the second time.
-- Run the read-only impact report (20261206_AddCourseExamDistribution_impact_report.sql) first.

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206141940_AddCourseExamDistribution'
)
BEGIN
    UPDATE [Exams] SET [AccessMode] = N'CourseEnrollment' WHERE [Status] = N'Draft' AND ([AccessMode] IS NULL OR [AccessMode] <> N'CourseEnrollment');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206141940_AddCourseExamDistribution'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261206141940_AddCourseExamDistribution', N'10.0.13');
END;

COMMIT;
GO

