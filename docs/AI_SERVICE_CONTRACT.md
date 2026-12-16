# Examora AI service: proposed HTTP contract (v1, draft for AI team review)

Status: **proposal** (2026-12-02). Nothing here exists yet on the AI side. The Backend will be built against this
contract with the integration **disabled by default**; no feature is reported as working until the real service passes
the checks in §6.

Who calls whom: **only the Backend calls the AI service.** Browsers and the mobile app never call it directly; they send
images and files to the Backend, which checks the user, the exam and the limits, then calls the AI service.

---

## 1. Common rules (all endpoints)

| Topic | Rule |
|---|---|
| Base URL | Configurable in the Backend (`AiService:BaseUrl`), e.g. `https://ai.examora.example/`. HTTPS required outside local development. |
| Versioning | Paths start with `/v1/`. Breaking changes need `/v2/`; adding optional response fields is allowed in v1. |
| Authentication | `Authorization: Bearer <API key>`. One shared secret per environment (dev, staging, production), stored only in environment variables on both sides. Missing or wrong key → `401`. |
| Content type | `application/json; charset=utf-8` for requests and responses. Field names in **camelCase**. |
| Request id | Every request body carries `requestId` (GUID string, made by the Backend). The service echoes it in the response and in its own logs, so both sides can trace one call. |
| Images | Base64 in JSON (`{ "contentType": "image/jpeg", "data": "<base64>" }`). Allowed: `image/jpeg`, `image/png`. Max **2 MB decoded** per image. Recommended at least 480×360, one face, frontal, good light. The Backend already rejects other types and sizes before calling. |
| Privacy | The service **must not store** images, embeddings or lecture text, and must not log image data, base64, or lecture text. Logging `requestId`, timings, scores and error codes is fine. |
| Errors | Non-2xx responses use this body: `{ "code": "invalid_image", "message": "human readable", "requestId": "…" }`. Codes are listed per endpoint. |
| Business outcomes are not errors | "No face", "two faces", "spoof detected" and "not the same person" are **normal results** (HTTP 200 with the outcome in the body), because the Backend must record them. 4xx is only for malformed requests. |
| Timeouts | Backend timeouts: face endpoints **10 s**, health **3 s**, question generation **120 s**. Target p95: face ≤ 3 s, generation ≤ 60 s. |
| Retries | The Backend retries **once** after 1 s on connection failure or `503`, only for `health` and question generation. Face verification is not retried automatically (the student simply tries again). |
| Service down | On timeout, connection failure, `5xx` or a response that does not match this contract, the Backend returns `503` with code `ai_service_unavailable` to the client. It **never** treats that as a pass. |

## 2. `GET /v1/health`

Response `200`:

```json
{
  "status": "ok",
  "version": "1.0.3",
  "capabilities": {
    "faceVerification": { "available": true, "model": "ArcFace", "detector": "retinaface" },
    "antiSpoofing":    { "available": true, "model": "MiniFASNet" },
    "questionGeneration": { "available": true, "model": "<llm name>" }
  }
}
```

`status` is `ok` or `degraded` (some capability unavailable). The Backend shows this on its own status endpoint for admins.

## 3. Face: `POST /v1/faces/analyze` (registration check)

Used when a student's **reference face** is registered. Checks there is exactly one usable, live face.

Request:

```json
{
  "requestId": "0f8c…",
  "image": { "contentType": "image/jpeg", "data": "<base64>" },
  "checks": ["face", "quality", "liveness"]
}
```

Response `200`:

```json
{
  "requestId": "0f8c…",
  "faceCount": 1,
  "face": { "box": { "x": 120, "y": 80, "width": 210, "height": 260 }, "qualityScore": 0.91 },
  "liveness": { "isLive": true, "score": 0.97, "threshold": 0.80, "model": "MiniFASNet" },
  "accepted": true,
  "problems": []
}
```

- `accepted` = exactly one face **and** quality ≥ quality threshold **and** `liveness.isLive`.
- *Dec 2026*: the reference can also come from a photo of the student's **Academic ID card**. Then the Backend sends
  `"checks": ["face", "quality"]` (no `"liveness"`: a printed card photo is never live), and `accepted` = exactly one
  face **and** quality ≥ threshold; `liveness` may be `null`. The service must honour `checks` and not report
  `spoof_suspected` for a card when liveness was not asked for. The card face is usually small: `face_too_small` should
  use a threshold that a clear phone photo of a card passes.
- `problems` (zero or more): `no_face`, `multiple_faces`, `face_too_small`, `low_quality`, `spoof_suspected`.
- When `faceCount` is 0, `face` and `liveness` may be `null`.

