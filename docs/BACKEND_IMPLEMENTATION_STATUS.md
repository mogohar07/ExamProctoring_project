# Backend implementation status

Last updated: 2026-12-05 (baseline plan Phases 8 and 9; decisions D4 and D5). This file tracks the "complete backend implementation" plan against the official Backend
(`D:\Grad Project\Examora\Backend`). The React app (`Frondend/frontend`), the Flutter app (`Frondend/examora_app`) and the
backend copy under `Frondend/src` were used as read-only references; no frontend file was changed.

## Phase 1: audit (done)

Starting point: auth (register, login, refresh with rotation and reuse detection, logout, change password, me), admin
accounts (instructors, temporary passwords, deactivate/reactivate, list), exams (CRUD, publish/unpublish/cancel, draft with
questions), questions (MCQ single-answer, Essay), Word import (`/api/exams/import/docx`). 471 unit and 654 integration tests
passing.

Gaps found against the React app: no forgot/reset password, no admin student creation, no Finished status, single-answer MCQ
only, no code questions, no question reorder, the React Word import calls `/api/questions/import/preview` and
`/api/exams/{id}/questions/import` (only present in the `Frondend/src` copy), no subjects/groups/assignments, and nothing for
students taking exams, grading, results, code execution, AI or proctoring.

## Phase 2: accounts (done)

| Feature | Endpoints | Notes |
|---|---|---|
| Forgot / reset password | `POST /api/auth/forgot-password`, `POST /api/auth/reset-password` | Generic answer, hashed single-use tokens, 30 min, 3 emails/hour/account, email delivery (Disabled / Pickup / SMTP; since 2026-12-04 through the database outbox). Reset ends every session. See `EMAIL_CONFIGURATION.md`. |
| Admin creates students | `POST /api/admin/students` | Multipart, React contract. Identity numbers and photos encrypted; photos checked by content. See `IDENTITY_DOCUMENT_STORAGE.md`. |
| Account management | `PUT /api/admin/accounts/{id}`, `POST …/revoke-sessions`, `GET …/identity-documents[/{id}/image]`, `search` on the list | Email change and revoke end sessions. |
| Audit log | table `AuditLog` | Instructor/student creation, edit, temporary password (until 2026-12-04; now the reset email), deactivate/reactivate, revoke, password reset, identity-document reads; since 2026-12-04 also course, group and enrollment changes. No secrets or numbers in details. |
| Subjects and groups | `/api/admin/subjects…`, `/api/admin/groups…`, `/api/subjects`, `/api/groups…`, `/api/instructor/students` | Admin manages; instructors manage students of their groups. |

## Phase 3: exam authoring (done)

| Feature | Notes |
|---|---|
| Finished status | Computed: Published and `now ≥ startsAt + duration`. `?status=Finished` filter; `Published` now means not yet ended. No background job. |
| Exam settings | Subject, planned total, instructions, pass mark %, randomize questions/options, back navigation, assign subject students, creation method. `PUT /api/exams/{id}/settings`, optional `settings` on create. |
| Assignments | `GET/PUT /api/exams/{id}/assignments`: students and groups in the instructor's scope, plus "all students of the subject". |
| Multiple-answer MCQ | One MCQ type; ≥ 1 correct option, several = multiple answers (`allowsMultipleAnswers`). |
| Code questions | Type `Code`: languages (C, C++, Java, Python, JavaScript), default language, auto-completion flag, starter code, time limit, visible/hidden weighted tests (table `CodeTestCases`). |
| Reorder | `PUT /api/exams/{examId}/questions/order`. |
| React Word import | `POST /api/questions/import/preview` + `POST /api/exams/{examId}/questions/import`, ported from the `Frondend/src` copy (multi-answer, `[MCQ]`/`[Short]`, default 1 mark, Arabic). The existing `/api/exams/import/docx` is kept. |

Migration: `20261119192231_AddAccountsAcademicsAndExamAuthoring` (additive only). See `DATABASE_MIGRATIONS.md`.

## Phase 4: taking exams (done)

| Feature | Notes |
|---|---|
| Student exam list and details | `GET /api/student/exams?filter=all|upcoming|available|completed`, `GET /api/student/exams/{id}`. Published, assigned exams only; no questions in either. Any client. |
| Attempts | One attempt per student and exam: start/resume, read, autosave per answer (stale revisions ignored), progress, submit. Questions/options shuffled per attempt when the exam says so. |
| Server timer | Deadline = min(start + duration, exam end). `GET /api/attempts/{id}/time` returns `serverNow` and `remainingSeconds`; answers are refused after the deadline + 15 s grace (`Exams:SubmissionGraceSeconds`). |
| Auto-submit | A background job closes expired attempts every 30 s; reads close them too. |
| Back navigation | When off, questions before the furthest one reached are locked (server-checked). |
| Website only | Exam-taking endpoints require a session opened on the website and a request from it (`403 web_client_required`). Listing, details, results and notifications work on mobile. Header-based, see `PROCTORING_SETUP.md`. |

## Phase 5: grading and results (done)

