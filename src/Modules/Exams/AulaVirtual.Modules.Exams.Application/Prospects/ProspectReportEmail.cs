using System.Globalization;
using System.Net;
using System.Text;
using AulaVirtual.Modules.Exams.Application.Diagnostics;
using AulaVirtual.Modules.Exams.Domain.Prospects;

namespace AulaVirtual.Modules.Exams.Application.Prospects;

/// <summary>
/// An email with one PDF. <paramref name="MessageId"/> identifies the message, not the try: a retry repeats it so the
/// receiver can tell it was already sent.
/// </summary>
public sealed record ReportEmail(
    string MessageId,
    string ToEmail,
    string ToName,
    string Subject,
    string TextBody,
    string HtmlBody,
    string AttachmentName,
    byte[] Attachment);

public interface IReportMailer
{
    /// <summary>False when the settings are missing: sending is then refused, not attempted.</summary>
    bool IsConfigured { get; }

    /// <exception cref="ReportMailRejectedException">The message itself was refused: trying again would not help.</exception>
    Task SendAsync(ReportEmail email, CancellationToken cancellationToken);
}

public sealed class ReportMailRejectedException(string message) : Exception(message);

/// <summary>Wakes up the background sending when a report has just been generated. Never waits for the email.</summary>
public interface IReportMailSignal
{
    void Notify();
}

/// <summary><paramref name="PortalUrl"/>: the page where the parent signs in, linked from the email.</summary>
public sealed record ReportMailSettings(string PortalUrl);

public enum ReportMailResult
{
    Sent,
    /// <summary>Nothing to send: it was already sent or no longer exists.</summary>
    Skipped,
    /// <summary>The mail service failed; the report stays pending.</summary>
    Failed,
    /// <summary>The message was refused; someone has to look at it.</summary>
    Rejected
}

/// <summary>Writes the parent's email: the result, the link to the portal and how to sign in (email and access code).</summary>
public static class ProspectReportEmail
{
    private static readonly TimeSpan Lima = TimeSpan.FromHours(-5);

    public static ReportEmail Build(Prospect prospect, ProspectAttempt? attempt, ProspectReport report, string portalUrl,
        string messageId, DateTimeOffset now)
    {
        // An expired code no longer opens the portal: then only the attached report is offered.
        var hasAccess = prospect.AccessCodeExpiresAt > now && portalUrl.Length > 0;
        var result = attempt is { Score: { } score, Level: { } level }
            ? $"Puntaje: {score} de 100. Nivel alcanzado: {DiagnosticLabels.Level(level)}."
            : null;
        var intro = $"{prospect.StudentName} terminó su prueba de entrada en Mate Fácil Academy.";
        const string attached = "Adjuntamos el informe en PDF con cada pregunta: lo que respondió, la respuesta correcta y las que dejó sin responder.";
        var expires = prospect.AccessCodeExpiresAt.ToOffset(Lima).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

        var text = new StringBuilder();
        text.AppendLine($"Hola, {prospect.GuardianName}:").AppendLine().AppendLine(intro);
        if (result is not null) text.AppendLine(result);
        text.AppendLine().AppendLine(attached);
        if (hasAccess)
        {
            text.AppendLine().AppendLine("También puedes ver el resultado en el portal del padre:").AppendLine(portalUrl)
                .AppendLine($"Usuario (correo): {prospect.GuardianEmail}")
                .AppendLine($"Contraseña (código de acceso): {prospect.AccessCode}")
                .AppendLine($"El código vence el {expires}.");
        }
        text.AppendLine().AppendLine("Mate Fácil Academy");

        static string E(string value) => WebUtility.HtmlEncode(value);
        var html = new StringBuilder("<div style=\"font-family:Arial,sans-serif;font-size:15px;line-height:1.5;color:#1f2937;max-width:560px\">");
        html.Append($"<p>Hola, {E(prospect.GuardianName)}:</p><p>{E(intro)}</p>");
        if (result is not null) html.Append($"<p><strong>{E(result)}</strong></p>");
        html.Append($"<p>{E(attached)}</p>");
        if (hasAccess)
        {
            html.Append("<p>También puedes ver el resultado en el portal del padre:</p>")
                .Append($"<p><a href=\"{E(portalUrl)}\" style=\"display:inline-block;background:#1e3a8a;color:#ffffff;padding:12px 20px;border-radius:6px;text-decoration:none\">Entrar al portal del padre</a></p>")
                .Append($"<p>Usuario (correo): <strong>{E(prospect.GuardianEmail)}</strong><br>")
                .Append($"Contraseña (código de acceso): <strong>{E(prospect.AccessCode)}</strong><br>")
                .Append($"El código vence el {expires}.</p>")
                .Append($"<p style=\"font-size:13px;color:#6b7280\">Si el botón no abre, copia este enlace: {E(portalUrl)}</p>");
        }
        html.Append("<p>Mate Fácil Academy</p></div>");

        return new ReportEmail(messageId, prospect.GuardianEmail, prospect.GuardianName,
            $"Resultado del diagnóstico de {prospect.StudentName}", text.ToString(), html.ToString(),
            $"diagnostico-{prospect.Id}.pdf", report.Content);
    }
}
