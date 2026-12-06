# AI-Based Exam Proctoring System — Flutter Developer Handover

**Mobile application (Flutter) — implementation specification and handover**

| | |
|---|---|
| Document revision | 1.1 — 2026-10-23 (owner decisions M.1 and M.9 applied) |
| Repository | `https://github.com/mogohar07/ExamProctoring_project` (branch `main`) |
| Backend verified at | commit `1373bae` (backend source unchanged since `f0c11e3`) |
| Evidence | Backend source in `src/`, integration and unit tests in `tests/`, `architecture-proposal.md` Revision 3.10 |
| Companion files | `docs/AI_Exam_Proctoring_Flutter_Implementation_Prompt.md` (Claude Code prompt); `docs/AI_Exam_Proctoring_Frontend_Developer_Handover.pdf` (React handover) |
| Audience | The Flutter developer (working with Claude Code) and the project owner |

## Change history

| Revision | Date | Change |
|---|---|---|
| 1.0 | 2026-10-23 | First version, written from the repository at `1373bae` and the owner decisions recorded up to that date. |
| 1.1 | 2026-10-23 | Owner decisions applied. **M.1:** Flutter keeps the full instructor workflow (Login → Create Exam → Set Schedule → Publish Exam → Follow Up); Create Exam offers Option A, manual creation (implement first), and Option B, PDF-based AI generation (planned only). **M.9:** Arabic and English with RTL/LTR, English as the default. New or rewritten: B.2, C.10 localization, D.7 and D.13–D.22 instructor workflow and settings, E.8 planned AI contract, L Phase 9, M.12–M.15. Backend contracts unchanged. |

## How to read this document

Every feature and endpoint carries one of these labels:

| Label | Meaning |
|---|---|
| [IMPLEMENTED] | Exists in the backend source and is covered by passing automated tests. Safe to build against. |
| [PLANNED] | Designed in `architecture-proposal.md` but **not implemented**. Do not build screens that call it. |
| [BLOCKED] | Waits for an unresolved architecture decision before it can even be designed in detail. |
| [PROPOSED] | A new requirement or a contract suggested in this document. Needs owner approval and backend work. |
| [OUT OF SCOPE] | Not part of the Flutter app. |
| [DECISION] | The owner must decide before the developer proceeds with that item. |
| [RECOMMENDATION] | Mobile implementation advice; not a backend contract. |
| [UNVERIFIED] | Could not be confirmed from the repository. |

**How this document was produced.** Routes, fields, messages, status codes and rules were read from the backend source: the controllers in `src/ExamProctoring.Api/Controllers/`, the DTOs, validators and services in `src/ExamProctoring.Application/`, the entities in `src/ExamProctoring.Domain/`, error handling in `src/ExamProctoring.Api/Errors/` and `src/ExamProctoring.Api/Authorization/`, and the configuration files. Behaviour was cross-checked against the integration tests in `tests/ExamProctoring.IntegrationTests/`. The last full test run (955 tests, at `f0c11e3`) passed; it was not re-run for this document, and no backend code has changed since.

**Limitations.** No Flutter project exists in the repository, and Flutter is not installed on the machine that wrote this document, so no Flutter code was compiled or run. The API was probed live only with `GET /health` and an empty login request. The original requirements PDF could not be rendered; the requirements summary relies on §1 of `architecture-proposal.md`.

---

## Scope decisions at a glance

| Topic | Current position | Status |
|---|---|---|
| Who takes exams | Students take exams on the **web exam app**, never in Flutter (architecture §3.1: Flutter "never takes exams"). | Confirmed |
| Student features in Flutter | Sign-up, sign-in, profile, change password are implemented. Exam schedule, exam info and results are **not implemented** (blocked by §2.4 and Phase 4). | Confirmed scope; limited backend |
| Admin features in Flutter | Architecture §3.1 assigns admin screens to Flutter; on 2026-10-23 the owner excluded admin screens from React, so **Flutter is the only planned admin client**. All six account-management endpoints exist. | Confirmed |
| Instructor exam management | **Decided (M.1, 2026-10-23): Flutter keeps the full instructor workflow** — Login → Create Exam → Set Schedule → Publish Exam → Follow Up. The React Instructor Dashboard offers overlapping features; it does not remove them from Flutter. | Confirmed |
| Create Exam methods in Flutter | **Option A, manual creation:** backend implemented; **implement first**. **Option B, PDF-based AI generation** (upload a lecture PDF, choose difficulty and number of questions, review and approve AI suggestions): **planned only** — no upload, extraction or AI endpoint exists. | A [IMPLEMENTED] in backend; B [PLANNED] |
| Instructor first-login password change | Implemented for every client; architecture §3.1 lists it under Flutter. | Confirmed |
| Arabic / English | **Decided (M.9, 2026-10-23):** both languages, RTL for Arabic, LTR for English, user-selectable, **English is the default** in Flutter (C.10). | Confirmed |
| Follow Up (results, reports) | Exam status, phase, details and questions are available; results, grades, integrity and collusion reports are **not implemented**. | Partly [IMPLEMENTED], rest [PLANNED] |
| Prepared-exam file import (third method) | Assessed on 2026-10-23 for the React dashboard only; not part of the Flutter decisions. | [PROPOSED], not implemented |

---

## A. Project overview

### A.1 Purpose

The AI-Based Exam Proctoring System gives universities a controlled environment for exams: identity verification, AI proctoring in the browser, randomized exams, automatic grading where possible, AI question generation, an integrity score and a collusion report (architecture §1). Actors are **Student**, **Instructor**, **Administrator** and the AI proctoring module (a system actor).

### A.2 System architecture

| Component | Role | Status |
|---|---|---|
| ASP.NET Core Web API (one deployable) | All business rules: authentication, account-status gate, role and ownership checks, exams, questions, publication; later attempts, grading, proctoring, analysis | [IMPLEMENTED] through Phase 2 Step 2.4 |
| SQL Server (EF Core) | System of record; reached only by the API | [IMPLEMENTED] |
| React web application | Instructor Dashboard (owner decision 2026-10-23) and student sign-up; a draft exists, never built | Draft, unverified |
| Web exam app (student exam taking) | Login, face enrollment, identity check, lockdown, exam taking, in-browser detectors | [PLANNED] Phases 4–5 |
| **Flutter mobile app** (this document) | Student account and information features, the instructor exam workflow (manual creation first, PDF-based AI generation later), admin account management; Arabic and English | **Not started** — no project exists |
| Background worker, file storage, LLM, face recognition | AI generation, post-exam analysis, lectures, face references | [PLANNED] Phases 3–6 |

```
 Flutter app ─┐
              ├── HTTPS JSON + JWT bearer ──> ASP.NET Core Web API ──> SQL Server
 React web  ──┘                                 (controllers -> services -> EF Core)
```

The Flutter app talks **only** to the Web API. It never connects to SQL Server directly and holds no database credentials.

### A.3 The Flutter app compared with the other clients

| Concern | Flutter app | React website | API |
|---|---|---|---|
| Student exam taking | Never | Web exam app (planned) | Attempts module (planned) |
| Student sign-up | Yes | Yes (owner decision) | `POST /api/auth/register` |
| Student schedule, info, results | Yes, when the API exists | No | `me/exams`, `me/results` (planned) |
| Instructor exam management (manual) | **Yes** (M.1) | Yes (Instructor Dashboard) — overlapping | Implemented; both clients use the same endpoints |
| Instructor PDF-based AI generation | Yes, **planned** (Option B) | Assessed only | Not implemented (Phase 3) |
| Languages | Arabic and English, English default | Arabic and English, Arabic default | Error and validation messages in English only (C.10) |
| Admin account management | Yes (only admin client) | No (owner decision) | Implemented |
| Security boundary | Never — UI checks are convenience only | Never | **Always**: every request is checked |

### A.4 Actors and responsibilities

| Actor | Responsibilities relevant to Flutter |
|---|---|
| Student | Signs up (account is Active immediately, D8), signs in, sees own profile, changes password. Later: own exam schedule, exam info and released grades. |
| Instructor | Account created by an admin with a temporary password (D9, D18); must change it at first sign-in. Creates, schedules, publishes and follows up own exams from the mobile app (no co-instructors). |
| Administrator | First admin is seeded from server configuration (D20). Creates instructors, issues temporary passwords, deactivates and reactivates Student and Instructor accounts. Cannot manage Admin accounts (D21) and has no access to exam data. |

### A.5 Verified technology stack

| Item | Verified value | Source |
|---|---|---|
| Backend framework | ASP.NET Core Web API on .NET 10, SDK `10.0.402` | `global.json`, `Directory.Build.props` |
| Data access | EF Core 10 with SQL Server; migrations applied manually, never at startup | `Directory.Packages.props`, `Program.cs` |
| Identity | ASP.NET Core Identity (no cookies) + JWT bearer (HS256) + rotating refresh tokens stored hashed | `Infrastructure/Identity/*`, `AuthService.cs` |
| Validation | FluentValidation 12.2.0 | `Directory.Packages.props` |
| Errors | RFC 9457 ProblemDetails with a `code` extension | `Api/Errors/ErrorResults.cs` |
| API docs | `/openapi/v1.json` and Swagger UI `/swagger`, Development only, no Authorize button | `Program.cs` |
| Flutter | **No Flutter project exists.** SDK and package versions are not pinned anywhere; use the current stable Flutter release and record versions in `pubspec.lock`. | Repository search: no `pubspec.yaml`, no `.dart` files |

---

## B. Scope and feature matrix

Paths in the endpoint column are relative to the API base URL.

### B.1 Student

| Feature | Flutter screen / workflow | Backend endpoint | Status | Dependencies / gaps |
|---|---|---|---|---|
| Create a student account | Sign-up (D.3) | `POST /api/auth/register` | [IMPLEMENTED] | None. Returns no tokens; sign in afterwards. |
| Sign in | Sign-in (D.2) | `POST /api/auth/login` | [IMPLEMENTED] | — |
| Stay signed in | Session restore (D.1) | `POST /api/auth/refresh` | [IMPLEMENTED] | Refresh tokens rotate (F.4). |
| Sign out | Menu action | `POST /api/auth/logout` | [IMPLEMENTED] | — |
| View own profile | Profile (D.5) | `GET /api/auth/me` | [IMPLEMENTED] | Read-only: id, full name, email, role. |
| Change password | Change password (D.4) | `POST /api/auth/change-password` | [IMPLEMENTED] | — |
| Edit name or email | — | none | Not available | No endpoint and no requirement. |
| Forgot / reset password | — | none | [PLANNED] (D17) | Workflow and email provider undecided (§6.11). |
| Upcoming exams and schedule (FR-14) | My exams (D.12) | `GET me/exams` | [BLOCKED] §2.4 | No endpoint. Depends on how students are matched to exams. |
| Exam information without taking it (FR-16) | Exam info (D.12) | `GET me/exams/{id}` | [BLOCKED] §2.4 | No endpoint. |
| Previous grades (FR-15) | My results (D.12) | `GET me/results` | [PLANNED] Phase 4 | No attempts or results exist yet. |
| Face enrollment | — | — | [OUT OF SCOPE] | Done in the web exam app (architecture §2.2). |
| Take an exam | — | — | [OUT OF SCOPE] | Web exam app only. |

