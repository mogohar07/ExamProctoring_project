-- Idempotent script for migration 20261206150709_AddProctoringEvidence (Phase 13: AI detections keep the detection
-- service's confidence and its evidence reference). Generated with `dotnet ef migrations script
-- 20261206141940_AddCourseExamDistribution 20261206150709_AddProctoringEvidence --idempotent`.
--
-- Additive only: two nullable columns on ProctoringEvents (Confidence decimal(4,3), EvidenceReference nvarchar(300)).
-- No data step, nothing is deleted or rewritten. Existing events keep NULL in both columns.
-- Phase 12 (AddCourseExamDistribution) must be applied first. Running it twice changes nothing the second time.
-- Run the read-only impact report (20261206_AddProctoringEvidence_impact_report.sql) first.

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206150709_AddProctoringEvidence'
)
BEGIN
    ALTER TABLE [ProctoringEvents] ADD [Confidence] decimal(4,3) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206150709_AddProctoringEvidence'
)
BEGIN
    ALTER TABLE [ProctoringEvents] ADD [EvidenceReference] nvarchar(300) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206150709_AddProctoringEvidence'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261206150709_AddProctoringEvidence', N'10.0.13');
END;

COMMIT;
GO

