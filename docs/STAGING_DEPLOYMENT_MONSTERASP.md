# Staging deployment on MonsterASP.NET

Purpose: a **temporary staging/testing** API so the React and Flutter teams can integrate against a public URL. It is not
the production launch. Use **test data only**: never real student identity documents, never a copy of a real database.

Status: **first deployed 2026-12-07** to `https://examora-api.runasp.net` (Free plan) from branch
`feature/course-exam-distribution` (Phases 8 to 13). Checked: `/health` → `Healthy`, admin login → role `Admin`. The notes
marked *Found on 2026-12-07* below come from that first deployment.

**Read first (blocking on the Free plan):** instructors are created without a password and activate their account only
through the emailed link (TL-A). The Free plan cannot send email, so **an instructor created on a Free-plan staging site
can never sign in**. Use a plan (or an external SMTP provider the plan can reach) that sends email, with `Email__Mode=Smtp`,
before creating instructors. Imported students are not blocked: with `StudentAccounts:InitialPassword=NationalId` they sign
in with `{AcademicId}@{UniversityDomain}` and their National ID even when the account email is not delivered.

## 1. What MonsterASP.NET gives (Free plan, as stated on monsterasp.net on 2026-12-02)

| Item | Free plan |
|---|---|
| Runtime | .NET 10 supported; IIS, in-process hosting recommended; 32-bit app pool by default (64-bit optional). |
| Site | 1 website, **256 MB RAM** (the app pool is recycled when the app reaches it), 5 GB storage. |
| Database | 1 database, **1 GB**, MSSQL. |
| Address | `*.runasp.net` or `*.tryasp.net` subdomain only. |
| HTTPS | Let's Encrypt **on request by support ticket** (automatic only on Premium). |
| Email | **Free sites cannot send email.** |
| Backups | None on Free. |
| Deploy | Visual Studio Web Deploy (publish profile from the control panel), FTP/SFTP, or GitHub with manual pull and publish. |
| Settings | Environment variables per website, applied on the next application start. |

Not stated on their pages, to be checked on the first deployment: idle shutdown of the app pool, outbound connections
(Judge0, the AI service, an SMTP server), and remote access to the database from SQL Server Management Studio.

## 2. One-time setup in the MonsterASP control panel (done by you)

1. Create the website, for example `examora-api` (address `https://examora-api.runasp.net`). Choose .NET 10.
2. Create **one new MSSQL database for staging**. Do not reuse or copy your development database.
3. Switch the application pool to **64-bit** (Scripting / application pool settings). *Found on 2026-12-07:* a new site
   was already .NET Core, Integrated, 64-bit.