### B.2 Instructor

The confirmed instructor workflow (M.1) is **Login → Create Exam → Set Schedule → Publish Exam → Follow Up** (D.7).

| Workflow step / feature | Flutter screen / workflow | Backend endpoint | Status | Dependencies / gaps |
|---|---|---|---|---|
| 1. Login; forced password change after a temporary password | Sign-in, Change password | `POST /api/auth/login`, `POST /api/auth/change-password` | [IMPLEMENTED] | — |
| 2. Create Exam — choose the method | Method choice (D.14) | — (client only) | Client feature | Option B shown as "coming later" until its backend exists |
| 2A. Option A: manual creation — exam details | Exam details step (D.15) | sent with `POST /api/exams` at step 3 | [IMPLEMENTED] backend; **implement first** | The API needs the schedule when the exam is created (M.12) |
| 2A. Option A: add, review, edit, delete questions and answers (MCQ, Essay) | Questions step and review (D.16) | `POST /api/exams/{examId}/questions`, `GET` same, `PUT`/`DELETE /api/questions/{id}` | [IMPLEMENTED] | Questions can only be stored after the exam exists (M.12) |
| 2B. Option B: upload a lecture PDF, choose difficulty and number of questions, AI generates suggestions, review and approve | AI generation steps (D.17) | `lectures`, `lectures/{id}/generations`, `generations/{id}`, `generated-questions/{id}/approve` … (design only, E.8) | [PLANNED] Phase 3 — **not implemented** | No upload, text extraction, AI provider or endpoint exists; LLM provider undecided (M.14) |
| 2B. Word (`.docx`) lectures | — | same planned endpoints | [PLANNED], separate capability | The architecture also allows `.docx` (FR-08); the confirmed Flutter flow is PDF — discrepancy reported in M.13 |
| 3. Set Schedule (date, start time, duration) | Schedule step (D.18) | `POST /api/exams` (new exam) or `PUT /api/exams/{id}` (change) | [IMPLEMENTED] | Start in the future; 1–360 minutes |
| 4. Publish Exam | Publish step / exam details (D.19) | `POST /api/exams/{id}/publish` | [IMPLEMENTED] | At least one valid question; before the start |
| 5. Follow Up — exam list, status, phase, details, questions | Exam list, Exam details (D.20, D.21) | `GET /api/exams`, `GET /api/exams/{id}`, `GET /api/exams/{examId}/questions` | [IMPLEMENTED] | — |
| 5. Follow Up — edit, unpublish, cancel or delete before the start | Exam details actions (D.21) | `PUT`/`DELETE /api/exams/{id}`, `POST …/unpublish`, `POST …/cancel` | [IMPLEMENTED] | Rules in H.6 |
| 5. Follow Up — results, essay marking, results release (FR-06) | — | `exams/{id}/results`, … (design only) | [PLANNED] Phase 4 | No attempts or results exist |
| 5. Follow Up — integrity score and collusion reports (FR-11, FR-12) | — | design only | [PLANNED] Phase 6 | — |
| Identity-verification override | — | design only | [PLANNED] Phase 4 | — |
| Import a prepared exam file (PDF/Word) | — | none | [PROPOSED] (React assessment only) | Not part of the Flutter decisions |

### B.3 Administrator

| Feature | Flutter screen / workflow | Backend endpoint | Status | Dependencies / gaps |
|---|---|---|---|---|
| Sign in | Sign-in | `POST /api/auth/login` | [IMPLEMENTED] | — |
| List Student and Instructor accounts, filter by role and status, paging | Accounts (D.8) | `GET /api/admin/accounts` | [IMPLEMENTED] | No search by name or email (M.6). |
| Account details | Account details (D.9) | `GET /api/admin/accounts/{id}` | [IMPLEMENTED] | — |
| Create an instructor (temporary password shown once) | Create instructor (D.10) | `POST /api/admin/instructors` | [IMPLEMENTED] | — |
| Issue a temporary password | Account details action (D.11) | `POST /api/admin/accounts/{id}/temporary-password` | [IMPLEMENTED] | — |
| Deactivate / reactivate | Account details actions (D.11) | `POST /api/admin/accounts/{id}/deactivate`, `/reactivate` | [IMPLEMENTED] | — |
| Review face references | — | designed | [PLANNED] Phase 4 | — |
| Manage Admin accounts | — | none | Not available by design (D21) | — |
| Edit the warning-limit setting | — | none | [PLANNED] later (D26) | Today a server configuration value. |

---

## C. Mobile application architecture

### C.1 Principles

- The **API is the security boundary**. The app checks roles only to show the right screens.
- Build **only** what has an implemented endpoint. Unimplemented features appear at most as clearly labelled "not available yet" notices.
- Keep the first release small: one HTTP client, one auth/session service, typed models, a router with guards, and feature screens.

### C.2 Recommended folder layout [RECOMMENDATION]

Location: a new `mobile/` folder at the repository root (separate from `src/`, the .NET backend, and `frontend/`, the React app).

```
mobile/
  pubspec.yaml  analysis_options.yaml  README.md
  lib/
    main.dart                     # reads environment, creates ProviderScope, runs App
    app/
      app.dart                    # MaterialApp.router, theme, localization
      router.dart                 # go_router routes + redirect (auth and role guards)
      env.dart                    # API_BASE_URL from --dart-define
    core/
      network/
        api_client.dart           # Dio instance, base URL, timeouts, JSON
        auth_interceptor.dart     # bearer header, single-flight refresh, retry once
        problem_details.dart      # parses application/problem+json
        api_exception.dart        # typed error: status, code, detail, fieldErrors, kind
      storage/
        token_storage.dart        # refresh token in secure storage
      widgets/                    # loading, empty, error, confirm dialog, form fields
      utils/                      # date/time formatting and offset conversion
    features/
      auth/
        data/                     # auth_api.dart, DTO models
        application/              # session_controller.dart (Riverpod)
        presentation/             # sign_in, sign_up, change_password, profile screens
      student/
        presentation/             # student home with "not available yet" notices
      admin/
        accounts/                 # data / application / presentation
      instructor/
        exams/                    # list, details, follow-up actions
        create_exam/              # method choice + Option A wizard (details, questions, review, schedule, publish)
        questions/                # question editor reused by the wizard and by exam details
        ai_generation/            # Option B placeholder only until the backend exists (D.17)
      settings/                   # language selection (C.10)
    l10n/
      app_en.arb                  # English strings (template, default)
      app_ar.arb                  # Arabic strings (same keys)
  l10n.yaml                       # gen-l10n configuration
  test/                           # mirrors lib/
  integration_test/               # optional, against a running backend
```

Layers inside each feature:

| Layer | Holds | Talks to |
|---|---|---|
| presentation | Widgets, screens, form state | application |
| application | Riverpod notifiers / controllers, UI state, use-case logic | data |
| data | API wrappers (one class per controller), DTO models, mapping | `core/network` |

### C.3 State management: Riverpod [RECOMMENDATION]

Use **Riverpod** (`flutter_riverpod`, without code generation at first).

- It provides dependency injection and state in one tool, so no separate service locator is needed.
- Providers can be overridden in tests (fake API, fake token storage) without changing app code.
- `AsyncValue` maps directly onto the loading / data / error states every screen needs.
- State is independent of the widget tree, which suits a session that must be read by the router, the HTTP interceptor and screens.

Bloc is an acceptable alternative if the developer already knows it; do not mix both.

### C.4 Navigation and route protection

- Use **go_router** with a top-level `redirect` driven by the session state:
  - no session → `/sign-in` (except `/sign-up`);
  - `mustChangePassword == true` → `/change-password` only;
  - role decides the home route: Student `/student`, Instructor `/instructor`, Admin `/admin`;
  - a route for another role → that role's home.
- `refreshListenable` (or an equivalent Riverpod listener) re-runs the redirect when the session changes (sign-in, sign-out, forced change done).
- The backend still answers 403 for a wrong role; treat that as "not allowed" (F.6).

### C.5 API client, serialization and models

- One `Dio` instance with `baseUrl`, JSON content type, connect/receive timeouts (G.8), and two interceptors: auth (F.3–F.5) and optional debug logging that **never prints headers or bodies of auth requests**.
- One small API class per backend controller: `AuthApi`, `AdminAccountsApi`, `ExamsApi`, `QuestionsApi`.
- DTO classes mirror the backend exactly (Section E/H). Keep enums as Dart enums with explicit string mapping; treat unknown values as an error, not a crash.
- **Code generation:** worthwhile but optional. About 20 DTOs are needed; `json_serializable` saves boilerplate and avoids field-name typos. Hand-written `fromJson`/`toJson` is acceptable for the first release. `freezed` is not needed.

### C.6 Configuration by environment

- Pass the API base URL at build time: `--dart-define=API_BASE_URL=http://10.0.2.2:5168`. Read it once in `env.dart`; fail fast with a clear message if it is missing.
- Optionally use `--dart-define-from-file=env/dev.json` (gitignored per developer). Commit only an `env/example.json` with placeholders.
- No secrets exist on the client: the app needs only the base URL.

### C.7 Reusable widgets and form validation

- Shared widgets: `LoadingView`, `EmptyView`, `ErrorView` (with retry), `ConfirmDialog` (danger style for irreversible actions), `AppTextField` (label, error text, obscure toggle for passwords), `PasswordPolicyHint`.
- Client-side validators mirror the server rules in Section H so most mistakes are caught early; server `errors` are still mapped to the fields (G.7).

### C.8 Error handling and logging

- Convert every failure into `ApiException { kind: http | network | timeout | cancelled, status, code, detail, fieldErrors }`.
- Never log passwords, temporary passwords, access tokens or refresh tokens. Never show `detail` of a 5xx response (it may contain internal text in Development).
- Use `debugPrint`/`dart:developer` logging in debug builds only; crash reporting is optional and out of scope for the first release.

### C.9 Essential versus optional

| Essential for the first release | Optional / later |
|---|---|
| Dio client + auth interceptor, secure refresh-token storage, session controller, go_router guards, typed DTOs, sign-in / sign-up / change password / profile, **instructor workflow with Option A manual creation** (create, questions, review, schedule, publish, follow up), admin account screens, **Arabic and English with RTL/LTR from the start** (C.10), error and loading states, unit and widget tests | `json_serializable` code generation, `integration_test` suite, crash reporting, offline caching, dark theme. **Option B PDF-based AI generation: a later phase, only after the backend implements it** (L, Phase 9) |

