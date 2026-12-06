# Email configuration

The API sends email for password recovery: `POST /api/auth/forgot-password` (the user asks) and
`POST /api/admin/accounts/{id}/password-reset` (an administrator sends the link to a student or instructor; this replaced
the temporary-password endpoint in Phase 8).

Emails go through a **database outbox** (table `EmailOutbox`, migration `20261204220512_AddEmailOutboxAndCourseDetails`):

- The request writes the email as an outbox row in the same database transaction as the change that needs it (for a reset,
  the reset token). Either both are saved or neither is, and nothing is sent from the request itself, so the response time
  does not reveal whether an account exists.
- A background worker (`EmailOutboxWorker`) sends the due emails. Each email is claimed with a lock first, so two API
  instances never send the same email.
- A failed send is retried later, with a delay that doubles each time (30 s, 1 min, 2 min, ... up to 60 min). After
  `MaxAttempts` attempts the email is marked `Failed`.
- An email with an expiry (a reset link) that is still unsent when its link expires is marked `Skipped` (`expired`), never
  sent late.
- Emails survive an API restart: an unsent email is sent after the next start.
- The body (which holds the one-time link) is stored encrypted with ASP.NET Core Data Protection and erased as soon as the
  email is finished. Finished rows are deleted after `RetentionDays`.
- Logs show only the email's id, kind and error type: never the address, subject, body or link.

Tested on 2026-12-04 with a fake sender in the integration tests only (sending, retry and backoff, `Failed`, `Skipped`,
expiry, an unreadable body, two workers at once, retention). **Delivery through a real SMTP server has not been tested.**

## Settings (`Email` section)