4. Enable **HTTPS (Let's Encrypt)** for the subdomain. *Found on 2026-12-07:* the panel's HTTPS page has an "Enable HTTPS"
   button that works on the Free plan (no ticket needed); the certificate renews automatically.
5. Create a folder for private files **outside** `wwwroot` (for example `data`). *Found on 2026-12-07:* the file manager's
   Home holds `data`, `private` and `wwwroot` side by side, and the API runs from `wwwroot`, so the relative settings
   `../data/identity-documents` and `../data/keys` work (relative paths are resolved from the API's folder). It will hold:
   - `data/identity-documents` (encrypted ID photos and registered face photos, later also lecture files),
   - `data/keys` (Data Protection keys: **losing them makes every stored document unreadable**).
6. Keep every password and key in a password manager. Do not post them in chats or commit them.

## 3. Environment variables (control panel → website → environment variables)

Names use `__` for nested settings. Values marked *secret* must be new values made only for staging.

| Variable | Example / rule |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Staging` |
| `ConnectionStrings__Default` | *secret*. From the panel's database page; add `TrustServerCertificate=True` only if their server requires it. |
| `Jwt__SigningKey` | *secret*. At least 64 random bytes, Base64 (PowerShell: `[Convert]::ToBase64String((1..64 \| % { Get-Random -Max 256 }) -as [byte[]])`). |
| `Seed__AdminEmail`, `Seed__AdminPassword` | *secret*. The first admin, created at first start only if no admin exists. Change the password after the first login. |
| `AllowedHosts` | `examora-api.runasp.net` (the API's own host name). Required: the API refuses to start with `*`. |
| `Cors__WebExamOrigins__0` | The React staging site, e.g. `https://examora-web.runasp.net` (https, no trailing slash). |
| `Cors__WebExamOrigins__1` | Optional: `http://localhost:5173` so React developers can use the staging API from their machines. Needs `Cors__AllowLocalhostOrigins=true` (already true in `appsettings.Staging.json`). |
| `IdentityDocuments__RootPath` | Absolute path of `data/identity-documents` (from the panel's file manager). |
| `IdentityDocuments__KeysPath` | Absolute path of `data/keys`. |
| `Proctoring__RequireConsent` | `true` (default). Set `false` only while the React exam page has no consent step. |
| `CodeExecution__Provider`, `CodeExecution__Judge0__BaseUrl`, `CodeExecution__Judge0__AuthToken` | Optional. `Judge0` and a reachable Judge0 instance. Student code never runs on the API server. Leave `Disabled` otherwise. |
| `Ai__Provider`, `Ai__Anthropic__ApiKey` | Optional, costs money per call: only with your approval. |
| `AiProctoring__Enabled` | `false` (default). `true` only once the Examora AI service runs on a public **https/wss** address; then also `AiProctoring__Instances__0__Url`, `AiProctoring__Instances__0__WsUrl`, `AiProctoring__ApiKey` (*secret*) and `AiProctoring__WebhookSecret` (*secret*), and the migration `20261228022226_AddAiProctoringSessions`. See `EXAMORA_AI_INTEGRATION.md`. |
| `FaceVerification__Provider` | `Disabled` (default). `AiService` only once the AI team's service is reachable over **https** and passed the checks in `AI_SERVICE_CONTRACT.md` §6; then also `AiService__BaseUrl` (https) and `AiService__ApiKey` (*secret*). While Disabled, faces cannot be registered and exams cannot require the identity check. Test photos only, of people who agreed. |
| `PracticeGeneration__Provider` | Also used by the instructor's "generate questions" (Phase 13). `Disabled` (default): students can upload lectures but not generate practice exams, and instructors get `503 ai_not_configured`. `AiService` once the AI team's question endpoint (`AI_SERVICE_CONTRACT.md` §5) is reachable over **https** (uses `AiService__BaseUrl`/`AiService__ApiKey`). `Anthropic` uses `Ai__Anthropic__ApiKey` and **costs money per generation**: only with your approval. Never switched automatically. |
| `StudentAccounts__UniversityDomain` | The university email domain used for imported students' accounts, e.g. `sha.edu.eg` (TL-B, U-6). Required for the student import and Admin student creation (otherwise `503 student_accounts_not_configured`). |
| `StudentAccounts__NationalIdHashKey` | *secret*. Base64 of at least 32 random bytes, made only for this site. Used to recognise National IDs without storing them. **Never change it after students are imported** (existing hashes would stop matching). |
| `StudentAccounts__InstitutionCode` | Optional; defaults to the domain. |
| `PasswordReset__FrontendBaseUrl` | The React staging site (https), used in reset, activation and email-confirmation links. Required (https) when email is enabled. |
| `Email__Mode`, `Email__FromAddress`, `Email__Smtp__Host`, `Email__Smtp__Port`, `Email__Smtp__UserName`, `Email__Smtp__Password` | `Smtp` plus the provider's values (*secret* password) on a plan that can send email. `Disabled` on the Free plan (see the note at the top). |
| `Swagger__Enabled` | Optional. `true` serves Swagger UI at `/swagger` and the OpenAPI document at `/openapi/v1.json` (anonymous), so the React and Flutter developers can read and try the API: sign in with `POST /api/auth/login`, then "Authorize" with the `accessToken`. Remove it (or `false`) to hide them. Refused in Production. |
| `ForwardedHeaders__Enabled` | Leave `false` on IIS in-process hosting. Only if a proxy in front of IIS hides the client IP: `true` plus `ForwardedHeaders__KnownProxies__0=<proxy IP>`. |

Email stays `Disabled` on the Free plan (`appsettings.Staging.json`). Password reset by email (the user's own request and
the admin's reset email, which replaced the temporary-password action on 4 December) therefore does not work on staging:
the emails are marked `Skipped`. `Pickup` mode is refused outside Development (decision D5), so staging can use only
`Disabled` or `Smtp`; test email with a plan that allows SMTP.

The API checks these settings at start (outside Development) and refuses to start, with a list of problems, when
`Cors:WebExamOrigins` is empty or unsafe (`*`, `http://` other than allowed localhost, a path), when `AllowedHosts` is `*`,
or when email is enabled without an https `PasswordReset:FrontendBaseUrl`. Separately, it refuses to start with
`Email:Mode=Pickup` (D5). Secrets are never printed.

## 4. Database migrations (staging test database only)

The API never applies migrations itself.

1. On your computer, from `D:\Grad Project\Examora\Backend`, generate one idempotent script from the committed code:
   ```powershell
   dotnet ef migrations script --idempotent `
     --project src/ExamProctoring.Infrastructure --startup-project src/ExamProctoring.Api `
     -o staging-migrations.sql
   ```
   (`dotnet ef` needs a connection string only to build the context; any local value works, nothing is applied.)
2. Run `staging-migrations.sql` against the **staging database**. The script checks `__EFMigrationsHistory` and only runs
   missing steps, so running it again is safe. *Found on 2026-12-07:* use the database page → **Import SQL** → "Upload SQL
   file" → "Import SQL file" (it handles the script's `GO` lines; the first import took 1 second). SSMS from outside does
   not connect while the database's remote access is off (port 1433 closed), and the panel's Adminer cannot run `GO`.
3. Check: `SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId` lists all 17 migrations, the last being
   `20261228022226_AddAiProctoringSessions`.

If the staging database already exists with data from an earlier deployment, run each phase's read-only impact report
in `docs/migrations/` first (Phases 8 to 13) and read `DATABASE_MIGRATIONS.md`: Phase 12 switches every Draft exam to the
course rule, and Phases 8 and 10 have data steps. A new, empty staging database needs none of that.

## 5. Publish

1. `dotnet publish src/ExamProctoring.Api -c Release -r win-x64 --self-contained false -o publish`
   (`web.config` in the project is published with it: in-process hosting, WebDAV removed so PUT/DELETE work).
   *Found on 2026-12-07:* keep `web.config` minimal. With a `<security><requestFiltering>` or `<httpProtocol>` section every
   request returned a generic IIS "500 - Internal server error", the API never started and the stdout log stayed empty;
   without them `/health` returned `Healthy`. Request sizes are limited per endpoint in the API (`[RequestSizeLimit]`).
2. Deploy `publish` with the Web Deploy profile from the panel (or FTP). With Web Deploy, tick "exclude App_Data" / do not
   delete extra files at destination, so the private `data` folder is never removed. *Found on 2026-12-07:* simplest is to
   zip the contents of `publish`, upload the zip into `wwwroot` with the file manager and click **Unzip** (target
   `/wwwroot/`, overwrite, restart the application pool), then delete the zip.
3. Restart the site so the environment variables are read.
4. If the site shows only a generic "500 - Internal server error": create `wwwroot/logs`, set `stdoutLogEnabled="true"` in
   the deployed `web.config`, restart, request `/health` and read `logs/stdout_*.log` (the API lists its start-up problems
   there, never secrets). Set it back to `false` afterwards.

## 6. Checks after each deployment

Record the real result of each step (pass/fail and what was seen):

1. `GET https://examora-api.runasp.net/health` → `200 Healthy` (the API runs and reaches the database).
2. Admin login (`POST /api/auth/login`) and `POST /api/auth/refresh`.
3. CORS: a browser call from the React staging origin works; a call from another origin is refused.
4. Admin: create a course; create an instructor with that course and open the activation email (needs email, see the
   top); download the template and import 2 test students into the course (preview first).
5. Instructor (after activation): create an exam in the course (manually, from a Word file, or with "generate questions"
   if a provider is configured), publish it: both enrolled test students see it and get a notification.
6. Student (on the React staging site): start, answer, submit; for an MCQ-only exam the score shows at once.
7. Student on the Flutter app (mobile login): dashboard, results, performance.
8. Restart the site, then open the test ID photo again (proves the `data` folder and keys persist).
9. Student: upload a test lecture PDF and a .docx (practice page). With a generation provider configured and approved,
   generate a practice exam, take it, and check the result and `/api/me/performance` → `practice`.
10. Optional: code run (Judge0), face verification (AI team service) and AI features only if configured and approved.

## 7. Known limits of this staging

- No email (Free plan). No backups. 256 MB RAM: very large uploads or many parallel users can recycle the app pool.
  Lecture files (up to 10 MB) are read in memory; practice exams are generated one at a time.
- Background jobs (auto-submit at the deadline, code grading) run inside the API. If IIS stops an idle site they pause until
  the next request; expired attempts are also closed whenever they are read, so results stay correct, only later.
- Only one API instance must run (the background jobs assume one).
- The Free plan is described by the vendor as without guarantees; it is not for production.
