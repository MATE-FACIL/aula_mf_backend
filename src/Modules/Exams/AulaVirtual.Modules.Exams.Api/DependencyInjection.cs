using AulaVirtual.Modules.Exams.Api.Background;
using AulaVirtual.Modules.Exams.Api.Controllers;
using AulaVirtual.Modules.Enrollments.Application;
using AulaVirtual.Modules.Exams.Application.Assignments;
using AulaVirtual.Modules.Exams.Application.Diagnostics;
using AulaVirtual.Modules.Exams.Application.Evaluations;
using AulaVirtual.Modules.Exams.Api.Mail;
using AulaVirtual.Modules.Exams.Application.Practice;
using AulaVirtual.Modules.Exams.Application.Prospects;
using AulaVirtual.Modules.Exams.Infrastructure.Persistence;
using AulaVirtual.Modules.Exams.Infrastructure.Prospects;
using AulaVirtual.SharedKernel.Application.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AulaVirtual.Modules.Exams.Api;

public static class DependencyInjection
{
    public static IServiceCollection AddExamsModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // Practice with immediate correction (SCRUM-59) and attempts and progress (SCRUM-60).
        services.AddControllers().AddApplicationPart(typeof(StudentPracticeController).Assembly);
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IPracticeRepository, PracticeRepository>();
        services.AddScoped<PracticeAdminUseCases>();
        services.AddScoped<StudentPracticeUseCases>();
        services.AddScoped<IPracticeProgressDirectory>(provider => provider.GetRequiredService<StudentPracticeUseCases>());

        // Entry diagnostic: question bank (SCRUM-47), the student's test (SCRUM-48/49) and the teacher's review.
        services.AddScoped<IDiagnosticRepository, DiagnosticRepository>();
        services.AddScoped<DiagnosticBankUseCases>();
        services.AddScoped<StudentDiagnosticUseCases>();
        services.AddScoped<DiagnosticReviewUseCases>();
        // Where the student's diagnostics stand, for the placement in a group (Enrollments, SCRUM-45).
        services.AddScoped<IDiagnosticLevelDirectory, DiagnosticLevelDirectory>();

        // Prospects' entry test without an account (SCRUM-47 to SCRUM-87): the parent registers, the student takes the exam,
        // the team loads the bank, reviews the prospects and sends the report by email.
        services.AddScoped<IProspectRepository, ProspectRepository>();
        services.AddScoped<ProspectRegistrationUseCases>();
        services.AddScoped<ProspectAdminUseCases>();
        services.AddSingleton<IExcelImporter, ClosedXmlExcelImporter>();
        services.AddSingleton<IReportPdfGenerator, QuestPdfReportGenerator>();
        services.AddReportMail(configuration);
        // Closes the exams the student left open, so the parent always gets a report.
        services.AddSingleton<ExamClosingSignal>();
        services.AddSingleton<IExamClosingSignal>(provider => provider.GetRequiredService<ExamClosingSignal>());
        services.AddHostedService<ExamClosingWorker>();
        // Signs the exam session token. The secret comes from Exam__TokenSecret; without it no exam can start.
        services.AddSingleton(new ProspectExamTokens(configuration["Exam:TokenSecret"]));
        services.AddScoped<ProspectGuardianUseCases>();
        services.AddSingleton(new ProspectGuardianTokens(configuration["Exam:TokenSecret"]));

        // Evaluations with automatic grading and a deadline controlled by the server (SCRUM-62).
        services.AddScoped<IEvaluationRepository, EvaluationRepository>();
        services.AddScoped<TeacherEvaluationUseCases>();
        services.AddScoped<StudentEvaluationUseCases>();

        // Assignments and deliveries with files in private storage (SCRUM-65/66). Without storage, text deliveries still work.
        services.AddScoped<IAssignmentRepository, AssignmentRepository>();
        services.AddScoped(provider => new AssignmentFiles(provider.GetService<IFileStorage>()));
        services.AddScoped<TeacherAssignmentUseCases>();
        services.AddScoped<StudentAssignmentUseCases>();

        services.AddDbContext<ExamsDbContext>(options =>
        {
            var connectionString = configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new InvalidOperationException("ConnectionStrings:DefaultConnection must be provided externally.");
            ExamsDbOptions.Configure(options, connectionString);
        });

        return services;
    }
}
