namespace ExamProctoring.Application.Common;

// Stable codes returned in the ProblemDetails "code" extension (§6.7). Each is added when first used.
public static class ErrorCodes
{
    public const string ValidationFailed = "validation_failed";
    public const string DuplicateAccount = "duplicate_account";
    public const string TokenInvalid = "token_invalid";
    public const string PasswordChangeRequired = "password_change_required";
    public const string InvalidCredentials = "invalid_credentials";
    public const string AccountLocked = "account_locked";
    public const string AccountDeactivated = "account_deactivated";
    public const string TemporaryPasswordExpired = "temporary_password_expired";
    public const string RefreshTokenReused = "refresh_token_reused";
    public const string AccountNotFound = "account_not_found";
    public const string AccountStatusUnchanged = "account_status_unchanged";

    // Admin password reset email (U-10): the account is not Active, or it reached the hourly limit of reset emails.
    public const string AccountNotActive = "account_not_active";
    public const string PasswordResetLimit = "password_reset_limit";
    public const string ExamNotFound = "exam_not_found";
    public const string ExamNotEditable = "exam_not_editable";
    public const string QuestionNotFound = "question_not_found";
    public const string ExamNotPublishable = "exam_not_publishable";

    // The exam has no access mode, or its mode has no eligible student (publish, or a change to a published exam).
    public const string ExamAudienceRequired = "exam_audience_required";
    public const string ExamCourseRequired = "exam_course_required";
    public const string ExamAudienceByCourse = "exam_audience_by_course";

    // A student import file with at least one invalid row (nothing is imported); errors are keyed by row ("row 5").
    public const string StudentImportHasErrors = "student_import_has_errors";
    public const string ExamNotUnpublishable = "exam_not_unpublishable";
    public const string ExamNotCancellable = "exam_not_cancellable";
    public const string ImportFileUnsupported = "import_file_unsupported";
    public const string ImportFileUnreadable = "import_file_unreadable";
    public const string ResetTokenInvalid = "reset_token_invalid";
    public const string ResetTokenExpired = "reset_token_expired";
    public const string DocumentNotFound = "document_not_found";
    public const string SubjectNotFound = "subject_not_found";
    public const string SubjectInUse = "subject_in_use";
    public const string GroupNotFound = "group_not_found";
    public const string DuplicateSubject = "duplicate_subject";

    // Course archiving: the course is archived (no new members, exams or imports), or already has the requested status.
    public const string SubjectArchived = "subject_archived";
    public const string SubjectStatusUnchanged = "subject_status_unchanged";
    public const string WebClientRequired = "web_client_required";
    public const string ExamNotAvailable = "exam_not_available";
    public const string AttemptNotFound = "attempt_not_found";
    public const string AttemptClosed = "attempt_closed";
    public const string BackNavigationDisabled = "back_navigation_disabled";
    public const string AttemptNotSubmitted = "attempt_not_submitted";
    public const string ResultsNotReady = "results_not_ready";

    // FR-31: the collusion report is asked for before the published exam has ended.
    public const string ExamNotEnded = "exam_not_ended";

    // Students join courses and groups only through the Admin (course creation with Excel, enrollment); instructors read.
    public const string StudentsManagedByAdmin = "students_managed_by_admin";

    // The student has no Academic ID card photo on file (POST /api/me/identity-card/use-existing).
    public const string IdentityCardNotFound = "identity_card_not_found";
    public const string ResultNotAvailable = "result_not_available";
    public const string CodeExecutionUnavailable = "code_execution_unavailable";
    public const string AiNotConfigured = "ai_not_configured";
    public const string AiFailed = "ai_failed";
    public const string ConsentRequired = "proctoring_consent_required";
    public const string IncidentNotFound = "incident_not_found";
    public const string NotificationNotFound = "notification_not_found";

    // Sprint 2 face registration and pre-exam identity check (docs/AI_SERVICE_CONTRACT.md). The AI service could not be
    // reached, failed, or answered outside the contract: never treated as a pass.
    public const string AiServiceUnavailable = "ai_service_unavailable";
    public const string FaceNotAccepted = "face_not_accepted";
    public const string FaceAlreadyRegistered = "face_already_registered";
    public const string FaceNotRegistered = "face_not_registered";
    public const string FaceNotFound = "face_not_found";
    public const string IdentityVerificationRequired = "identity_verification_required";
    public const string IdentityVerificationNotRequired = "identity_verification_not_required";
    public const string IdentityVerificationLimit = "identity_verification_limit";

    // The Examora AI service (docs/EXAMORA_AI_INTEGRATION.md): monitoring (or the old photo check) needs a passed live
    // pre-exam verification; the pre-exam is blocked until staff reset it; every AI instance is full; the AI service could
    // not use the registered photo; no AI session or evidence to act on.
    public const string PreExamRequired = "pre_exam_required";
    public const string PreExamBlocked = "pre_exam_blocked";
    public const string AiServerFull = "ai_server_full";
    public const string FaceReferenceUnusable = "face_reference_unusable";
    public const string AiSessionNotFound = "ai_session_not_found";
    public const string EvidenceNotFound = "evidence_not_found";

    // Sprint 3 AI self-assessment (practice exams from the student's lecture files).
    public const string LectureNotFound = "lecture_not_found";
    public const string DuplicateLecture = "duplicate_lecture";
    public const string LectureLimitReached = "lecture_limit_reached";
    public const string LectureTextInsufficient = "lecture_text_insufficient";
    public const string PracticeExamNotFound = "practice_exam_not_found";
    public const string PracticeExamNotReady = "practice_exam_not_ready";
    public const string PracticeDailyLimit = "practice_daily_limit";

    // Instructor activation (Phase 10, TL-A): the account has not set its password through the activation link yet; the
    // link is unknown, used or cancelled, or expired; the account is not waiting for activation; the hourly email limit.
    public const string AccountPendingActivation = "account_pending_activation";
    public const string ActivationTokenInvalid = "activation_token_invalid";
    public const string ActivationTokenExpired = "activation_token_expired";
    public const string AccountNotPending = "account_not_pending";
    public const string ActivationEmailLimit = "activation_email_limit";

    // Course responsibility (Phase 10, TL-C, Q8, Q17): the instructor is already the responsible one; or the change would
    // leave the course's exams without a responsible instructor to take them over.
    public const string ResponsibleInstructorUnchanged = "responsible_instructor_unchanged";
    public const string ResponsibleInstructorRequired = "responsible_instructor_required";

    // Phase 11: per-course student import and student accounts.
    public const string StudentAccountsNotConfigured = "student_accounts_not_configured";
    public const string StudentImportConflict = "student_import_conflict";
    public const string StudentImportNotFound = "student_import_not_found";
    public const string EmailConfirmationTokenInvalid = "email_confirmation_token_invalid";
    public const string EmailConfirmationTokenExpired = "email_confirmation_token_expired";
    public const string EmailAlreadyConfirmed = "email_already_confirmed";
    public const string EmailConfirmationLimit = "email_confirmation_limit";
}