## 4. Face: `POST /v1/faces/verify` (pre-exam check)

Compares a **live photo** taken just before the exam with the student's **reference photo**, and checks liveness of the
live photo. The service is **stateless**: the Backend sends the reference image each time (it is stored encrypted in the
Backend), so the AI side keeps no biometric data.

Request:

```json
{
  "requestId": "6a1d…",
  "reference": { "contentType": "image/jpeg", "data": "<base64>" },
  "probe":     { "contentType": "image/jpeg", "data": "<base64>" },
  "checks": ["match", "liveness"]
}
```

Response `200`:

```json
{
  "requestId": "6a1d…",
  "faceCount": 1,
  "match": { "isMatch": true, "metric": "cosine", "distance": 0.41, "threshold": 0.68, "model": "ArcFace" },
  "liveness": { "isLive": true, "score": 0.95, "threshold": 0.80, "model": "MiniFASNet" },
  "verified": true,
  "problems": []
}
```

- `verified` = exactly one face in the probe **and** `match.isMatch` **and** `liveness.isLive`.
- `problems`: `no_face`, `multiple_faces`, `face_too_small`, `low_quality`, `spoof_suspected`, `face_mismatch`,
  `reference_unusable` (no usable face in the reference; the student must register again).
- `match` is `null` when there is no single face to compare.

**Thresholds** are owned and tuned by the AI team (slide 44: tuned on our own data). Starting values: ArcFace cosine
distance **≤ 0.68** = match (the DeepFace default), liveness score **≥ 0.80** = live. The service always returns the
threshold it used, and the Backend stores score and threshold with every attempt, so results can be audited later.

## 4b. Exam monitoring: `POST /v1/proctoring/frame` (during the exam)

*Added 2026-12-16; implemented in the AI team's repository (`service/`, models of the desktop proctoring program) and
in the Backend (`POST /api/attempts/{id}/frames`).* The exam page sends one webcam frame about every 5 s to the Backend,
which forwards it here. The service is **stateless**: it reports what this one frame shows; the Backend keeps the
history and decides when several frames in a row are an incident. Nothing is stored.

Request:

```json
{
  "requestId": "9c2e…",
  "image": { "contentType": "image/jpeg", "data": "<base64>" },
  "gazeBaseline": { "headYaw": 0.01, "irisH": -0.02, "headPitch": 0.62, "eyeV": 0.09 }
}
```

`gazeBaseline` (optional): the student's own "looking at the screen" position, which the Backend measures as the median
of the first frames' gaze values. Without it `gaze.direction` is `null`.

Response `200`:

```json
{
  "requestId": "9c2e…",
  "faceCount": 1,
  "phone": { "detected": false, "confidence": 0.03, "threshold": 0.40, "model": "YOLO11" },
  "gaze": { "faceFound": true, "direction": "CENTER", "headYaw": 0.02, "irisH": -0.01, "headPitch": 0.61,
            "eyeV": 0.08, "blink": 0.04, "model": "MediaPipe FaceLandmarker" }
}
```

- `faceCount`: faces at least 40 px high (YuNet).
- `phone`: YOLO11 "cell phone" (COCO 67) with look-alike rejection; `detected` = `confidence >= threshold`. `null` when
  the model is not loaded.
- `gaze`: MediaPipe Face Landmarker. `direction` is one of `CENTER`, `LEFT`, `RIGHT`, `DOWN`, `UP`, `AWAY`, `CLOSED`,
  `NO_FACE`, relative to `gazeBaseline`. `null` when the model is not loaded.
- `/v1/health` adds `phoneDetection` and `gazeTracking` capabilities.

Backend rules (`ProctoringFrames` settings): `NoFaceDetected` after 2 frames in a row without a face,
`MultipleFacesDetected` after 2 with more than one, `PhoneDetected` when 2 of the last 3 frames show a phone (with the
highest confidence), `LookingAway` after 3 frames looking left, right, down or away; the same type at most once a
minute. Once in every 5-minute interval, at a random moment, the frame is compared with the registered Academic ID
photo through §4 (`verify`); a mismatch confirmed on the next frame is `IdentityMismatch`. A failure of the service is
never an incident.

## 5. Questions: `POST /v1/practice/questions` (AI self-assessment)

The Backend extracts the text from the student's PDF or Word file and sends **text**, not the file, so any provider
(AI team service or the alternative provider) gets the same input.

Request:

