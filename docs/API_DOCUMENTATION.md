# Examora API

Base path `/api`. JSON uses camelCase. Errors are RFC 9457 ProblemDetails (`application/problem+json`) with a stable `code`
and, for field errors, `errors: { field: [messages] }`. Every endpoint needs a bearer access token unless it says
**anonymous**. Roles: Admin, Instructor, Student. Another instructor's exam is answered like an unknown one (404).

The OpenAPI document is served at `/openapi/v1.json` (Swagger UI at `/swagger`) in Development, and on staging when
`Swagger:Enabled` is `true` (never in Production). Swagger UI's "Authorize" button takes the `accessToken` from `/auth/login`.

This file lists every endpoint. Endpoints marked *new* were added on 2026-11-19, *Sprint 1–3* on 2026-12-02 and *Phase 8* or
*Phase 9* on 2026-12-04; existing endpoints keep their contracts, except where *additive* is noted (new response fields,
never removed or renamed ones) and these **behaviour changes**: exam access modes (2026-12-02, see "Exams"); the Admin
temporary-password endpoint is **removed** and replaced by a reset email (*Phase 8*, U-10); results of MCQ-only exams are
no longer shown at once, only after the instructor's release (*Phase 9*, U-11).

## Auth

| Method | Path | Who | Notes |
|---|---|---|---|
| POST | `/auth/register` | anonymous | Student sign-up. *Phase 11 (U-9)*: also emails a confirmation link (`{PasswordReset:FrontendBaseUrl}/confirm-email?token=…`); the student can sign in at once, with `emailConfirmed: false`. |
| POST | `/auth/login` | anonymous | `{ email, password }` → tokens. *Phase 11*: the response has `usesInitialPassword` (after `mustChangePassword`, before `user`; also in refresh and change-password): true while a student still signs in with the initial password (the National ID, TL-B). Recommend a password change; nothing is blocked. |
| POST | `/auth/refresh` | anonymous | Rotates the refresh token. |
| POST | `/auth/logout` | signed in | |
| POST | `/auth/change-password` | signed in | |
| GET | `/auth/me` | signed in | `{ id, fullName, email, role, mustChangePassword, usesInitialPassword, emailConfirmed }` (*Phase 11* added the last two). |
| POST | `/auth/confirm-email` | anonymous, *Phase 11* | U-9. `{ token }` → 204; the account's email is confirmed (an import may then link the account to its Academic ID). Single use; the newest link only; valid `AccountActivation:TokenHours`. `400 email_confirmation_token_invalid`, `400 email_confirmation_token_expired`, `400 validation_failed`. Does not sign in. Same per-IP rate limit as reset-password. |
| POST | `/auth/confirm-email/resend` | signed in, *Phase 11* | Emails a new confirmation link; older links stop working. 204. `409 email_already_confirmed`; `429 email_confirmation_limit` after `AccountActivation:MaxEmailsPerHour` (3) links in the last hour, the sign-up email included. |
| POST | `/auth/forgot-password` | anonymous, *new* | `{ email }` → `200 { message }`, always the same message. 400 only for a malformed email. 5/min per IP. |
| POST | `/auth/activate` | anonymous, *Phase 10* | Instructor activation (TL-A). `{ token, newPassword, confirmPassword }` → 204; the account becomes Active and its email confirmed, then the instructor logs in normally. The token comes from the emailed link `{PasswordReset:FrontendBaseUrl}/activate-account?token=…`, works once and for `AccountActivation:TokenHours` (72). `400 activation_token_invalid` (unknown, used, replaced by a newer link, or the account is no longer pending), `400 activation_token_expired`, `400 validation_failed` (`newPassword` policy, `confirmPassword` mismatch). Same per-IP rate limit as reset-password. A pending account that tries to log in gets `401 invalid_credentials` (it has no password); `403 account_pending_activation` is returned where the account state is checked after the password. |
| POST | `/auth/reset-password` | anonymous, *new* | `{ token, newPassword, confirmPassword }` → 204. `400 reset_token_invalid` (unknown/used), `400 reset_token_expired`, `400 validation_failed` (`newPassword` policy, `confirmPassword` mismatch). Ends every session. |

## Admin: accounts

