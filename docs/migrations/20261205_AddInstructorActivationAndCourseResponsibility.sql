BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205185739_AddInstructorActivationAndCourseResponsibility'
)
BEGIN
    ALTER TABLE [Subjects] ADD [ResponsibleInstructorId] uniqueidentifier NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205185739_AddInstructorActivationAndCourseResponsibility'
)
BEGIN
    ALTER TABLE [Exams] ADD [OwnerId] uniqueidentifier NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205185739_AddInstructorActivationAndCourseResponsibility'
)
BEGIN
    EXEC(N'UPDATE [Exams] SET [OwnerId] = [InstructorId];');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205185739_AddInstructorActivationAndCourseResponsibility'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Exams]') AND [c].[name] = N'OwnerId');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [Exams] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [Exams] ALTER COLUMN [OwnerId] uniqueidentifier NOT NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205185739_AddInstructorActivationAndCourseResponsibility'
)
BEGIN
    CREATE TABLE [AccountActivationTokens] (
        [Id] uniqueidentifier NOT NULL,
        [UserId] uniqueidentifier NOT NULL,
        [TokenHash] char(64) NOT NULL,
        [CreatedAt] datetimeoffset NOT NULL,
        [ExpiresAt] datetimeoffset NOT NULL,
        [UsedAt] datetimeoffset NULL,
        CONSTRAINT [PK_AccountActivationTokens] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_AccountActivationTokens_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205185739_AddInstructorActivationAndCourseResponsibility'
)
BEGIN
    CREATE INDEX [IX_Subjects_ResponsibleInstructorId] ON [Subjects] ([ResponsibleInstructorId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205185739_AddInstructorActivationAndCourseResponsibility'
)
BEGIN
    CREATE INDEX [IX_Exams_OwnerId] ON [Exams] ([OwnerId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205185739_AddInstructorActivationAndCourseResponsibility'
)
BEGIN
    CREATE UNIQUE INDEX [IX_AccountActivationTokens_TokenHash] ON [AccountActivationTokens] ([TokenHash]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205185739_AddInstructorActivationAndCourseResponsibility'
)
BEGIN
    CREATE INDEX [IX_AccountActivationTokens_UserId_CreatedAt] ON [AccountActivationTokens] ([UserId], [CreatedAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205185739_AddInstructorActivationAndCourseResponsibility'
)
BEGIN
    ALTER TABLE [Exams] ADD CONSTRAINT [FK_Exams_AspNetUsers_OwnerId] FOREIGN KEY ([OwnerId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE NO ACTION;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205185739_AddInstructorActivationAndCourseResponsibility'
)
BEGIN
    ALTER TABLE [Subjects] ADD CONSTRAINT [FK_Subjects_AspNetUsers_ResponsibleInstructorId] FOREIGN KEY ([ResponsibleInstructorId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE SET NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205185739_AddInstructorActivationAndCourseResponsibility'
)
BEGIN
    EXEC(N'UPDATE s SET s.ResponsibleInstructorId = si.InstructorId
    FROM Subjects AS s
    JOIN SubjectInstructors AS si ON si.SubjectId = s.Id
    WHERE s.ResponsibleInstructorId IS NULL
      AND (SELECT COUNT(*) FROM SubjectInstructors AS x WHERE x.SubjectId = s.Id) = 1;');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205185739_AddInstructorActivationAndCourseResponsibility'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261205185739_AddInstructorActivationAndCourseResponsibility', N'10.0.13');
END;

COMMIT;
GO

