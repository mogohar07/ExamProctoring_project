BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261204220512_AddEmailOutboxAndCourseDetails'
)
BEGIN
    ALTER TABLE [Subjects] ADD [AcademicYear] nvarchar(20) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261204220512_AddEmailOutboxAndCourseDetails'
)
BEGIN
    ALTER TABLE [Subjects] ADD [ArchivedAt] datetimeoffset NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261204220512_AddEmailOutboxAndCourseDetails'
)
BEGIN
    ALTER TABLE [Subjects] ADD [Semester] nvarchar(30) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261204220512_AddEmailOutboxAndCourseDetails'
)
BEGIN
    ALTER TABLE [Subjects] ADD [Status] varchar(20) NOT NULL DEFAULT 'Active';
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261204220512_AddEmailOutboxAndCourseDetails'
)
BEGIN
    ALTER TABLE [Subjects] ADD [UpdatedAt] datetimeoffset NOT NULL DEFAULT '0001-01-01T00:00:00.0000000+00:00';
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261204220512_AddEmailOutboxAndCourseDetails'
)
BEGIN
    EXEC(N'UPDATE [Subjects] SET [UpdatedAt] = [CreatedAt];');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261204220512_AddEmailOutboxAndCourseDetails'
)
BEGIN
    CREATE TABLE [EmailOutbox] (
        [Id] uniqueidentifier NOT NULL,
        [Kind] varchar(50) NOT NULL,
        [ToAddress] nvarchar(256) NOT NULL,
        [Subject] nvarchar(200) NOT NULL,
        [ProtectedBody] nvarchar(max) NULL,
        [Status] varchar(20) NOT NULL,
        [Attempts] int NOT NULL,
        [CreatedAt] datetimeoffset NOT NULL,
        [NextAttemptAt] datetimeoffset NOT NULL,
        [LockedUntil] datetimeoffset NULL,
        [ExpiresAt] datetimeoffset NULL,
        [CompletedAt] datetimeoffset NULL,
        [LastError] varchar(200) NULL,
        CONSTRAINT [PK_EmailOutbox] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261204220512_AddEmailOutboxAndCourseDetails'
)
BEGIN
    CREATE INDEX [IX_Subjects_Status] ON [Subjects] ([Status]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261204220512_AddEmailOutboxAndCourseDetails'
)
BEGIN
    CREATE INDEX [IX_EmailOutbox_CompletedAt] ON [EmailOutbox] ([CompletedAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261204220512_AddEmailOutboxAndCourseDetails'
)
BEGIN
    CREATE INDEX [IX_EmailOutbox_Status_NextAttemptAt] ON [EmailOutbox] ([Status], [NextAttemptAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261204220512_AddEmailOutboxAndCourseDetails'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261204220512_AddEmailOutboxAndCourseDetails', N'10.0.13');
END;

COMMIT;
GO