| Method | Path | Notes |
|---|---|---|
| GET | `/admin/accounts?role=&status=&search=&page=&pageSize=` | `search` (*new*): part of the name or email, or an exact account id. |
| GET | `/admin/accounts/{id}` | |
| POST | `/admin/instructors` | *Changed in Phase 10 (TL-A)*. `{ fullName, email, courseIds? }` (`courseIds`: up to 50 course ids; unknown → `400` on `courseIds`, archived → `409 subject_archived`). → `201 { id, fullName, email, role, accountStatus: "PendingActivation", activationLinkExpiresAt, courseIds }`. **No password is created or returned.** The account has no password until the instructor opens the emailed activation link (sent through the outbox, in the same transaction). The instructor is added to the given courses and becomes their responsible instructor where the course had none. Audited (`account.create_instructor`, `account.send_activation_email`). |
| POST | `/admin/instructors/{id}/activation-email` | *Phase 10*. Emails a new activation link to an instructor in `PendingActivation`; earlier links stop working. → `202 { message, linkExpiresAt }` (no token or link in the response). Not an instructor or unknown → `404 account_not_found`; Active or Deactivated → `409 account_not_pending`; more than `AccountActivation:MaxEmailsPerHour` (3) links in the last hour, the creation email included → `429 activation_email_limit`. Audited. |
| POST | `/admin/subjects/with-students` (+ `/preview`) | *Dec 2026*. A new course **and** its students in one step. `multipart/form-data`: `name` (required), `code`, `description`, `academicYear`, `semester`, `file` (the student template, .xlsx ≤ 2 MB, ≤ 500 rows). Same row checks and matching as the per-course import (existing students are enrolled, new ones get an account, already-enrolled rows change nothing). **All or nothing**: the course is saved only when every row is valid. `/preview` writes nothing and returns the import preview. `201 { subject, import }`. `400` on the course fields or `file`, `409 duplicate_subject`, `422 student_import_has_errors`, `409 student_import_conflict`, `503 student_accounts_not_configured`. Audited (`subject.create`, `subject.import_students`). |
| POST | `/admin/students` | *Changed in Phase 11 (U-6, K2)*. `multipart/form-data`: `fullName`, `academicId`, `nationalIdNumber` (required); `nationalIdImage` (optional), `collegeIdImage` (optional; *Dec 2026*: may come alone, the card is then recorded under the Academic ID), `collegeStudentId` (optional, needs `collegeIdImage`), `subjectId` (optional: also enroll in this active course; *Dec 2026*: send the field once for each course, at most 50, for several courses: all of them or none). No `email`: it is `{academicId}@{StudentAccounts:UniversityDomain}`. Photos JPG/PNG/WebP ≤ 5 MB, checked by content. → `201 { id, fullName, email, role: "Student", academicId, accountStatus, initialPassword, subjectId, subjectIds }` (`subjectId` is the first of `subjectIds`, or null). **No password is returned.** `initialPassword` says how the student gets the first one: `national_id` (Active; the account email tells them to sign in with their National ID, TL-B) or `activation_link` (`PendingActivation`; a single-use link was emailed). `400` keys: `fullName`, `academicId`, `nationalIdNumber`, `nationalIdImage`, `collegeStudentId`, `collegeIdImage`, `subjectId`. `404 subject_not_found`, `409 subject_archived`. `409 duplicate_account` when the Academic ID, the National ID or the email is taken (the message never repeats the number). `413` photo over 5 MB. `503 student_accounts_not_configured`. Audited (`initial_password`, no number). |
| POST | `/admin/students/{id}/activation-email` | *Phase 11*. Like the instructor route, for students created while `StudentAccounts:InitialPassword` is `ActivationLink`. Not a student → `404 account_not_found`; `409 account_not_pending`; `429 activation_email_limit`. |
| PUT | `/admin/accounts/{id}` | *new*. `{ fullName, email }` → account summary. Email change ends the account's sessions and (*Phase 11*) makes the email unconfirmed, cancelling older confirmation links. `409 duplicate_account`. |
| POST | `/admin/accounts/{id}/revoke-sessions` | *new*. 204. |
| GET | `/admin/settings` | *2026-12-28*. `{ faceVerificationMaxAttempts, faceVerificationMaxAttemptsMinimum, faceVerificationMaxAttemptsMaximum, faceVerificationMaxAttemptsDefault, updatedAt, updatedByName }`. The last two are null until the first change. |
| PUT | `/admin/settings` | *2026-12-28*. `{ faceVerificationMaxAttempts }`, 1 to 10 (`400` otherwise) → the same as `GET`. How many attempts a student has at the live camera check of an exam. Applies at once; audited. |
| POST | `/admin/accounts/{id}/password-reset` | *Phase 8* (U-10), **replaces** `POST /admin/accounts/{id}/temporary-password`, which is removed (404). Emails the account owner a single-use reset link (the same link as forgot password, valid `PasswordReset:TokenMinutes`, through the email outbox). → `202 { message, linkExpiresAt }`; **no password or link is ever returned**. The account, its password and its sessions are unchanged until the owner uses the link (`POST /auth/reset-password` then ends every session and clears a lockout); sending the email does not revoke sessions (decision D4, 5 December). Student or Instructor only; Admin, own or unknown account → `404 account_not_found`; not Active → `409 account_not_active`; more than `PasswordReset:MaxRequestsPerHour` links in the last hour (counted together with forgot password) → `429 password_reset_limit`. Audited (`account.send_password_reset`). |
| POST | `/admin/accounts/{id}/deactivate` / `reactivate` | Now also audited. *Phase 10*: deactivating a pending instructor cancels its activation links; reactivating an account that never set a password returns it to `PendingActivation` (send a new activation email), never to Active. The account list filter `status` also accepts `PendingActivation`; the password reset email to a pending account → `409 account_not_active`. |
| GET | `/admin/accounts/{id}/identity-documents` | *new*. `[{ id, kind: NationalId|CollegeId, number, contentType, sizeBytes, uploadedAt }]`, no-store, audited. |
| GET | `/admin/accounts/{id}/identity-documents/{documentId}/image` | *new*. Image bytes, no-store, audited. `404 document_not_found`. |
| POST | `/admin/accounts/{id}/identity-documents` | *Sprint 1–3*. Students only. `multipart/form-data`: `kind` (`NationalId` or `CollegeId`), `number`, `image` (JPG/PNG/WebP ≤ 5 MB, checked by content). `201` identity document (as in the list). A document of the same kind is **replaced**. `400` keys `kind`, `number`, `image`; `404 account_not_found` (also for instructors); `413` photo over 5 MB. Audited. |
| GET | `/admin/accounts/{id}/face` | *Sprint 2*. Students only. `{ registered, registeredAt, serviceEnabled, registeredBySelf, qualityScore, livenessScore, model }` (scores as reported by the AI service at registration). `404 account_not_found`. |
| POST | `/admin/accounts/{id}/face` | *Sprint 2*. `multipart/form-data`: `photo` (JPG/PNG ≤ 2 MB, checked by content). Registers or **replaces** the student's reference face after the AI service accepts it (exactly one live face of usable quality). `201` same shape. `422 face_not_accepted` with `errors.photo` = problem codes (`no_face`, `multiple_faces`, `face_too_small`, `low_quality`, `spoof_suspected`); `503 ai_not_configured` (face verification disabled); `503 ai_service_unavailable`; `413` over 2 MB. Audited. |
| DELETE | `/admin/accounts/{id}/face` | *Sprint 2*. `204`; the student can register again. `404 face_not_found`. Audited. |
| GET | `/admin/accounts/{id}/face/image` | *Sprint 2*. The decrypted reference photo (to compare with the identity document), no-store, audited. `404 face_not_found`. |
| GET | `/admin/students/import/template` | *Changed in Phase 11*. The Excel template (`.xlsx`): sheet "Students" with header `Student Name`, `Academic ID`, `National ID` (columns formatted as Text, so leading zeros and 14-digit numbers survive); sheet "Instructions". |
| POST | `/admin/subjects/{id}/students/import/preview` | *Phase 11 (TL-B)*. Per-course import, preview. `multipart/form-data`: `file` (.xlsx ≤ 2 MB, ≤ 500 student rows), optional `groupId`. **Writes nothing.** `200 { totalRows, validRows, invalidRows, canImport, enrollment: { subjectId, subjectName, groupId, groupName }, summary: { created, enrolled, linked, alreadyEnrolled, review }, initialPassword, sameFileImportedAt, rows: [{ rowNumber, fullName, academicId, email, status: "valid"\|"invalid", action, reason, studentId, errors: [], warnings: [] }] }`. Headers (any order, case and spaces ignored; Arabic headers accepted): `Student Name`/`Full name`/`Name`, `Academic ID`/`University Account`/`Student ID`, `National ID`. Row checks: name rules, Academic ID (`StudentAccounts:AcademicIdPattern`), National ID (`StudentAccounts:NationalIdFormat`, default Egyptian 14 digits with a valid birth date), duplicates inside the file. `action`: `created`, `enrolled`, `linked`, `already_enrolled`, `review` (with `reason`: `not_a_student`, `name_mismatch`, `national_id_mismatch`, `national_id_on_another_account`, `email_in_use`, `email_not_confirmed`) or `invalid`. `canImport` is true when every row is valid; review rows do not block. **The National ID is never returned.** `sameFileImportedAt`: when the same file (SHA-256) was last imported into this course. |
| POST | `/admin/subjects/{id}/students/import` | *Phase 11*. Same form. **All or nothing**: any invalid row → `422 student_import_has_errors` with `errors: { "row 5": [...] }` and nothing is written. Otherwise `201 { batchId, totalRows, enrollment, summary, initialPassword, rows }` (rows as in the preview, `studentId` set for created ones). New accounts: Student, email `{academicId}@{domain}`, Academic ID, National ID hash, first password by `StudentAccounts:InitialPassword` (see `POST /admin/students`), account email through the outbox. Existing students are enrolled with no other change; already enrolled rows and review rows change nothing, so the same sheet can be imported again safely. Linked accounts get the Academic ID. Optional group membership. One transaction under a lock on the course; `409 student_import_conflict` if another change collided (nothing imported). Audited (`subject.import_students`, `account.create_student`, `account.link_academic_id`). Errors as the preview, plus `400` on `subjectId` for an archived course. |
| POST | `/admin/students/import/preview`, `/admin/students/import` | *Sprint 1–3 routes, kept*. Same as the per-course routes, with the course as the **required** `subjectId` form field (`400` on `subjectId` when missing). |
| GET | `/admin/subjects/{id}/student-imports` | *Phase 11*. The course's imports, newest first (≤ 200): `[{ id, subjectId, groupId, createdAt, createdById, createdByName, totalRows, summary, initialPassword, fileSha256 }]`. `404 subject_not_found`. |
| GET | `/admin/student-imports/{batchId}` | *Phase 11*. `{ batch, rows: [{ rowNumber, academicId, fullName, outcome, studentId, reason }] }`. No National ID. `404 student_import_not_found`. |

