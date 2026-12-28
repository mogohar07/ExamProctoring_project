# Proctoring setup

What the backend does for proctoring, how to configure it, and what it cannot do.

## What exists

| Part | Where | Notes |
|---|---|---|
| Consent | `POST /api/exams/{id}/consent` | Required before an attempt starts (`Proctoring:RequireConsent`, default true). Stored once per student and exam. |
| Browser events | `POST /api/attempts/{id}/events` | The website reports what it detects. Each event is stored with its weight; most raise the attempt's warning count. |
| Heartbeat | `POST /api/attempts/{id}/heartbeat` | The exam page calls it every `heartbeatIntervalSeconds` (in the attempt response). A background job records `HeartbeatMissed` when an open attempt is silent for longer than `Proctoring:HeartbeatGraceSeconds`. |
| Warning limit | exam `warningLimit` | When the warning count reaches it, the attempt becomes `Terminated`: answers are locked, saved answers are graded, the student is notified. |
| Review | `GET /api/incidents`, `PUT /api/incidents/{id}/decision`, `GET /api/exams/{id}/integrity` | The exam's instructor dismisses or confirms each event. The integrity score and risk level are advisory: they never change marks and are never shown to students. |
| Collusion report (FR-31) | `GET /api/exams/{id}/collusion` | After the exam ends, compares every pair of answers to each Essay and Code question (word-sequence similarity, Arabic normalized) and lists the pairs at or above `Collusion:ThresholdPercent`. Calculated on request; advisory only; never shown to students. |
| Website only | `[RequireWebExamClient]` on every exam-taking endpoint | See "Limits". |

Event types the website may send: `TabOrWindowSwitch`, `FullscreenExit`, `CopyPasteAttempt`, `ContextMenuAttempt`,
`ScreenshotKeyPressed`, `NoFaceDetected`, `MultipleFacesDetected`, `LookingAway`, `VoiceDetected`, `CameraOrMicLost`.
`HeartbeatMissed` is recorded by the server only, and so are `IdentityMismatch` and `OtherAiWarning` (the Examora AI
service). With AI proctoring on, the AI service's own warnings are stored as incidents with their screenshot and video:
see `EXAMORA_AI_INTEGRATION.md`.

## Configuration (`Proctoring` section)

| Key | Default | Meaning |
|---|---|---|
| `RequireConsent` | true | Refuse to start an attempt without consent (`409 proctoring_consent_required`). |
| `TerminateAtWarningLimit` | true | End the attempt when warnings reach the exam's limit. When false, warnings are only counted. |
| `HeartbeatIntervalSeconds` | 15 | Told to the client. |
| `HeartbeatGraceSeconds` | 60 | Silence before `HeartbeatMissed` (checked every 30 s). |
| `MediumRiskFrom` / `HighRiskFrom` | 30 / 60 | Integrity score thresholds (score = sum of weights of events not dismissed). |
| `MaxEventsPerAttempt` | 500 | Events stored per attempt; later events still count as warnings. |
| `Weights` | Tab/window 3, fullscreen 3, copy/paste 2, context menu 2, screenshot key 2, no face 3, multiple faces 5, looking away 2, voice 3, camera/mic lost 4, heartbeat missed 2, identity mismatch 5, other AI warning 2 | Weight 0 = stored but neither scored nor a warning. |
| `NotWarnings` | `[HeartbeatMissed]` | Types that are scored but do not raise the warning count (a lost heartbeat is often the network). |

The warning limit itself is per exam (`warningLimit`, 1–20; new exams take `Exams:WarningLimit`, default 20).

## Configuration (`Collusion` section)

| Key | Default | Meaning |
|---|---|---|
| `ThresholdPercent` | 80 | A pair is reported when its similarity is at least this (50-100). |
| `MinWords` | 15 | Answers with fewer words are not compared (1-500): short answers are often alike by chance. |
| `ShingleSize` | 3 | Words per compared sequence (1-10). |

Environment variables: `Collusion__ThresholdPercent`, `Collusion__MinWords`, `Collusion__ShingleSize`. Out-of-range values stop the API at start.

## Limits (read before presenting this as secure)

- **Detection happens in the browser.** The backend records and enforces what the website reports. A student who changes
  the page's JavaScript can stop events from being sent. The heartbeat makes a page that stops talking visible to the
  instructor, but it cannot prove the page was honest.
- **No camera or microphone analysis exists in this backend.** The Examora AI service analyses the camera, when it is
  turned on (`EXAMORA_AI_INTEGRATION.md`); the backend then stores, encrypted, the screenshot and the short video of each
  warning and nothing else of the camera. There is no microphone analysis: `VoiceDetected` is accepted only if the website
  detects it.
- **"Website only" is based on request headers.** A session opened by logging in from an allowed website origin carries
  `cli=web` in its token, and exam-taking requests must also carry that origin (or be same-origin). Browsers set these
  headers themselves, which stops the mobile app and casual tools, but a determined user with a script can forge headers.
  It is a policy control, not a security boundary.
- Termination is final for that attempt; there is no "reopen attempt" endpoint.
- **The collusion report compares text only.** It finds answers that share the same word sequences. It does not catch
  answers that were reworded or translated, it can flag answers that are alike because the question allows one wording
  (for example a definition from the lecture), and it skips MCQs. The instructor decides; nothing changes automatically.

## Enable for the website

`Cors:WebExamOrigins` (the same list that already controls CORS) must list the website's origin, exactly as the browser sends it:

```json
"Cors": { "WebExamOrigins": [ "https://exam.example.edu" ] }
```

Development already allows `http://localhost:5173` (`appsettings.Development.json`). Logins from any other origin, or with
no origin (the Flutter app), can use everything except exam-taking.
