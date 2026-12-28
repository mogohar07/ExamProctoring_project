using ExamProctoring.Domain.Academics;
using ExamProctoring.Domain.Attempts;
using ExamProctoring.Domain.Audit;
using ExamProctoring.Domain.Exams;
using ExamProctoring.Domain.Identity;
using ExamProctoring.Domain.Notifications;
using ExamProctoring.Domain.Practice;
using ExamProctoring.Domain.Proctoring;
using ExamProctoring.Domain.Settings;
using ExamProctoring.Domain.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace ExamProctoring.Application.Abstractions;

// How Application uses EF Core, instead of repositories (§4.2). Implemented by AppDbContext.
public interface IAppDbContext
{
    DbSet<ApplicationUser> Users { get; }

    // Identity's role tables, for queries that need each account's role (admin account list, D23).
    DbSet<IdentityRole<Guid>> Roles { get; }

    DbSet<IdentityUserRole<Guid>> UserRoles { get; }

    DbSet<RefreshToken> RefreshTokens { get; }

    // Exams and their questions (§5.2).
    DbSet<Exam> Exams { get; }

    DbSet<Question> Questions { get; }

    DbSet<QuestionOption> QuestionOptions { get; }

    DbSet<CodeTestCase> CodeTestCases { get; }

    // Students and groups assigned to an exam.
    DbSet<ExamStudentAssignment> ExamStudentAssignments { get; }

    DbSet<ExamGroupAssignment> ExamGroupAssignments { get; }

    // Students' exam attempts and their answers.
    DbSet<ExamAttempt> ExamAttempts { get; }

    DbSet<AttemptAnswer> AttemptAnswers { get; }

    // Proctoring events and consents.
    DbSet<ProctoringEvent> ProctoringEvents { get; }

    DbSet<ProctoringConsent> ProctoringConsents { get; }

    // The Examora AI service: its sessions, the webhook deliveries already received, and the copied evidence files.
    DbSet<AiSession> AiSessions { get; }

    DbSet<AiWebhookDelivery> AiWebhookDeliveries { get; }

    DbSet<AiEvidenceFile> AiEvidenceFiles { get; }

    DbSet<Notification> Notifications { get; }

    // Emails waiting to be sent, and the record of sent ones (the email outbox).
    DbSet<EmailOutboxMessage> EmailOutbox { get; }

    DbSet<PasswordResetToken> PasswordResetTokens { get; }

    DbSet<AccountActivationToken> AccountActivationTokens { get; }

    DbSet<IdentityDocument> IdentityDocuments { get; }

    // Sprint 2: reference faces (one per student) and pre-exam identity checks.
    DbSet<FaceRegistration> FaceRegistrations { get; }

    DbSet<IdentityVerification> IdentityVerifications { get; }

    // Sprint 3 AI self-assessment: students' lecture texts, practice exams and practice attempts (private to the student).
    DbSet<LectureSource> LectureSources { get; }

    DbSet<PracticeExam> PracticeExams { get; }

    DbSet<PracticeAttempt> PracticeAttempts { get; }

    DbSet<AuditLogEntry> AuditLog { get; }

    // The values an Admin can change while the site runs.
    DbSet<SystemSetting> SystemSettings { get; }

    // Subjects, groups and their members.
    DbSet<Subject> Subjects { get; }

    DbSet<SubjectInstructor> SubjectInstructors { get; }

    DbSet<SubjectStudent> SubjectStudents { get; }

    DbSet<StudyGroup> Groups { get; }

    DbSet<GroupInstructor> GroupInstructors { get; }

    DbSet<GroupStudent> GroupStudents { get; }

    // Per-course student import history (Phase 11). No National ID is stored.
    DbSet<StudentImportBatch> StudentImportBatches { get; }

    DbSet<StudentImportRowResult> StudentImportRowResults { get; }

    // Single-use email confirmation links for self-registered students (U-9).
    DbSet<EmailConfirmationToken> EmailConfirmationTokens { get; }

    // For explicit transactions that span several saves (for example user + role at sign-up, §6.4).
    DatabaseFacade Database { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
