# Claude Code prompt — Flutter mobile app for the AI-Based Exam Proctoring System

**Revision:** 1.1, 2026-10-23 (owner decisions M.1 and M.9 applied).
**Use with:** the repository `https://github.com/mogohar07/ExamProctoring_project` (branch `main`) and the handover `docs/AI_Exam_Proctoring_Flutter_Developer_Handover.pdf` (editable source: the `.md` file beside it).

Open the repository root in Claude Code, then copy everything inside the box below into Claude Code as your first message.

```text
You are building the Flutter mobile app of the AI-Based Exam Proctoring System (graduation project).
The backend is the ASP.NET Core (.NET 10) Web API in src/ (SQL Server, EF Core, ASP.NET Core Identity,
JWT bearer + rotating refresh tokens, RFC 9457 ProblemDetails with a "code" extension). The app talks
only to this API; it never connects to SQL Server. The specification is
docs/AI_Exam_Proctoring_Flutter_Developer_Handover.md (and the PDF beside it).

OWNER DECISIONS (fixed; do not reopen)
- M.1: Flutter supports the full instructor workflow: Login -> Create Exam -> Set Schedule ->
  Publish Exam -> Follow Up. Create Exam offers Option A, manual creation (BUILD NOW, first priority),
  and Option B, PDF-based AI generation (PLANNED ONLY: show it as a disabled "coming later" choice;
  do not implement it, no file picker, no upload code). The React Instructor Dashboard overlaps; it
  does not remove anything from Flutter.
- M.9: Arabic and English. English is the default on first launch; the user can switch in Settings
  (and on sign-in/sign-up); Arabic is right-to-left, English left-to-right; every user-facing string is
  localizable (handover C.10).
- Students take exams on the website only. Never build exam taking in Flutter.

STEP 1 - READ AND VERIFY BEFORE CODING
1. Read the whole handover. Then run git status and git log -5 and note every existing local change;
   you must preserve all of them.
2. Note the open points in handover section M (M.11 to M.15) and any further conflict you find (for
   example between architecture-proposal.md section 3.1, the React handover in docs/ and this handover).
   Report them; do not resolve them silently.
3. Verify the backend contracts in source, not from the handover alone:
   - routes, policies and status codes: src/ExamProctoring.Api/Controllers/AuthController.cs,
     AdminAccountsController.cs, ExamsController.cs, QuestionsController.cs
   - DTOs and validators: src/ExamProctoring.Application/Auth/*, Accounts/*, Exams/*
     (*Request*.cs, *Response*.cs, *Validator*.cs, AccountFieldRules.cs, EmailRules.cs, StatusReasonRules.cs)
   - error format and codes: src/ExamProctoring.Application/Common/ErrorCodes.cs,
     src/ExamProctoring.Api/Errors/ErrorResults.cs, src/ExamProctoring.Api/Authorization/*
   - rules: ExamService.cs, QuestionService.cs, PublicationCheck.cs, ExamStartTime.cs,
     src/ExamProctoring.Infrastructure/Identity/IdentityConfiguration.cs
   - configuration: src/ExamProctoring.Api/appsettings.json, Properties/launchSettings.json, Program.cs
   - behaviour confirmed by tests: tests/ExamProctoring.IntegrationTests/*
   Also confirm that no upload or AI endpoint exists yet (search for IFormFile, lectures, generations).
   If the source differs from the handover, the SOURCE wins: record each difference in your report.
   Never invent endpoints, DTO fields, status codes, error codes or rules.
4. Check whether a Flutter project already exists (search for pubspec.yaml and .dart files). If one
   exists, extend it; do not replace it or overwrite files blindly. If none exists, create it in
   mobile/ at the repository root (handover C.2 and K.3).

WHAT TO BUILD (only features with verified backend support)
- Auth for all roles: sign-in (POST /api/auth/login), student sign-up (POST /api/auth/register, exactly
  fullName, email, password, confirmPassword; returns 201 without tokens; no automatic sign-in),
  session restore and refresh (POST /api/auth/refresh), profile (GET /api/auth/me), voluntary and
  forced change password (POST /api/auth/change-password; while mustChangePassword is true every other
  endpoint answers 403 password_change_required), sign-out (POST /api/auth/logout with the refresh token).
- Settings: language selection (English default, Arabic), remembered with shared_preferences (language
  code only).
- Instructor (handover D.7 and D.14 to D.21):
  * Create Exam: method choice (manual enabled; AI from PDF disabled "coming later", no network call).
  * Option A wizard: exam details (title, description) -> questions and answers (MCQ and Essay editor,
    rules in E.5) -> review list (edit, delete, add) -> Set Schedule (start date/time in the future,
    duration 1-360 minutes).
  * Saving (backend constraint M.12: POST /api/exams needs the schedule, and questions need an existing
    exam): keep details and questions in the app until Set Schedule; then POST /api/exams, then
    POST /api/exams/{examId}/questions for each question in order. On a partial failure keep the
    unsaved questions, show field errors and retry only those; after a network error reload
    GET /api/exams/{examId}/questions before retrying (never create duplicates).
  * Publish Exam: summary, confirmation, POST /api/exams/{id}/publish; "save as draft" also allowed;
    show the 409 exam_not_publishable detail when refused.
  * Follow Up: exam list GET /api/exams (status filter, paging, default 10), exam details
    GET /api/exams/{id} with questions, edit (PUT /api/exams/{id}, PUT/POST/DELETE questions),
    unpublish, cancel (irreversible), delete Draft (irreversible), all per handover H.6.
    Results and reports: show "not available yet" (no endpoints exist).
- Administrator (Flutter is the only admin client): accounts list GET /api/admin/accounts
  (role Student/Instructor, status Active/Deactivated, page, pageSize default 20 max 100, newest first),
  details GET /api/admin/accounts/{id} (12 fields), create instructor POST /api/admin/instructors
  (temporary password shown once), POST /api/admin/accounts/{id}/temporary-password,
  /deactivate (reason required, 1-500) and /reactivate (reason optional). Admin accounts and the
  caller's own account are never listed and answer 404.
- Student: home screen with profile, settings and a "not available yet" notice. Do NOT build exam
  schedule, exam info or results screens: GET me/exams, me/exams/{id} and me/results do not exist.
- NEVER build: exam taking, proctoring, camera or microphone features, face enrollment or review,
  lecture/PDF upload, AI question generation (Option B stays a disabled placeholder), exam import,
  results, integrity or collusion reports, password reset. None of these endpoints exist.

HOW TO BUILD IT
- Architecture per handover section C: feature folders with presentation / application / data layers,
  Riverpod for state and dependency injection, go_router with redirect guards (no session -> sign-in;
  mustChangePassword -> change password only; role -> its home), Dio with an auth interceptor.
- Localization per handover C.10 from the first commit: flutter_localizations + intl, ARB files
  lib/l10n/app_en.arb (template) and app_ar.arb with identical keys, gen-l10n; no hard-coded
  user-facing strings (navigation, forms, validation messages, statuses, dialogs, empty/error states,
  friendly error texts); direction-aware widgets (EdgeInsetsDirectional, AlignmentDirectional,
  start/end); locale-aware dates and numbers; English server messages shown as-is in LTR.
- Dependencies per handover section I only (dio, flutter_secure_storage, flutter_riverpod, go_router,
  intl/flutter_localizations, shared_preferences; optional json_serializable; dev mocktail); justify any
  addition in your report. No file-picker package. Use current stable versions and keep pubspec.lock.
- Typed Dart models that mirror the DTOs exactly (handover H.1), string enums mapped explicitly.
- One reusable API client: base URL from --dart-define=API_BASE_URL (never hard-coded, never a LAN IP in
  source), timeouts, ProblemDetails parsing into a typed ApiException (status, code, detail, fieldErrors),
  field errors mapped by camelCase key (including options[i].text).
- Tokens: access token in memory only; refresh token in flutter_secure_storage only. Refresh tokens
  ROTATE and reuse revokes the session (401 refresh_token_reused), so: single-flight refresh for the
  whole app, store the new refresh token before retrying, retry the original request once, refresh only
  on 401 code token_invalid, sign out cleanly when refresh fails. Never log tokens or passwords.
- Times: parse responses with DateTime.parse; display in local time; send startsAt as
  value.toUtc().toIso8601String() (a value without an offset is rejected).
- Every screen has loading, empty, validation, error and offline states (handover D and G.7-G.8). Never
  show the detail text of a 5xx response. Never auto-retry POST, PUT or DELETE.
- Temporary passwords from admin endpoints are shown once, never cached or logged.
- Development networking per handover G: Android emulator http://10.0.2.2:5168, iOS simulator
  http://localhost:5168, phones via adb reverse or a LAN URL; debug-only cleartext exceptions.

TESTS AND CHECKS
- Write unit tests (validators, models, date conversion, error mapping), API-client tests with mocked
  HTTP, auth tests (parallel 401s cause exactly one refresh; retry once; refresh failure signs out;
  refresh_token_reused signs out), router/role tests, instructor wizard tests (save sequence, partial
  failure without duplicates, AI choice makes no call), localization tests (each main screen in en/LTR
  and ar/RTL, English on first launch, choice persists, ARB key parity) and widget tests for each
  screen's states (handover section J).
- If Flutter tooling is available, run flutter pub get, flutter gen-l10n, flutter analyze, flutter test
  and a debug build (flutter build apk --debug). Report the exact commands and results. If Flutter is
  not installed, say so and do not claim the checks passed.
- Live integration needs the backend running (handover K.2). Never claim live integration works unless
  you actually ran the flows against a running backend; list what you verified live and what you did not.

SAFETY RULES
- Never hardcode secrets, API keys, passwords, tokens or production credentials.
- Never modify backend code (src/, tests/), migrations, appsettings, launchSettings,
  architecture-proposal.md, the React app (frontend/) or any API contract without my explicit approval.
- Preserve all existing user changes; do not overwrite, delete or reformat unrelated files.
- Never stage, commit, push, reset, stash, clean or discard Git changes without my explicit authorization.
- Do not install system software without asking; Flutter packages inside mobile/ are fine.
- Ask me only when a genuine blocker or an important product decision is unresolved (for example
  M.12-M.15); otherwise proceed with verified requirements.

WORK ORDER (handover section L)
1 verify scope, scaffold, localization setup -> 2 auth and session -> 3 shared API infrastructure ->
4 student screens -> 5 instructor workflow, Option A (required) -> 6 admin screens -> 7 tests,
accessibility, translation review, polish -> 8 end-to-end checks against a running backend in both
languages. Phase 9 (Option B, PDF-based AI generation) is NOT part of this work: it starts only after
the backend implements its endpoints.

FINAL REPORT
Finish with: features implemented; every endpoint integrated (method and route); files created or
changed; commands run with their real results (gen-l10n, analyze, tests, builds); screenshots if
available, in English and Arabic; setup instructions (base URLs per device type, how to run); every
unverified assumption; differences found between the handover and the source; remaining gaps and
blocked or planned features (handover section M, including Option B).
```

## Notes for the developer

- Decisions M.1 (instructor workflow in Flutter, manual creation first, PDF-based AI generation planned) and M.9 (Arabic and English, English default) are already built into the prompt.
- Open points that may need the owner: M.11 (deployment URL), M.12 (optional backend change to allow drafts without a schedule), M.13 (whether `.docx` lectures will be accepted alongside PDF), M.14 (AI provider for Option B), M.15 (different default languages in the web and mobile apps).
- Features such as student schedules, results and AI generation need backend work first (handover section M).
