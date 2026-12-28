# Examora AI service integration

How the backend works with the AI team's service (<https://github.com/AhmedAshraf7007/examora>, commit `952c5f7`, its
`docs/API.md`): the live identity check before an exam and the monitoring during it. The AI service is not changed or
copied here; the backend only calls it. **Off by default** (`AiProctoring:Enabled`).

This replaces, while it is on, the older one-photo check (`AI_SERVICE_CONTRACT.md`, `FaceVerification`).

## 1. Who talks to whom

```
Browser ──(1) POST pre-exam / monitoring──▶ Backend ──(2) create session, X-API-Key──▶ AI service
Browser ◀─(3) { aiServerUrl, websocketPath, clientToken }── Backend
Browser ══(4) camera frames over WebSocket═════════════════════════════════════════▶ AI service
Backend ◀─(5) signed webhook: warnings, results── AI service
Backend ──(6) GET status / violations / evidence, POST stop──▶ AI service
```

- The browser sends the camera **directly** to the AI service. No frame passes through the backend.
- The browser gets only its own session's address, path and token. The API key and the webhook secret never leave the
  server.
- The backend decides. Whatever the browser says about a result is never used.

## 2. Settings (`AiProctoring`)

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | false | The switch. While false nothing below is needed and exams work as before. |
| `Instances:0:Url` | | The backend's address of an AI instance. `https://` outside Development. |
| `Instances:0:WsUrl` | | The browser's WebSocket address of the same instance. `wss://` outside Development. |
| `ApiKey` | | *Secret*. Same value as `EXAMORA_API_KEY` of the AI service. At least 24 characters outside Development. |
| `WebhookSecret` | | *Secret*. Same value as `EXAMORA_WEBHOOK_SECRET`. At least 24 characters outside Development. |
| `RequestTimeoutSeconds` / `HealthTimeoutSeconds` | 30 / 3 | One call; one health check. |
| `PhoneDetection`, `EyeTracking`, `Evidence` | true | Sent with every monitoring session. |
| `TestModeIntervalSeconds` | not set | Testing only: random identity checks every N seconds instead of 300. |
| `WorkerIntervalSeconds` / `ReconcileIntervalSeconds` | 3 / 60 | The background job; how often an active session is read. |
| `VideoRetrySeconds` / `VideoMaxWaitSeconds` | 5 / 120 | Retries of a video that is not written yet. |
| `StopGiveUpMinutes` | 15 | A stop that still fails after this long marks the session lost. |
| `MaxWebhookBytes` | 2 MB | A larger webhook is refused (413). |

The settings are checked when the API starts; a wrong one stops it with a clear message. **Never put `ApiKey` or
`WebhookSecret` in `appsettings.json`**: use user secrets locally and environment variables on the server
(`AiProctoring__ApiKey`, `AiProctoring__WebhookSecret`, `AiProctoring__Instances__0__Url`, ...).

There is no global warning limit setting: every exam already has its own `warningLimit`, and it is the one enforced.
The time a passed check is valid and the number of checks per hour are the existing `FaceVerification` settings
(`VerificationValidMinutes` 10, `MaxChecksPerHour` 10).

Several instances: add `Instances:1:...` and so on. One instance serves about 4 students. A new pre-exam session goes to
the instance with the most free places (`GET /health`), and the monitoring of the same student stays on it, because the
AI service keeps the pre-exam result in its own memory.

## 3. Endpoints

All under `/api`. **web**: only from the Examora website (`403 web_client_required` otherwise).

| Method | Path | Who | Result |
|---|---|---|---|
| POST | `/exams/{id}/pre-exam` | Student, **web** | `200 { aiServerUrl, websocketPath, clientToken }`. Called again, it returns the active session (a reloaded page reconnects). `409 proctoring_consent_required`, `409 face_not_registered`, `409 pre_exam_blocked` (every attempt used, §6: an instructor resets), `409 exam_not_available`, `429 identity_verification_limit`, `503 ai_server_full`, `503 ai_service_unavailable`, `503 ai_not_configured`. |
| GET | `/exams/{id}/pre-exam` | Student, **web** | `200 { status, verified, verifiedUntil, attempts, maxAttempts }`. `verified: true` is what lets the student start. `attempts` are the failed ones since the last pass or reset, `maxAttempts` is the Admin's setting. Also applies the limit (§6), so the page asks after every failed attempt. |
| POST | `/attempts/{id}/monitoring` | Student, **web** | As pre-exam, for an open attempt. `409 pre_exam_required` without a passed pre-exam check, `409 attempt_closed`. |
| POST | `/exams/{id}/students/{studentId}/pre-exam/reset` | Instructor | `200 { reset, sessionId }`: new attempts for a blocked student: the count starts from 0 with the next session. Audited. |
| GET, PUT | `/admin/settings` | Admin | `faceVerificationMaxAttempts` (1 to 10, default 3). Applies at once. Audited (`settings.update`). |
| GET | `/exams/{id}/ai-sessions?studentId=` | Instructor | Every AI session of the exam: kind, status, attempts, warnings, reset. |
| GET | `/incidents/{id}/evidence/{screenshot\|video}` | Instructor | The JPEG or MP4 of a warning. `404 evidence_not_found` until it is copied. Never cached; audited. |
| POST | `/ai/events` | AI service | The signed webhook (§5). |

