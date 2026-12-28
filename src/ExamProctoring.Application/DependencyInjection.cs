using ExamProctoring.Application.Abstractions;
using ExamProctoring.Application.Academics;
using ExamProctoring.Application.Audit;
using ExamProctoring.Application.Accounts;
using ExamProctoring.Application.Attempts;
using ExamProctoring.Application.Auth;
using ExamProctoring.Application.Exams;
using ExamProctoring.Application.Exams.Import;
using ExamProctoring.Application.Grading;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace ExamProctoring.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly);
        services.AddScoped<AccountSessions>();
        services.AddScoped<AccountAdminService>();
        services.AddScoped<ExamService>();
        services.AddScoped<QuestionService>();
        services.AddScoped<ExamImportService>();
        services.AddSingleton<IExamSettings, ConfiguredExamSettings>();
        services.AddScoped<AuthService>();
        services.AddScoped<PasswordResetService>();
        services.AddScoped<AccountActivationService>();
        services.AddScoped<AuditTrail>();
        services.AddScoped<AcademicService>();
        services.AddScoped<ExamAssignmentService>();
        services.AddScoped<Accounts.Import.StudentImportService>();
        services.AddScoped<Accounts.Students.StudentAccountProvisioner>();
        services.AddScoped<EmailConfirmationService>();
        services.AddScoped<Grading.PerformanceService>();
        services.AddScoped<Exams.WordImport.QuestionImportService>();
        services.AddScoped<StudentExamService>();
        services.AddScoped<AttemptService>();
        services.AddScoped<GradingService>();
        services.AddScoped<InstructorGradingService>();
        services.AddScoped<StudentResultService>();
        services.AddScoped<CodeExecution.CodeEvaluator>();
        services.AddScoped<CodeExecution.CodeGradingService>();
        services.AddScoped<CodeExecution.CodeRunService>();
        services.AddScoped<Ai.StarterCodeService>();
        services.AddScoped<Proctoring.ProctoringService>();
        services.AddScoped<Proctoring.CollusionService>();
        services.AddScoped<Settings.SystemSettingsService>();
        services.AddScoped<AiProctoring.PreExamAttempts>();
        services.AddScoped<AiProctoring.AiIngestService>();
        services.AddScoped<AiProctoring.AiProctoringService>();
        services.AddScoped<AiProctoring.AiWebhookService>();
        services.AddScoped<AiProctoring.AiProctoringJobs>();
        services.AddScoped<Identity.FaceRegistrationService>();
        services.AddScoped<Identity.IdentityVerificationService>();
        services.AddScoped<Practice.PracticeService>();
        services.AddScoped<Practice.PracticeGenerationService>();
        services.AddScoped<QuestionGenerationService>();
        services.AddScoped<Notifications.NotificationService>();
        services.AddScoped<Notifications.CourseExamNotifier>();
        services.AddScoped<Dashboards.DashboardService>();

        return services;
    }
}
