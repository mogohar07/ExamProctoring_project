using ExamProctoring.Application.Abstractions;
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
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace ExamProctoring.Infrastructure.Persistence;

// Identity tables (AspNetUsers, AspNetRoles, AspNetUserRoles, ...) with Guid keys, plus the application's own entities.
public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options), IAppDbContext
{
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<Exam> Exams => Set<Exam>();

    public DbSet<Question> Questions => Set<Question>();

    public DbSet<QuestionOption> QuestionOptions => Set<QuestionOption>();

    public DbSet<CodeTestCase> CodeTestCases => Set<CodeTestCase>();

    public DbSet<ExamStudentAssignment> ExamStudentAssignments => Set<ExamStudentAssignment>();

    public DbSet<ExamGroupAssignment> ExamGroupAssignments => Set<ExamGroupAssignment>();

    public DbSet<ExamAttempt> ExamAttempts => Set<ExamAttempt>();

    public DbSet<AttemptAnswer> AttemptAnswers => Set<AttemptAnswer>();

    public DbSet<ProctoringEvent> ProctoringEvents => Set<ProctoringEvent>();

    public DbSet<ProctoringConsent> ProctoringConsents => Set<ProctoringConsent>();

    public DbSet<AiSession> AiSessions => Set<AiSession>();

    public DbSet<AiWebhookDelivery> AiWebhookDeliveries => Set<AiWebhookDelivery>();

    public DbSet<AiEvidenceFile> AiEvidenceFiles => Set<AiEvidenceFile>();

    public DbSet<Notification> Notifications => Set<Notification>();

    public DbSet<EmailOutboxMessage> EmailOutbox => Set<EmailOutboxMessage>();

    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();

    public DbSet<AccountActivationToken> AccountActivationTokens => Set<AccountActivationToken>();

    public DbSet<IdentityDocument> IdentityDocuments => Set<IdentityDocument>();

    public DbSet<FaceRegistration> FaceRegistrations => Set<FaceRegistration>();

    public DbSet<IdentityVerification> IdentityVerifications => Set<IdentityVerification>();

    public DbSet<LectureSource> LectureSources => Set<LectureSource>();

    public DbSet<PracticeExam> PracticeExams => Set<PracticeExam>();

    public DbSet<PracticeAttempt> PracticeAttempts => Set<PracticeAttempt>();

    public DbSet<AuditLogEntry> AuditLog => Set<AuditLogEntry>();

    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();

    public DbSet<Subject> Subjects => Set<Subject>();

    public DbSet<SubjectInstructor> SubjectInstructors => Set<SubjectInstructor>();

    public DbSet<SubjectStudent> SubjectStudents => Set<SubjectStudent>();

    public DbSet<StudyGroup> Groups => Set<StudyGroup>();

    public DbSet<GroupInstructor> GroupInstructors => Set<GroupInstructor>();

    public DbSet<GroupStudent> GroupStudents => Set<GroupStudent>();

    public DbSet<StudentImportBatch> StudentImportBatches => Set<StudentImportBatch>();

    public DbSet<StudentImportRowResult> StudentImportRowResults => Set<StudentImportRowResult>();

    public DbSet<EmailConfirmationToken> EmailConfirmationTokens => Set<EmailConfirmationToken>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Must run first: it defines the Identity tables that the configurations below refine.
        base.OnModelCreating(modelBuilder);

        // Picks up one IEntityTypeConfiguration<T> per entity from Persistence/Configurations.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
