# Claude Code prompt — Backend: import an exam from a Word (.docx) document

**For:** the backend developer. Open the repository root in Claude Code and paste everything inside the box below.
**Date:** 2026-10-24. **Owner decision:** Word documents are parsed **on the server**, so the React website and the Flutter app use the same API.

```text
You are adding a new backend capability to the AI-Based Exam Proctoring System (graduation project):
importing an existing exam from a Word (.docx) document. The backend is the ASP.NET Core (.NET 10) Web API
in src/ (Clean Architecture: Domain, Application, Infrastructure, Api; SQL Server; EF Core; FluentValidation;
ProblemDetails errors with a "code" extension; xUnit v3 unit and integration tests).

WHAT THE FEATURE IS
- An instructor uploads a .docx that ALREADY contains exam questions. The server reads it and returns the
  questions it can recognize, with every problem reported per question. The instructor then reviews and
  corrects them in the React or Flutter app, and the app saves them with the EXISTING endpoints
  (POST /api/exams, then POST /api/exams/{examId}/questions for each question, then publish).
- This is NOT AI generation of questions from lecture material (that is a separate planned feature).
- The import endpoint is STATELESS: it parses and returns a result. It never creates an exam, never saves
  questions, never stores the file, and never publishes anything.

STEP 1 - INSPECT AND PLAN BEFORE CODING (then stop and wait for my approval)
1. Run git status and note every existing local change; preserve all of them (there are whitespace-only
   edits in AccountAdminService.cs and Infrastructure/DependencyInjection.cs that are not yours).
2. Read: architecture-proposal.md (Revision 3.10; sections 2.2, 4, 5, 6, 7, 8; decisions D25-D36),
   docs/AI_Exam_Proctoring_Frontend_Developer_Handover.html sections D.12-D.13 (format and rules of the
   import), src/ExamProctoring.Api/Controllers/ExamsController.cs and QuestionsController.cs,
   src/ExamProctoring.Application/Exams/* (QuestionRequest, QuestionRequestValidator, QuestionService,
   ExamService), src/ExamProctoring.Domain/Exams/* (QuestionRules, ExamFieldLimits), Common/ErrorCodes.cs,
   Api/Errors/ErrorResults.cs, Api/RateLimiting/*, Program.cs, Directory.Packages.props, and the tests in
   tests/ (especially ApiFactory and QuestionManagementTests).
3. Confirm that no upload, document-parsing or import code exists yet (search for IFormFile, multipart,
   OpenXml). If something already exists, report it instead of duplicating it.
4. Present a short plan with: the exact endpoint contract (below, adjusted only where the code requires it),
   the new error codes, the files you will add or change, the NuGet package and version, the limits, and the
   tests. Wait for my approval before writing code.

PROPOSED CONTRACT (adjust only with a stated reason)
- POST /api/exams/import/docx  (policy InstructorOnly, like ExamsController; also blocked by the forced
  password change like every other instructor endpoint)
  Request: multipart/form-data with one file field named "file".
  Response 200:
  {
    "summary": { "found": 12, "ready": 9, "needsAttention": 2, "notImported": 1 },
    "questions": [
      {
        "index": 1,
        "status": "Ready" | "NeedsAttention" | "NotImported",
        "type": "Mcq" | "Essay" | null,
        "text": "...",
        "marks": 2.00 | null,
        "modelAnswer": "..." | null,
        "options": [ { "text": "...", "isCorrect": true | false } ],
        "issues": [ { "code": "no_correct_answer", "message": "No correct answer was found." } ],
        "sourceText": "the original lines from the document"
      }
    ],
    "unassignedText": [ "lines that matched no rule" ],
    "unsupportedContent": [ { "questionIndex": 3, "kind": "Image" | "Table" | "Equation" | "Other" } ]
  }
  The question fields use the SAME names and value formats as QuestionRequest, so a corrected question can
  be sent to POST /api/exams/{examId}/questions without conversion.
- Errors (ProblemDetails with "code"; add the codes to ErrorCodes.cs and ErrorResults.cs):
  400 validation_failed      - no file, or more than one file
  400 import_file_unsupported - not a .docx (wrong extension, not a ZIP/OOXML package, legacy .doc,
                               macro-enabled .docm, PDF, etc.)
  400 import_file_unreadable  - corrupted, password-protected/encrypted, or missing word/document.xml
  413 (request too large)    - over the size limit
  401/403 as for every protected endpoint; 429 if you add a rate limit (recommended).
  A readable document with no recognizable questions is NOT an error: return 200 with "found": 0 so the
  apps can show the format help.

DOCUMENT FORMAT TO RECOGNIZE (same as handover D.12.3; English and Arabic)
- Question start: "1." "1)" "Q1." "Question 1:" or Arabic "س1" (with any of . ) : -).
- MCQ options: letter A-H (or a-h) followed by ")" "." or "-"; Arabic letters أ ب ج د ه و ز ح likewise.
- Correct answer: either "*" immediately before the option letter, or a line "Answer: B" /
  Arabic "الإجابة: ب".
- Marks: "Marks: 2" or "(2 marks)" / Arabic "الدرجة: 2".
- Essay: a question with no option lines; optional "Model answer: ..." / Arabic "الإجابة النموذجية: ...".
- Read paragraph text in document order (body paragraphs; also text inside simple tables only if you can
  keep it unambiguous, otherwise report it as unsupported content). Images, equations, text boxes, charts
  and embedded objects are not imported; report them per question.

RULES: REPORT, NEVER GUESS
- Never invent a correct answer, marks, options or question type. Uncertain results are NeedsAttention.
- Validate each extracted question with the existing rules (QuestionRules, ExamFieldLimits and
  IExamSettings.MaxMcqOptions): text 1-4000, option text 1-1000, model answer <= 4000, marks > 0 and
  <= 9999.99 with <= 2 decimals, MCQ 2..MaxMcqOptions options, exactly one correct, no repeated option text
  (trimmed, case-insensitive), Essay has no options. Each failed rule becomes an issue with a stable code,
  e.g. no_correct_answer, multiple_correct_answers, answer_not_matching_option, too_few_options,
  too_many_options, duplicate_option_text, marks_missing, marks_invalid, text_missing, text_too_long,
  option_too_long, model_answer_too_long, unsupported_content, ambiguous_split.
- Keep every line that matches no rule in unassignedText; nothing disappears silently.
- Status: Ready only if no issues; NotImported when the block cannot be turned into a question at all.

SECURITY AND LIMITS
- Accept only .docx: check the extension AND the content (ZIP signature, OOXML main part
  word/document.xml, content type of a normal Word document; reject .docm/macro content).
- Size limit 10 MB for this endpoint ([RequestSizeLimit] and multipart limits); reject larger files early.
- Protect against ZIP bombs: limit total uncompressed size and number of parts; stop parsing on timeout
  (for example 10 seconds) and return import_file_unreadable.
- Read in memory or a temp stream; never write the file to disk permanently; never log document content.
- Add a rate limit for this endpoint (for example 10 requests per minute per user), following the existing
  RateLimiting setup.
- Ownership: the endpoint does not touch exams, so no exam id is needed; it is instructor-only.

IMPLEMENTATION GUIDANCE
- Package: DocumentFormat.OpenXml (Microsoft), added through Directory.Packages.props (central package
  management) to the Infrastructure project only. Report the exact version you chose.
- Application layer: an abstraction (for example IDocxQuestionExtractor) that returns raw blocks/lines and
  unsupported content, plus an import service that applies the format rules and the existing question
  validation and builds the response DTOs. Keep parsing rules unit-testable without files.
- Infrastructure layer: the OpenXml implementation of the abstraction.
- Api layer: one action on ExamsController (or a new small controller) with the multipart binding, limits
  and rate limit; map errors with the existing ErrorResults/ProblemDetails conventions.
- Do NOT change existing endpoints, DTOs, the scheduling rules (D25: POST /api/exams still requires the
  schedule), the database schema or migrations. No new tables: the import is stateless.

TESTS (add, then run the full suite)
- Unit tests for the format rules: English and Arabic samples, each issue code, unassigned lines,
  essays, marks parsing, multiple/no correct answers, too many options, duplicate options, long texts.
- Unit/integration tests with real .docx files generated in the tests with OpenXml (no binary fixtures
  needed): valid exam, empty document, no recognizable questions, image/table content, corrupted file,
  non-ZIP file renamed to .docx, .docm/macro content, over-size file, ZIP bomb guard.
- Integration tests for the endpoint: 401 without token, 403 for Student and Admin, 403
  password_change_required, 400 no file, 400 unsupported, 400 unreadable, 413 too large, 200 result shape,
  and that nothing is written to the database.
- Run: dotnet build, dotnet test (unit and integration). Report the real results and counts.

DOCUMENTATION
- Propose (do not silently apply) a new architecture decision recording the import (for example D37) and
  the API overview row in architecture-proposal.md; apply it only after I approve.

SAFETY
- Do not modify React (frontend/) or Flutter code, or the handover documents, in this task.
- Never stage, commit, push, reset, stash, clean or discard changes without my explicit authorization.
- Never print or log secrets (JWT key, connection string, passwords).
- If something blocks you or a product decision is needed, stop and ask one concise question.

FINAL REPORT
List: the endpoint contract as built (route, request, response, error codes, limits); files added and
changed; the package and version; commands run with real results (build, test counts); any deviation from
this prompt and why; and what the React and Flutter developers need to know to call the endpoint.
```