### C.10 Localization: Arabic and English (decided, M.9)

| Topic | Requirement |
|---|---|
| Languages | English (`en`, left-to-right) and Arabic (`ar`, right-to-left). |
| Default | **English** on first launch. *Discrepancy to note:* the React handover makes Arabic the default for the website; that decision was scoped to React, and no requirement sets a default for the mobile app, so Flutter follows the owner's instruction (English). Reported in M.15. |
| Switching | A language setting in a Settings screen (reachable from the profile menu) and a compact language switch on the Sign-in and Sign-up screens. Switching applies immediately to the whole app, keeps the current screen and any typed form input, and does not affect the session. |
| Persistence | Store only the language code (`en` or `ar`) with `shared_preferences`. It is not sensitive; never store tokens there. If nothing is stored, use English. |
| Mechanism | Flutter's built-in localization: `flutter_localizations`, `intl`, ARB files `lib/l10n/app_en.arb` (template) and `app_ar.arb` with identical keys, generated with `flutter gen-l10n` (`generate: true` in `pubspec.yaml`). `MaterialApp.locale` comes from the language setting; `supportedLocales` = `en`, `ar`. |
| Direction | Setting the Arabic locale makes Flutter lay out right-to-left automatically. Use direction-aware widgets and values: `EdgeInsetsDirectional`, `AlignmentDirectional`, `PositionedDirectional`, `start`/`end` instead of `left`/`right`. Mirror directional icons (back/next arrows); never mirror numbers, clock times, emails or code. |
| What must be localized | Every user-facing string: navigation and app bars, buttons, form labels and hints, client-side validation messages, status and phase names (Draft, Published, Cancelled, Upcoming, Open, Closed, Active, Deactivated, roles, MCQ/Essay), dialogs and confirmations, empty/loading/error/offline states, snackbars, and the friendly error texts of Appendix B. No hard-coded user-facing strings in widgets. |
| Server messages | The API returns `detail` and field messages **in English only**. Show localized text for known `code` values and known field rules. When the server sends a message the app cannot map (for example a publish refusal naming question N), show the English text as is, inside an LTR text direction so it reads correctly in an Arabic screen. |
| User content | Exam titles, descriptions, question and option text are shown exactly as entered; give such text fields and labels `TextDirection` based on their content (for example with `intl`'s `Bidi.detectRtlDirectionality`) so mixed Arabic/English content reads correctly. |
| Dates and numbers | Format with `intl` (`DateFormat`, `NumberFormat`) using the active locale and the device time zone; show the time-zone name near the schedule. Inputs for marks and duration accept Western digits, as the API expects; convert Arabic-Indic digits typed by the user before validation [RECOMMENDATION]. |
| Fonts | The platform fonts on Android and iOS support Arabic. A bundled font (for example Noto Naskh Arabic) is optional. |
| Testing | Widget tests run each main screen in both locales and assert `Directionality` (`TextDirection.rtl` for `ar`); a test fails if a key is missing from either ARB file. |

---

## D. Screen-by-screen specification

Common rules for every screen:

- **Loading:** show a progress indicator; disable submit buttons while a request runs (prevents double submissions).
- **Empty:** a short message and, where useful, the next action.
- **Error:** the mapped message (G.7) and a retry button for loads; field errors under fields for forms.
- **Offline / timeout:** "Cannot reach the server. Check your connection and try again." with retry (G.8).

### D.1 Splash / session restore — all roles

- **Purpose:** decide where to go when the app starts.
- **Actions:** read the refresh token from secure storage. None → Sign-in. Present → `POST /api/auth/refresh`.
  - 200 → store the new tokens, route by role and `mustChangePassword`.
  - 401/403 → delete the stored token, go to Sign-in (show the 403 `detail`, for example a deactivated account).
  - Network error → show an error with retry and a "Sign in again" option; do not delete the token.
- **Acceptance:** a user with a valid stored session lands on their home without typing a password; an expired or revoked session lands on Sign-in.

### D.2 Sign in — anonymous

- **Fields:** Email (required), Password (required, obscured with a show/hide toggle).
- **API:** `POST /api/auth/login` → `TokenResponse`.
- **Success:** keep the access token in memory, store the refresh token securely, then route: `mustChangePassword` → Change password; else the role's home.
- **Errors:** 400 (field messages), 401 `invalid_credentials` / `account_locked`, 403 `account_deactivated` / `temporary_password_expired`, 429 (wait a minute). Show `detail`; never retry automatically.
- **Navigation:** link to Sign up.
- **Acceptance:** wrong password shows "The email or password is incorrect."; five wrong passwords lock the account for 15 minutes and show the locked message.

### D.3 Sign up (student) — anonymous

- **Fields:** Full name, Email, Password, Confirm password — exactly the four backend fields. No university, role or student-ID field (D11, D12).
- **Validation (mirrors the server):** full name required, at most 150 characters after trimming, no control characters; email required and valid (E.2); password at least 8 characters with an upper-case letter, a lower-case letter and a digit; confirm password equal to password.
- **API:** `POST /api/auth/register` → 201 `{ id, fullName, email, role }` — **no tokens**.
- **Success:** clear both password fields; show "Your account has been created. You can now sign in." with a button to Sign in (pre-fill the email). Do not sign in automatically. [RECOMMENDATION]
- **Errors:** 400 field messages (`password` may carry several policy messages); 409 `duplicate_account` on the email field; 429.
- **Acceptance:** the request body contains exactly the four fields; a duplicate email shows "An account with this email already exists."

### D.4 Change password — any signed-in role

- **Purpose:** voluntary change, or the **forced** change after a temporary password (all other screens are unreachable until done).
- **Fields:** Current password, New password, Repeat new password (the repeat is client-only; the API has no confirmation field).
- **API:** `POST /api/auth/change-password` → new `TokenResponse`. Replace both tokens; every other session of the account is ended by the server.
- **Errors:** 400 with field messages, for example `currentPassword`: "The current password is incorrect.", `newPassword`: "The new password must be different from the current password." or policy messages; 401 `account_locked` after too many wrong current passwords; 401 `token_invalid` → sign-in.
- **Acceptance:** after a forced change the user lands on their home and `mustChangePassword` is false.

### D.5 Profile — any signed-in role

- **Data:** full name, email, role (from `GET /api/auth/me`, or from the `user` object of the last token response).
- **Actions:** Change password, Settings and language (D.13), Sign out (`POST /api/auth/logout` with the refresh token; clear local state even if the call fails).
- **Acceptance:** sign out returns to Sign-in and the stored refresh token is gone.

### D.6 Student home — Student

- **Content today:** greeting, profile shortcut, and an information card: "Your exam schedule and results will appear here when this feature is available." [RECOMMENDATION] No exam data exists for students (B.1).
- **Acceptance:** no network call other than auth endpoints is made from student screens.

### D.7 Instructor workflow overview — Instructor (decided, M.1)

```
Login ──> Create Exam ──> Set Schedule ──> Publish Exam ──> Follow Up
            │
            ├── Option A: Manual creation      [backend implemented — build first]
            │     details -> questions and answers -> review
            └── Option B: PDF-based AI generation  [PLANNED — do not build yet]
                  upload lecture PDF -> difficulty + number of questions
                  -> AI suggestions -> review and approve
```

- **Instructor home** is the Follow Up exam list (D.20) with a prominent "Create exam" action.
- **Important backend constraint (M.12):** `POST /api/exams` requires the start time and duration when the exam is created, and questions can only be stored once the exam exists. To keep the confirmed order without changing the backend, the Option A wizard keeps the details and questions **in the app** until the Set Schedule step, then saves everything (D.18). This is the recommended approach for the first release.
- Exams created on the React dashboard appear in Flutter and vice versa: both clients use the same API and the same data.

### D.8 Accounts (list) — Admin

- **API:** `GET /api/admin/accounts?role=&status=&page=&pageSize=`.
- **Controls:** role filter (All, Student, Instructor), status filter (All, Active, Deactivated), paging (default page size 20, maximum 100; infinite scroll or next/previous). Sorted by creation date, newest first (fixed).
- **Item shows:** full name, email, role, status badge, "locked" badge when `isLockedOut`, "must change password" badge.
- **Empty:** "No accounts match these filters." **Acceptance:** filters map to query parameters exactly; a page past the end shows the empty state with the real total.

### D.9 Account details — Admin

- **API:** `GET /api/admin/accounts/{id}` → the 12 fields of E.3.
- **Shows:** all fields, times in local time; status reason and status-change time when present; temporary-password expiry when set.
- **Actions:** Issue temporary password; Deactivate (when Active); Reactivate (when Deactivated).
- **Errors:** 404 `account_not_found` (also for Admin accounts, the caller's own account and malformed ids) → "Account not found" and back to the list.

### D.10 Create instructor — Admin

- **Fields:** Full name, Email (same rules as sign-up).
- **API:** `POST /api/admin/instructors` → 201 with `temporaryPassword` and `temporaryPasswordExpiresAt`.
- **Success:** a one-time result screen showing the temporary password with a copy button and its expiry (72 hours by default); a warning that it cannot be shown again. Do not cache it, log it or keep it after leaving the screen. Optionally block screenshots on this screen (Android `FLAG_SECURE`). [RECOMMENDATION]
- **Errors:** 400 field messages; 409 `duplicate_account`.

### D.11 Account actions — Admin

| Action | Confirmation | API | Result |
|---|---|---|---|
| Issue temporary password | "The user's current password stops working and all their sessions end." | `POST /api/admin/accounts/{id}/temporary-password` (no body) | 200 → one-time password screen (as D.10). The account status does not change; a lockout is cleared. |
| Deactivate | Reason field, required, 1–500 characters after trimming | `POST /api/admin/accounts/{id}/deactivate` `{ "reason": "..." }` | 204 → reload details. The user is signed out everywhere. |
| Reactivate | Optional reason, at most 500 characters | `POST /api/admin/accounts/{id}/reactivate` `{ "reason": "..." }` or no body | 204 → reload details. |

- **Errors:** 409 `account_status_unchanged` ("The account is already deactivated." / "The account is already active.") → show and reload; 404; 400 for the reason.

### D.12 Student exam schedule, exam info, results — Student

[BLOCKED] / [PLANNED]. **Do not build** until the endpoints in M.2–M.4 exist. Keep the D.6 notice instead.

### D.13 Settings and language — all roles

- **Purpose:** choose the app language (C.10).
- **Actions:** select English or العربية; the change applies immediately and is remembered on the device.
- **Also available:** a compact language switch on Sign-in and Sign-up.
- **Acceptance:** after switching to Arabic, every screen is right-to-left and translated; after a restart the chosen language is kept; a first launch shows English.

### D.14 Create Exam — choose the method — Instructor

- **Purpose:** step 2 of the workflow. The instructor picks exactly one method for this exam.
- **Shows:** two cards.
  - **Manual creation** — enabled. Leads to D.15.
  - **Generate from a lecture PDF (AI)** — shown **disabled** with the label "Coming later", until the backend implements it (D.17). [RECOMMENDATION] Do not call any endpoint from it.
- **Acceptance:** only the manual path can be started; the AI card makes no network call.

### D.15 Option A, step 1: exam details — Instructor

- **Fields:** Title (required, at most 200 characters after trimming), Description (optional, at most 2000).
- **Nothing is sent yet** (M.12): the values stay in the wizard state.
- **Navigation:** Next → D.16. Back or close → confirm "Discard this exam?" if anything was typed.

### D.16 Option A, step 2: questions, answers and review — Instructor

- **Question editor:** Type (MCQ or Essay), Text (1–4000), Marks (> 0, ≤ 9999.99, at most 2 decimals), Model answer (optional, ≤ 4000). For MCQ: options (at least 2; the server maximum is 8 by default and is not exposed, so do not hard-block at 8 — show the server message if exceeded), exactly one marked correct (radio buttons), no repeated text (compared trimmed and case-insensitively), each 1–1000 characters. Essay: no options.
- **Review list:** all questions in order with type, marks, text, options (correct one marked with text, not colour only) and model answer; total marks; edit and delete each; add more.
- **Validation:** client-side rules mirror E.5 so that saving at D.18 rarely fails. At least one question is needed to continue (publication requires it).
- **Navigation:** Next → Set Schedule (D.18).
- **Acceptance:** the instructor can add, edit, delete and review questions before scheduling; invalid questions cannot be continued with.

### D.17 Option B: PDF-based AI generation — Instructor — [PLANNED], do not build

The intended flow (owner decision M.1), to be built only after the backend's Phase 3 exists:

1. Upload a lecture **PDF** from the device.
2. Choose the **difficulty** (the architecture designs Easy, Medium, Hard) and the **number of questions**.
3. The server extracts the text and the AI generates proposed questions (designed as an asynchronous job with status Pending, Processing, Completed or Failed; the app polls).
4. The instructor reviews each suggestion: edit, approve or reject. Only approved suggestions become exam questions; unapproved AI output never reaches students.
5. Continue with Set Schedule (D.18) and Publish (D.19).

- **Planned backend contract:** design only, E.8. It may change when implemented; re-verify against the source before building.
- **Not available today:** no upload endpoint, no multipart handling, no text extraction, no AI provider, no generation endpoints (verified: no `IFormFile`, no document or AI packages in the backend).
- **Open points:** LLM provider and costs (M.14); `.docx` lectures, which the architecture also allows (M.13); maximum number of questions per request; the designed generation request is tied to an existing exam, which interacts with M.12.
- **Do not add** a file picker package or upload code until this phase starts.

### D.18 Set Schedule — Instructor

- **Fields:** Date and start time (local time, shown with the device time zone; must be in the future), Duration in minutes (1–360). The end time is shown as start + duration.
- **Saving a new exam (Option A).** Update 2026-10-25: prefer one request, `POST /api/exams/with-questions` with the exam fields and all questions (all or nothing, status Draft; questions may have `marks: null`); see `docs/API_Draft_Exams_and_Optional_Marks.md`. The per-question sequence below still works:
  1. `POST /api/exams` with `{ title, description, startsAt, durationMinutes }`, `startsAt` sent as UTC with `Z` (G.6). → 201 with the exam (status Draft).
  2. `POST /api/exams/{examId}/questions` for each question **in order**. Track which local questions were saved.
  3. Success → Publish step (D.19).
- **Partial failure:** the exam already exists as a Draft. Keep the unsaved questions in the wizard, show the server's field errors on the failing question, let the instructor fix and retry **only the unsaved ones**. After a network error on a question request, first reload `GET /api/exams/{examId}/questions` to see whether it was stored, then continue (never blindly re-send, to avoid duplicates).
- **Changing the schedule later** (Follow Up): `PUT /api/exams/{id}` with all four fields; send the original `startsAt` string unchanged if the user did not change it. Allowed only while the exam is Draft or Published and its phase is Upcoming.
- **Errors:** 400 "Start time must be in the future." (for example if the wizard stayed open too long) → stay on this step; other field errors as in E.4.

### D.19 Publish Exam — Instructor

- **Shows:** a summary — title, start, end, duration, number of questions, total marks.
- **Actions:** **Publish** (confirmation dialog: "Students will be able to see this exam when student access is available." [RECOMMENDATION]) → `POST /api/exams/{id}/publish` → 200 → exam details (D.21). **Save as draft** → exam details without publishing.
- **Errors:** 409 `exam_not_publishable` with a readable `detail` (for example "The exam has no questions.", "Question 2 needs exactly one correct option.", "The start time has passed.") → show it, reload the exam, offer to fix.
- **Acceptance:** after publishing, the status shows Published with the published time.

### D.20 Follow Up: exam list (instructor home) — Instructor

- **API:** `GET /api/exams?status=&page=&pageSize=` (own exams only; default page size 10, maximum 100; sorted by start time, newest first; fixed).
- **Item shows:** title, start (local time), duration, status badge (Draft, Published, Cancelled), phase badge (Upcoming, Open, Closed).
- **Actions:** filter by status, paging or infinite scroll, pull to refresh, "Create exam" (D.14), open details (D.21).
- **Empty:** "No exams yet" with "Create exam".

### D.21 Follow Up: exam details and actions — Instructor

- **Shows:** title, description, status and phase, start, end, duration, published time, warning limit (read-only), the question list (`GET /api/exams/{examId}/questions`).
- **Actions (rules in H.6):** Edit details and schedule (D.15/D.18 forms in edit mode, `PUT`), manage questions (D.16 editor; `POST`, `PUT /api/questions/{id}`, `DELETE /api/questions/{id}`), Publish (Draft), Unpublish (Published), Cancel exam (Published; **irreversible**), Delete (Draft; **irreversible**). Every action asks for confirmation. Disable editing and lifecycle actions when the phase is not Upcoming (Delete stays for a Draft).
- **Results and reports:** show a section "Results and reports" with the notice "Not available yet" — results, grades, integrity scores and collusion reports are [PLANNED] (Phases 4 and 6) and have no endpoints.
- **Errors:** 409 → show `detail` and reload; 404 → "Exam not found" and back to the list. Never change the status locally without a server response.

### D.22 Not allowed / not available — any role

- Wrong role for a route → that role's home.
- Backend 403 without a `code` → "You do not have access to this feature."

---

## E. Verified API reference

### E.1 Conventions (all endpoints)

- Base path `/api` (health check `/health` is outside it). JSON with **camelCase** names. Enum values are **strings** in responses (`"Draft"`, `"Mcq"`, `"Instructor"`). GUIDs are strings.
- Times are ISO 8601 strings. Responses use UTC (`+00:00`). Requests that carry a time must include an offset (H.5).
- Protected endpoints need `Authorization: Bearer <accessToken>`. On every protected request the server also checks that the account still exists, is Active, has the same security stamp, and (except where noted) has no pending forced password change.
- Errors are ProblemDetails (`application/problem+json`) with `status`, `detail`, a stable `code` (except role failures, 413 and 429) and, for validation, `errors` (field → messages). Field keys are camelCase, including nested keys such as `options[1].text` and `options[2]` (0-based index).
- Unknown ids, malformed ids and other users' resources answer 404 (existence is never revealed).
- Create endpoints return 201 with the body and **no** `Location` header.

Sources: `Api/Controllers/*.cs`, `Api/Errors/ErrorResults.cs`, `Api/Authorization/ProblemDetailsAuthorizationResultHandler.cs`, `Api/Authorization/AuthenticationSetup.cs`.

### E.2 Authentication endpoints — `AuthController` [IMPLEMENTED]

| Method and route | Access | Request | Success |
|---|---|---|---|
| `POST /api/auth/login` | Anonymous; 10 per minute per IP; body ≤ 16 KB | `{ "email", "password" }` | 200 `TokenResponse` |
| `POST /api/auth/refresh` | Anonymous; 30 per minute per IP; body ≤ 16 KB | `{ "refreshToken" }` | 200 `TokenResponse` (new access **and** refresh token) |
| `POST /api/auth/logout` | Bearer; allowed during a forced password change; body ≤ 16 KB | `{ "refreshToken" }` | 204 |
| `POST /api/auth/change-password` | Bearer; allowed during a forced password change; body ≤ 16 KB | `{ "currentPassword", "newPassword" }` | 200 `TokenResponse` |
| `GET /api/auth/me` | Bearer; allowed during a forced password change | — | 200 `{ id, fullName, email, role, mustChangePassword }` |
| `POST /api/auth/register` | Anonymous; 5 per minute per IP | `{ "fullName", "email", "password", "confirmPassword" }` | 201 `{ id, fullName, email, role }` (role always `"Student"`; no tokens) |

**TokenResponse** (`Application/Auth/TokenResponse.cs`):

```json
{
  "tokenType": "Bearer",
  "accessToken": "<JWT>",
  "accessTokenExpiresAt": "2026-10-23T09:15:00+00:00",
  "refreshToken": "<opaque token>",
  "refreshTokenExpiresAt": "2026-10-30T09:00:00+00:00",
  "mustChangePassword": false,
  "user": { "id": "<guid>", "fullName": "Example User", "email": "user@example.edu", "role": "Admin" }
}
```

`role` is one of `"Admin"`, `"Instructor"`, `"Student"`.

**Validation and errors (exact messages from the source):**

| Endpoint | Status / code | Message (`detail` or field) |
|---|---|---|
| login | 400 `validation_failed` | `email`: "Email is required."; `password`: "Password is required." |
| login | 401 `invalid_credentials` | "The email or password is incorrect." (also for unknown emails) |
| login, change-password | 401 `account_locked` | "This account is temporarily locked after too many failed attempts. Try again later." (5 failures → 15 minutes) |
| login, refresh | 403 `account_deactivated` | "This account has been deactivated." |
| login, refresh | 403 `temporary_password_expired` | "The temporary password has expired. Ask an administrator for a new one." |
| refresh | 400 `validation_failed` | `refreshToken`: "Refresh token is required." |
| refresh | 401 `token_invalid` | "The refresh token is invalid or has expired." |
| refresh | 401 `refresh_token_reused` | "This refresh token was already used. The session has been ended; please log in again." (the whole session is revoked) |
| change-password | 400 `validation_failed` | `currentPassword`: "Current password is required." / "The current password is incorrect."; `newPassword`: "New password is required." / "The new password must be different from the current password." / Identity policy messages |
| register | 400 `validation_failed` | `fullName`: "Full name is required." / "Full name must be at most 150 characters." / "Full name must not contain control characters."; `email`: "Email is required." / "Email is not a valid email address."; `password`: "Password is required." + Identity policy messages; `confirmPassword`: "Passwords do not match." |
| register | 409 `duplicate_account` | "An account with this email already exists." (any role, any status) |
| any protected | 401 `token_invalid` | "A valid access token is required." + header `WWW-Authenticate: Bearer` |
| any protected except logout, change-password, me | 403 `password_change_required` | "You must change your password before using this endpoint." |
| login, refresh, register | 429 (no code) | Rate limit |
| token endpoints | 413 (no code) | Body larger than 16 KB |

**Email rule** (`Application/Auth/EmailRules.cs`): after trimming, 1–256 characters; no whitespace, control or invisible format (Unicode Cf) characters; exactly one `@` with text on both sides; the domain contains a dot, does not start or end with `.` or `-`, and has no `..`. Any domain; non-English letters allowed.

**Password policy** (`Infrastructure/Identity/IdentityConfiguration.cs`): at least 8 characters, an upper-case letter, a lower-case letter and a digit; no symbol required.

### E.3 Admin endpoints — `AdminAccountsController` (policy `AdminOnly`) [IMPLEMENTED]

Responses of `accounts`, `accounts/{id}`, `instructors` and `temporary-password` carry `Cache-Control: no-store`. These endpoints manage **Student and Instructor accounts only** (D21). No rate limits (D24).

| Method and route | Request | Success | Errors |
|---|---|---|---|
| `GET /api/admin/accounts` | Query `role` (Student, Instructor; any letter case), `status` (Active, Deactivated), `page` (≥ 1, default 1), `pageSize` (1–100, default 20) | 200 `{ items: [AccountSummary], page, pageSize, totalCount }`, newest first | 400 "Role must be Student or Instructor.", "Status must be Active or Deactivated.", "Page must be 1 or greater.", "Page size must be between 1 and 100." |
| `GET /api/admin/accounts/{id}` | — | 200 `AccountSummary` | 404 `account_not_found` ("The account was not found."): unknown, malformed, Admin, or the caller's own account |
| `POST /api/admin/instructors` | `{ "fullName", "email" }` (same rules as sign-up) | 201 `{ id, fullName, email, role, temporaryPassword, temporaryPasswordExpiresAt }` | 400; 409 `duplicate_account` |
| `POST /api/admin/accounts/{id}/temporary-password` | no body | 200 `{ temporaryPassword, temporaryPasswordExpiresAt }` | 404 |
| `POST /api/admin/accounts/{id}/deactivate` | `{ "reason" }` required, 1–500 after trimming | 204 | 400 "A reason is required." / "The reason must be at most 500 characters."; 404; 409 `account_status_unchanged` "The account is already deactivated." |
| `POST /api/admin/accounts/{id}/reactivate` | `{ "reason" }` optional (≤ 500) or no body | 204 | 400; 404; 409 `account_status_unchanged` "The account is already active." |

**AccountSummary** (`Application/Accounts/AccountSummaryResponse.cs`), exactly these 12 fields:

```json
{
  "id": "<guid>", "fullName": "...", "email": "...", "role": "Instructor",
  "accountStatus": "Active", "mustChangePassword": true,
  "temporaryPasswordExpiresAt": "2026-10-26T09:00:00+00:00",
  "isLockedOut": false, "createdAt": "...", "lastLoginAt": null,
  "statusChangedAt": null, "statusReason": null
}
```

**Side effects (from `AccountAdminService`):** a temporary password sets `mustChangePassword`, clears a lockout, ends every session of the user and leaves the account status unchanged. Deactivation and reactivation record the time, admin and reason, change the security stamp and end every session. Temporary passwords are 16 characters (letters and digits without 0, O, 1, l, I) and expire after `Auth:TemporaryPasswordHours` (72 by default).

### E.4 Exam endpoints — `ExamsController` (policy `InstructorOnly`, own exams) [IMPLEMENTED]

| Method and route | Request | Success | Main errors |
|---|---|---|---|
| `GET /api/exams` | Query `status` (Draft, Published, Cancelled; any letter case; numbers rejected), `page` (≥ 1, default 1), `pageSize` (1–100, default 10) | 200 `{ items: [Exam], page, pageSize, totalCount }`, newest start first | 400 "Status must be Draft, Published or Cancelled.", "Page must be 1 or greater.", "Page size must be between 1 and 100." |
| `POST /api/exams` | `ExamRequest` | 201 `Exam` (status Draft, warning limit from server configuration, 20) | 400 |
| `GET /api/exams/{id}` | — | 200 `Exam` | 404 `exam_not_found` ("The exam was not found.") |
| `PUT /api/exams/{id}` | `ExamRequest` (full replacement of the four fields) | 200 `Exam` | 400; 404; 409 `exam_not_editable` ("The exam can no longer be changed in its current state.") |
| `DELETE /api/exams/{id}` | — | 204 (Draft only, also after its start; deletes questions) | 404; 409 `exam_not_editable` |
| `POST /api/exams/{id}/publish` | no body | 200 `Exam` (Published, `publishedAt` set) | 404; 409 `exam_not_publishable` (H.6) |
| `POST /api/exams/{id}/unpublish` | no body | 200 `Exam` (Draft, `publishedAt` null) | 404; 409 `exam_not_unpublishable` |
| `POST /api/exams/{id}/cancel` | no body | 200 `Exam` (Cancelled, terminal) | 404; 409 `exam_not_cancellable` |

**ExamRequest** (`Application/Exams/ExamRequest.cs`): `{ "title", "description", "startsAt", "durationMinutes" }`. Messages: "Title is required.", "Title must be at most 200 characters.", "Description must be at most 2000 characters.", "Start time is required.", "Start time must be a date and time with a time-zone offset, for example 2026-11-01T09:00:00Z or 2026-11-01T11:00:00+02:00.", "Start time is too far in the future.", "Start time must be in the future.", "Duration is required.", "Duration must be between 1 and 360 minutes." Lengths are counted after trimming. Extra fields (status, warningLimit, publishedAt, id) are ignored.

**Exam** (`Application/Exams/ExamResponse.cs`), exactly these fields: `id`, `title`, `description` (nullable), `startsAt`, `durationMinutes`, `endsAt` (calculated), `status` (Draft, Published, Cancelled), `phase` (Upcoming, Open, Closed; calculated when read), `warningLimit`, `publishedAt` (nullable).

### E.5 Question endpoints — `QuestionsController` (policy `InstructorOnly`, own exams) [IMPLEMENTED]

| Method and route | Request | Success | Main errors |
|---|---|---|---|
| `GET /api/exams/{examId}/questions` | — | 200 `{ items: [Question] }` in position order, not paged | 404 `exam_not_found` |
| `POST /api/exams/{examId}/questions` | `QuestionRequest` | 201 `Question` (appended) | 400; 404; 409 `exam_not_editable` |
| `PUT /api/questions/{id}` | `QuestionRequest` | 200 `Question` (full replacement; new option ids) | 400; 404 `question_not_found` ("The question was not found."); 409 |
| `DELETE /api/questions/{id}` | — | 204 (later positions move up) | 404; 409 `exam_not_editable` (also "A published exam must keep at least one question.") |

> **Update 2026-10-25:** questions of a Draft exam may have no marks (`marks: null`), publishing requires them, and `POST /api/exams/with-questions` saves a reviewed exam and its questions as a Draft in one request. See `docs/API_Draft_Exams_and_Optional_Marks.md`; it overrides this document where they differ.

**QuestionRequest:** `{ "type": "Mcq" or "Essay", "text", "marks", "modelAnswer", "options": [ { "text", "isCorrect" } ] }` (a missing `isCorrect` means false; `marks` may be `null` or missing only while the exam is a Draft). Messages: "Type is required.", "Type must be Mcq or Essay.", "Text is required.", "Text must be at most 4000 characters.", "Marks are required for a question of a published exam." (missing marks on a Published exam), "Marks must be greater than 0.", "Marks must be at most 9999.99.", "Marks can have at most 2 decimal places.", "Model answer must be at most 4000 characters.", "An MCQ question needs at least 2 options.", "An MCQ question can have at most N options." (N = server setting `Exams:MaxMcqOptions`, default 8), "An MCQ question needs exactly one correct option.", "Options must not repeat the same text.", "Option is required.", "Option text is required.", "Option text must be at most 1000 characters.", "An Essay question has no options."

**Question:** `{ id, examId, type, text, marks, modelAnswer, position, options: [ { id, text, isCorrect, position } ] }`; `options` is empty for Essay; `marks` is a number with 2 decimals or `null` (not set yet, Draft only; show "No marks yet", leave it out of totals). Publishing is refused with "Question N has no marks. Add marks before publishing." while any question has no marks.

### E.6 Health — [IMPLEMENTED]

`GET /health` → 200 `Healthy` (plain text), anonymous. Useful as a connectivity check in development.

### E.7 Endpoints that do not exist

Do not call these: `GET /api/questions/{id}`; any question reordering; any lecture upload or AI generation endpoint (E.8 is design only); `me/exams`, `me/exams/{id}`, `me/results`; any attempt, answer, result, grading, face-reference, lecture, generation, proctoring-event or report endpoint; password reset; exam import; account search by name or email; admin endpoints for Admin accounts; a settings endpoint exposing `Exams:MaxMcqOptions`.

### E.8 Planned contract for Option B (PDF-based AI generation) — [PLANNED], design only

Source: `architecture-proposal.md` §3.3 (flow 2), §5.2 (entities), §7 (API overview), §2.2 and §8 (upload rules). **None of this exists in the code.** Field names, paths and status codes will be fixed only when the backend implements Phase 3; re-verify before building.

| Designed endpoint | Purpose |
|---|---|
| `POST lectures`, `GET lectures`, `DELETE lectures/{id}` | Upload and manage the instructor's own lecture files |
| `POST lectures/{id}/generations` | Start an AI generation for an exam (difficulty, requested count) |
| `GET generations/{id}` | Generation status: Pending, Processing, Completed or Failed (with a failure reason) |
| `GET generations/{id}/questions` | The generated suggestions |
| `PUT generated-questions/{id}` | Edit a suggestion before approval |
| `POST generated-questions/{id}/approve`, `/reject` | Approve (copied into the exam's questions) or reject |

Designed data: `LectureMaterial` (original file name, file type `Pdf` or `Docx`, size, extraction status), `QuestionGenerationRequest` (lecture, exam, **difficulty Easy/Medium/Hard**, requested count, status), `GeneratedQuestion` (type, difficulty, text, options, suggested answer, review status Pending/Approved/Rejected). Designed upload rules: `.pdf` and `.docx` only, at most 20 MB, file-signature check, stored privately, extraction timeout. The LLM provider is not chosen (architecture §2.3).

---

## F. Authentication and authorization

### F.1 Lifecycle summary

| Step | What the app does |
|---|---|
| Sign in | `POST /api/auth/login`. Keep `accessToken` in memory; store `refreshToken` in secure storage; keep `user` and `mustChangePassword` in the session state. |
| Use the API | Add `Authorization: Bearer <accessToken>` to every request except login, refresh and register. |
| Refresh | Before `accessTokenExpiresAt` (for example 60 seconds early) or after a 401 `token_invalid`, call `POST /api/auth/refresh` once, store the **new** refresh token, then retry the original request once. |
| Forced change | While `mustChangePassword` is true, route only to Change password, Profile and Sign out. |
| Sign out | `POST /api/auth/logout` with the bearer token and `{ refreshToken }`; then delete the stored token and clear state, even if the call failed. |

Token lifetimes come from server configuration: access token 15 minutes, refresh token 7 days, clock skew 30 seconds (`appsettings.json`, `Jwt` section). Read the actual expiry from the response fields rather than hard-coding them.

### F.2 Secure storage

- Store the **refresh token** with `flutter_secure_storage` (Android Keystore-backed encrypted storage, iOS Keychain). Never use `SharedPreferences`, files, logs or analytics for tokens.
- Keep the **access token in memory** only. After a restart, obtain a new one with the refresh token (D.1).
- Store nothing else sensitive. The base URL is configuration, not a secret.

### F.3 Attaching tokens

An auth interceptor adds the header when a session exists and the path is not one of `/api/auth/login`, `/api/auth/refresh`, `/api/auth/register`.

### F.4 Refresh safely (rotation and races)

The backend **rotates** refresh tokens: each refresh returns a new refresh token and invalidates the old one. Presenting an already-used token returns 401 `refresh_token_reused` **and revokes the whole session** (`AuthService`, decision D14). Therefore:

1. **Single flight.** Only one refresh may run at a time across the whole app. Concurrent 401s wait for the same refresh result (a shared `Future`/`Completer`, or Dio's `QueuedInterceptor`).
2. **Persist before use.** Write the new refresh token to secure storage before releasing waiting requests.
3. **Retry once.** Mark a retried request so a second 401 does not trigger another refresh (prevents loops).
4. **Never refresh after login-type failures**: only 401 with `code == "token_invalid"` on a protected request triggers a refresh.
5. **Give up cleanly.** If refresh returns 401 or 403, delete the stored token, clear state and go to Sign-in with a message ("Your session has ended. Please sign in again." or the 403 `detail`).
6. **App killed mid-refresh.** If the server rotated the token but the app died before storing it, the next start presents the old token and gets `refresh_token_reused`; the user simply signs in again. Acceptable; do not try to work around it.

### F.5 Expiry handling

- Schedule or check expiry using `accessTokenExpiresAt` with the device clock. If the device clock is wrong, the server's 401 still triggers the refresh path, so the app stays correct.
- On app resume after a long background period, refresh before the first call if the access token is near expiry.

### F.6 401 versus 403

| Response | Meaning | App behaviour |
|---|---|---|
| 401 `token_invalid` on a protected call | Missing, invalid or expired access token; or the account was deactivated / its password changed elsewhere | Refresh once (F.4); if that fails, sign out |
| 401 `invalid_credentials`, `account_locked` | Login or change-password failure | Show `detail`; do not refresh |
| 401 `refresh_token_reused` | Session revoked | Sign out with a message |
| 403 `password_change_required` | Forced change pending | Go to Change password |
| 403 `account_deactivated`, `temporary_password_expired` | Login or refresh refused | Show `detail`; sign out |
| 403 without `code` | Wrong role for this endpoint | "You do not have access to this feature." |

### F.7 Role-based navigation

- Route by `user.role` from the token response. This is **convenience only**; the API enforces roles (`AdminOnly`, `InstructorOnly` policies), account status and ownership on every request.
- Never decode the JWT to make authorization decisions.

### F.8 Backend limitations the developer must know

- Signing out does not revoke the current access token; it stays valid until it expires (at most 15 minutes).
- There is no password reset; a locked or forgotten account needs an admin's temporary password (instructors and students) or server access (admins).
- There is no push notification, email or profile-editing endpoint.
- No rate limits exist on exam, question or admin endpoints (only on login, refresh, register).

---

## G. API integration and configuration

### G.1 Backend URLs (from `src/ExamProctoring.Api/Properties/launchSettings.json`)

| Launch profile | URLs | Environment |
|---|---|---|
| `http` | `http://localhost:5168` | Development |
| `https` | `https://localhost:7046` and `http://localhost:5168` | Development |

Both profiles listen on **localhost only**. With the `https` profile, plain-HTTP requests are redirected to 7046 (`UseHttpsRedirection`); with the `http` profile they are answered directly. **Use the `http` profile for mobile development**: emulators and phones do not trust the ASP.NET Core development certificate.

### G.2 "localhost" is per device

`localhost` always means "this device". On an emulator or phone it is the emulator or phone itself, not the development computer.

| Where the app runs | Base URL to use | Backend change needed |
|---|---|---|
| Android emulator | `http://10.0.2.2:5168` (the emulator's alias for the host's loopback) | None |
| iOS simulator (macOS host) | `http://localhost:5168` | None |
| Android phone over USB | Run `adb reverse tcp:5168 tcp:5168`, then `http://localhost:5168` | None |
| Phone over Wi-Fi | `http://<development computer's LAN IP>:5168` (find it with `ipconfig`) | Start the API listening on all interfaces, for example `dotnet run --project src/ExamProctoring.Api --launch-profile http --urls http://0.0.0.0:5168`, and allow inbound TCP 5168 in Windows Firewall for the **private** network profile only. This exposes the development API to the local network; use only on a trusted network. |
| Deployed environment | The real HTTPS URL | Deployment is not defined yet |

Never hard-code a LAN IP in source code; pass it with `--dart-define`.

### G.3 Cleartext HTTP in development

- **Android 9+** blocks cleartext HTTP by default. Allow it **in the debug build only**, for example with a debug-only `network_security_config.xml` that permits `10.0.2.2`, `localhost` and your LAN IP.
- **iOS** App Transport Security blocks HTTP. For development, `NSAllowsLocalNetworking` allows `localhost`; a LAN IP needs a debug-only exception. Release builds must use HTTPS only.

### G.4 CORS

CORS applies to **browsers only**. A native Flutter app (Android, iOS) is not affected. `Cors:WebExamOrigins` is empty today; only a **Flutter web** build would need an entry there (a backend configuration change requiring approval).

### G.5 Environment configuration

```
flutter run --dart-define=API_BASE_URL=http://10.0.2.2:5168
flutter run --dart-define-from-file=env/dev.json      # env/dev.json is gitignored
```

`env/example.json` (committed): `{ "API_BASE_URL": "http://10.0.2.2:5168" }`.

### G.6 Serialization and time handling

- Parse response times with `DateTime.parse(...)`; strings ending in `+00:00` become UTC `DateTime` values. Display with `toLocal()` and `intl` formatting, and show the time-zone name near date fields.
- Send times as **UTC with `Z`**: `startsAt.toUtc().toIso8601String()` produces for example `2026-11-01T09:00:00.000Z`, which matches the server pattern (fractional seconds up to 7 digits are accepted). **Never** send `DateTime.toIso8601String()` of a local time: it has no offset and is rejected.
- Marks: parse the user's text with at most 2 decimals and send a number; display with 2 decimals. Avoid arithmetic on doubles before sending.
- Unknown JSON properties should be ignored; missing required properties are an error.

### G.7 Mapping errors to the UI

1. Parse `application/problem+json`: `status`, `detail`, `code`, `errors`.
2. If `errors` exists, show each message under the matching field (keys are camelCase; `options[i].text` is the i-th option, 0-based). Show `detail` above the form.
3. Otherwise map known `code` values to friendly text (table in Appendix B) and fall back to `detail` for 4xx.
4. For 5xx never show `detail`; show "Something went wrong. Please try again."
5. Malformed-JSON 400 errors use framework key names; show the general message only.

### G.8 Timeouts and retries

- Connect timeout about 10 seconds, receive timeout about 20 seconds [RECOMMENDATION].
- Retry automatically only idempotent `GET` requests, at most once, on network errors or timeouts. Never auto-retry `POST`, `PUT` or `DELETE` (a publish or create could run twice); offer a manual retry instead.
- After a network error on a write, reload the affected data before letting the user try again.

### G.9 Multipart uploads

No upload endpoint exists (`IFormFile` is not used anywhere in the API). Do not add file pickers or uploads now. When Option B is implemented (E.8), the lecture upload will be a multipart request limited to 20 MB; plan for upload progress, cancellation and a longer timeout in that phase.

---

## H. Data models and business rules

### H.1 Dart models to create (mirroring the DTOs exactly)

| Model | Fields | Source |
|---|---|---|
| `AuthUser` | id, fullName, email, role | `AuthUserResponse` |
| `TokenResponse` | tokenType, accessToken, accessTokenExpiresAt, refreshToken, refreshTokenExpiresAt, mustChangePassword, user | `TokenResponse` |
| `Me` | id, fullName, email, role, mustChangePassword | `MeResponse` |
| `RegisterRequest` / `RegisterResponse` | fullName, email, password, confirmPassword / id, fullName, email, role | `RegisterStudentRequest/Response` |
| `AccountSummary` | 12 fields of E.3 | `AccountSummaryResponse` |
| `AccountPage` | items, page, pageSize, totalCount | `AccountListResponse` |
| `CreateInstructorRequest` / `CreatedInstructor` | fullName, email / id, fullName, email, role, temporaryPassword, temporaryPasswordExpiresAt | `CreateInstructor*` |
| `TemporaryPassword` | temporaryPassword, temporaryPasswordExpiresAt | `TemporaryPasswordResponse` |
| `Exam`, `ExamPage`, `ExamRequest` | E.4 | `ExamResponse`, `ExamListResponse`, `ExamRequest` |
| `Question`, `QuestionOption`, `QuestionRequest` | E.5 | `Question*` |
| `ProblemDetails` | status, title, detail, code, errors | `ErrorResults` |

Enums: `Role { admin, instructor, student }`, `AccountStatus { active, deactivated }`, `ExamStatus { draft, published, cancelled }`, `ExamPhase { upcoming, open, closed }`, `QuestionType { mcq, essay }` — each mapped to and from the exact strings `Admin`, `Active`, `Draft`, `Upcoming`, `Mcq`, and so on.

### H.2 Users and roles

Each account has exactly one role. Email is the sign-in name and is unique across all roles. Students sign up themselves and are Active immediately; instructors are created by admins; the first admin comes from server seeding.

### H.3 Account status

`Active` or `Deactivated`. Deactivation ends all sessions immediately; a deactivated user cannot sign in or refresh.

### H.4 Exams

Owned by one instructor; only the owner sees them. `warningLimit` is set by the server (configuration value 20) and is read-only for instructors.

### H.5 Schedule and duration

- `startsAt` must carry an offset and be in the future when created, and when changed on update.
- `durationMinutes` is 1–360. `endsAt = startsAt + duration` (calculated).
- `phase` is calculated by the server when read: Upcoming before the start, Open until the end, Closed afterwards. It can become stale while a screen stays open; reload after actions.

### H.6 Lifecycle rules (`ExamService`, `PublicationCheck`)

| Exam state | Edit exam / questions | Delete | Publish | Unpublish | Cancel |
|---|---|---|---|---|---|
| Draft, before start | allowed | 204 | allowed if valid | 409 "The exam is not published." | 409 "Only a published exam can be cancelled." |
| Draft, at/after start | 409 | 204 | 409 "The start time has passed." | 409 "The exam is not published." | 409 "Only a published exam can be cancelled." |
| Published, before start | allowed (not deleting the last question) | 409 | 409 "The exam is already published." | allowed | allowed |
| Published, at/after start | 409 | 409 | 409 "The exam is already published." | 409 "The start time has passed." | 409 "The start time has passed." |
| Cancelled (terminal) | 409 | 409 | 409 "A cancelled exam cannot be published." | 409 "A cancelled exam cannot be unpublished." | 409 "The exam is already cancelled." |

Publishing also requires at least one question and every question valid under the current rules; the 409 `detail` names the first problem, for example "The exam has no questions.", "Question 2 needs exactly one correct option." or "Question 3 has more options than the current maximum of 8."

### H.7 Questions and options

MCQ: 2 to the configured maximum (default 8) options, exactly one correct, option texts unique (trimmed, case-insensitive), each 1–1000 characters. Essay: no options. Marks > 0, ≤ 9999.99, at most 2 decimals. Text 1–4000; model answer ≤ 4000. Positions are assigned by the server.

### H.8 Results and reports

Not implemented. No result, grade, integrity or collusion model exists in the API.

---

## I. Recommended Flutter dependencies [RECOMMENDATION]

Use the latest stable versions compatible with the chosen Flutter SDK; nothing is installed yet.

| Package | Why it is needed |
|---|---|
| `dio` | HTTP client with interceptors (auth header, single-flight refresh), timeouts and cancellation |
| `flutter_secure_storage` | Refresh token in Keychain / Keystore-backed storage |
| `flutter_riverpod` | State management and dependency injection (C.3) |
| `go_router` | Declarative routes with redirect-based auth and role guards (C.4) |
| `intl` + `flutter_localizations` (from the SDK) | Arabic/English localization with generated ARB-based strings; locale-aware date, time and number formatting (C.10) |
| `shared_preferences` | Remembers the chosen language code only (C.10); never used for tokens |
| `json_annotation` + dev: `json_serializable`, `build_runner` | Optional typed JSON code generation (C.5) |
| dev: `mocktail` | Mocks and fakes for API and storage in unit/widget tests |
| dev: `flutter_lints` (default in new projects) | Static analysis rules |

Not needed for the first release: `freezed`, `get_it`, `bloc` (unless chosen instead of Riverpod), `http` (Dio covers it), any form-builder package, any analytics SDK, and **any file-picker package** (only needed when Option B is built, Phase 9).

---

## J. Testing strategy

| Level | What to test | Examples |
|---|---|---|
| Unit | Validators, DTO parsing, date conversion, error mapping, session controller | Email rule edge cases; `+00:00` parsing; `options[1].text` mapping; marks with 3 decimals rejected |
| API client (mocked HTTP) | Every endpoint wrapper: path, method, body, status handling | Register sends exactly 4 fields; 204 handled; ProblemDetails parsed |
| Auth and refresh | Interceptor behaviour | Two parallel 401s cause **one** refresh; retry happens once; refresh failure signs out; new refresh token stored before retry; `refresh_token_reused` signs out |
| Navigation | Router redirects | No session → sign-in; `mustChangePassword` → change password only; Student cannot open admin or instructor routes |
| Instructor wizard | Option A state and saving | Details and questions kept until Set Schedule; save order exam → questions; partial failure retries only unsaved questions; network error reloads before retry; AI card makes no call |
| Localization | Both languages and directions | Every main screen in `en` (LTR) and `ar` (RTL); language persists across restarts; English on first launch; ARB key parity; server English messages shown LTR inside Arabic screens |
| Widget | Screens and states | Loading, empty, error-with-retry, field errors, disabled submit while saving, confirm dialogs |
| Integration (running backend) | Real flows with a test database | Sign-up → sign-in; admin creates instructor → instructor forced change; deactivate → user's next call fails and app signs out |
| Error / offline | Timeouts, no network, server down | Offline message with retry; no automatic retry of POST |
| Manual acceptance | Android emulator, Android phone, iOS simulator / iPhone if available | Checklist in N |

**Acceptance criteria per workflow:**

| Workflow | Accepted when |
|---|---|
| Sign-up | Valid data → success message, no tokens stored; duplicate email → message on email field; policy errors shown |
| Sign-in and session | Correct credentials → role home; restart keeps the session; expired session → sign-in; locked account message shown |
| Forced password change | New instructor or reset user can reach only change password until done; afterwards home |
| Sign-out | Server called, token removed, back to sign-in, back button does not return to protected screens |
| Admin accounts | Filters and paging correct; create instructor shows the password once; temporary password, deactivate (reason required) and reactivate work and refresh the details; 409 messages shown |
| Instructor: create (Option A) | Method choice shows manual enabled and AI "coming later"; details → questions → review → schedule → publish works end to end; schedule sent with an offset; a failing question can be fixed and retried without duplicates |
| Instructor: follow up | Exam list filters and paging; details show status, phase and questions; edit, unpublish, cancel, delete follow H.6; 409 `detail` shown and data reloaded; results/reports show "not available yet" |
| Localization | Switching language updates text and direction immediately; validation messages, statuses and dialogs are translated in both languages |
| Errors | Every code in Appendix B mapped; 5xx never shows server text |

---

## K. Development setup and runbook

### K.1 Prerequisites

- Flutter SDK (current stable) with Dart; Android Studio with an Android SDK and an emulator; Xcode on macOS for iOS.
- For the backend: .NET SDK `10.0.402` (pinned in `global.json`), a reachable SQL Server, and the repository.

### K.2 Backend setup (each developer machine)

1. User Secrets for `src/ExamProctoring.Api` (never in `appsettings*.json`, never committed):
   - `ConnectionStrings:Default` — your SQL Server connection string
   - `Jwt:SigningKey` — Base64 of at least 32 random bytes (the API stops at startup without it)
   - `Seed:AdminEmail` and `Seed:AdminPassword` — used **only while no Admin exists**, to create the first admin
2. Apply migrations: `dotnet tool restore`, then `dotnet ef database update --project src/ExamProctoring.Infrastructure --startup-project src/ExamProctoring.Api`.
3. Start: `dotnet run --project src/ExamProctoring.Api --launch-profile http`; check `http://localhost:5168/health`.
4. Sign in to the Flutter app as the seeded admin; create an instructor from the admin screens (or with Swagger at `http://localhost:5168/swagger` in Development).

### K.3 Create and run the Flutter project

No Flutter project exists. Create it once (after scope approval), for example `flutter create --org <your.org> --project-name exam_proctoring_mobile mobile`, then:

| Task | Command |
|---|---|
| Install packages | `flutter pub get` |
| Run (Android emulator) | `flutter run --dart-define=API_BASE_URL=http://10.0.2.2:5168` |
| Run (iOS simulator) | `flutter run --dart-define=API_BASE_URL=http://localhost:5168` |
| Static analysis | `flutter analyze` |
| Tests | `flutter test` |
| Code generation (if used) | `dart run build_runner build --delete-conflicting-outputs` |
| Generate localization classes | `flutter gen-l10n` (also runs automatically with `generate: true`) |
| Debug build | `flutter build apk --debug` |
| Release builds | `flutter build appbundle --release`; `flutter build ipa` (macOS) |

### K.4 Safe environment handling

Commit only `env/example.json`; gitignore `env/*.json` except the example. No keys or passwords exist in the app; never add test credentials to source code.

### K.5 When the backend is unavailable

Unit, widget and API-client tests run with mocks and need no backend. For manual UI work, a fake API provider (Riverpod override) can return fixture data. Never claim live integration without a running backend.

### K.6 Common problems

| Symptom | Likely cause | Fix |
|---|---|---|
| `Connection refused` on Android emulator | Using `localhost` | Use `http://10.0.2.2:5168` |
| `Cleartext HTTP traffic not permitted` | Android cleartext policy | Debug-only network security config (G.3) |
| iOS request blocked | App Transport Security | Debug-only ATS exception (G.3) |
| Phone cannot reach the API | API listens on localhost; firewall | `adb reverse` (USB) or `--urls http://0.0.0.0:5168` + firewall rule (G.2) |
| Certificate errors | `https` profile | Use the `http` profile in development |
| API stops at startup | Missing `Jwt:SigningKey` or seed settings on an empty database | K.2 step 1 |
| 400 on start time | Local time sent without offset | `toUtc().toIso8601String()` |
| Endless sign-in loop | Refresh retried repeatedly | F.4 rules 1–3 |
| Everything returns 403 `password_change_required` | Temporary password not changed yet | Route to change password |

---

## L. Implementation roadmap

| Phase | Work | Depends on | Deliverables | Risks | Done when |
|---|---|---|---|---|---|
| 1. Verify scope, scaffold | Re-check Section E against the source; create `mobile/`; lints; env config; **localization set up from the start** (ARB files, `gen-l10n`, language setting, RTL/LTR) | — | App that builds on Android (and iOS if available), switching between English and Arabic | Retrofitting RTL later is costly | `flutter analyze` and `flutter test` pass; the empty app renders in both directions |
| 2. Auth and session | Sign-in, sign-up, session restore, forced/voluntary change password, profile, settings, sign-out, secure storage, interceptor | 1 | Working account flows in both languages | Refresh races | J auth tests pass; manual sign-in/out on a device |
| 3. Shared API infrastructure | ApiException, ProblemDetails mapping to localized messages, timeouts, shared widgets, router guards | 2 (in parallel) | Reusable core | — | Error-mapping tests pass |
| 4. Student workflows | Student home with "not available yet" notices; no exam data | 2 | Student experience for today's API | Students expect schedules | Matches B.1 exactly |
| 5. Instructor workflow — Option A (**required**, M.1) | Method choice (AI disabled), manual wizard (details, questions, review), Set Schedule with the save sequence, Publish, Follow Up list and details with edit, unpublish, cancel, delete | 2, 3 | The complete Login → Create → Schedule → Publish → Follow Up flow | Partial saves (D.18); the M.12 constraint | J instructor criteria pass, including live checks |
| 6. Administrator workflows | Accounts list, details, create instructor, temporary password, deactivate, reactivate | 2, 3 | Admin client | Showing temporary passwords safely | J admin criteria pass |
| 7. Quality | Tests, accessibility (labels, large text, contrast), complete Arabic translation review, UI polish | 4–6 | Release candidate | RTL layout details | Checklist N items done except live integration |
| 8. End-to-end integration | Run every workflow against a running backend on emulator and device, in both languages | 7, backend running | Integration report with results | Network setup | Checklist N complete |
| 9. Option B — PDF-based AI generation (**planned, later**) | Lecture PDF upload, difficulty and count, generation progress, review and approve suggestions, then schedule and publish | **Backend Phase 3** (upload, extraction, LLM provider, generation endpoints), M.13, M.14 | Second creation method | External AI dependency; latency; cost; extraction quality | Built only after the backend endpoints exist and are verified in source and tests |

---

## M. Backend gaps and owner decisions

### M.1 Instructor exam management in Flutter — **decided** (2026-10-23)

- **Decision:** Flutter must support the full instructor workflow: Login → Create Exam → Set Schedule → Publish Exam → Follow Up. Create Exam offers Option A (manual; implement first) and Option B (PDF-based AI generation; planned).
- **React:** the React Instructor Dashboard remains part of the web architecture and offers overlapping exam management through the same API. Neither client removes the other's features.
- **Architecture note:** this matches architecture §3.1 (Flutter: exams, schedule, questions, lecture upload, AI review). The React dashboard's instructor scope (owner decision of 2026-10-23 for React) is an addition on the web side; `architecture-proposal.md` has not been updated to record either decision.

### M.2 Student exam schedule — [BLOCKED], does not block the first release

- **Missing:** `GET me/exams`. **Why:** FR-14, the student's main mobile feature. **Blocked by:** §2.4 (how students are assigned to exams).
- **Proposed contract** [PROPOSED], from the architecture: `GET /api/me/exams` → list of exams the student is eligible for, with schedule only (no questions), deny by default.

### M.3 Student exam information — [BLOCKED]

- **Missing:** `GET me/exams/{id}` (FR-16). Same dependency as M.2. [PROPOSED]: exam title, description, start, end, duration, status, phase; never questions or answers.

### M.4 Student results — [PLANNED] Phase 4

- **Missing:** `GET me/results` (FR-15). Needs attempts, grading and results release first. [PROPOSED]: released grades per exam only; no integrity or collusion data.

### M.5 Instructor Follow Up: results and reports — [PLANNED] Phases 4 and 6

- **Missing:** results, essay marking, results release, integrity score and collusion report endpoints (FR-06, FR-11, FR-12). The Follow Up step therefore covers exam status, phase, details and questions only; results and reports show "not available yet". Does not block the first release.

### M.6 Admin account search — [PROPOSED], can be deferred

- **Missing:** search by name or email in `GET /api/admin/accounts`. **Why:** with many students, paging alone is slow to use. [PROPOSED]: optional `search` query parameter (contains, case-insensitive) — a backend change needing approval.

### M.7 Password recovery — [PLANNED] (D17), can be deferred

- No forgot/reset endpoints; email provider undecided (§6.11). Until then, admins issue temporary passwords.

### M.8 Face reference review (admin) — [PLANNED] Phase 4

- Planned for the Flutter admin; no endpoints yet.

### M.9 Languages — **decided** (2026-10-23)

- **Decision:** Arabic and English, RTL and LTR, user-selectable, English by default. Specified in C.10.

### M.10 Prepared-exam file import — [PROPOSED], not part of the Flutter scope

- Importing a prepared exam file was assessed on 2026-10-23 for the React dashboard. It is not one of the Flutter creation methods; nothing to build in Flutter.

### M.11 Deployment target — [DECISION], does not block development

- No production URL, hosting or HTTPS certificate is defined. Release builds need a real HTTPS base URL.

### M.12 Schedule required at exam creation — backend constraint, workaround defined

- **What:** `POST /api/exams` requires `startsAt` (in the future) and `durationMinutes` (decision D25, `ExamRequestValidator`), and questions can only be added to an existing exam. The confirmed flow puts Set Schedule **after** the questions.
- **First release (no backend change):** the Option A wizard keeps details and questions in the app and saves them at Set Schedule (D.18). Does not block the first release.
- **[PROPOSED] backend change, optional:** allow a Draft without a schedule and require the schedule only at publication. It would let the wizard save each step and survive app restarts, and it would also suit Option B (the designed generation request belongs to an existing exam). It changes decisions D25, D27–D29 and needs owner approval and a migration.

### M.13 PDF versus Word lectures — discrepancy reported for review

- **Confirmed Flutter flow (M.1):** the instructor uploads a lecture **PDF**.
- **Source documentation:** the requirements summary says "Upload PDF/Word lectures (FR-08)", and the architecture allows `.pdf` and `.docx`, 20 MB maximum (§2.2, §8).
- **Handling in this document:** PDF is the documented Option B flow; Word (`.docx`) is kept as a separately identified planned capability (B.2). Nothing was changed in the agreed PDF flow. **Owner to confirm** whether the mobile app should also accept `.docx` when Option B is built. Does not block the first release.

### M.14 AI generation backend (Option B) — [PLANNED] Phase 3, blocks Phase 9 only

- **Missing:** lecture upload, text extraction, the LLM integration, generation jobs and review/approval endpoints (E.8). **Open:** LLM provider, cost and data-privacy acceptance (architecture §2.3), maximum number of questions per request, question types to generate.

### M.15 Default language differs between the apps — reported, no action needed

- React defaults to Arabic (React handover, owner decision); Flutter defaults to English (M.9). Both support switching. Confirm if the two apps should share one default.

---

## N. Final handover checklist

The Flutter developer completes every item before claiming the app is integrated:

- [ ] Scope verified: decisions M.1 and M.9 applied, open points M.11–M.15 noted in the app README
- [ ] Instructor workflow (Option A) works end to end: Login → Create Exam → Set Schedule → Publish Exam → Follow Up; Option B shown only as "coming later"
- [ ] Arabic and English verified on every screen: RTL for Arabic, LTR for English, English on first launch, language choice remembered
- [ ] Every endpoint and DTO used was checked against the backend source (Section E file paths)
- [ ] Sign-up, sign-in, session restore, refresh (including parallel requests), forced change and sign-out tested
- [ ] Role permissions tested: each role reaches only its screens; backend 403 handled
- [ ] Base URLs documented for emulator, simulator and physical device
- [ ] `flutter analyze` clean and `flutter test` passing; results included in the final report
- [ ] Every implemented workflow run against a **running** backend on at least one Android target (and iOS if available)
- [ ] Unsupported features shown only as "not available yet" notices; none call missing endpoints
- [ ] No secrets, tokens, passwords or local IPs committed; tokens never logged
- [ ] Final report lists build and test results, endpoints integrated, assumptions and remaining gaps

---

## Appendix A. Traceability

| Requirement | Flutter workflow | Endpoint(s) | Backend source | Status |
|---|---|---|---|---|
| FR-01, FR-13 Login | Sign-in, session | `POST /api/auth/login`, `/refresh`, `/logout` | `AuthController`, `AuthService` | [IMPLEMENTED] |
| D8, D11, D12 Student sign-up | Sign-up | `POST /api/auth/register` | `RegisterStudentRequest(Validator)`, `EmailRules` | [IMPLEMENTED] |
| D9, D18 First-login password change | Change password | `POST /api/auth/change-password` | `AuthService.ChangePasswordAsync` | [IMPLEMENTED] |
| D13–D16 Logout, reuse detection, temporary-password expiry, lockout | Session handling | auth endpoints | `AuthService`, `IdentityConfiguration` | [IMPLEMENTED] |
| D18–D23 Admin account management | Admin screens | `/api/admin/*` | `AdminAccountsController`, `AccountAdminService` | [IMPLEMENTED] |
| FR-02 to FR-05 Exams, questions, schedule, publish | Instructor workflow, Option A (D.7, D.14–D.21) | `/api/exams*`, `/api/questions/{id}` | `ExamsController`, `QuestionsController`, `ExamService`, `QuestionService`, `PublicationCheck` | [IMPLEMENTED] |
| FR-14 Student schedule | My exams | `me/exams` | none | [BLOCKED] §2.4 |
| FR-16 Exam info on mobile | Exam info | `me/exams/{id}` | none | [BLOCKED] §2.4 |
| FR-15 Previous grades | My results | `me/results` | none | [PLANNED] Phase 4 |
| FR-06 Results | Follow Up: results (shown as "not available yet") | designed | none | [PLANNED] Phase 4 |
| FR-07 to FR-10 AI generation | Create Exam, Option B: PDF upload, difficulty and count, review (D.17) | designed (E.8) | none | [PLANNED] Phase 3; Flutter Phase 9 |
| FR-11, FR-12 Integrity, collusion | Follow Up: reports (shown as "not available yet") | designed | none | [PLANNED] Phase 6 |
| FR-17 to FR-29 Exam taking and proctoring | — | — | — | [OUT OF SCOPE] for Flutter (web exam app) |
| D17 Password recovery | — | none | none | [PLANNED] |

## Appendix B. Error codes to friendly messages

The messages below are the English versions; every one must also exist in Arabic in the ARB files (C.10).

| Code | HTTP | Suggested message |
|---|---|---|
| `validation_failed` | 400 | Field messages from `errors`; "Please correct the highlighted fields." |
| `token_invalid` | 401 | (refresh silently) / "Your session has ended. Please sign in again." |
| `invalid_credentials` | 401 | "The email or password is incorrect." |
| `account_locked` | 401 | "Too many failed attempts. Try again later." |
| `refresh_token_reused` | 401 | "Your session has ended. Please sign in again." |
| `password_change_required` | 403 | (navigate to change password) |
| `account_deactivated` | 403 | "This account has been deactivated." |
| `temporary_password_expired` | 403 | "Your temporary password has expired. Ask an administrator for a new one." |
| (none) | 403 | "You do not have access to this feature." |
| `account_not_found` | 404 | "Account not found." |
| `exam_not_found` | 404 | "Exam not found." |
| `question_not_found` | 404 | "Question not found." |
| `duplicate_account` | 409 | "An account with this email already exists." |
| `account_status_unchanged` | 409 | Server `detail` |
| `exam_not_editable`, `exam_not_publishable`, `exam_not_unpublishable`, `exam_not_cancellable` | 409 | Server `detail`, then reload |
| (none) | 413 | "The request is too large." |
| (none) | 429 | "Too many attempts. Please wait a minute." |
| (none) | 5xx | "Something went wrong. Please try again." |
| network / timeout | — | "Cannot reach the server. Check your connection and try again." |

*End of document.*