Common to the Phase 11 student endpoints: without `StudentAccounts:UniversityDomain` and `StudentAccounts:NationalIdHashKey`
(Base64, ≥ 32 bytes, a secret kept in User Secrets or the environment) they answer `503 student_accounts_not_configured`.

## Subjects and groups

| Method | Path | Who | Notes |
|---|---|---|---|
| GET/POST | `/admin/subjects` | Admin | List (`search`, `page`, `pageSize`, *Phase 8* `status` = `Active` or `Archived`, any case; all when left out, else `400`) / create `{ name, code?, description?, academicYear?, semester? }` (*Phase 8*: `academicYear` ≤ 20 and `semester` ≤ 30 characters, free text such as `2026/2027` and `Fall`). `409 duplicate_subject` (name or code). *Phase 8, additive*: list items and the detail also return `academicYear`, `semester`, `status` (`Active` or `Archived`), `updatedAt` and `archivedAt`. |
| GET/PUT/DELETE | `/admin/subjects/{id}` | Admin | Detail includes instructors and students, and (*Phase 10*) `responsibleInstructor` (`{ id, fullName, email }` or null); list items add `responsibleInstructorId`. PUT (*Phase 8*): `academicYear` and `semester` left out (null) keep their value, an empty string clears them, so older clients never erase them. Delete: `409 subject_in_use` while exams use it. |
| POST | `/admin/subjects/{id}/archive` / `restore` | Admin | *Phase 8*. → `200` subject detail. An archived subject keeps its members, groups, exams and results, and every role still sees it (with its `status`), but it takes **no new members, no new exams and no imports** (`409 subject_archived`; for the import `400` on `subjectId`); an exam already in it keeps it and stays editable, and a group already linked keeps the link. Archiving an archived subject or restoring an active one → `409 subject_status_unchanged`. Audited. |
| POST | `/admin/subjects/{id}/instructors` / `students` | Admin | `{ userIds: [...] }` → `{ added, alreadyAssigned }`. Wrong role → `400` on `userIds`. Archived subject → `409 subject_archived` (*Phase 8*). |
| DELETE | `/admin/subjects/{id}/instructors/{userId}` / `students/{userId}` | Admin | 204. *Phase 10*: the responsible instructor can't be removed until a replacement is assigned → `409 responsible_instructor_required` (also when they are the only instructor). A removed co-instructor loses access to the course's exams at once, and the exams they **own** in the course move to the responsible instructor (one `exam.change_owner` audit entry per exam); their creator is unchanged. |
| PUT | `/admin/subjects/{id}/responsible-instructor` | Admin | *Phase 10 (Q17, U-19)*. `{ instructorId, keepFormerAsCoInstructor? }` (an Active or pending instructor) → `200` subject detail. The instructor is added to the course if needed and becomes responsible, with access at once. The **former responsible instructor is removed from the course and loses access**, and the exams they own in it move to the new one, unless `keepFormerAsCoInstructor` is `true`: then they stay as a co-instructor with their access and exams. Exams keep their creator; attempts, results and audit history are unchanged. Allowed on an archived course. Same instructor → `409 responsible_instructor_unchanged`; bad id, deactivated or not an instructor → `400` on `instructorId`; unknown course → `404 subject_not_found`. Audited (`subject.change_responsible_instructor`: former and new instructor, whether the former was kept, how many exams moved; plus `exam.change_owner` per moved exam). |
| GET/POST | `/admin/groups` | Admin | Create `{ name, subjectId? }`. |
| GET/PUT/DELETE | `/admin/groups/{id}` | Admin | Delete removes the group's memberships and exam assignments. |
| POST/DELETE | `/admin/groups/{id}/instructors` …, `/admin/groups/{id}/students` … | Admin | As for subjects. |
| GET | `/subjects` | any role | `{ items: [{ id, name, code, status, isResponsible }] }` (`status` *Phase 8, additive*; `isResponsible` *Phase 10*, true or false for instructors, null for other roles): Admin all, Instructor taught, Student enrolled. An `Archived` subject cannot be chosen for an exam (`PUT /exams/{id}/settings` → `409 subject_archived`). |
| GET | `/groups`, `/groups/{id}` | Instructor | Only groups the instructor is assigned to. |
| POST/DELETE | `/groups/{id}/students` … | Instructor | *Changed Dec 2026*: always `403 students_managed_by_admin`. Students are enrolled only by the Admin; instructors read their courses' students (`GET /subjects/{id}/students`). |
| GET | `/instructor/students?search=` | Instructor | Students in the instructor's subjects and groups (for assignment). |
| GET | `/subjects/{id}/students?search=&page=&pageSize=` | Instructor | *Phase 10 (C5)*. The Active students enrolled in one of the instructor's courses (responsible or co-instructor), paged, `search` by name or email → `{ items: [{ id, fullName, email }], page, pageSize, totalCount }`. Another course → `404 subject_not_found`. |

