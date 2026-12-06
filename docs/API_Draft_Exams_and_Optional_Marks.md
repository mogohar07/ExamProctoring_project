# API change: Draft exams with optional marks (2026-10-25)

This note covers the owner decision of 2026-10-25 and applies to the website and the mobile app. A Word import is reviewed and then saved as a **Draft** exam in one request. A question may be saved **without marks** while its exam is a Draft. **Publishing requires valid marks** for every question.

Where an older handover section says otherwise, this note wins:
- React handover: C.5, D.5, D.13 and the implementation prompt.
- Flutter handover: D.16, D.18 and E.5.

## 1. Workflow

1. `POST /api/exams/import/docx`. The server parses the Word file and returns questions for review. It is stateless: no exam, question or file is stored.
2. The instructor reviews and edits the questions in the app, then enters the exam details: title, description, start time and duration.
3. `POST /api/exams/with-questions`. The server saves the exam and all its questions as a new **Draft**, in one transaction.
4. The instructor fills in any missing marks with `PUT /api/questions/{id}`.
5. `POST /api/exams/{id}/publish`. The server refuses while any question has no marks or is otherwise invalid.

Importing or saving never publishes an exam.

## 2. `marks` can be `null` (breaking change for typed clients)

- `QuestionResponse.marks` is `number | null`. `null` means the marks are not set yet; it never means 0.
- `QuestionRequest.marks` may be `null` or left out, but only for a question of a **Draft** exam.
- A value that is sent must still be greater than 0, at most 9999.99, with at most 2 decimals. The messages are unchanged: "Marks must be greater than 0.", "Marks must be at most 9999.99." and "Marks can have at most 2 decimal places.". The message "Marks are required." is no longer returned for a Draft.
- On a **Published** exam, `POST /api/exams/{examId}/questions` or `PUT /api/questions/{id}` with no marks returns **400** `validation_failed` with:
  - `errors.marks`: "Marks are required for a question of a published exam."
- The server never fills in a default.

**What clients must do:**
- Show "No marks yet" (or the localized equivalent) for `null`.
- Leave `null` out of totals and show a count of questions without marks.
- Open the editor with an empty marks field.

## 3. `POST /api/exams/with-questions`

This endpoint is for instructors only, under the same `InstructorOnly` policy as the other exam endpoints:
- 401 `token_invalid` without a valid token;
- 403 for students and admins;
- 403 `password_change_required` while a password change is pending.

The new exam belongs to the caller.

**Request (JSON):**

```json
{
  "title": "Midterm",
  "description": null,
  "startsAt": "2026-11-02T09:00:00+03:00",
  "durationMinutes": 60,
  "questions": [
    { "type": "Mcq", "text": "Capital of France?", "marks": 2,
      "options": [ { "text": "Paris", "isCorrect": true }, { "text": "Lyon", "isCorrect": false } ] },
    { "type": "Essay", "text": "Explain the water cycle.", "marks": null,
      "modelAnswer": "Evaporation, condensation, precipitation." }
  ]
}
```

- The exam fields follow the rules of `POST /api/exams`.
- Each question follows the rules of `POST /api/exams/{examId}/questions`, except that `marks` may be `null`.
- There must be 1 to 500 questions, and their positions are 1..n in the order sent.
- Questions returned by the import can be sent as they are. Their extra fields (`index`, `status`, `issues`, `sourceText`) are ignored, but every question must pass validation. A `NeedsAttention` question with only `marks_missing` passes; other issues must be fixed first.

**201 response:**

```json
{ "exam": ExamResponse /* status "Draft", publishedAt null */,
  "questions": [ QuestionResponse, ... ] }
```

**400 `validation_failed`:** nothing is saved. Every problem is listed under `errors`, with field keys in the request's own camelCase:
- exam keys: `title`, `description`, `startsAt`, `durationMinutes`;
- the list itself: `questions` ("At least one question is required.", "At most 500 questions can be saved at once.");
- one question: `questions[i]` ("Question is required."), `questions[i].type`, `questions[i].text`, `questions[i].marks`, `questions[i].modelAnswer`, `questions[i].options`, `questions[i].options[j].text` and `questions[i].options[j]`. `i` and `j` count from 0.

A start time in the past gives `startsAt`: "Start time must be in the future."; it is checked after the field rules.

**Atomicity:** the exam, its questions and their options are written in one database transaction. If any check or write fails, no exam and no question from the request remains, so a retry cannot create duplicates of a partial save.

## 4. Publishing

`POST /api/exams/{id}/publish` checks every question on the server, so the same rules apply to the website, the app and any other client. A question without marks gives **409** `exam_not_publishable`, with a `detail` such as:

> Question 2 has no marks. Add marks before publishing.

Invalid marks (0 or below) still give "Question N has invalid marks.". All other publish rules and messages are unchanged.

## 5. Database

Migration `20261025025918_MakeQuestionMarksNullable`:
- `Questions.Marks` changes from `decimal(6,2) NOT NULL` to `decimal(6,2) NULL`.
- `CK_Questions_Marks ([Marks] > 0)` is dropped and added back with the same rule. NULL passes the check; 0 and negative values are still rejected.
- Existing rows are not changed.
- **Rolling back** stops with an error while any question has no marks. It does not write a default value.

**Deployment:** apply the migration before deploying the new API. The old API cannot read a NULL marks value, so do not roll the API back while questions without marks exist.