| Feature | Notes |
|---|---|
| Automatic grading | On submit: MCQ all-or-nothing, unanswered = 0, essay waits for the instructor, code goes to the code-execution worker (or the instructor when none is configured). |
| Manual marking | `PUT /api/attempts/{id}/answers/{questionId}/marks` with feedback; overrides automatic scores; audited. |
| Review | `GET /api/exams/{id}/attempts`, `GET /api/attempts/{id}/review` (correct options, model answer, all tests). |
| Results release | `POST /api/exams/{id}/results/release` after the exam ends and every attempt is graded; audited; students notified. |
| Student results | `GET /api/me/results`, `GET /api/attempts/{id}/result` (any client, after release, no answer key). |
| Reports | `GET /api/exams/{id}/report`, `GET /api/exams/{id}/report/attempts.csv`. |

## Phase 6: code execution, AI, proctoring (done, with external dependencies)

| Feature | Notes |
|---|---|
| Code execution | Separate Judge0 service over HTTP, never on the API server. Students run visible tests (web, 20/min); instructors run all tests; a background worker grades submitted code by test weight. **Disabled by default; not yet run against a real Judge0 server.** See `CODE_EXECUTION_SETUP.md`. |
| AI starter code | `POST /api/questions/{id}/starter-code` via the official Anthropic SDK. Returns a skeleton; saves nothing. **Disabled by default (no key); not yet called with a real key.** See `AI_INTEGRATION_SETUP.md`. |
| Proctoring | Consent, browser events with weights and warnings, heartbeats, termination at the warning limit, incident review, integrity score. **No camera/microphone analysis in the backend.** See `PROCTORING_SETUP.md`. |

## Phase 7: notifications and dashboards (done)

| Feature | Notes |
|---|---|
| Notifications | `GET /api/notifications`, `GET …/unread-count`, `POST …/{id}/read`, `POST …/read-all`. Created on publish, cancel, results release, termination, and answers to mark (once per attempt). In-app only (no push or email); clients poll. |
| Dashboards | `GET /api/admin/dashboard`, `GET /api/instructor/dashboard`, `GET /api/student/dashboard`. Live counts from the database, each role's own scope. |

## Phase 8: verification (done)

- Tests: see "Tests" below for the latest numbers. New integration tests cover the student flow end to end (consent, start,
  autosave, back navigation, deadline, submit, auto-submit), marking, release, results without the answer key, reports and
  CSV, code runs with a stand-in runner, AI disabled, proctoring termination and review, heartbeats, notifications and
  dashboards.
- Security review of the new code: every new endpoint has a role policy (notifications: any active user, own rows only);
  instructors only reach their own exams/attempts/incidents (404 otherwise); students only their own attempts; correct
  options, model answers, hidden tests and expected outputs of hidden tests never appear in student responses (asserted
  by tests); identity data is not used by any new endpoint; no new log line contains a password, token, key, identity
  number or answer text; secrets (Judge0 token, AI key) come from user secrets or environment only, with start-up
  validation; CSV export neutralises formula cells; code and AI endpoints are rate limited; the API never executes
  submitted code.
- Known limits (documented, not fixable in the backend alone): browser-side proctoring can be bypassed by a modified page;
  the website-only rule relies on headers; Judge0 and the AI provider are unverified until configured.

## Sprint 1–3 completion (2026-12-02)

Scope: the official presentation's Sprints 1–3 only. Sprint 4–5 code is kept as it is and not extended.

| Phase | Feature | State |
|---|---|---|
| 1 | AI service contract (`AI_SERVICE_CONTRACT.md`) | Proposal for the AI team; Backend side built against it. |
| 2 | Exam access modes: SpecificStudents, SpecificGroups, AllActiveStudents | Done. Enforced in list, details, start, resume, answers and code runs. Publish needs a non-empty audience. Data migration for existing exams. The old global "unassigned exams open to all" setting is removed. |
| 3 | Excel student import | Done. Template, preview with row errors and duplicates, all-or-nothing import, optional subject/group, temporary passwords. ID photo added later by the admin (`POST /api/admin/accounts/{id}/identity-documents`). |
| 4 | Instant results for MCQ-only exams, missed exams, performance | Done. Exams with essay or code questions keep the instructor's release. `GET /api/me/performance`. **The instant MCQ result was removed on 2026-12-04 (baseline Phase 9, U-11): every result now waits for the instructor's release.** |
| 5 | Staging hardening | Done. Start-up checks outside Development, `web.config`, `appsettings.Staging.json`, `STAGING_DEPLOYMENT_MONSTERASP.md`. First deployed 2026-12-07 (`https://examora-api.runasp.net`, Free plan); `web.config` reduced to what MonsterASP accepts. |
| 6 | Face registration and pre-exam identity check (Sprint 2) | Backend done and tested **with a stand-in service**. Student registers once (`/api/me/face`), admin views/replaces/removes, exam setting `requireIdentityVerification`, check `POST /api/exams/{id}/identity-verification` before start. **Disabled by default; not verified against the AI team's real service** (needs the service, then `AI_SERVICE_CONTRACT.md` §6). Never passes when the service is off or fails. |
| 7 | AI self-assessment from lecture files (Sprint 3) | Backend done and tested **with stand-in providers**. Students upload PDF/.docx lectures (text kept, file not), generate practice exams in the background, take them with an immediate result and explanations, keep a history; practice figures in `/api/me/performance`. Separate from official exams, private to the student. Providers: AI team's service (`AI_SERVICE_CONTRACT.md` §5) or Anthropic, chosen only by configuration. **Disabled by default; not run against either real provider** (the AI team's service does not exist yet; an Anthropic run costs money and needs approval). |