`status` of the pre-exam: `none`, `active`, `blocked` (every attempt used), `passed`, `failed` (may start again),
`photo_unusable` (the registered card photo needs exactly one clear face: upload the card again), `setup_error` (the AI
service could not run the check) or `lost` (the AI service restarted: start again).

Changed answers: student exam items add `liveIdentityCheck`; the attempt adds `aiMonitoring` (the page must open the
camera); incidents add `aiViolationId`, `aiEventType`, `aiWarningNumber` and `evidence: [{ kind, status }]`;
`GET /incidents` also filters by `studentId`; `GET /me/face` adds `newPhotoNeeded`. While AI proctoring is on,
`POST /exams/{id}/identity-verification` (one photo) answers `409 pre_exam_required`.

Reviewing a warning is the existing `PUT /incidents/{id}/decision` (`Confirmed` or `Dismissed`).

## 4. Calls to the AI service

`IAiProctoringClient` (`ExamoraAiClient`): `GET /health`, `POST /pre-exam`, `POST /exam-monitoring`,
`GET /sessions/{id}`, `GET /sessions/{id}/violations`, `GET /sessions/{id}/evidence/{violation}/{kind}`,
`POST /pre-exam/{id}/proctor-reset`, `POST /stop-monitoring`.

- Student and exam ids are sent as 32 hex digits (the GUID without dashes); session ids are random (`pre-…`, `mon-…`) and
  never reused. All match `^[A-Za-z0-9._-]{1,64}$`.
- Every answer is checked: it must echo the ids that were sent. A timeout, a connection error or an answer outside the
  contract is "unavailable" and never a pass. Redirects are refused, so the key cannot be sent elsewhere.

| AI answer | What the backend does |
|---|---|
| 409 `session_exists` | A new session id, once. |
| 503 `server_full` | The next instance; all full: `503 ai_server_full`. |
| 403 `pre_exam_required`, `pre_exam_not_passed` | `409 pre_exam_required` (the student does the camera check again). |
| 422 photo errors | `422 face_reference_unusable`. |
| 409 `video_not_ready` | Retried every 5 s for 2 minutes. |
| 404 `session_not_found` | The session is lost; during an exam the instructor is alerted. |
| 401, 5xx, timeout | `503 ai_service_unavailable`. |

## 5. Webhook

`POST /api/ai/events`. The signature `X-Examora-Signature: sha256=<hex>` (HMAC-SHA256 of the raw body with
`WebhookSecret`) is compared in constant time **before anything is parsed**; missing or wrong is `401`. Every
`delivery_id` is stored, so a repeated delivery changes nothing. The work is a few database rows; files are copied by the
background job. An error answers `500` and forgets the delivery, so the AI service's retry is processed.

| Event | Effect |
|---|---|
| `violation` | One warning per (session, `violation_id`), counted towards the exam's limit; evidence queued. |
| `pre_exam.completed` | The result is applied once (§6). |
| `exam.terminated` | The attempt is terminated. |
| `session.stopped` | The final result is stored; warnings missing so far are added. |
| `session.connection_lost` | `CameraOrMicLost` on the attempt and a notification to the instructor. |

## 6. Rules the backend enforces

- **Passed** only when the AI's final result has `status: success`, `access_granted: true`, `result.verified: true` and
  the session's own student and exam.
- **Attempts before the exam**: the Admin's setting `faceVerificationMaxAttempts`. The AI service has a fixed rule of its
  own, 3 failed attempts and then `blocked`, and no option to change it, so the backend applies the limit from outside
  (`PreExamAttempts`): at the limit it stops the AI session; when the AI blocks earlier than that, it calls the AI's
  `proctor-reset` and goes on counting. Attempts are counted over all of the student's sessions for the exam, so opening
  the page again gives no new ones; a pass or an instructor's reset starts from 0. The limit is applied when the page
  asks, about once a minute by the background job, and again on the final result: a pass on an attempt over the limit
  does not count. Raising the setting lets a blocked student go on; lowering it can block one.
