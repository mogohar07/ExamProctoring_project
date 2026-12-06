BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    ALTER TABLE [SubjectStudents] ADD [ImportBatchId] uniqueidentifier NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    ALTER TABLE [SubjectStudents] ADD [Status] nvarchar(20) NOT NULL DEFAULT N'Active';
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    ALTER TABLE [AspNetUsers] ADD [AcademicId] nvarchar(50) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    ALTER TABLE [AspNetUsers] ADD [InstitutionCode] nvarchar(50) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    ALTER TABLE [AspNetUsers] ADD [NationalIdHash] char(64) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    ALTER TABLE [AspNetUsers] ADD [UsesInitialPassword] bit NOT NULL DEFAULT CAST(0 AS bit);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    CREATE TABLE [EmailConfirmationTokens] (
        [Id] uniqueidentifier NOT NULL,
        [UserId] uniqueidentifier NOT NULL,
        [TokenHash] char(64) NOT NULL,
        [CreatedAt] datetimeoffset NOT NULL,
        [ExpiresAt] datetimeoffset NOT NULL,
        [UsedAt] datetimeoffset NULL,
        CONSTRAINT [PK_EmailConfirmationTokens] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_EmailConfirmationTokens_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    CREATE TABLE [StudentImportBatches] (
        [Id] uniqueidentifier NOT NULL,
        [SubjectId] uniqueidentifier NOT NULL,
        [GroupId] uniqueidentifier NULL,
        [CreatedById] uniqueidentifier NOT NULL,
        [CreatedAt] datetimeoffset NOT NULL,
        [FileSha256] char(64) NOT NULL,
        [InitialPassword] varchar(30) NOT NULL,
        [TotalRows] int NOT NULL,
        [CreatedCount] int NOT NULL,
        [EnrolledCount] int NOT NULL,
        [LinkedCount] int NOT NULL,
        [AlreadyEnrolledCount] int NOT NULL,
        [ReviewCount] int NOT NULL,
        CONSTRAINT [PK_StudentImportBatches] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_StudentImportBatches_AspNetUsers_CreatedById] FOREIGN KEY ([CreatedById]) REFERENCES [AspNetUsers] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_StudentImportBatches_Subjects_SubjectId] FOREIGN KEY ([SubjectId]) REFERENCES [Subjects] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    CREATE TABLE [StudentImportRowResults] (
        [Id] uniqueidentifier NOT NULL,
        [BatchId] uniqueidentifier NOT NULL,
        [RowNumber] int NOT NULL,
        [AcademicId] nvarchar(50) NOT NULL,
        [FullName] nvarchar(150) NOT NULL,
        [Outcome] varchar(30) NOT NULL,
        [StudentId] uniqueidentifier NULL,
        [Reason] nvarchar(300) NULL,
        CONSTRAINT [PK_StudentImportRowResults] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_StudentImportRowResults_StudentImportBatches_BatchId] FOREIGN KEY ([BatchId]) REFERENCES [StudentImportBatches] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    CREATE INDEX [IX_SubjectStudents_ImportBatchId] ON [SubjectStudents] ([ImportBatchId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_AspNetUsers_InstitutionCode_AcademicId] ON [AspNetUsers] ([InstitutionCode], [AcademicId]) WHERE [InstitutionCode] IS NOT NULL AND [AcademicId] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_AspNetUsers_InstitutionCode_NationalIdHash] ON [AspNetUsers] ([InstitutionCode], [NationalIdHash]) WHERE [InstitutionCode] IS NOT NULL AND [NationalIdHash] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    CREATE UNIQUE INDEX [IX_EmailConfirmationTokens_TokenHash] ON [EmailConfirmationTokens] ([TokenHash]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    CREATE INDEX [IX_EmailConfirmationTokens_UserId_CreatedAt] ON [EmailConfirmationTokens] ([UserId], [CreatedAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    CREATE INDEX [IX_StudentImportBatches_CreatedById] ON [StudentImportBatches] ([CreatedById]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    CREATE INDEX [IX_StudentImportBatches_SubjectId_CreatedAt] ON [StudentImportBatches] ([SubjectId], [CreatedAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    CREATE INDEX [IX_StudentImportBatches_SubjectId_FileSha256] ON [StudentImportBatches] ([SubjectId], [FileSha256]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    CREATE UNIQUE INDEX [IX_StudentImportRowResults_BatchId_RowNumber] ON [StudentImportRowResults] ([BatchId], [RowNumber]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    CREATE INDEX [IX_StudentImportRowResults_StudentId] ON [StudentImportRowResults] ([StudentId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261206091823_AddAcademicIdentityAndImportHistory'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261206091823_AddAcademicIdentityAndImportHistory', N'10.0.13');
END;

COMMIT;
GO

