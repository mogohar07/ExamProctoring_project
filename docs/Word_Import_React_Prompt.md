You are adding "Import exam from Word" to the React instructor web app (frontend/) of the AI-Based Exam
Proctoring System. The app follows docs/AI_Exam_Proctoring_Frontend_Developer_Handover.html (revision 3):
React + TypeScript + Vite, the typed API client in src/api, the existing exam editor, QuestionForm and
QuestionsPanel, Arabic/English. The backend for this feature is DONE and pushed (commit b552c59 on main).
Read docs/API_Draft_Exams_and_Optional_Marks.md first: it overrides the handover where they differ
(especially handover D.12, which still describes parsing in the browser: that is obsolete).

OWNER DECISIONS (fixed)
- Create Exam offers TWO methods: "Create manually" (existing) and "Import from Word (.docx)".
- The .docx is parsed by the BACKEND. Do not parse Word files in the browser and do not add a .docx library.
  It is NOT AI generation.
- Questions without marks may be saved in a DRAFT exam (marks = null) and filled in later. Never fill in
  marks or a correct answer automatically; never use 0 for "no marks".
- Publishing is checked by the server: it is refused while any question has no marks.
- Importing or saving never publishes. Publish needs the instructor's confirmation.

STEP 1 - VERIFY BEFORE CODING
1. Run git status; preserve all existing changes. Read the handover sections C, D.4-D.6, D.11, D.13,
   F, H and docs/API_Draft_Exams_and_Optional_Marks.md.
2. Confirm the contracts in the backend source (the source wins over this prompt):
   - ExamsController.ImportDocx (POST /api/exams/import/docx) and Application/Exams/Import/
     DocxImportResponse.cs, ImportIssueCodes.cs, ExamImportService.cs.
   - ExamsController.CreateExamWithQuestions (POST /api/exams/with-questions) and
     Application/Exams/DraftExamRequest.cs.
   - QuestionResponse.cs (marks is nullable), QuestionService.cs, PublicationCheck.cs.
3. Note what is already done in frontend/ (commit b552c59): src/types/api.ts has marks: number | null;
   QuestionsPanel shows "No marks yet" and a "without marks" count; QuestionForm opens with an empty
   marks field. These were not type-checked: run npm install, typecheck and tests first and fix anything.

BACKEND CONTRACT (implemented)
1) Parse: POST /api/exams/import/docx, multipart/form-data, ONE file in field "file", .docx only,
   max 10 MB. Stateless: stores nothing. Instructor only. Rate limit 10 requests per minute per IP.
   200 body:
   { "summary": { "found", "ready", "needsAttention", "notImported" },
     "questions": [ { "index", "status": "Ready"|"NeedsAttention"|"NotImported",
                      "type": "Mcq"|"Essay"|null, "text", "marks": number|null, "modelAnswer": string|null,
                      "options": [ { "text", "isCorrect" } ], "issues": [ { "code", "message" } ],
                      "sourceText" } ],
     "unassignedText": [ string ],
     "unsupportedContent": [ { "questionIndex": number|null, "kind": "Image"|"Table"|"Equation"|"Other" } ] }
   found = 0 is a valid result: show the format help.
   Issue codes (translate by code; message is English): text_missing, text_too_long, too_few_options,
   too_many_options, option_text_missing, option_too_long, duplicate_option_text,
   option_letters_out_of_sequence, no_correct_answer, multiple_correct_answers,
   answer_not_matching_option, conflicting_answer_markers, answer_without_options, marks_missing,
   marks_invalid, model_answer_too_long, unsupported_content, unrecognized_lines, ambiguous_split.
   Errors: 400 validation_failed (errors.file: "A .docx file is required.", "Upload exactly one file.",
   "The file is empty."), 400 import_file_unsupported (not a .docx, macro-enabled, template),
   400 import_file_unreadable (damaged, password-protected, too big when unpacked, more than 500
   questions, took too long), 413 (larger than 10 MB), 429 (rate limit), 401/403 as usual.
2) Save: POST /api/exams/with-questions, JSON:
   { "title", "description", "startsAt" (ISO with offset, as POST /api/exams), "durationMinutes",
     "questions": [ QuestionRequest ] }   1..500 questions, positions = order sent.
   QuestionRequest = { "type", "text", "marks" (number or null), "modelAnswer", "options": [ { "text", "isCorrect" } ] }.
   The import questions may be sent as they are (extra fields are ignored), but each must pass the
   normal question rules; only marks may be missing. ALL OR NOTHING: on any error nothing is saved.
   201: { "exam": ExamResponse (status "Draft"), "questions": [ QuestionResponse ] }.
   400 validation_failed with errors keyed title, description, startsAt, durationMinutes, questions,
   questions[i], questions[i].type|text|marks|modelAnswer|options, questions[i].options[j].text,
   questions[i].options[j] (i, j from 0); "Start time must be in the future." on startsAt.
