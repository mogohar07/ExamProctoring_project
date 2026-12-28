# Database migrations

The API never applies migrations by itself. Apply them explicitly, after a backup.

## Migrations

| Migration | Contents |
|---|---|
| `20261020150807_InitialBaseline` | Empty baseline. |
| `20261020165251_AddIdentityAndRefreshTokens` | Identity tables, refresh tokens. |
| `20261021222411_AddExams` | Exams, Questions, QuestionOptions. |
| `20261025025918_MakeQuestionMarksNullable` | `Questions.Marks` nullable (Draft only). |
| `20261119192231_AddAccountsAcademicsAndExamAuthoring` | **New.** See below. |
| `20261119200034_AddExamAttempts` | **New.** Attempts and answers. |
| `20261119201411_AddCodeGradingAndProctoring` | **New.** Code grading columns, proctoring. |
| `20261119202446_AddNotifications` | **New.** In-app notifications. |
| `20261202123631_AddExamAccessMode` | **Sprint 1–3.** Exam access mode, with a reviewed data step. See below. |
| `20261202131415_AddFaceVerification` | **Sprint 2.** Face registration and pre-exam identity checks. Additive only. |
| `20261202133815_AddPracticeAssessments` | **Sprint 3.** AI self-assessment: lecture texts, practice exams, practice attempts. Additive only. |
| `20261204220512_AddEmailOutboxAndCourseDetails` | **Phase 8.** Email outbox table; course details and archiving on `Subjects`. Additive, with one data step. See below. **Not applied to any real database yet.** |
| `20261205185739_AddInstructorActivationAndCourseResponsibility` | **Phase 10.** Instructor activation links, responsible instructor, exam owner. Additive, with data steps. See below. **Not applied to any real database yet.** |
| `20261206091823_AddAcademicIdentityAndImportHistory` | **Phase 11.** Academic identity on accounts, import history, email confirmation, enrollment status. Additive only. See below. **Not applied to any real database yet.** |
| `20261206141940_AddCourseExamDistribution` | **Phase 12.** Exams go to every student actively enrolled in their course. Data only (Draft exams get `AccessMode = CourseEnrollment`), no schema change. See below. **Not applied to any real database yet.** |
| `20261206150709_AddProctoringEvidence` | **Phase 13.** AI detections keep the service's confidence and evidence reference: two nullable columns on `ProctoringEvents`. Additive only. See below. **Not applied to any real database yet.** |
| `20261228022226_AddAiProctoringSessions` | The Examora AI service: tables `AiSessions`, `AiWebhookDeliveries`, `AiEvidenceFiles` and four nullable columns on `ProctoringEvents`. Additive only. See below. Applied to staging on 2026-12-28. |
| `20261228225322_AddSystemSettings` | The settings an Admin changes from the dashboard: table `SystemSettings`; column `AiSessions.AttemptsBeforeReset`. Additive only. See below. **Not applied to any real database yet.** |

### AddAccountsAcademicsAndExamAuthoring (additive only)

Reviewed: the `Up` method only adds; nothing existing is altered, renamed or dropped, and no row is deleted.

- New columns on `Exams` (all nullable or with a default for existing rows): `SubjectId`, `PlannedTotalMarks`, `Instructions`,
  `PassMarkPercent`, `RandomizeQuestions` (0), `RandomizeOptions` (0), `AllowBackNavigation` (1), `AssignSubjectStudents` (0),
  `CreationMethod`; FK `Exams.SubjectId → Subjects` (no cascade) and its index.
- New columns on `Questions`: `CodeLanguages`, `DefaultLanguage`, `AutoCompletionEnabled` (1), `StarterCode`, `CodeTimeLimitSeconds`.
- New tables: `PasswordResetTokens`, `IdentityDocuments`, `AuditLog`, `Subjects`, `SubjectInstructors`, `SubjectStudents`,
  `Groups`, `GroupInstructors`, `GroupStudents`, `ExamStudentAssignments`, `ExamGroupAssignments`, `CodeTestCases`.

Existing exams keep working: their new boolean columns get the previous behaviour (back navigation allowed, no
randomization) and the new nullable columns stay empty.

### AddExamAttempts (additive only)

- New nullable column `RefreshTokens.ClientKind` (varchar(20)): `web` for sessions opened on the website. Existing sessions
  stay null (treated as not-web; users log in again on the website to take an exam).
