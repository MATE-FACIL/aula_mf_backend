using AulaVirtual.Modules.Exams.Application.Prospects;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using MimeKit;

namespace AulaVirtual.Modules.Exams.Api.Mail;

/// <summary>
/// Sends the report through any SMTP server, when Mail__BridgeUrl is empty (the free plan of Render blocks SMTP). Settings come from configuration only; in production they are set as
/// environment variables: Smtp__Host, Smtp__Port, Smtp__UseStartTls, Smtp__User, Smtp__Password, Smtp__FromAddress,
/// Smtp__FromName. The repository keeps them empty. Until they are set, sending is refused (not attempted).
/// </summary>
public sealed class SmtpReportMailer(IConfiguration configuration) : IReportMailer
{
    private const int DefaultPort = 587;

    private string Host => configuration["Smtp:Host"]?.Trim() ?? string.Empty;
    private string User => configuration["Smtp:User"]?.Trim() ?? string.Empty;
    private string Password => configuration["Smtp:Password"] ?? string.Empty;
    private string FromAddress => string.IsNullOrWhiteSpace(configuration["Smtp:FromAddress"]) ? User : configuration["Smtp:FromAddress"]!.Trim();
    private string FromName => string.IsNullOrWhiteSpace(configuration["Smtp:FromName"]) ? "Mate Fácil" : configuration["Smtp:FromName"]!.Trim();
    private int Port => int.TryParse(configuration["Smtp:Port"], out var port) ? port : DefaultPort;
    private bool UseStartTls => !bool.TryParse(configuration["Smtp:UseStartTls"], out var useStartTls) || useStartTls;

    public bool IsConfigured => Host.Length > 0 && FromAddress.Length > 0;

    public async Task SendAsync(ReportEmail email, CancellationToken cancellationToken)
    {
        if (!IsConfigured) throw new InvalidOperationException("El correo no está configurado.");

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(FromName, FromAddress));
        message.To.Add(new MailboxAddress(email.ToName, email.ToEmail));
        message.Subject = email.Subject;
        var builder = new BodyBuilder { TextBody = email.TextBody, HtmlBody = email.HtmlBody };
        builder.Attachments.Add(email.AttachmentName, email.Attachment, new ContentType("application", "pdf"));
        message.Body = builder.ToMessageBody();

        using var client = new SmtpClient();
        await client.ConnectAsync(Host, Port, UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto, cancellationToken);
        // Some relays accept unauthenticated mail from known addresses: authenticate only when a user is configured.
        if (User.Length > 0) await client.AuthenticateAsync(User, Password, cancellationToken);
        await client.SendAsync(message, cancellationToken);
        await client.DisconnectAsync(true, cancellationToken);
    }
}