Product decisions taken in Sprint 1–3 work (can be changed):

| Decision | Where |
|---|---|
| A student registers their face once; replacing it is an admin action (prevents swapping in another person's face). | `FaceRegistrationService` |
| A passed identity check is valid 10 minutes and is needed to start, not to resume an attempt already started. | `FaceVerification:VerificationValidMinutes`, `AttemptService.StartAsync` |
| At most 10 identity checks per student per exam per hour. | `FaceVerification:MaxChecksPerHour` |
| The live photo of a check is not stored; scores, thresholds and problem codes are. | `IdentityVerificationService` |
| An exam that requires the check cannot be set or published while face verification is disabled. | `ExamService` |
| Lecture files: PDF (text layer only, no OCR) or .docx, at most 10 MB and 300 PDF pages; the first 60,000 characters are used; under 300 characters is refused; the same file cannot be uploaded twice; 50 lectures per student. | `PracticeOptions`, `PracticeService` |
| At most 10 practice generations per student per 24 hours (failed and deleted ones count: each may have cost a provider call). | `PracticeGeneration:MaxGenerationsPerDay` |
| Generated questions that break the rules are dropped, never repaired; the practice exam keeps the valid ones and shows how many. | `PracticeQuestionRules` |
| A practice question scores one mark, all-or-nothing, like official MCQs; a practice exam can be taken again, every attempt is kept. | `PracticeService.SubmitAsync` |
| Practice averages are rounded to 2 decimals the same way as official ones (to even: 66.665 → 66.66). | `PerformanceService` |

## Baseline plan Phases 8 and 9 (2026-12-04)

Approved on 2026-12-04, under the decision log in `architecture-proposal.md` §0. Not deployed; the migration is not
applied to any real database.

| Phase | Feature | State |
|---|---|---|
| 8 | Database email outbox | Done. Table `EmailOutbox`; the email is saved in the same transaction as the change that needs it; a background worker sends it with a lock per email, retries with a doubling delay, marks it `Failed` after `MaxAttempts`, `Skipped` when its link has expired or email is disabled; encrypted bodies erased once finished; finished rows deleted after 30 days. Replaces the in-memory queue. **Tested with a fake sender only, not against a real SMTP server.** See `EMAIL_CONFIGURATION.md`. |
| 8 | Email templates | Done. Password reset (user request) and the administrator's reset email, text and HTML, HTML-encoded. |
| 8 | Q18 (U-10): administrator sends a reset email | Done. `POST /api/admin/accounts/{id}/password-reset` (`202`) replaces `POST /api/admin/accounts/{id}/temporary-password`, which is removed. Active students and instructors only; shares the hourly reset limit (`429 password_reset_limit`); audited (`account.send_password_reset`). No password, token or link in the response. |
| 8 | Course details and archiving | Done. Subjects gain academic year, semester, status (`Active`/`Archived`), last update and archive time. `POST /api/admin/subjects/{id}/archive` and `/restore`; list filter `status`. An archived course takes no new students, instructors, groups, exams or imports (`409 subject_archived`); its existing members, groups and exams are unchanged. |
| 8 | Audit of course, group and enrollment changes | Done. Course create, update, delete, archive, restore, member added and removed; group create, update, delete, member added and removed. Ids only, no personal data. |
| 8 | Migration `20261204220512_AddEmailOutboxAndCourseDetails` | Additive, one data step (`UpdatedAt = CreatedAt`). Idempotent script and a read-only impact report in `docs/migrations/`. Verified on disposable databases only. See `DATABASE_MIGRATIONS.md`. |
| 8 | Decision log in `architecture-proposal.md` | Done (§0). |
| 9 | Results only after release (U-11, Q19) | Done. A student sees a score, an exam result or "result available" only after the instructor releases the exam's results, MCQ-only exams included. Nothing is released automatically. Applies to the exam list and details, submit, `/api/me/results`, the dashboards and performance. No schema change. |

Kept as before on purpose (decisions or later phases):

- The delete behaviour of courses is unchanged; archiving is the new alternative.
- Archiving does not close or hide exams already linked to the course, and does not change who may take them.
- A course name stays unique across academic years and semesters.
- Student creation and the Excel import still return temporary passwords (Phase 11, K2). Instructor creation no longer
  does (Phase 10).
- The administrator's reset email does not end the account's sessions until the link is used (the temporary password
  did it at once); the revoke-sessions endpoint remains for urgent cases. **Confirmed as your decision D4 on
  5 December 2026.**
- Course names unique across terms (D1), archiving with upcoming or running exams (D2) and deleting a course with
  enrollments (D3) stay as described above until the Team Leader decides. (Q8 and Q17 were decided on 5 December and
  built in Phase 10, below.)

Decision D5 (5 December 2026): `Pickup` email mode is rejected outside the Development environment; Staging, Production
and any other environment accept only `Smtp` or `Disabled` (`EmailOptionsValidator`, unit tests in
`tests/ExamProctoring.UnitTests/Email/EmailOptionsValidatorTests.cs`, start-up test in `HostingTests`). See
`EMAIL_CONFIGURATION.md`.

## Baseline plan Phase 10 (2026-12-05)

Approved on 2026-12-05 together with the decisions on Q8 and Q17 (U-18, U-19) and the co-instructor rules (U-20) in
`architecture-proposal.md` §0. Not deployed; the migration is not applied to any real database; nothing committed.

| Item | Feature | State |
|---|---|---|
| A4, A8, K1 | Instructors created pending, with no password | Done. `POST /api/admin/instructors` creates the account in `PendingActivation` with no password and returns no password (`accountStatus`, `activationLinkExpiresAt`, `courseIds`). Existing Active instructors stay Active. |
| A5 | Activation link by email | Done. Table `AccountActivationTokens` (SHA-256 hash only, `AccountActivation:TokenHours` 72, single use); the email goes through the outbox in the same transaction. `POST /api/admin/instructors/{id}/activation-email` resends (`202`), cancels older links, `AccountActivation:MaxEmailsPerHour` 3 (`429 activation_email_limit`). Audited. |
| A6 | Activation | Done. `POST /api/auth/activate` (anonymous, rate limited): full password policy, single use, the account becomes Active with its email confirmed. Audited (`account.activate`). |
| A7 | Pending accounts can't sign in | Done. No password, so login fails; forgot password sends nothing; the Admin reset email is `409`; reactivating a never-activated account returns it to `PendingActivation`; deactivating cancels its links. List filter and Admin dashboard count `pendingActivation`. |
| A3 | Courses at creation | Done. Optional `courseIds` (≤ 50). Unknown `400`, archived `409 subject_archived`. |
| C2, K11, Q8, Q17 | Responsible instructor and co-instructors | Done. `Subjects.ResponsibleInstructorId`; `PUT /api/admin/subjects/{id}/responsible-instructor` moves responsibility and access (the former instructor is removed from the course); the responsible instructor can't be removed until a replacement is assigned (`409 responsible_instructor_required`); a course with one instructor gets it as responsible automatically; `keepFormerAsCoInstructor` keeps the former responsible instructor as a co-instructor. Exams have a current owner (`Exams.OwnerId`, U-21) besides their creator: a removed co-instructor's course exams move to the responsible instructor, a replaced (not kept) responsible instructor's to the new one, audited per exam; the creator is never rewritten. Every current course instructor manages the course's exams and results (`InstructorExamScope.ManagedBy`, used by exams, questions, assignments, grading, results, reports, proctoring, code runs and starter code, and the instructor dashboard); exams with no course stay with their owner; `Exams.InstructorId` is never rewritten; "grading needed" goes to every course instructor. |
| C5 | Per-course student list | Done. `GET /api/subjects/{id}/students` for the course's instructors. `isResponsible` in `GET /api/subjects`. |
| M3, M4, M12 | Migration `20261205185739_AddInstructorActivationAndCourseResponsibility` | Additive, two data steps (exam owner = creator; responsible = only instructor). Idempotent script and read-only impact report in `docs/migrations/`. Verified on disposable databases only. See `DATABASE_MIGRATIONS.md`. |

Phase 7 (practice exams) is untouched. No React or Flutter change was made (see "Frontend changes that need approval").

## Baseline plan Phase 11 (2026-12-06)

Approved on 2026-12-05 ("continue with what's next") with the TL-B rules and U-6 to U-9 in `architecture-proposal.md` §0.
Not deployed; the migration is not applied to any real database; nothing committed.

| Item | Feature | State |
|---|---|---|
| TL-B, B1, B2 | Per-course import | Done. `POST /api/admin/subjects/{id}/students/import/preview` and `/import` (multipart `file`, optional `groupId`). Columns Student Name, Academic ID, National ID (English or Arabic headers, any order; "University Account" accepted). At most 500 rows, 2 MB. A file with any invalid row imports nothing (`422 student_import_has_errors`). The older `/api/admin/students/import[/preview]` routes stay and now require the `subjectId` form field. |
| B3, Q13 | Identifiers | Done. Both kept as text: spaces and invisible characters removed, Arabic-Indic digits converted, Excel scientific notation (`2.98E+13`) and `.0` turned back into digits, leading zeros kept. Academic ID: `StudentAccounts:AcademicIdPattern` (default letters and digits, 3 to 30). National ID: `StudentAccounts:NationalIdFormat` `Egyptian` (default; 14 digits, century 2 or 3, a valid birth date) or `Any`. Duplicates inside the file are row errors. |
| U-6, Q1 | Generated email | Done. `{AcademicId}@{StudentAccounts:UniversityDomain}` in lower case; Academic IDs and National IDs are unique per `InstitutionCode` (default: the domain). |
| B4, P2, P3 | National ID storage | Done. Only `AspNetUsers.NationalIdHash` (HMAC-SHA256 with `StudentAccounts:NationalIdHashKey`, a secret of at least 32 bytes kept in User Secrets or the environment, never in `appsettings.json`). The number is never stored, returned, written to the audit log or logged; the uploaded sheet is never stored. |
| U-8, Q11 | Matching | Done. Academic ID first: same student, same name (case, spacing and Arabic letter variants ignored), no other National ID → enrolled (or already enrolled). Otherwise held for review: `not_a_student`, `name_mismatch`, `national_id_mismatch`, `national_id_on_another_account`. With no Academic ID match: a National ID on another account → review; the generated email on a self-registered student with no Academic ID, a confirmed email and the same name → linked (Academic ID and hash stored, password untouched); otherwise `email_in_use`, `email_not_confirmed` or `name_mismatch`. Review rows change nothing and do not block the import; accounts are never merged. A new student with the same name as an existing one without an Academic ID gets a warning. |
| B5, B6 | Existing students | Done. Enrolled without changing their password or other enrollments; already enrolled rows are left as they are, so importing the same sheet again changes nothing. |
| TL-B, B7, K2 | First password | Done. `StudentAccounts:InitialPassword`: `NationalId` (set explicitly in `appsettings.json`, TL-B): the National ID is hashed with Identity's password hasher in a dedicated path (later changes keep the full policy), the account is Active, `UsesInitialPassword` is true (in login, refresh, change-password and `/api/auth/me`), and the account email goes through the encrypted outbox. `ActivationLink` (the code default): `PendingActivation` with a single-use link, like instructors; resend with `POST /api/admin/students/{id}/activation-email`. Changing or resetting the password, or activating, clears `UsesInitialPassword`. |
| B8, B9 | Transaction and concurrency | Done. One transaction; the course row is locked first so two imports into the same course run one after the other, and the rows are decided again under the lock. A unique-index collision with another change returns `409 student_import_conflict` and imports nothing. |
| B10, B12 | Import history | Done. `StudentImportBatches` (course, group, Admin, time, file SHA-256, mode, counts) and `StudentImportRowResults` (row, Academic ID, name, outcome, account, reason; no National ID). `GET /api/admin/subjects/{id}/student-imports`, `GET /api/admin/student-imports/{batchId}`. The preview shows `sameFileImportedAt`. Enrollments record `ImportBatchId`. Audited: `subject.import_students`, `account.create_student` (`source=import`), `account.link_academic_id`. |
| B11 | Template | Done. `GET /api/admin/students/import/template`: Student Name, Academic ID, National ID, formatted as Text. |
| U-6, K2 | Admin student creation | Done. `POST /api/admin/students` (multipart): `fullName`, `academicId`, `nationalIdNumber` required; `nationalIdImage`, the college ID pair and `subjectId` (repeated for several courses) optional. Same account rules as the import. `409 duplicate_account` for a taken Academic ID, National ID or email. The response has no password (`academicId`, `accountStatus`, `initialPassword`, `subjectId`, `subjectIds`). |
| U-9, Q12 | Email confirmation | Done. Sign-up queues a confirmation link (`EmailConfirmationTokens`, SHA-256 only, `AccountActivation:TokenHours`, single use, newest link only). `POST /api/auth/confirm-email` (anonymous), `POST /api/auth/confirm-email/resend` (signed in; `409 email_already_confirmed`, `429 email_confirmation_limit` after `AccountActivation:MaxEmailsPerHour`). `/api/auth/me` returns `emailConfirmed`. An Admin email change makes the email unconfirmed and cancels older links. Public sign-up stays (U-1). |
| C3 | Enrollment status | Done (schema). `SubjectStudents.Status` (`Active`, `Withdrawn`; existing rows `Active`) and `ImportBatchId`. Removing a student still deletes the row; nothing sets `Withdrawn` yet. |
| — | Configuration | `StudentAccounts` section. Without `UniversityDomain` and `NationalIdHashKey` the import and Admin student creation answer `503 student_accounts_not_configured`; the rest of the API runs. Values that are set are validated at start-up. |
| M | Migration `20261206091823_AddAcademicIdentityAndImportHistory` | Additive only, no data step. Idempotent script and read-only impact report in `docs/migrations/`. Verified on the disposable test database only. See `DATABASE_MIGRATIONS.md`. |

Before using it on a development machine: set the secret key and the domain, for example
`dotnet user-secrets set "StudentAccounts:NationalIdHashKey" "<Base64 of 32 random bytes>"` and
`dotnet user-secrets set "StudentAccounts:UniversityDomain" "<university domain>"` in `src/ExamProctoring.Api`.

Open with the Team Leader: P9 (digits in the email) and P10 (change the password before the first exam), Q21. TL-B is
built as written: the National ID appears in the account email.

## Baseline plan Phase 12 (2026-12-06)

Approved on 2026-12-06 (Q14 recommendation accepted; "keep published exams, switch drafts" chosen for existing exams).
Not deployed; the migration is not applied to any real database.

| Item | Feature | State |
|---|---|---|
| TL-E, U-4 | Course-based distribution | Done. New access mode `CourseEnrollment`: every active student with an `Active` enrollment in the exam's course. New exams get it; publishing always sets it and needs a course (`409 exam_course_required`) with at least one active enrolled student (`409 exam_audience_required`). Nobody picks students: `PUT /api/exams/{id}/assignments` answers `409 exam_audience_by_course` except on exams published before Phase 12. `GET /api/exams/{id}/assignments` shows `accessMode` and the eligible count. |
| U-7 | Groups | Groups give no access to course exams. Group data, endpoints and the optional group at import are unchanged. |
| Q14 | Enrollment changes | Done. A student enrolled after publication (Admin enrollment, per-course import, Admin student creation with a course) gets the exam and one "new exam" notification (`CourseExamNotifier`; not repeated after removal and re-enrollment). A student removed from the course loses exams they have not started and keeps an exam they already started an attempt on (to finish it and see the result). A deactivated account has no access. |
| — | Course of a published exam | Fixed while the exam is published (`409 exam_not_editable` on `PUT /api/exams/{id}/settings` with another course); unpublishing makes it editable again. |
| — | Existing exams | Exams published before Phase 12 keep their `SpecificStudents`, `SpecificGroups` or `AllActiveStudents` audience until they end, and can still be changed as before. Unpublished and published again, they switch to `CourseEnrollment`. |
| TL-E | Student dashboard | Unchanged: the upcoming, available, completed and missed filters already existed; they now follow the course rule. |
| M | Migration `20261206141940_AddCourseExamDistribution` | Data only: Draft exams get `CourseEnrollment`. No schema change. Idempotent script and read-only impact report in `docs/migrations/`. Verified on the disposable test database only. `Down` loses the audience of exams published after Phase 12. See `DATABASE_MIGRATIONS.md`. |

Practice exams (Phase 7) are not affected.

## Phase 13: remaining master-prompt items (2026-12-06)

Requested on 2026-12-06 ("finish all of the Team Leader's changes so I can upload to MonsterASP"), checked against the
Team Leader's master prompt. Not deployed; the migration is not applied to any real database.

| Item | Feature | State |
|---|---|---|
| TL-D, Q16, U-24 | Instructor AI question generation | Done. `POST /api/exams/{id}/questions/generate` (multipart: a PDF/.docx lecture or pasted text; count, difficulty, language, options, multiple answers). Returns MCQs as a **preview that is never stored**; the instructor reviews and adds each one with `POST /api/exams/{id}/questions`. Same provider setting as practice exams (`PracticeGeneration:Provider`): `Disabled` → `503 ai_not_configured`; provider failure or no valid question → `502 ai_failed`; invalid generated questions are dropped, never repaired. Only exams the instructor manages, before they start. Rate limited (10/min). Source text and questions are never logged. Essay and code questions are not generated (the provider contract covers MCQs only). |
| Master prompt §10 | Student state "Terminated" | Done. `GET /api/student/exams?filter=terminated` (attempts ended at the proctoring warning limit; also in `completed`) and `terminatedExams` on the student dashboard. |
| TL-G, U-25 | Violation alert to instructors | Done. Notification `proctoring_alert` to every instructor who manages the exam, once per attempt terminated at the warning limit (with the number of warnings, never images or scores). Replaces U-13. |
| Master prompt §13 | Phone detection, anti-spoofing, confidence, evidence | Done (backend side). Event types `PhoneDetected` and `SpoofSuspected` (weight 5, configurable); events accept `confidence` (0–1) and `evidenceReference` (≤ 300) and show them to the exam's instructors in the incidents. The backend stores only what the AI detection service reports through the exam client: it never invents a detection, and it never stores images, video or audio. The models themselves belong to the AI team (pre-exam anti-spoofing already runs through `AI_SERVICE_CONTRACT.md` §4). |
| M | Migration `20261206150709_AddProctoringEvidence` | Additive only: two nullable columns on `ProctoringEvents`. Idempotent script and read-only impact report in `docs/migrations/`. Verified on the disposable test database only. See `DATABASE_MIGRATIONS.md`. |

Already in place before Phase 13 (checked against the master prompt, not changed): instructor activation (Phase 10),
course management and responsibility (Phases 8, 10), per-course Excel import with preview, template, history and
idempotency (Phase 11), course-based distribution (Phase 12), attempts with server timing, autosave, auto-submit and
termination (Phases 4, 6), MCQ auto-grading, manual grading, statistics and result release (Phases 5, 9), notifications
with read/unread, unread count and an email outbox with retries (Phases 7, 8), audit log, rate limiting, CORS and
Problem Details (Phases 1–8).

## FR-31: anti-collusion report (2026-12-11)

| Feature | State |
|---|---|
| Collusion report | Done. `GET /api/exams/{id}/collusion` for the instructors who manage the exam, after a published exam has ended (`409 exam_not_ended` before). For each Essay and Code question, every pair of answers is compared with the Jaccard similarity of their 3-word sequences, after normalizing case, punctuation and Arabic letters (diacritics, tatweel, alef/yeh/teh marbuta forms). Pairs at or above `Collusion:ThresholdPercent` (80) are listed, most similar first; answers under `Collusion:MinWords` (15) are skipped. Calculated on request like the integrity report: **no table and no migration**. Advisory only; never shown to students. See `PROCTORING_SETUP.md`. |

## The Examora AI service (2026-12-28)

The AI team rebuilt its service as FastAPI (<https://github.com/AhmedAshraf7007/examora>, commit `952c5f7`). The backend
only calls it. **Off by default** (`AiProctoring:Enabled`). On staging since 2026-12-28 (migration applied by the owner),
with the AI service on the owner's computer. Everything about it: `EXAMORA_AI_INTEGRATION.md`.

| Item | Status |
|---|---|
| Live identity check before an exam | Done. `POST`/`GET /api/exams/{id}/pre-exam`. The browser sends the camera to the AI service directly; the backend creates the session and reads the result itself. |
| Monitoring during an exam | Done. `POST /api/attempts/{id}/monitoring`; submit, time up and termination stop it. |
| Warnings | Done. Signed webhook `POST /api/ai/events`; one warning per AI violation, counted towards the exam's own `warningLimit`. |
| Evidence | Done. Screenshot and video copied to the private, encrypted store; `GET /api/incidents/{id}/evidence/{kind}` for the exam's instructors, audited. |
| Missed webhooks, restarts | Done. Active sessions are read about once a minute; a forgotten one is `Lost` and the instructor is alerted. |
| Number of attempts before the exam | Done (2026-12-28). An Admin sets it: `GET`/`PUT /api/admin/settings` (1 to 10, default 3). Enforced by the backend, because the AI service's own 3 cannot be changed. |
| Reset of a blocked student | Done. `POST /api/exams/{id}/students/{studentId}/pre-exam/reset`, audited. |
| Migration `20261228022226_AddAiProctoringSessions` | Additive only. Idempotent script and read-only impact report in `docs/migrations/`. |
| Migration `20261228225322_AddSystemSettings` | Additive only. Idempotent script and read-only impact report in `docs/migrations/`. Verified on disposable databases only; not applied to a real database yet. |

**Not tested:** a real person in front of a real camera, several students or AI instances at the same time, HTTPS/WSS. The full list is in `EXAMORA_AI_INTEGRATION.md` §9.

Known problem, older than this work and not changed here: deleting an unpublished exam after a student accepted the
proctoring consent fails with 500, because `FK_ProctoringConsents_Exams_ExamId` does not cascade.

## Migrations

`20261119192231_AddAccountsAcademicsAndExamAuthoring`, `20261119200034_AddExamAttempts`,
`20261119201411_AddCodeGradingAndProctoring`, `20261119202446_AddNotifications`, `20261202123631_AddExamAccessMode`
(additive, with a reviewed data step), `20261202131415_AddFaceVerification` (additive), `20261202133815_AddPracticeAssessments` (additive),
`20261204220512_AddEmailOutboxAndCourseDetails` (additive, one data step; not applied to a real database yet),
`20261205185739_AddInstructorActivationAndCourseResponsibility` (additive, one data step; not applied to a real database
yet), `20261206091823_AddAcademicIdentityAndImportHistory` (additive only; not applied to a real database yet),
`20261206141940_AddCourseExamDistribution` (data only; not applied to a real database yet),
`20261206150709_AddProctoringEvidence` (additive only; not applied to a real database yet),
`20261228022226_AddAiProctoringSessions` (additive only; applied to staging on 2026-12-28),
`20261228225322_AddSystemSettings` (additive only; not applied to a real database yet). See
`DATABASE_MIGRATIONS.md`.

## Product decisions taken (can be changed)

| Decision | Default | Where |
|---|---|---|
| A multiple-answer MCQ is scored all-or-nothing. | | `GradingService.Score` |
| Duplicate identity-document numbers across students are not detected (numbers are encrypted). | | |
| Results are released manually by the instructor, only after the exam ends and every attempt is graded. Since 2026-12-04 this applies to MCQ-only exams too (U-11). | | `InstructorGradingService.ReleaseAsync`, `StudentResultService` |
| A proctoring warning limit ends the attempt (answers so far are submitted). | on | `Proctoring:TerminateAtWarningLimit` |
| Consent is required before starting an exam. | on | `Proctoring:RequireConsent` |
| A missed heartbeat is scored but is not a warning. | | `Proctoring:NotWarnings` |

## Enabling the React feature flags

Only after the migration is applied and the API is running with these changes (React `.env`, then restart `npm run dev`):

```
VITE_FINISHED_STATUS=true        # after checking GET /api/exams?status=Finished returns 200
VITE_ADMIN_CREATE_STUDENT=true   # after checking POST /api/admin/students creates a student (Admin token)
```

No production configuration was changed.

## Frontend changes that need approval (not made)

- *Sprint 1–3:* publishing now needs an access mode: the instructor screen must send `PUT /api/exams/{id}/assignments` with
  `accessMode` before `POST /api/exams/{id}/publish` (otherwise `409 exam_audience_required`). The student "completed"
  filter no longer contains missed exams (new `missed` filter).
- *Sprint 2:* face registration screen (`POST /api/me/face`), the exam setting `requireIdentityVerification`, and the
  camera step before start (`POST /api/exams/{id}/identity-verification`, then start). Admin account page: face status,
  photo, replace, remove.
- *Phases 8 and 9 (2026-12-04):* the admin account page must call `POST /api/admin/accounts/{id}/password-reset` (answer
  `202`, "email sent") instead of the removed temporary-password action, and show `409 account_not_active` and
  `429 password_reset_limit`. Course pages can show and edit academic year, semester and status, filter by status and
  archive or restore. Student screens must not expect an MCQ score right after submitting: `resultAvailable` stays false
  until the instructor releases the results.
- *Phase 10 (2026-12-05):* an Admin screen that creates instructors must stop reading `temporaryPassword` and show
  "activation email sent" (`accountStatus`, `activationLinkExpiresAt`), may send `courseIds`, and needs a "resend
  activation email" action (`POST /api/admin/instructors/{id}/activation-email`) and the `PendingActivation` status in
  lists and the dashboard. A public `/activate-account?token=…` page must call `POST /api/auth/activate`. Course pages can
  show and change the responsible instructor; the instructor course page can list its students
  (`GET /api/subjects/{id}/students`).
- *Phase 11 (2026-12-06):* the Admin course page needs the per-course import (template download, upload, preview with
  row errors, the matching outcome and review reasons, confirm) and the import history; the create-student form must send
  `academicId` and `nationalIdNumber` (photos optional, no email) and stop reading `temporaryPassword`; a "resend
  activation email" action for students when the server uses `ActivationLink`. Students: a banner recommending a password
  change while `usesInitialPassword` is true, a public `/confirm-email?token=…` page calling `POST /api/auth/confirm-email`,
  and a "resend confirmation email" action while `emailConfirmed` is false. The login response has a new
  `usesInitialPassword` field before `user`.
- *Phase 12 (2026-12-06):* the instructor exam screen must stop offering "specific students / specific groups / all
  active students" for new exams: the exam needs a course (settings `subjectId`) and goes to the course's enrolled
  students. Show `409 exam_course_required`, `409 exam_audience_required` ("no active student enrolled") and
  `409 exam_audience_by_course` on publish and assignments, and the eligible count from
  `GET /api/exams/{id}/assignments`. Keep showing the old audience for exams published before Phase 12. The course of a
  published exam is read-only (`409 exam_not_editable`).
- *Phase 13 (2026-12-06):* instructor exam editor: a "Generate with AI" panel (file or text, count, difficulty,
  language) that calls `POST /api/exams/{id}/questions/generate`, shows the preview for review and edit, and adds the
  chosen questions with `POST /api/exams/{id}/questions`; handle `503 ai_not_configured` and `502 ai_failed`. Student
  exam lists: a "Terminated" tab (`filter=terminated`) and `terminatedExams` on the dashboard. Instructor inbox: the
  `proctoring_alert` type links to the attempt's incidents; incidents show `confidence` and `evidenceReference`. Exam
  page / mobile app: send `PhoneDetected` and `SpoofSuspected` with `confidence` and `evidenceReference` when the AI
  service reports them.
- *FR-31 (2026-12-11):* instructor exam report page (web and mobile): a "Similar answers" section that calls
  `GET /api/exams/{id}/collusion` after the exam ends, lists each question's flagged pairs (both students and the
  similarity percentage) and links to each attempt's review; show `409 exam_not_ended` as "available after the exam ends".
- *Sprint 3:* practice pages for students (web and mobile): lecture upload and list, "generate practice exam" with
  options, a waiting state that polls `GET /api/practice/exams/{id}`, the practice exam, the result with explanations, the
  history, and the `practice` part of the performance page. All under `/api/practice` (see `API_DOCUMENTATION.md`).

- React has no student exam-taking screens yet. The endpoints under "Taking exams" in `API_DOCUMENTATION.md` are what they
  need; the session must be opened by logging in from the website (the browser's Origin header does this).
- Flutter `missing_endpoints.dart` lists the student endpoints now provided (`/api/student/exams`, `/api/student/exams/{id}`,
  consent, results). Flutter must not offer exam-taking: those endpoints answer `403 web_client_required` from the app.
- React has no `/reset-password` page; the email link points to `{PasswordReset:FrontendBaseUrl}/reset-password?token=…`.
  `ForgotPasswordPage.tsx` is static and should call `POST /api/auth/forgot-password`.
- React `Question.marks` is typed `number`, but the API returns `null` for a Draft question without marks.
- React keeps code-question fields and subjects locally; they can now be saved through the API.

## Tests

Run: `dotnet test ExamProctoring.slnx` with `EXAMPROCTORING_TEST_CONNECTION` pointing to a disposable database (the
integration tests drop and recreate it).

Latest run (2026-12-28, after the attempts setting): 819 unit tests and 943 integration tests, all passing, twice
(2026-12-28, after the Examora AI service: 814 and 928; 2026-12-11, after FR-31: 784 and 898; before FR-31, after the staging fixes: 773 and 896; after Phase 13: 773 and
894; after Phase 12: 773
and 890; after Phase 11: 773 and 885; 2026-12-05,
after Phase 10: 733 and 874; after baseline Phases 8 and 9 and decision D5: 729 and 841; 2026-12-04, after Phases 8 and 9: 715 and 840; 2026-12-02, after Sprint 1–3 phase 7: 699 and 816; after phase 6:
676 and 779; 2026-11-19: 676 and 719; Phase 1 baseline: 471 and 654).