- New tables `ExamAttempts` (unique per exam and student; FKs to `Exams` and `AspNetUsers` without cascade) and
  `AttemptAnswers` (deleted with their attempt; FK to `Questions` without cascade).

### AddCodeGradingAndProctoring (additive only)

- New columns on `ExamAttempts` (the table from the previous migration): `LastHeartbeatAt` (nullable), `WarningCount`
  (default 0). On `AttemptAnswers`: `CodeGradingStatus`, `CodeTestsPassed`, `CodeTestsTotal` (nullable).
- New tables `ProctoringEvents` (deleted with their attempt) and `ProctoringConsents` (FKs without cascade).

### AddNotifications (additive only)

- New table `Notifications` (deleted with its user) and two indexes.

None of the four new migrations alters, renames or drops an existing column or table, or deletes rows. Each `Down` removes
only what its `Up` added.

### AddExamAccessMode (additive, with a data step)

- New nullable column `Exams.AccessMode` (varchar(30)): `SpecificStudents`, `SpecificGroups`, `AllActiveStudents`, or null
  (not chosen).
- Data step, so every existing exam keeps the audience it had (nothing is deleted):
  1. An exam that targeted groups **and** students or its subject: the group members are copied into
     `ExamStudentAssignments` (a snapshot at migration time).
  2. An exam with `AssignSubjectStudents = 1`: the subject's students are copied into `ExamStudentAssignments`.
  3. Mode: direct students (after 1–2) or the subject flag → `SpecificStudents`; otherwise groups → `SpecificGroups`;
     otherwise a **Published** exam with nobody targeted (it was open to every student under the old default setting) →
     `AllActiveStudents`; otherwise (Draft or Cancelled with nobody targeted) → null, and the instructor chooses.
  4. `AssignSubjectStudents` is set to 0 (it no longer gives access).
- Group assignments are always kept. `Down` drops the column only; the copied direct assignments stay.
- Each data statement runs through `EXEC(N'...')`, so the migration also works inside an idempotent script (one batch).
- Verified on disposable databases (2026-12-02), both with `dotnet ef database update` and with the idempotent script
  (fresh database, the same script run twice, and an upgrade from `AddNotifications` with data), with nine exam shapes (direct, groups, nothing published, nothing draft,
  direct + group, subject, draft subject + group, cancelled, subject with overlapping direct student): each got the mode
  and students listed above, with no duplicate rows.
- **Check before applying to a real database:** if the API there ran with `Exams:UnassignedExamsOpenToAllStudents=false`,
  published exams with nobody assigned were *not* open to all; step 3 would open them. In that case run this first and
  decide per exam: `SELECT Id, Title FROM Exams e WHERE Status='Published' AND AssignSubjectStudents=0 AND NOT EXISTS
  (SELECT 1 FROM ExamStudentAssignments a WHERE a.ExamId=e.Id) AND NOT EXISTS (SELECT 1 FROM ExamGroupAssignments g WHERE
  g.ExamId=e.Id)`.

### AddFaceVerification (additive only)

- `Exams.RequireIdentityVerification` bit NOT NULL, default 0 (existing exams do not require the check).
- New table `FaceRegistrations`: one reference face per student (unique `UserId`, unique `StorageKey`), with the photo's
  content type and size, who registered it and the AI service's quality/liveness scores. The photo itself is an encrypted
  file in the identity-document folder (`IdentityDocuments:RootPath`), never in the database. Deleting an account removes
  the row (cascade); the registering admin is kept (restrict).
- New table `IdentityVerifications`: every completed pre-exam check (exam, student, time, verified, problem codes, face
  count, match distance and threshold, liveness score and threshold, model, expiry of a passed check). The live photo is
  not stored. Deleting a (Draft) exam removes its checks; students are kept (restrict).
- No data step. Verified 2026-12-02 on a disposable database with the idempotent script (run twice; 10 migrations).

### AddPracticeAssessments (additive only)

Three new tables; nothing existing is changed.

- `LectureSources`: a student's uploaded lecture as **extracted text only** (`nvarchar(max)`, at most 60,000 characters),
  with title, display file name, type (`pdf`/`docx`), size, SHA-256 of the file (duplicate detection), text length and a
  truncated flag. The file itself is never stored. Deleting an account removes the rows (cascade).
- `PracticeExams`: one generation request and its result: status (`Pending`, `Generating`, `Ready`, `Failed`), requested
  and kept question counts, difficulty, language, options, provider and model, the questions as JSON (with the correct
  options and explanations, never sent before an attempt), failure code, times, and `DeletedAt` (a deleted practice exam
  keeps its row without questions, so the daily generation limit still counts it). Deleting a lecture sets
  `LectureSourceId` to NULL (the practice exam stays). Owner: restrict.