**Course instructors and exam access (Phase 10, U-18 to U-20).** A course exam is managed by **every current instructor
of its course** (the responsible instructor and every co-instructor), with the full instructor rights: read, edit,
settings, questions, assignments, publish, unpublish, cancel, delete, proctoring review, grading, result release,
reports and exports. An exam with no course is managed only by its owner (its creator unless ownership moved). Anyone
else gets the usual `404`. Each exam keeps its creator, never rewritten, and has a current owner (internal, not in the
exam responses) that moves to the responsible instructor when its owner leaves the course (U-21). Every action is
audited with its real actor. "Grading needed" notifications go to every current course instructor.
Admins still have no exam access.

## Exams (Instructor)

| Method | Path | Notes |
|---|---|---|
| GET | `/exams?status=&page=&pageSize=` | `status`: Draft, Published, Cancelled or **Finished** (*new*). Published = published and not yet ended; Finished = published and ended. |
| POST | `/exams` | `{ title, description?, startsAt, durationMinutes, settings? }`. `settings` (*new*, optional) = the settings object below. |
| POST | `/exams/with-questions` | Draft with questions (code questions supported). |
| GET / PUT / DELETE | `/exams/{id}` | PUT ignores settings (use `/settings`). |
| PUT | `/exams/{id}/settings` | *new*. `{ subjectId?, plannedTotalMarks?, instructions?, passMarkPercent?, randomizeQuestions?, randomizeOptions?, allowBackNavigation?, requireIdentityVerification?, creationMethod? }` (full replacement; missing booleans → defaults false/false/true/false). `requireIdentityVerification` (*Sprint 2*): students must pass the face check before starting; refused (`400` on `requireIdentityVerification`) while face verification is not configured on the server, and an exam that requires it cannot be published then (`409 exam_not_publishable`). Exam responses carry `requireIdentityVerification`. The subject must be one the instructor teaches. Before the exam starts. `assignSubjectStudents: true` is now **rejected** (`400` on `assignSubjectStudents`); use the access mode. |
| GET / PUT | `/exams/{id}/assignments` | PUT `{ accessMode?, studentIds: [], groupIds: [] }`. `accessMode` (*Sprint 1–3*): `SpecificStudents`, `SpecificGroups` or `AllActiveStudents`; when missing, the current mode is kept. The lists replace the stored direct students and groups (only students in the instructor's scope, only groups assigned to the instructor); lists of the kind the mode does not use are stored but give no access. Response `{ examId, accessMode, students, groups, eligibleStudentCount, openToAllStudents, assignSubjectStudents }` (`openToAllStudents` = mode is AllActiveStudents; `assignSubjectStudents` is always false, kept for older clients). On a **published** exam a change that leaves no eligible active student is refused: `409 exam_audience_required`. Until the exam ends. *Phase 12:* PUT works only on exams published before Phase 12 that still use one of these three modes; otherwise (every new exam, `accessMode: "CourseEnrollment"`) `409 exam_audience_by_course`. GET also returns `accessMode: "CourseEnrollment"` and its eligible count. |
| POST | `/exams/{id}/publish` / `unpublish` / `cancel` | Publish (*Phase 12*) needs a course (`409 exam_course_required`) with at least one active student actively enrolled (`409 exam_audience_required`), and sets `accessMode` to `CourseEnrollment`. Students enrolled in the course get the "new exam" notification. |
| POST | `/exams/import/docx` | Existing one-step import (unchanged). |

**Exam response (additive fields):** `subjectId`, `plannedTotalMarks`, `instructions`, `passMarkPercent`, `randomizeQuestions`,
`randomizeOptions`, `allowBackNavigation`, `assignSubjectStudents`, `accessMode` (*Sprint 1–3*; `CourseEnrollment` for new exams since Phase 12),
`creationMethod`, `resultsPublishedAt`.

**Exam access (Phase 12, 2026-12-06; TL-E, U-4, U-7, Q14).** A published exam goes to every student actively enrolled in
its course; the instructor does not pick students. Exams published before Phase 12 keep the mode the instructor chose
(2026-12-02) until they end:

| `accessMode` | Who can see and take the exam |
|---|---|
| `CourseEnrollment` (every new exam; set by publishing) | Every active student with an active enrollment in the exam's course. A student enrolled after publication gets the exam and one notification; a removed student keeps only an exam they already started. Groups give no access. The course of a published exam cannot be changed (`409 exam_not_editable`) until it is unpublished. |
| `null` (old data) | Nobody. |
| `SpecificStudents` | Only the students assigned directly. |
| `SpecificGroups` | Only current members of the assigned groups. |
| `AllActiveStudents` | Every active student account. |

The rule applies to the student exam list, exam details, dashboard counts, starting/resuming an attempt and every attempt
operation (`GET /attempts/{id}`, time, answers, progress, submit, code run). Released results stay readable. The old global
setting `Exams:UnassignedExamsOpenToAllStudents` was **removed**: an exam with no audience is never open to everyone.
Existing exams were given a mode by the `AddExamAccessMode` migration (see DATABASE_MIGRATIONS.md).
**Frontend impact (Phase 12):** the exam needs a course before publishing (`409 exam_course_required`), and the course
needs an active enrolled student (`409 exam_audience_required`). Choosing students, groups or "all active students" is
refused for new exams (`409 exam_audience_by_course`). `status` is
`Draft`, `Published`, `Cancelled` or `Finished` (computed from the server clock).

## Questions (Instructor)

| Method | Path | Notes |
|---|---|---|
| GET / POST | `/exams/{examId}/questions` | |
| PUT / DELETE | `/questions/{id}` | |
| PUT | `/exams/{examId}/questions/order` | *new*. `{ questionIds: [...] }`, every question of the exam exactly once. |
| POST | `/questions/import/preview` | *new*. Multipart `file` (.docx ≤ 10 MB). Nothing saved. See `Word_Import_Format.md`. |
| POST | `/exams/{examId}/questions/import` | *new*. `{ questions: [QuestionRequest] }`, appended all-or-none → `201 { items }`. |
| POST | `/exams/{examId}/questions/generate` | *Phase 13* (TL-D, Q16). AI question generation, **preview only, nothing saved**. Multipart: `file` (PDF or .docx, ≤ 10 MB) **or** `text` (pasted lecture text), `questionCount` (1–`PracticeGeneration:MaxQuestionCount`, default 10), `difficulty` (`easy`, `medium`, `hard`, `mixed`), `language` (`en`, `ar`), `optionsPerQuestion` (2–6, default 4), `allowMultipleAnswers` (default false). → `200 { examId, provider, model, requestedCount, sourceTruncated, questions: [{ type: "Mcq", text, options: [{ text, isCorrect }], multipleAnswers, explanation, difficulty }], note }`. The instructor reviews and edits each question, then adds it with `POST /exams/{examId}/questions` (marks chosen by the instructor). Only for exams the instructor manages, before the exam starts (`409 exam_not_editable`). Uses the provider set in `PracticeGeneration:Provider`; none → `503 ai_not_configured`; the provider fails or returns no valid question → `502 ai_failed` (never invented questions); too little text → `422 lecture_text_insufficient`; unsupported file → `400 import_file_unsupported`. 10/min. Waits for the provider (usually under a minute). |

**Question request:** `type` is `Mcq`, `Essay` or `Code` (*new*). MCQ: 2..`MaxMcqOptions` options, **at least one** correct
(several = multiple-answer question). Code (*new*): no options; `languages` (subset of `c`, `cpp`, `java`, `python`,
`javascript`), `defaultLanguage` (in `languages`), `autoCompletionEnabled` (default true), `starterCode?` (≤ 20000),
`timeLimitSeconds?` (1–20, default `Exams:DefaultCodeTimeLimitSeconds` = 5), `testCases: [{ input, expectedOutput, isHidden, weight (1–100) }]` (≤ 50).

**Question response (additive fields):** `allowsMultipleAnswers`, and for code questions `languages`, `defaultLanguage`,
`autoCompletionEnabled`, `starterCode`, `timeLimitSeconds`, `testCases` (instructor only; students never receive hidden tests
or expected outputs).

## Taking exams (Student)

Endpoints marked **web** only work from the Examora website: the session must have been opened by logging in from an origin
listed in `Cors:WebExamOrigins`, and the request must come from that origin (or be a same-origin browser request).
Otherwise `403 web_client_required`. The mobile app can list exams, read details, read results and notifications, but
cannot take an exam. This is a server-side check on headers and the session; see `PROCTORING_SETUP.md` for its limits.

| Method | Path | Notes |
|---|---|---|
| GET | `/student/exams?filter=&page=&pageSize=` | *new*. `filter`: `all` (default), `upcoming`, `available` (open now, not submitted), `completed` (the student took it: submitted, or started and the exam has ended), `missed` (*Sprint 1–3*: ended and never started), `terminated` (*Phase 13*: the attempt was ended at the proctoring warning limit; these exams are also in `completed`). **Change 2026-12-02:** `completed` no longer includes ended exams the student never started; those are `missed`. Published exams in the student's audience (access mode) only. `resultAvailable` is true once the instructor has released the exam's results and the attempt is graded (*Phase 9*: MCQ-only exams too; before, they were instant). Item: `{ id, title, description, subjectName, startsAt, durationMinutes, endsAt, phase, status, questionCount, totalMarks, allowBackNavigation, attempt: { id, status, startedAt, submittedAt }?, canStart, resultAvailable }`. |
| GET | `/student/exams/{id}` | *new*. Same item plus `instructions` and `proctoringConsentGiven`. Never contains questions. Items also carry `requiresIdentityVerification` (*Sprint 2*); details add `identityVerifiedUntil` (end of the student's latest passed check while valid, else null). |
| GET | `/me/face` | *Sprint 2*, Student, any client. `{ registered, registeredAt, serviceEnabled, identityCardOnFile }` (*Dec 2026*: `identityCardOnFile` = an Academic ID card photo is stored). |
| POST | `/me/identity-card` | *Dec 2026*, Student, any client. `multipart/form-data`: `photo` (JPG/PNG ≤ 2 MB, a photo of the Academic ID card). First-time identity registration: the AI service checks the card shows one usable face (`checks: ["face","quality"]`, no liveness); the card is stored encrypted as the student's College ID document (replacing an older one) and its photo becomes the reference face. `201` as `/me/face`. `409 face_already_registered` (once only; an admin can change it), `422 face_not_accepted`, `503 ai_not_configured` / `ai_service_unavailable`. Nothing is stored unless accepted. 10/min per IP. |
| POST | `/me/identity-card/use-existing` | *Dec 2026*, Student. No body. Uses the card photo the Admin uploaded (College ID) as the reference, so the student does not upload it again. `201`, `404 identity_card_not_found`, `409 face_already_registered`, `422`, `503` as above. |
| POST | `/me/face` | *Sprint 2*, Student, any client. `multipart/form-data`: `photo` (JPG/PNG ≤ 2 MB). Registers the student's reference face **once**, after the AI service accepts it. `201 { registered: true, registeredAt, serviceEnabled }`. `409 face_already_registered` (changing it is an admin action), `422 face_not_accepted` (`errors.photo` = problem codes), `503 ai_not_configured`, `503 ai_service_unavailable`, `413`. 10/min per IP. Nothing is stored unless the service accepted the photo. |
| POST | `/exams/{id}/identity-verification` | *Sprint 2*, **web**. `multipart/form-data`: `photo` (a live camera photo, JPG/PNG ≤ 2 MB). The AI service compares it with the registered face and checks liveness. `200 { verified, problems: [], checkedAt, expiresAt }`; `verified: false` is a normal outcome (`problems`: `no_face`, `multiple_faces`, `face_too_small`, `low_quality`, `spoof_suspected`, `face_mismatch`, `reference_unusable`); the student may try again. A passed check lets the student start the exam until `expiresAt` (`FaceVerification:VerificationValidMinutes`, default 10). Accepted from that many minutes before the start until the end. Scores and thresholds are stored for audit but not returned; the photo is not kept. `409 identity_verification_not_required`, `409 face_not_registered`, `409 exam_not_available` (ended, too early, already submitted), `429 identity_verification_limit` (`MaxChecksPerHour`, default 10 per exam), `503 ai_not_configured`, `503 ai_service_unavailable` (never a pass), `404 exam_not_found`. 10/min per IP. |
| POST | `/exams/{id}/consent` | *new*, **web**. `{ accepted: true }` → `{ examId, consentedAt }`. Required before starting (`Proctoring:RequireConsent`). |
| POST | `/exams/{id}/attempts` | *new*, **web**. Starts, or resumes the student's single attempt. `200` with the attempt (same shape as `GET /attempts/{id}`). `409 proctoring_consent_required`, `409 identity_verification_required` (*Sprint 2*: the exam requires a passed, unexpired face check to **start**; resuming an attempt already started needs none. *Dec 2026*: while face verification is on, **every** exam requires it, not only those marked `requireIdentityVerification`), `409 exam_not_available` (not open, or already submitted), `404 exam_not_found`. |
| GET | `/attempts/{id}` | *new*, **web**. `{ id, examId, examTitle, instructions, status, startedAt, deadline, serverNow, remainingSeconds, submittedAt, allowBackNavigation, currentPosition, questions: [...], warningCount, warningLimit, heartbeatIntervalSeconds }`. Questions are in the attempt's (possibly shuffled) order: `{ id, position, type, text, marks, allowsMultipleAnswers, options: [{ id, text }], locked, answer, languages?, defaultLanguage?, autoCompletionEnabled?, starterCode?, timeLimitSeconds?, exampleTests? }`. Never correct options, model answers, hidden tests. |
| GET | `/attempts/{id}/time` | *new*, **web**. `{ attemptId, status, serverNow, deadline, remainingSeconds, submittedAt }`. The deadline is the server's; clients only display it. |
| PUT | `/attempts/{id}/answers/{questionId}` | *new*, **web**. Autosave. `{ selectedOptionIds?, text?, code?, language?, revision? }` → `{ questionId, revision, savedAt, stale, remainingSeconds }`. A lower `revision` than stored is ignored (`stale: true`). `409 attempt_closed` after submit or deadline (+ `Exams:SubmissionGraceSeconds`, default 15), `409 back_navigation_disabled`. |
| PUT | `/attempts/{id}/progress` | *new*, **web**. `{ position }` (1-based) → the time response. |
| POST | `/attempts/{id}/submit` | *new*, **web**. → time response with `status: Submitted` and `resultAvailable`: *Phase 9*: `false`, MCQ-only exams included (MCQ answers are graded at once but stay hidden until the instructor releases the results); `true` only if the results were already released. Idempotent. |
| POST | `/attempts/{id}/answers/{questionId}/run` | *new*, **web**. `{ code, language }` → `{ questionId, language, passed, total, tests: [{ position, input, expectedOutput, actualOutput, passed, outcome, error, timeSeconds }] }` on the **visible** tests only. 20/min. `503 code_execution_unavailable` when no service is configured. |
| POST | `/attempts/{id}/events` | *new*, **web**. `{ type, occurredAt?, details?, confidence?, evidenceReference? }` → `{ attemptId, warningCount, warningLimit, terminated, status, serverNow, remainingSeconds }`. `type`: `TabOrWindowSwitch`, `FullscreenExit`, `CopyPasteAttempt`, `ContextMenuAttempt`, `ScreenshotKeyPressed`, `NoFaceDetected`, `MultipleFacesDetected`, `LookingAway`, `VoiceDetected`, `CameraOrMicLost`, and (*Phase 13*) `PhoneDetected`, `SpoofSuspected` (weight 5 each). *Phase 13:* `confidence` (0–1, rounded to 3 decimals) and `evidenceReference` (≤ 300 characters, an opaque id of the evidence kept by the AI service or the client; the API never stores images, video or audio) are optional and are what the AI detection service reported: the API never invents a detection. Neither is returned to the student. |
| POST | `/attempts/{id}/heartbeat` | *new*, **web**. → same state response. Send every `heartbeatIntervalSeconds`. |
| GET | `/me/results` | *new*, any client. Released results only: `{ items: [{ attemptId, examId, examTitle, subjectName, submittedAt, score, maxScore, percent, passed?, releasedAt, releaseMode }] }`. *Phase 9*: a result appears only after the instructor's release, for every exam (TL-F, U-11); results not released before this change stay hidden and none is released automatically. `releaseMode` is always `released` (the value `instant` is no longer used; the field is kept for older clients); `releasedAt` is the release time. |
| GET | `/attempts/{id}/result` | *new*, any client. `{ summary, questions: [{ position, questionId, type, text, marks, awardedMarks, feedback, selectedOptionIds, text, code, language }] }`. `404 result_not_available` until the instructor releases the results. Never correct options, model answers or tests, in either mode. |
| GET | `/me/performance` | *Sprint 1–3*, any client. From the visible results: `{ official: { results, averagePercent, bestPercent, latestPercent, recentChange, passed, withPassMark }, timeline: [{ attemptId, examId, examTitle, subjectName, date, percent, passed, releaseMode }] (oldest first), bySubject: [{ subjectName, results, averagePercent, bestPercent, latestPercent }], missedExams, serverNow, practice }`. `recentChange` = average of the last 3 results minus the 3 before (null with fewer than 4). `practice` (*Sprint 3*): the student's own practice, never mixed into the official figures: `{ practiceExams, attempts, averagePercent, bestPercent, latestPercent, recent: [{ attemptId, practiceExamId, title, submittedAt, percent }] (newest first, at most 20) }`. |

Attempt `status`: `InProgress`, `Submitted`, `AutoSubmitted` (deadline passed; a background job closes it within 30 s, and
every read closes it too), `Terminated` (proctoring warning limit). Grading status: `NotGraded`, `Pending`, `Graded`.

*AI proctoring (2026-12-28)*, when `AiProctoring:Enabled` is true: `POST` and `GET /exams/{id}/pre-exam` (the live camera
check, instead of the one-photo check) and `POST /attempts/{id}/monitoring` (the exam camera). Exam items add
`liveIdentityCheck`, the attempt adds `aiMonitoring`, `GET /me/face` adds `newPhotoNeeded`. See
`EXAMORA_AI_INTEGRATION.md` §3.

## AI self-assessment: practice exams (Student)

*Sprint 3*. Student only, any client (website or mobile app). Practice exams are generated by AI from the student's own
lecture files and are **separate from official exams**: no assignment, no proctoring, no instructor, never in
`/me/results`. Everything is private: another student's ids answer `404`. Generation is **disabled by default**
(`PracticeGeneration:Provider` = `Disabled`, `AiService` or `Anthropic`; never switched automatically). Uploading lectures
works while it is disabled; creating a practice exam then answers `503 ai_not_configured`.

| Method | Path | Notes |
|---|---|---|
| GET | `/practice/lectures` | `[{ id, title, fileName, fileType, sizeBytes, textLength, truncated, uploadedAt }]`, newest first. The text itself is not returned. |
| POST | `/practice/lectures` | `multipart/form-data`: `file` (PDF or Word `.docx`, detected from the content, ≤ 10 MB), `title?` (≤ 200; default: the file name). Only the extracted **text** is kept (the beginning 60,000 characters, `truncated: true` when longer); the file is not stored. `201` lecture. `400 import_file_unsupported` (not a PDF/.docx, old `.doc`, macro-enabled or password-protected Word file), `400 import_file_unreadable` (damaged or password-protected PDF, more than 300 pages), `422 lecture_text_insufficient` (under 300 characters of text, e.g. a scanned PDF without a text layer: there is no OCR), `409 duplicate_lecture` (same file already uploaded), `409 lecture_limit_reached` (50 lectures), `413` over 10 MB. 10/min per IP. |
| DELETE | `/practice/lectures/{id}` | `204`. Its practice exams stay (their `lectureId` becomes null). `404 lecture_not_found`. |
| POST | `/practice/exams` | `{ lectureId, questionCount? (1–30, default 10), difficulty? (easy, medium, hard, mixed: default), language? (en default, ar), optionsPerQuestion? (2–6, default 4), allowMultipleAnswers? (default false), title? }` → `202` practice exam with `status: Pending` and a `Location` header. The questions are written in the background: poll `GET /practice/exams/{id}` until `Ready` or `Failed`. `503 ai_not_configured`, `404 lecture_not_found`, `429 practice_daily_limit` (10 per 24 hours, failed and deleted ones included), `400`. 10/min per IP. |
| GET | `/practice/exams?page=&pageSize=` | `{ items: [practice exam without questions], page, pageSize, totalCount }`, newest first. |
| GET | `/practice/exams/{id}` | `{ id, title, lectureId, status, requestedQuestionCount, questionCount, difficulty, language, allowMultipleAnswers, failureCode, failureMessage, createdAt, completedAt, attempts, bestPercent, latestPercent, provider, model, questions }`. `status`: `Pending`, `Generating`, `Ready`, `Failed`. `questions` (only when Ready): `[{ id, position, text, allowsMultipleAnswers, options: [{ id, text }] }]`, **never** the correct options or explanations. `questionCount` can be lower than requested: invalid generated questions are dropped, never shown. `failureCode`: `source_insufficient`, `source_too_long`, `source_deleted`, `no_valid_questions`, `provider_unavailable`, `interrupted`. `provider`/`model` say which AI wrote the questions. |
| DELETE | `/practice/exams/{id}` | `204`. Removes the questions and every attempt. `404 practice_exam_not_found`. |
| POST | `/practice/exams/{id}/attempts` | `{ answers: [{ questionId, selectedOptionIds: [] }] }` → `201` graded at once: `{ id, practiceExamId, submittedAt, correctCount, questionCount, percent, questions: [{ questionId, position, text, allowsMultipleAnswers, options: [{ id, text, isCorrect }], selectedOptionIds, correct, explanation }] }`. One mark per question, all-or-nothing (exactly the correct options); unanswered questions are wrong. May be taken again; every attempt is kept. `409 practice_exam_not_ready`, `400` (unknown question or option, a question answered twice, several options for a single-answer question). |
| GET | `/practice/exams/{id}/attempts` | `[{ id, submittedAt, correctCount, questionCount, percent }]`, newest first. |
| GET | `/practice/exams/{id}/attempts/{attemptId}` | The graded attempt, as returned when submitted. `404 attempt_not_found`. |

## Grading, results and reports (Instructor)

| Method | Path | Notes |
|---|---|---|
| GET | `/exams/{id}/attempts` | *new*. `{ examId, examTitle, resultsReleasedAt, items: [{ id, studentId, studentName, studentEmail, status, gradingStatus, startedAt, submittedAt, totalScore, maxScore, answersToGrade }] }`. |
| GET | `/attempts/{id}/review` | *new*. Every question with the correct options (`isCorrect`, `selected`), model answer, all tests, the student's answer, `autoScore`, `awardedMarks`, `feedback`, and for code `codeGradingStatus` (`Queued`, `Graded`, `Failed`, `Manual`), `codeTestsPassed`, `codeTestsTotal`. |
| PUT | `/attempts/{id}/answers/{questionId}/marks` | *new*. `{ marks, feedback? }` (0..question marks, ≤ 2 decimals) → `{ attemptId, questionId, awardedMarks, feedback, gradingStatus, totalScore }`. Overrides automatic scores too. `409 attempt_not_submitted`. Audited. |
| POST | `/exams/{id}/results/release` | *new*. → `{ examId, resultsReleasedAt, releasedAttempts }`. Only after the exam has ended and every attempt is `Graded`, else `409 results_not_ready`. Idempotent. Audited; notifies the students. |
| GET | `/exams/{id}/report` | *new*. Eligible/attempted/submitted/graded counts, average/highest/lowest score, pass count, per-question statistics. |
| GET | `/exams/{id}/report/attempts.csv` | *new*. CSV (UTF-8 with BOM; cells starting with `= + - @` are neutralised). |
| POST | `/questions/{id}/run` | *new*. Runs code against **all** tests of the instructor's code question (`isHidden` shown). 20/min. |
| GET | `/code-execution/status` | *new*, any role. `{ enabled, provider, languages }`. |
| GET | `/ai/status` | *new*. `{ starterCode: { enabled, provider, model } }`. |
| POST | `/questions/{id}/starter-code` | *new*. `{ language }` → `{ questionId, language, starterCode, provider, model, generatedAt }`. Nothing is saved; the instructor puts it in the question. 10/min. `503 ai_not_configured`, `502 ai_failed`. |

Scoring: MCQ all-or-nothing (exactly the correct options). Essay: instructor. Code: marks × (weight of passed tests ÷
total weight), run by the background worker in the code-execution service; `Manual` when no service is configured or the
question has no tests, `Failed` when the service failed. Unanswered questions score 0.

## Proctoring review (Instructor)

| Method | Path | Notes |
|---|---|---|
| GET | `/incidents?examId=&attemptId=&decision=&page=&pageSize=` | *new*. Events of the instructor's exams: `{ id, attemptId, examId, studentId, studentName, type, source (Browser/Server), occurredAt, receivedAt, weight, countedAsWarning, details, decision (Pending/Dismissed/Confirmed), decidedAt, decisionNote, confidence, evidenceReference }` (the last two *Phase 13*, null when the client sent none). |
| GET | `/incidents/{id}` | *new*. |
| PUT | `/incidents/{id}/decision` | *new*. `{ decision: Dismissed|Confirmed, note? }`. A dismissed event no longer counts in the integrity score (the warning count does not go back). Audited. |
| GET | `/exams/{id}/integrity` | *new*. Per attempt: `{ examId, examTitle, warningLimit, attempts: [{ attemptId, studentId, studentName, status, warningCount, events, pendingReview, integrityScore, riskLevel }] }`. Advisory only: never changes grades, never shown to students. |
| GET | `/exams/{id}/collusion` | *FR-31*. Pairs of attempts whose answers to the same Essay or Code question are unusually similar: `{ examId, examTitle, thresholdPercent, minWords, attempts, flaggedPairs, questions: [{ questionId, position, type, text, answersCompared, pairs: [{ attemptAId, studentAId, studentAName, attemptBId, studentBId, studentBName, similarityPercent }] }] }`, pairs most similar first. Only after a published exam has ended, else `409 exam_not_ended`. Calculated on request (nothing stored). Advisory only: never changes grades, never shown to students. Answers shorter than `minWords` words are not compared. |

*AI proctoring (2026-12-28)*: incidents add `aiViolationId`, `aiEventType`, `aiWarningNumber` and
`evidence: [{ kind, status }]` (`Pending`, `Saved`, `Failed`); `GET /incidents` also takes `studentId`. New:
`GET /incidents/{id}/evidence/{screenshot|video}`, `GET /exams/{id}/ai-sessions?studentId=` and
`POST /exams/{id}/students/{studentId}/pre-exam/reset`. See `EXAMORA_AI_INTEGRATION.md` §3.

## Notifications (every role)

| Method | Path | Notes |
|---|---|---|
| GET | `/notifications?unreadOnly=&page=&pageSize=` | *new*. `{ items: [{ id, type, title, body, examId, attemptId, createdAt, readAt }], page, pageSize, totalCount, unreadCount }`. |
| GET | `/notifications/unread-count` | *new*. `{ unreadCount }`. |
| POST | `/notifications/{id}/read` | *new*. → the notification. `404 notification_not_found` (also for another user's). |
| POST | `/notifications/read-all` | *new*. → `{ unreadCount: 0 }`. |

Types: `exam_published`, `exam_cancelled`, `results_released`, `attempt_terminated` (students); `grading_needed`
(instructor, once per attempt with answers to mark); `proctoring_alert` (*Phase 13*, every instructor who manages the
exam, once per attempt ended at the proctoring warning limit; `examId` and `attemptId` link to the incidents); `ai_monitoring_lost` (instructors: the exam camera of an open attempt was lost). There is no push channel; clients poll `unread-count`.

## Dashboards

| Method | Path | Who | Response |
|---|---|---|---|
| GET | `/admin/dashboard` | Admin | *new*. `{ users: [{ role, total, active, deactivated, pendingActivation }], exams: { draft, published, finished, cancelled, total }, examsOpenNow, attemptsInProgress, subjects, groups, pendingIncidents, serverNow, studentImports, studentImportsLast30Days, recentActivity: [{ id, action, targetType, targetId, actorId, actorName, occurredAt }] }` (*Dec 2026*: imports from the import history; `recentActivity` = the latest 10 audit-log entries, newest first, without details). |
| GET | `/instructor/dashboard` | Instructor | *new*. The exams the instructor manages (own exams with no course, and every exam of their courses, *Phase 10*): `{ exams, examsOpenNow, nextExams: [{ id, title, subjectName, startsAt, endsAt, durationMinutes, status, phase }], attemptsInProgress, attemptsToGrade, answersToGrade, examsAwaitingRelease, examsReadyToRelease, pendingIncidents, unreadNotifications, serverNow }`. *Phase 9*: every ended exam whose results are not released counts as awaiting release, MCQ-only exams included. |
| GET | `/student/dashboard` | Student | *new*. `{ upcomingExams, availableExams, completedExams, nextExams: [student exam item], resultsReleased, averagePercent, resultsPassed, unreadNotifications, serverNow, missedExams, terminatedExams }` (`missedExams` *Sprint 1–3*, `terminatedExams` *Phase 13*). Counts equal the `/student/exams` list totals; `resultsReleased` counts every released result. |

## Error codes added

`reset_token_invalid` (400), `reset_token_expired` (400), `document_not_found` (404), `subject_not_found` (404),
`group_not_found` (404), `subject_in_use` (409), `duplicate_subject` (409), `web_client_required` (403),
`exam_not_available` (409), `attempt_not_found` (404), `attempt_closed` (409), `back_navigation_disabled` (409),
`attempt_not_submitted` (409), `results_not_ready` (409), `result_not_available` (404), `proctoring_consent_required` (409),
`incident_not_found` (404), `notification_not_found` (404), `code_execution_unavailable` (503), `ai_not_configured` (503),
`ai_failed` (502), `exam_audience_required` (409, *Sprint 1–3*), `student_import_has_errors` (422, *Sprint 1–3*).
*Phase 12*: `exam_course_required` (409), `exam_audience_by_course` (409).
*Sprint 2*: `ai_service_unavailable` (503: the AI service failed, timed out or answered outside the contract; never a pass),
`face_not_accepted` (422), `face_already_registered` (409), `face_not_registered` (409), `face_not_found` (404),
`identity_verification_required` (409), `identity_verification_not_required` (409), `identity_verification_limit` (429),
`identity_card_not_found` (404), `students_managed_by_admin` (403).
*Sprint 3 practice*: `lecture_not_found` (404), `duplicate_lecture` (409), `lecture_limit_reached` (409),
`lecture_text_insufficient` (422), `practice_exam_not_found` (404), `practice_exam_not_ready` (409),
`practice_daily_limit` (429).
*AI proctoring*: `pre_exam_required` (409), `pre_exam_blocked` (409), `ai_server_full` (503), `face_reference_unusable` (422),
`ai_session_not_found` (404), `evidence_not_found` (404).
*FR-31*: `exam_not_ended` (409: the collusion report before a published exam has ended).
*Phase 8*: `account_not_active` (409: the Admin reset email needs an Active account), `password_reset_limit` (429),
`subject_archived` (409), `subject_status_unchanged` (409).
*Phase 10*: `account_pending_activation` (403), `activation_token_invalid` (400), `activation_token_expired` (400),
`account_not_pending` (409), `activation_email_limit` (429), `responsible_instructor_unchanged` (409),
`responsible_instructor_required` (409).
*Phase 11*: `student_accounts_not_configured` (503), `student_import_conflict` (409), `student_import_not_found` (404),
`email_confirmation_token_invalid` (400), `email_confirmation_token_expired` (400), `email_already_confirmed` (409),
`email_confirmation_limit` (429).