| Key | Default | Meaning |
|---|---|---|
| `Email:Mode` | `Disabled` (appsettings.json), `Pickup` (appsettings.Development.json) | `Disabled`: nothing is sent; each email is marked `Skipped` (`email_disabled`) and a warning (without its content) is logged. `Pickup`: each email is written as an `.eml` file to `PickupDirectory`; **allowed in the Development environment only** (below). `Smtp`: sent through the SMTP server below. |
| `Email:FromAddress` | `no-reply@examora.local` | Sender address. Use an address your SMTP provider allows. |
| `Email:FromName` | `Examora` | Sender display name. |
| `Email:PickupDirectory` | `App_Data/mail-pickup` | Folder for `Pickup` mode (relative to the API's working directory). |
| `Email:Smtp:Host` | empty | Required when `Mode` is `Smtp` (startup fails otherwise). |
| `Email:Smtp:Port` | `587` | |
| `Email:Smtp:EnableSsl` | `true` | STARTTLS/TLS. Only turn off for a local test server. |
| `Email:Smtp:UserName` | empty | |
| `Email:Smtp:Password` | not in any file | **Secret.** Set it outside source control (below). |
| `Email:Smtp:TimeoutSeconds` | `30` | |

## Outbox settings (`Email:Outbox` section)

Startup fails if a value is outside its range.

| Key | Default | Range | Meaning |
|---|---|---|---|
| `Email:Outbox:PollSeconds` | `10` | 1 to 3600 | How often the worker looks for emails that are due. |
| `Email:Outbox:BatchSize` | `20` | 1 to 500 | Emails handled per pass. |
| `Email:Outbox:MaxAttempts` | `6` | 1 to 50 | Attempts before an email is marked `Failed`. |
| `Email:Outbox:RetryBaseSeconds` | `30` | 1 to 3600 | Delay after the first failure; it doubles after each further failure. |
| `Email:Outbox:MaxRetryDelayMinutes` | `60` | 1 to 1440 | The longest delay between two attempts. |
| `Email:Outbox:LockSeconds` | `120` | 30 to 3600 | How long one worker holds an email while sending it. If the API stops mid-send, the email is retried after this. |
| `Email:Outbox:RetentionDays` | `30` | 1 to 3650 | Sent, skipped and failed rows are deleted after this many days. |

Email statuses in `EmailOutbox.Status`: `Pending`, `Sent`, `Skipped` (`email_disabled` or `expired` in `LastError`),
`Failed` (the exception type in `LastError`, or a body that could not be decrypted).

To see stuck or failed emails without reading any content:

```sql
SELECT Status, Kind, COUNT(*) AS Emails, MAX(Attempts) AS MaxAttempts, MIN(CreatedAt) AS Oldest
FROM EmailOutbox GROUP BY Status, Kind;
```

The encryption keys are the Data Protection key ring in `IdentityDocuments:KeysPath` (the same keys as identity
documents). Back that folder up with the database: if it is lost, unsent emails cannot be decrypted and are marked
`Failed`, and users must ask for a new link.

## Password reset settings (`PasswordReset` section)

| Key | Default | Meaning |
|---|---|---|
| `PasswordReset:FrontendBaseUrl` | `http://localhost:5173` | The React app. The link is `{FrontendBaseUrl}/reset-password?token=...`. Must be `https` (plain `http` only for localhost); startup fails otherwise. |
| `PasswordReset:TokenMinutes` | `30` | Link lifetime (5 to 1440). |
| `PasswordReset:MaxRequestsPerHour` | `3` | Reset emails per account per hour, counting both the user's requests and the administrator's. Further user requests get the same answer but send nothing; a further administrator request gets `429 password_reset_limit`. |

## Development

`appsettings.Development.json` uses `Pickup` mode: open the `.eml` files in `src/ExamProctoring.Api/App_Data/mail-pickup`
(any mail client opens them) and follow the link. `App_Data/` is in `.gitignore`.

## Which modes each environment accepts (decision D5, 5 December 2026)

`Pickup` writes every email, with its one-time links, as a file on the server's disk, so it is for development only.

| Environment (`ASPNETCORE_ENVIRONMENT`) | `Disabled` | `Smtp` | `Pickup` |
|---|---|---|---|
| `Development` | Allowed | Allowed | Allowed |
| `Staging` | Allowed | Allowed | **Rejected** |
| `Production` | Allowed | Allowed | **Rejected** |
| Any other name | Allowed | Allowed | **Rejected** |

The environment name is compared without regard to case. When `Pickup` is set outside Development, the API refuses to
start with: `Email:Mode Pickup is allowed only in the Development environment (this is '<environment>'). Use Smtp or
Disabled.` No other setting value is printed. A mode that is not one of the three names is rejected in every
environment. The check is `EmailOptionsValidator` (`src/ExamProctoring.Infrastructure/Email/EmailOptionsValidator.cs`),
run at start-up with the other `Email` checks.

## Production (SMTP)

Never put the SMTP password in `appsettings*.json`. Use one of:

```powershell
# Development machine, per user, outside the repository
dotnet user-secrets set "Email:Mode" "Smtp" --project src/ExamProctoring.Api
dotnet user-secrets set "Email:Smtp:Host" "smtp.example.com" --project src/ExamProctoring.Api
dotnet user-secrets set "Email:Smtp:UserName" "examora@example.com" --project src/ExamProctoring.Api
dotnet user-secrets set "Email:Smtp:Password" "<app password>" --project src/ExamProctoring.Api
```

```bash
# Server: environment variables (double underscore = section separator)
Email__Mode=Smtp
Email__Smtp__Host=smtp.example.com
Email__Smtp__UserName=examora@example.com
Email__Smtp__Password=<app password>
Email__FromAddress=examora@example.com
PasswordReset__FrontendBaseUrl=https://exam.example.com
```

For Gmail, use an *App password* (Google account → Security → 2-Step Verification → App passwords), host
`smtp.gmail.com`, port 587, SSL on.

## Behaviour that does not depend on the mode

- `forgot-password` always answers `200 {"message":"If an account exists for this email, password reset instructions have been sent."}`
  for a well-formed email: unknown, deactivated and rate-limited accounts get the same answer.
- Only the SHA-256 hash of the token is stored (`PasswordResetTokens.TokenHash`). The token is single-use, expires after
  `TokenMinutes`, and a successful reset invalidates every other outstanding token of the account.
- A successful reset sets the new password, clears a forced password change and a lockout, changes the security stamp and
  revokes every refresh token (`password_reset`), so every session ends. It is written to the audit log.
- Both endpoints are rate limited per IP (5 per minute).
- Emails not yet sent when the API stops stay in the outbox and are sent after the next start (unless their link has
  expired by then).
- The administrator's reset email (`POST /api/admin/accounts/{id}/password-reset`, `202`) only works for an active student
  or instructor account. It queues the email and writes the audit entry `account.send_password_reset`; the password,
  lockout and sessions change only when the owner uses the link. Sending the email does **not** end the account's
  sessions (decision D4, 5 December 2026): they stay active until the owner opens the link and sets a new password, which
  then ends every session. To end sessions at once, use the separate revoke-sessions endpoint. The response contains no
  password, token or link.
