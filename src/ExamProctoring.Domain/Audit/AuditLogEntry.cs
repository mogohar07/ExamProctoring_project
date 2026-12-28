namespace ExamProctoring.Domain.Audit;

// A record of a sensitive operation (account administration, identity-document access, grading decisions). Details never
// contain passwords, tokens, identity numbers or document content.
public class AuditLogEntry
{
    public long Id { get; set; }

    // The user who did it; null for the system (background jobs).
    public Guid? ActorId { get; set; }

    // A stable action name such as "account.create_student" (AuditActions).
    public string Action { get; set; } = string.Empty;

    public string TargetType { get; set; } = string.Empty;

    public string? TargetId { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    // Short, non-sensitive context, for example "kind=NationalId".
    public string? Details { get; set; }
}

public static class AuditActions
{
    public const string CreateInstructor = "account.create_instructor";
    public const string CreateStudent = "account.create_student";
    public const string ImportStudents = "account.import_students";
    public const string AddIdentityDocument = "identity_document.add";
    public const string UpdateAccount = "account.update";
    // No longer written: the temporary-password endpoint was replaced by the reset email (U-10). Kept so older entries
    // can still be read.
    public const string IssueTemporaryPassword = "account.temporary_password";
    public const string SendPasswordResetEmail = "account.send_password_reset";
    public const string Deactivate = "account.deactivate";
    public const string Reactivate = "account.reactivate";
    public const string RevokeSessions = "account.revoke_sessions";
    public const string PasswordReset = "account.password_reset";
    public const string ViewIdentityDocuments = "identity_document.list";
    public const string ViewIdentityDocumentImage = "identity_document.view_image";
    public const string GradeAnswer = "attempt.grade_answer";
    public const string ReleaseResults = "exam.release_results";
    public const string ReviewIncident = "proctoring.review_incident";
    public const string RegisterFace = "face.register";
    public const string DeleteFace = "face.delete";
    public const string ViewFaceImage = "face.view_image";

    // The Examora AI service: a staff member allowed new pre-exam attempts after a blocked verification, or opened a
    // warning's screenshot or video.
    public const string ResetPreExam = "proctoring.reset_pre_exam";
    public const string ViewAiEvidence = "proctoring.view_ai_evidence";

    // Courses (subjects), groups and enrollments (Phase 8). Member changes write one entry per person, with the
    // person's id in Details ("student=<id>" or "instructor=<id>").
    public const string CreateSubject = "subject.create";
    public const string UpdateSubject = "subject.update";
    public const string DeleteSubject = "subject.delete";
    public const string ArchiveSubject = "subject.archive";
    public const string RestoreSubject = "subject.restore";
    public const string AddSubjectMember = "subject.add_member";
    public const string RemoveSubjectMember = "subject.remove_member";
    public const string CreateGroup = "group.create";
    public const string UpdateGroup = "group.update";
    public const string DeleteGroup = "group.delete";
    public const string AddGroupMember = "group.add_member";
    public const string RemoveGroupMember = "group.remove_member";

    // Instructor activation (Phase 10, TL-A). The email entry is written by the Admin who created the account or asked
    // for a new link; the activation entry by the instructor.
    public const string SendActivationEmail = "account.send_activation_email";
    public const string ActivateAccount = "account.activate";

    // Course responsibility (Phase 10, Q17): Details records the former and new responsible instructor, whether the former
    // one stays as a co-instructor and how many exams moved to the new owner
    // ("from=<id>;to=<id>;former_kept=<bool>;exams_transferred=<n>"), or "from=none;to=<id>;reason=only_instructor".
    public const string ChangeResponsibleInstructor = "subject.change_responsible_instructor";

    // Exam ownership moved (Phase 10, U-21), one entry per exam, written by the action that moved it with that action's
    // actor: "from=<id>;to=<id>;subject=<id>;reason=removed_from_course|replaced_as_responsible". The creator
    // (Exam.InstructorId) and earlier audit entries are never changed.
    public const string ChangeExamOwner = "exam.change_owner";

    // Phase 11. Details: subject=;batch=;rows=;created=;enrolled=;linked=;already=;review=;initial_password=
    public const string ImportStudentsToCourse = "subject.import_students";

    // A self-registered account linked to an import row by its confirmed email (U-8). Details: subject=;batch=
    public const string LinkStudentAccount = "account.link_academic_id";

    public const string ConfirmEmail = "account.confirm_email";

    // An Admin changed a setting of the site. TargetId is its key; Details: from=;to=
    public const string UpdateSettings = "settings.update";
}