- `PracticeAttempts`: each submission with its score (`CorrectCount`, `QuestionCount`, `Percent`) and the selected options
  as JSON. Removed with their practice exam (cascade). Owner: restrict.
- Indexes for the student's history, the daily limit and the generation queue.
- No data step. Verified 2026-12-02 on a disposable database with the idempotent script (run twice; 11 migrations, the last
  `20261202133815_AddPracticeAssessments`; foreign keys as described).

### AddEmailOutboxAndCourseDetails (additive, with one data step)

**Not applied to the development or any real database.** Before applying it, run the read-only impact report (below) and
review its output.

Exact schema changes (`Up`):

| Object | Change |
|---|---|
| `Subjects.AcademicYear` | New, `nvarchar(20) NULL`. |
| `Subjects.Semester` | New, `nvarchar(30) NULL`. |
| `Subjects.Status` | New, `varchar(20) NOT NULL DEFAULT 'Active'` (`Active` or `Archived`). |
| `Subjects.UpdatedAt` | New, `datetimeoffset NOT NULL` (added with a placeholder default, then filled by the data step). |
| `Subjects.ArchivedAt` | New, `datetimeoffset NULL`. |
| `IX_Subjects_Status` | New index on `Subjects(Status)`. |
| `EmailOutbox` | New table: `Id uniqueidentifier` (PK `PK_EmailOutbox`), `Kind varchar(50)`, `ToAddress nvarchar(256)`, `Subject nvarchar(200)`, `ProtectedBody nvarchar(max) NULL`, `Status varchar(20)`, `Attempts int`, `CreatedAt`, `NextAttemptAt`, `LockedUntil NULL`, `ExpiresAt NULL`, `CompletedAt NULL` (all `datetimeoffset`), `LastError varchar(200) NULL`. No foreign keys. |
| `IX_EmailOutbox_Status_NextAttemptAt` | New index on `EmailOutbox(Status, NextAttemptAt)` (the worker's queue). |
| `IX_EmailOutbox_CompletedAt` | New index on `EmailOutbox(CompletedAt)` (retention purge). |

- Data step: `UPDATE [Subjects] SET [UpdatedAt] = [CreatedAt]` (through `EXEC(N'...')`, so it also works in the idempotent
  script). Every existing course becomes `Active` through the column default, with empty academic year and semester.
- Nothing is deleted or dropped. Members, groups, exams, attempts, results, tokens and users are not changed.
- `ProtectedBody` holds the email body encrypted with ASP.NET Core Data Protection (purpose `Examora.EmailOutbox.v1`); it
  is erased when the email is sent, skipped or failed, and finished rows are deleted after `Email:Outbox:RetentionDays`.
  Losing the key ring (`IdentityDocuments:KeysPath`) makes pending bodies unreadable: those emails are marked `Failed`.
- `Down` drops `EmailOutbox`, `IX_Subjects_Status` and the five new `Subjects` columns. Courses are kept; their academic
  year, semester, status and archive time are lost.
- The Phase 9 change (results shown only after release) needs **no** schema change. Its effect on existing data is in
  section 6 of the impact report.

Files:

- Idempotent SQL script (from `AddPracticeAssessments` to this migration):
  `docs/migrations/20261204_AddEmailOutboxAndCourseDetails.sql`.
- Read-only impact report: `docs/migrations/20261204_AddEmailOutboxAndCourseDetails_impact_report.sql`. Every statement is
  a `SELECT`, inside a transaction that is rolled back; it returns counts and ids only (no names, emails or answers). It
  reports: the migration state, whether the new objects already exist, the courses that become `Active`, the unchanged
  member, group and exam counts, unused reset tokens, accounts with an outstanding temporary password, and the Phase 9
  exams and attempts whose results become hidden until the instructor releases them (with the exam ids per instructor).

```powershell
# Read-only: changes nothing.
sqlcmd -S localhost -E -d <YourDatabase> -I -i docs\migrations\20261204_AddEmailOutboxAndCourseDetails_impact_report.sql
```

Use `-I` (quoted identifiers on) with `sqlcmd` for both the report and the script: some existing tables have filtered
indexes, and without `-I` SQL Server refuses statements that touch them.

Verified 2026-12-04 on disposable databases only:

- A database at `AddPracticeAssessments` with two courses: the impact report showed "not applied", no new object present,
  2 courses to become Active, all other counts 0.
- The idempotent script, run twice on it: no errors; both courses `Active`, `UpdatedAt = CreatedAt`; columns and indexes as
  listed above.
- `dotnet ef database update 20261202133815_AddPracticeAssessments` (Down): the table, index and columns removed, both
  courses kept. Then `dotnet ef database update` (Up again): applied, courses `Active` with `UpdatedAt = CreatedAt`.
- The full integration suite runs against this migration on its own disposable database.

### AddInstructorActivationAndCourseResponsibility (additive, with one data step)

Migration `20261205185739_AddInstructorActivationAndCourseResponsibility` (Phase 10; regenerated on 5 December evening to add `Exams.OwnerId`, replacing the earlier unapplied `20261205182200` version). **Not applied to the development or
any real database.** Before applying it, run the read-only impact report (below) and review its output.

Exact schema changes (`Up`):

| Object | Change |
|---|---|
| `Subjects.ResponsibleInstructorId` | New, `uniqueidentifier NULL`. |
| `IX_Subjects_ResponsibleInstructorId` | New index on `Subjects(ResponsibleInstructorId)`. |
| `FK_Subjects_AspNetUsers_ResponsibleInstructorId` | New foreign key to `AspNetUsers(Id)`, `ON DELETE SET NULL`. |
| `Exams.OwnerId` | New, `uniqueidentifier NOT NULL`. Added as nullable, filled by a data step with `InstructorId` (the creator, which is not changed), then made `NOT NULL`. No default constraint is left. |
| `IX_Exams_OwnerId` | New index on `Exams(OwnerId)`. |
| `FK_Exams_AspNetUsers_OwnerId` | New foreign key to `AspNetUsers(Id)`, `ON DELETE NO ACTION` (like the creator: an account that owns exams cannot be deleted). Added after the data step. |
| `AccountActivationTokens` | New table: `Id uniqueidentifier` (PK `PK_AccountActivationTokens`), `UserId uniqueidentifier` (FK `FK_AccountActivationTokens_AspNetUsers_UserId` to `AspNetUsers(Id)`, `ON DELETE CASCADE`), `TokenHash char(64)` (SHA-256 hex; the token itself is never stored), `CreatedAt`, `ExpiresAt`, `UsedAt NULL` (all `datetimeoffset`). |
| `IX_AccountActivationTokens_TokenHash` | New **unique** index. |
| `IX_AccountActivationTokens_UserId_CreatedAt` | New index (hourly resend limit). |
| `AspNetUsers.AccountStatus` | **No schema change.** The existing text column gains the value `PendingActivation`. |

- Data step 1 (through `EXEC(N'...')`): `UPDATE [Exams] SET [OwnerId] = [InstructorId]`. Every exam is owned by its creator.
- Data step 2 (through `EXEC(N'...')`, so it also works in the idempotent script): a course with **exactly one** row in
  `SubjectInstructors` gets that instructor as `ResponsibleInstructorId`. A course with no instructor or with several is
  left empty; the report lists the ones with several so the Admin can choose
  (`PUT /api/admin/subjects/{id}/responsible-instructor`).
- Nothing is deleted. `SubjectInstructors`, enrollments, exams (`Exams.InstructorId` keeps the creator), attempts,
  results, audit entries and practice exams are not changed. Existing Active instructors stay Active.
- **Access change with no schema change (U-18 to U-20):** from Phase 10, a course exam is managed by every current
  instructor of its course, not only by its creator. Existing co-instructors (extra `SubjectInstructors` rows) therefore
  gain access to the course's existing exams, and a creator who is no longer an instructor of the exam's course loses it.
  Section 5 of the impact report counts both, with ids.
- Foreign keys on delete: `Subjects.ResponsibleInstructorId` **SET NULL** (deleting such an account would leave the
  course without a responsible instructor instead of failing; accounts are never deleted through the API, only
  deactivated); `Exams.OwnerId` **NO ACTION**; `AccountActivationTokens.UserId` **CASCADE** (links go with the account).
- `Down` first sets every `PendingActivation` account to `Deactivated` (the previous version knows only Active and
  Deactivated), then drops the foreign keys, the table, the indexes and the two columns. Responsible-instructor choices and
  unused activation links are lost; courses and their instructor rows are kept.

Files:

- Idempotent SQL script (from `AddEmailOutboxAndCourseDetails` to this migration):
  `docs/migrations/20261205_AddInstructorActivationAndCourseResponsibility.sql`.
- Read-only impact report: `docs/migrations/20261205_AddInstructorActivationAndCourseResponsibility_impact_report.sql`.
  Only `SELECT`s inside a transaction that is rolled back; counts and ids only. Sections: migration state; whether the
  new objects exist; courses by number of instructors (responsible set automatically, left empty, several to choose);
  ids of courses with several instructors; exam access impact (exams with no course, course exams co-instructors will
  see, course exams whose creator loses access, course exams with no instructor), with ids; instructors by status (with
  an outstanding temporary password, never signed in); counts left unchanged, Phase 7 practice exams included.

```powershell
# Read-only: changes nothing.
sqlcmd -S localhost -E -d <YourDatabase> -I -i docs\migrations\20261205_AddInstructorActivationAndCourseResponsibility_impact_report.sql
```

Verified 2026-12-05 (final version) on the disposable `ExamProctoring_Tests` database only (local Docker SQL Server; the
test suite drops and recreates it): dropped, migrated to `AddEmailOutboxAndCourseDetails`, seeded with courses with
one, two and no instructors and three exams; the impact report showed "not applied", all three objects absent, 1 / 1 / 1
courses, 3 exams getting owner = creator, 1 course exam co-instructors will see; the idempotent script ran twice with no
errors (one history row); result: the one-instructor course got its instructor as responsible, the other two empty,
every exam owner = creator, `Exams.OwnerId` NOT NULL with no default constraint, foreign keys SET NULL
(ResponsibleInstructorId), NO ACTION (OwnerId) and CASCADE (activation links), all 3 instructor rows kept. `Down` (with one `PendingActivation` account): both columns and
the table removed, the pending account became `Deactivated`, rows kept. `Up` again: the same result. A test
(`MigrationBackfill_SetsTheOnlyInstructor_AndLeavesCoursesWithNoneOrSeveralEmpty`) runs the same backfill statement on
courses with zero, one and several instructors, twice.

Earlier check of the first version (without `OwnerId`), on a scratch disposable database `ExamProctoring_P10Check`
(dropped afterwards; from now on only `ExamProctoring_Tests` is used):

- At `AddEmailOutboxAndCourseDetails`, with three courses (one with one instructor, one with two, one with none): the
  report showed "not applied", both objects absent, 1 course to get its only instructor, 1 left empty, 1 with several
  (its id listed).
- `dotnet ef database update` (Up): course with one instructor → that instructor responsible; the other two empty.
- `dotnet ef database update 20261204220512_AddEmailOutboxAndCourseDetails` (Down) with a `PendingActivation` account:
  column and table removed, the pending account became `Deactivated`, the Active one unchanged. Up again: same result as
  the first time.
- The idempotent script, run twice in a row on the database at the Phase 8 migration: no errors, the same data result,
  one history row. (The first version of the script failed because the data step referenced the new column in the same
  batch; the data step now runs in its own `EXEC`.)
- The full integration suite runs against this migration on its own disposable database (`ExamProctoring_Tests`).

### AddAcademicIdentityAndImportHistory (additive only)

Migration `20261206091823_AddAcademicIdentityAndImportHistory` (Phase 11: per-course student import, TL-B, U-6 to U-9).
**Not applied to the development or any real database.** Before applying it, run the read-only impact report (below)
and review its output. It must be applied after `AddInstructorActivationAndCourseResponsibility`.

Exact schema changes (`Up`):

| Object | Change |
|---|---|
| `AspNetUsers.AcademicId` | New, `nvarchar(50) NULL`. |
| `AspNetUsers.InstitutionCode` | New, `nvarchar(50) NULL`. |
| `AspNetUsers.NationalIdHash` | New, `char(64) NULL` (HMAC-SHA256 hex of the National ID; the number itself is never stored). |
| `AspNetUsers.UsesInitialPassword` | New, `bit NOT NULL DEFAULT 0`. Existing rows get 0. |
| `IX_AspNetUsers_InstitutionCode_AcademicId` | New **unique** index, filtered `WHERE [InstitutionCode] IS NOT NULL AND [AcademicId] IS NOT NULL`. |
| `IX_AspNetUsers_InstitutionCode_NationalIdHash` | New **unique** index, filtered `WHERE [InstitutionCode] IS NOT NULL AND [NationalIdHash] IS NOT NULL`. |
| `SubjectStudents.Status` | New, `nvarchar(20) NOT NULL DEFAULT N'Active'` (`Active`, `Withdrawn`). Existing rows get `Active`. |
| `SubjectStudents.ImportBatchId` | New, `uniqueidentifier NULL`, no foreign key (import history can be pruned independently). Index `IX_SubjectStudents_ImportBatchId`. |
| `StudentImportBatches` | New table: `Id` (PK), `SubjectId` (FK to `Subjects`, `ON DELETE CASCADE`), `GroupId NULL` (no FK), `CreatedById` (FK to `AspNetUsers`, `ON DELETE NO ACTION`), `CreatedAt datetimeoffset`, `FileSha256 char(64)`, `InitialPassword varchar(30)`, `TotalRows`, `CreatedCount`, `EnrolledCount`, `LinkedCount`, `AlreadyEnrolledCount`, `ReviewCount` (all `int`). Indexes on `CreatedById`, `(SubjectId, CreatedAt)`, `(SubjectId, FileSha256)`. |
| `StudentImportRowResults` | New table: `Id` (PK), `BatchId` (FK to `StudentImportBatches`, `ON DELETE CASCADE`), `RowNumber int`, `AcademicId nvarchar(50)`, `FullName nvarchar(150)`, `Outcome varchar(30)`, `StudentId uniqueidentifier NULL` (no FK), `Reason nvarchar(300) NULL`. **Unique** index `(BatchId, RowNumber)`, index on `StudentId`. No National ID column. |
| `EmailConfirmationTokens` | New table: `Id` (PK), `UserId` (FK to `AspNetUsers`, `ON DELETE CASCADE`), `TokenHash char(64)` (SHA-256 only), `CreatedAt`, `ExpiresAt`, `UsedAt NULL`. **Unique** index on `TokenHash`, index `(UserId, CreatedAt)`. |

- No data step. Nothing is deleted or rewritten: no password, email, status, role, enrollment, exam, attempt, result,
  audit entry or practice exam (Phase 7) changes. Both new unique indexes cover only rows where the columns are set, and
  every existing row has them `NULL`, so creating them cannot fail on existing data.
- Behaviour that follows (no schema impact): existing students have no Academic ID, so an import finds them only by the
  generated university email, and links them only when that email is confirmed and the name matches (U-8, U-9);
  self-registered students have `EmailConfirmed = 0` until they confirm.
- `Down` drops the three tables, the two indexes and the six columns. Academic IDs, National ID hashes, import history,
  confirmation links and `UsesInitialPassword` are lost; accounts created by imports stay (with their university emails
  and passwords), and enrollments stay.

Files:

- Idempotent SQL script (from `AddInstructorActivationAndCourseResponsibility` to this migration):
  `docs/migrations/20261206_AddAcademicIdentityAndImportHistory.sql`.
- Read-only impact report: `docs/migrations/20261206_AddAcademicIdentityAndImportHistory_impact_report.sql`. Only
  `SELECT`s inside a transaction that is rolled back; counts only. Set `@UniversityDomain` at the top to count students
  already on the university domain. Sections: migration state; whether the new objects exist; accounts by role (all get
  an empty academic identity; temporary passwords; unconfirmed emails); enrollments becoming `Active`; self-registered
  students and how the new matching treats them; counts left unchanged, Phase 7 practice exams included.

```powershell
# Read-only: changes nothing.
sqlcmd -S localhost -E -d <YourDatabase> -I -i docs\migrations\20261206_AddAcademicIdentityAndImportHistory_impact_report.sql
```

Verified 2026-12-06 on the disposable `ExamProctoring_Tests` database only (local Docker SQL Server; the test suite drops
and recreates it), filled with the data the integration suite leaves (804 accounts, 23 enrollments in 10 courses, 289
exams, 21 practice exams): `dotnet ef database update` back to `AddInstructorActivationAndCourseResponsibility` (`Down`)
ran without errors; the impact report showed "not applied", every object absent, the counts per role, 23 enrollments
becoming `Active`, and the student counts; the idempotent script ran twice in a row with no errors (one history row);
afterwards all 23 enrollments were `Active` with no batch, all 804 accounts had `UsesInitialPassword = 0` and no
academic identity, both unique indexes had their filters, and `dotnet ef migrations has-pending-model-changes` reported
no difference between the model and the migrations. The full integration suite (885 tests) runs against this migration.

### AddCourseExamDistribution (data only)

Migration `20261206141940_AddCourseExamDistribution` (Phase 12: course-based exam distribution, TL-E, U-4, U-7, Q14).

Exact changes:

- **Schema:** none. `Exams.AccessMode` is already a `varchar(30)` string; the new value `CourseEnrollment` fits it, and
  `dotnet ef migrations add` produced an empty migration with an unchanged model snapshot.
- **Data (`Up`):** `UPDATE [Exams] SET [AccessMode] = N'CourseEnrollment' WHERE [Status] = N'Draft' AND ([AccessMode] IS NULL
  OR [AccessMode] <> N'CourseEnrollment')`. Published, Cancelled and ended exams keep the audience chosen before Phase 12
  until they end (decision of 6 December 2026: no student gains or loses an exam that is already published). No row is
  deleted: `ExamStudentAssignments`, `ExamGroupAssignments`, groups, enrollments, attempts, notifications and Phase 7
  practice exams are not touched.
- **`Down`:** every exam with `CourseEnrollment` goes back to `NULL` (no audience), because the pre-Phase 12 code does not
  know that value. The modes the drafts had before `Up` are not restored, and an exam **published** with
  `CourseEnrollment` after Phase 12 loses its audience on a downgrade (its students stop seeing it until an instructor
  chooses a mode again). Do not roll back on a database where exams were published after Phase 12.

What the code does with it (not stored by the migration): publishing needs a course with at least one active enrolled
student and always sets `CourseEnrollment`; `PUT /api/exams/{id}/assignments` only works on exams published before
Phase 12; a student enrolled after publication gets the exam and one "new exam" notification; a student removed from the
course keeps only an exam they already started.

Files:

- Idempotent SQL script (from `AddAcademicIdentityAndImportHistory` to this migration):
  `docs/migrations/20261206_AddCourseExamDistribution.sql`.
- Read-only impact report: `docs/migrations/20261206_AddCourseExamDistribution_impact_report.sql`. Only `SELECT`s inside
  a transaction that is rolled back; counts only. Sections: migration state; exams by status and access mode, now and
  after; drafts that have no course or whose course has no active student (they cannot be published until that is
  fixed); published exams that keep their pre-Phase 12 audience; counts left unchanged, Phase 7 practice exams included.

```powershell
# Read-only: changes nothing.
sqlcmd -S localhost -E -d <YourDatabase> -I -i docs\migrations\20261206_AddCourseExamDistribution_impact_report.sql
```

Verified 2026-12-06 on the disposable `ExamProctoring_Tests` database only (local Docker SQL Server), filled with the data
the integration suite leaves: `dotnet ef database update` back to `AddAcademicIdentityAndImportHistory` (`Down`) ran
without errors; the impact report showed "not applied", 188 drafts going to `CourseEnrollment` (159 of them with no course,
8 whose course has no active student), 30 published exams keeping a pre-Phase 12 mode, and the unchanged counts (29
direct and 4 group assignments, 81 enrollments, 19 attempts, 21 practice exams, 32 notifications); the idempotent script
ran twice in a row with no errors (188 rows the first time, none the second, one history row); the report afterwards
showed every draft on `CourseEnrollment`, the other rows and every count unchanged; `dotnet ef migrations
has-pending-model-changes` reported no difference. The `Down` run also confirmed the documented downgrade loss: the 31
exams published with `CourseEnrollment` by the test suite went back to no audience. The full integration suite (890
tests) runs against this migration.

### AddProctoringEvidence (additive only)

Migration `20261206150709_AddProctoringEvidence` (Phase 13: AI detections such as `PhoneDetected` and `SpoofSuspected`
keep what the AI detection service reported).

Exact changes:

- **Schema:** `ProctoringEvents.Confidence` `decimal(4,3) NULL` (the service's confidence, 0 to 1) and
  `ProctoringEvents.EvidenceReference` `nvarchar(300) NULL` (an opaque reference to the evidence the AI service or the
  client keeps; the API stores no image, video or audio). No index, no constraint, no default.
- **Data:** none. Existing events keep `NULL` in both columns. The new event types are stored as text in the existing
  `EventType` column (`varchar(40)`), so they need no schema change.
- **`Down`:** drops both columns (the confidence and evidence references recorded after Phase 13 are lost; the events
  themselves stay).

Files:

- Idempotent SQL script (from `AddCourseExamDistribution` to this migration):
  `docs/migrations/20261206_AddProctoringEvidence.sql`.
- Read-only impact report: `docs/migrations/20261206_AddProctoringEvidence_impact_report.sql` (counts only, inside a
  transaction that is rolled back).

```powershell
# Read-only: changes nothing.
sqlcmd -S localhost -E -d <YourDatabase> -I -i docs\migrations\20261206_AddProctoringEvidence_impact_report.sql
```

Verified 2026-12-06 on the disposable `ExamProctoring_Tests` database only (local Docker SQL Server): `dotnet ef
database update` back to `AddCourseExamDistribution` (`Down`) ran without errors; the impact report showed "not applied",
both columns "will be added" and the row counts; the idempotent script ran twice in a row with no errors (the second run
changed nothing, one history row); the report afterwards showed "already applied", both columns present and the same
counts, with no event holding a value in the new columns; `dotnet ef migrations has-pending-model-changes` reported no
difference. The full integration suite (894 tests) runs against this migration.

### AddAiProctoringSessions (additive only)

Migration `20261228022226_AddAiProctoringSessions` (the Examora AI service, `EXAMORA_AI_INTEGRATION.md`).

- New tables `AiSessions` (unique session id; deleted with its exam, as identity checks are; FKs to the student, the
  attempt and the instructor who reset it without cascade), `AiWebhookDeliveries` (one row per delivery id) and `AiEvidenceFiles` (deleted with their event).
- New nullable columns on `ProctoringEvents`: `AiSessionId`, `AiViolationId`, `AiEventType`, `AiWarningNumber`, a unique
  index on (`AiSessionId`, `AiViolationId`) for rows that have both, and a foreign key to `AiSessions`.
- No data step. Existing events keep NULL. `Down` removes only what `Up` added.
- Idempotent script: `docs/migrations/20261228_AddAiProctoringSessions.sql`. Read-only impact report:
  `docs/migrations/20261228_AddAiProctoringSessions_impact_report.sql`.

Verified 2026-12-28 on a disposable database only (local Docker SQL Server): the report showed "not applied"; the script
ran twice in a row with no errors (one history row); the report then showed everything present; `Down` ran without errors;
`has-pending-model-changes` reported no difference.

### AddSystemSettings (additive only)

Migration `20261228225322_AddSystemSettings` (the settings an Admin changes from the dashboard; first the number of face
verification attempts, `EXAMORA_AI_INTEGRATION.md` §6).

- New table `SystemSettings` (`Key`, `Value`, `UpdatedAt`, `UpdatedById`; FK to the Admin without cascade). It starts
  empty: a setting that was never changed has its default (3 attempts).
- New column `AiSessions.AttemptsBeforeReset` (`int NOT NULL DEFAULT 0`).
- No data step. The version of the site before this change works with the changed database, so apply it **before**
  publishing. `Down` removes only what `Up` added.
- Idempotent script: `docs/migrations/20261228_AddSystemSettings.sql`. Read-only impact report:
  `docs/migrations/20261228_AddSystemSettings_impact_report.sql`.

Verified 2026-12-28 on a disposable database only (local Docker SQL Server): the report showed "not applied"; the script
ran twice in a row with no errors (one history row); an existing row and a row inserted without the new column got 0; the
report then showed everything present; `Down` and `Up` ran without errors; `has-pending-model-changes` reported no
difference.

## Applying (Windows, development database)

```powershell
cd "D:\Grad Project\Examora\Backend"
# 1. Back up first (SQL Server Management Studio → Tasks → Back Up, or):
sqlcmd -S localhost -E -Q "BACKUP DATABASE [ExamProctoring] TO DISK = N'C:\Backups\ExamProctoring_before_2026-11-19.bak' WITH INIT"
# 2. See what will run (optional): writes the SQL without touching the database
dotnet ef migrations script 20261025025918_MakeQuestionMarksNullable 20261119202446_AddNotifications `
  --project src/ExamProctoring.Infrastructure --startup-project src/ExamProctoring.Api --idempotent -o migration-2026-11-19.sql
# 3. Apply
dotnet ef database update --project src/ExamProctoring.Infrastructure --startup-project src/ExamProctoring.Api
```

The database name above is an example; use the one in your `ConnectionStrings:Default` user secret.

## Tests

Integration tests use their own database (`ExamProctoring_Tests`, or `EXAMPROCTORING_TEST_CONNECTION`), which they drop and
recreate on every run. They never touch the development database.

## Rules

- Never drop or recreate the development or production database to apply a change.
- Never delete or edit an applied migration; add a new one.
- Review the generated `Up` method before applying; anything that drops or alters existing data needs an explicit decision.