```json
{
  "requestId": "b77e…",
  "language": "en",
  "source": { "title": "Lecture 3 – Normalization", "text": "…extracted lecture text, max 60,000 characters…" },
  "options": {
    "questionCount": 10,
    "questionTypes": ["mcq_single", "mcq_multi"],
    "difficulty": "mixed",
    "optionsPerQuestion": 4
  }
}
```

- `language`: `en` or `ar` (the language the questions are written in).
- `questionCount`: 1–30. `difficulty`: `easy`, `medium`, `hard`, `mixed`. `optionsPerQuestion`: 2–6.

Response `200`:

```json
{
  "requestId": "b77e…",
  "model": "<llm name>",
  "questions": [
    {
      "type": "mcq_single",
      "text": "Which normal form removes partial dependencies?",
      "options": [
        { "text": "1NF", "isCorrect": false },
        { "text": "2NF", "isCorrect": true },
        { "text": "3NF", "isCorrect": false },
        { "text": "BCNF", "isCorrect": false }
      ],
      "explanation": "2NF requires every non-key attribute to depend on the whole key.",
      "difficulty": "easy"
    }
  ]
}
```

Rules the Backend enforces on every response (invalid questions are dropped, never shown):

- `mcq_single` has exactly one correct option; `mcq_multi` has at least one correct **and at least one wrong** option;
  2–6 options; no empty or duplicate option text (case-insensitive); no duplicate question text.
- Only the types listed in `options.questionTypes` are accepted (`mcq_multi` only when the student allowed it).
- At most 100 questions in a response; extra valid questions beyond `questionCount` are ignored.
- Question text ≤ 2,000 characters, option ≤ 500, explanation ≤ 2,000.
- If fewer valid questions come back than requested, the practice exam is saved with what is valid and says so; if none
  are valid, generation is marked failed.

Errors: `400 invalid_request`, `413 source_too_long`, `422 source_insufficient` (not enough content to write questions),
`429 rate_limited`, `503 model_unavailable`.

## 6. Acceptance checks before the Backend reports a feature as working

Run against the **real** AI service on dev or staging:

1. `GET /v1/health` returns `ok` with the expected capabilities.
2. Register a reference photo of a test person → `accepted: true`.
3. Verify a new photo of the same person → `verified: true`; a different person → `face_mismatch`; a photo of a printed
   photo or a phone screen → `spoof_suspected`; two people → `multiple_faces`; empty frame → `no_face`.
4. Wrong API key → `401`; service stopped → Backend returns `ai_service_unavailable`, the exam cannot start when
   verification is required.
5. Generate 10 questions from a real lecture PDF and DOCX → 10 valid questions; nonsense text → `source_insufficient`.

Use **test people who agreed**, never real student identity documents.

## 7. Backend side (for information)

- `IFaceVerificationService` with two implementations: `Disabled` (default; returns "not configured", never a pass) and
  `HttpAiService` (this contract). Selected by `FaceVerification:Provider` = `Disabled | AiService`.
- `IPracticeQuestionGenerator` with `Disabled` (default), `AiService` (this contract) and `Anthropic` (alternative).
  Selected by `PracticeGeneration:Provider`. The Backend **never switches provider automatically**; changing it is a
  configuration change made by a person, because the alternative provider costs money per call.
- Reference photos are encrypted at rest like identity documents. Live photos from the pre-exam check are **not kept**:
  only the outcome, problem codes, scores and thresholds are stored.
- Implemented on the Backend (2026-12-02): `AiServiceFaceVerification` (this contract, strict response checks), settings
  `FaceVerification:Provider`, `AiService:BaseUrl`, `AiService:ApiKey`, `AiService:FaceTimeoutSeconds` (10). Tested only
  against a stub; **not yet run against the real service** (§6 is still open).
- Implemented on the Backend (2026-12-02): `AiServicePracticeGenerator` (§5, one retry after 1 s on a connection failure or
  `503`, `AiService:GenerationTimeoutSeconds` 120) and `AnthropicPracticeGenerator` (alternative; streamed, structured
  JSON output, model `Ai:Anthropic:Model`), selected by `PracticeGeneration:Provider`. Both tested only against stubs;
  **neither has been run against a real provider** (§6 step 5 is still open; an Anthropic run costs money and needs the
  project owner's approval). The Backend extracts the text of PDF (PdfPig, text layer only, no OCR) and `.docx` files itself.

## 8. Questions for the AI team

1. Where will the service run for staging (URL), and can it reach / be reached over HTTPS?
2. Python framework (FastAPI suggested, it produces OpenAPI from this contract).
3. Confirm thresholds, and whether `qualityScore` is available from your detector.
4. Can the LLM produce Arabic questions, and which model will you use (cost per call)?
5. Expected latency on the hardware you will use (CPU only?).