3) Edit later: PUT /api/questions/{id}. marks may be null only while the exam is Draft; on a Published
   exam: 400, errors.marks "Marks are required for a question of a published exam."
4) Publish: POST /api/exams/{id}/publish. 409 exam_not_publishable with detail such as
   "Question 2 has no marks. Add marks before publishing." Show the detail and scroll to that question.

WHAT TO BUILD
- API client (src/api): importDocx(file, { signal, onProgress }) with FormData field "file" (use
  XMLHttpRequest or fetch; upload progress needs XHR), and createExamWithQuestions(request). Types for
  every DTO above in src/types/api.ts. The auth handling of apiRequest still applies.
- Create Exam method choice: two cards, "Create manually" and "Import from Word (.docx)".
- Import wizard: Details (title, description) -> Choose file -> Upload and read -> Review -> Schedule
  -> Save as Draft -> Publish (optional, confirmed). Reuse ExamForm fields and the existing publish action.
- Choose file: <input type="file" accept=".docx"> plus drag and drop; check extension and size
  (<= 10 MB) before uploading. Show the format help: questions numbered "1." (or Word numbering),
  options "A)", "Answer: B" or "*" before the correct option, "Marks: 2" or "(2 marks)",
  "Model answer: ...", Arabic markers "س1", "أ)", "الإجابة:", "الدرجة:", "الإجابة النموذجية:".
  Images, equations and complex tables are not imported.
- Upload: progress bar, cancel button (AbortController); never auto-retry the upload.
- Review screen:
  * summary "N found · X ready · Y need attention · Z not imported"; filter "only needs attention";
  * each question as an editable card reusing QuestionForm logic (type, text, options with one correct
    radio, marks, model answer), its status, its issues in plain localized words (by code), and a
    collapsible "As written in the document" with sourceText;
  * ambiguous_split means the server could not tell where a question ends: ask the instructor to check
    that question and the next one;
  * remove, add and reorder questions; a "set marks for all questions without marks" action that applies
    only the value the instructor types;
  * an "Unassigned text" section and a list of content that was not imported (per question);
  * NotImported questions are dropped unless the instructor fixes them;
  * Continue when there is at least one question and every question passes the client rules EXCEPT
    missing marks, which is allowed (show a warning that publishing needs them).
- Save: one call to POST /api/exams/with-questions after the schedule step. On 400 map errors to the
  details, the schedule fields or the matching card (questions[i] = position i in the list sent); fix
  and resend (nothing was saved). After a network error with no response, check GET /api/exams before
  resending to avoid a duplicate draft.
- After saving: open the Draft exam details page; offer "Publish" (confirmation) or "Keep as draft".
  If publish is refused for missing marks, show the detail and open that question's editor.
- Allow saving marks as empty in QuestionForm for a Draft exam (send null), and require marks for a
  Published exam (the server enforces it either way).
- Errors: friendly messages for every code above, network errors and 500 (no server detail).
- Losing work: beforeunload warning while the wizard has unsaved changes; optional sessionStorage
  autosave of the wizard (never tokens).
- Localization: every new string in Arabic and English; RTL for Arabic; document text with dir="auto".

TESTS (vitest + Testing Library)
- Unit: file checks, import response and error mapping, issue-code texts, nullable marks in totals and
  QuestionForm, Continue rules (missing marks allowed, others blocked), "never auto-fill" rules, mapping
  of questions[i].field errors.
- Components: method choice, file step states (uploading, cancelled, errors), review with
  Ready/NeedsAttention/NotImported cards, editing an issue away, "No marks yet", Arabic RTL.
- API client: multipart request shape and the with-questions JSON with mocked fetch/XHR;
  400/409/413/429 handling; marks null round trip.
- Flow: save -> Draft; save 400 -> nothing saved, errors on the right cards; publish refused for missing
  marks -> editor opens; publish after fixing marks.
- Run npm install, npm run typecheck, npm test and npm run build; report the real results. Test live
  against a running backend when available; never claim live integration that was not run.

SAFETY
- Do not modify the backend (src/, tests/), migrations, the Flutter app or the handover documents.
- No secrets in source; the API base URL stays in .env (VITE_ variables), not committed.
- Never stage, commit, push, reset, stash, clean or discard changes without my explicit authorization.
- Ask me only if a real blocker or a product decision remains.

FINAL REPORT
Features implemented; live tests run or not; files created or changed; packages added and why; commands
run with real results; screenshots (English and Arabic) if available; remaining gaps.
