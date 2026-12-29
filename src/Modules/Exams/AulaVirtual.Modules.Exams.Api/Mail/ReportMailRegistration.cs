using AulaVirtual.Modules.Exams.Application.Prospects;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AulaVirtual.Modules.Exams.Api.Mail;

internal static class ReportMailRegistration
{
    /// <summary>The report's email: through the hosting when Mail__BridgeUrl is set, otherwise through SMTP.</summary>
    public static IServiceCollection AddReportMail(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpClient(HostingReportMailer.HttpClientName, client =>
            {
                client.Timeout = TimeSpan.FromSeconds(25);
                client.MaxResponseContentBufferSize = 64 * 1024;
            })
            // Without redirects: a child's result must not follow to another address.
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

        if (string.IsNullOrWhiteSpace(configuration["Mail:BridgeUrl"])) services.AddSingleton<IReportMailer, SmtpReportMailer>();
        else services.AddSingleton<IReportMailer, HostingReportMailer>();

        services.AddSingleton(new ReportMailSettings(configuration["Mail:PortalUrl"]?.Trim() ?? string.Empty));
        services.AddSingleton<ReportMailSignal>();
        services.AddSingleton<IReportMailSignal>(provider => provider.GetRequiredService<ReportMailSignal>());
        services.AddHostedService<ReportMailWorker>();
        return services;
    }
}