- **Monitoring** only for the student's own open attempt, after a passed check of the same student and exam.
- **Warning limit**: the exam's `warningLimit`. The warning that reaches it terminates the attempt once, and the AI is
  stopped. Warnings that arrive after the attempt closed are stored but not counted.
- **Stops**: submitting, the end of the time and a termination request a stop; the background job sends it and repeats it
  until the AI service answers.
- **Evidence**: copied to the private, encrypted store (the same as identity documents), because the AI service keeps it
  for about an hour only.
- **Reconciliation**: every active session is read about once a minute, so a missed webhook loses nothing.

Warning types: `phone_detection` → `PhoneDetected`, `multiple_faces` and `exam_terminated` → `MultipleFacesDetected`,
`eye_tracking` → `LookingAway`, `face_mismatch` → `IdentityMismatch`, `face_validation_failed` → `SpoofSuspected`,
`face_missing` → `NoFaceDetected`, any other → `OtherAiWarning`.

## 7. Data

Tables `AiSessions`, `AiWebhookDeliveries`, `AiEvidenceFiles`; new columns on `ProctoringEvents`. Migration
`20261228022226_AddAiProctoringSessions` (additive; see `DATABASE_MIGRATIONS.md`). The client token is stored encrypted
and removed when the session ends.

## 8. Try it on one machine

1. Apply the migration to the development database (`DATABASE_MIGRATIONS.md`, back up first).
2. Start the AI service (PowerShell, in the AI folder):

   ```powershell
   $env:EXAMORA_DEV_MODE = "1"
   $env:EXAMORA_WEBHOOK_URL = "http://localhost:5168/api/ai/events"
   $env:EXAMORA_WEBHOOK_SECRET = "dev-webhook-secret"
   python run_api.py
   ```

   <http://127.0.0.1:8000/health> must show `"models_ready": true`.
3. Give the backend the same values (in the backend folder; these are local test values only):

   ```powershell
   dotnet user-secrets set "AiProctoring:Enabled" "true" --project src/ExamProctoring.Api
   dotnet user-secrets set "AiProctoring:Instances:0:Url" "http://127.0.0.1:8000" --project src/ExamProctoring.Api
   dotnet user-secrets set "AiProctoring:Instances:0:WsUrl" "ws://127.0.0.1:8000" --project src/ExamProctoring.Api
   dotnet user-secrets set "AiProctoring:ApiKey" "dev-key" --project src/ExamProctoring.Api
   dotnet user-secrets set "AiProctoring:WebhookSecret" "dev-webhook-secret" --project src/ExamProctoring.Api
   ```

4. Run the backend and the website. As a student: upload the card, consent, do the camera check (look at the camera, turn
   the head as asked), start the exam. Cover the camera for 5 seconds: a warning appears, and about 10 seconds later the
   instructor sees its screenshot and video. Submit: the AI service's log shows the session ended.
5. Lost session: stop the AI service during an exam and start it again. Within a minute the instructor gets
   "monitoring lost".

In Development the webhook also accepts `http://` (it is not redirected to `https://`), because Python does not trust the
development certificate.

On a server: the AI service needs a public `https://`/`wss://` address, its own long random key and secret, and
`EXAMORA_ALLOWED_ORIGINS` set to the website's address. A backend on shared hosting cannot reach an AI service that runs
on a laptop.

## 9. What was tested, and what was not

Tested (2026-12-28):

- Unit and integration tests with a stand-in AI service (`AiRulesTests`, `ExamoraAiClientTests`,
  `StudentExamTests.AiProctoring`).
- One scripted run against the **real** AI service at `952c5f7`, on one Linux machine with the disposable test database:
  sessions created, frames streamed over the WebSocket, a still photo not verified, the webhook received and its signature
  accepted, a "no face" warning stored with its screenshot and video, submit stopping the AI, a forgotten session found and
  the instructor alerted, and a card photo refused by the AI uploaded again.

- The attempts setting in a browser against the real AI service (still photo as the camera, so every attempt fails, and
  shorter waits between attempts): limit 4 with the page reloaded after 2 attempts, blocked after exactly 4, an
  instructor's reset, then limit 1, blocked after exactly 1.

**Not tested:** a real person passing the check in front of a real camera (in the scripted run the pre-exam verdict was
set by a test harness, because nobody was there to turn their head); phone, eye-tracking, identity-mismatch and
two-person warnings from a real camera; several AI instances or several students at the same time; HTTPS/WSS; staging.
