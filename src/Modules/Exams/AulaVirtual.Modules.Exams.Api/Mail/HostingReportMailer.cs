using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AulaVirtual.Modules.Exams.Application.Prospects;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AulaVirtual.Modules.Exams.Api.Mail;

/// <summary>
/// Sends the report through the PHP of the hosting (hosting/formularios/api/aula.php) over HTTPS, because the free plan of
/// Render blocks the SMTP ports. Settings: Mail__BridgeUrl and Mail__BridgeKey (the same key as in the hosting). The PHP
/// decides the sender and the team's copy. Every request is signed; the key itself never travels.
/// </summary>
public sealed partial class HostingReportMailer(
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    TimeProvider timeProvider,
    ILogger<HostingReportMailer> logger) : IReportMailer
{
    public const string HttpClientName = "report-mail-bridge";
    public const int MinimumKeyLength = 32;

    private string Key => configuration["Mail:BridgeKey"]?.Trim() ?? string.Empty;

    // Plain HTTP is only accepted on the same machine (tests): the message carries a child's result.
    private Uri? Url => Uri.TryCreate(configuration["Mail:BridgeUrl"]?.Trim(), UriKind.Absolute, out var url)
        && (url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)) ? url : null;

    public bool IsConfigured => Url is not null && Key.Length >= MinimumKeyLength;

    public async Task SendAsync(ReportEmail email, CancellationToken cancellationToken)
    {
        if (!IsConfigured) throw new InvalidOperationException("El correo no está configurado.");

        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = email.MessageId,
            para = email.ToEmail,
            nombre = email.ToName,
            asunto = email.Subject,
            texto = email.TextBody,
            html = email.HtmlBody,
            adjuntos = new[] { new { nombre = email.AttachmentName, contenido = Convert.ToBase64String(email.Attachment) } }
        });

        var reply = await PostAsync(body, cookie: null, cancellationToken);
        // Some cPanel servers answer the first visit with an anti-bot page that only sets a cookie: repeat once with it.
        if (reply.Error is null && !reply.Ok && reply.Cookie is not null)
            reply = await PostAsync(body, reply.Cookie, cancellationToken);
        if (reply.Ok) return;

        // Never logs the address or the content: only what is needed to find the cause.
        logger.LogWarning("El hosting no envió el correo del informe: HTTP {Status}, {Error}.", (int)reply.Status, reply.Error ?? "respuesta inesperada");
        if (reply.Status is HttpStatusCode.UnprocessableEntity or HttpStatusCode.RequestEntityTooLarge)
            throw new ReportMailRejectedException("El hosting rechazó el mensaje.");
        throw new HttpRequestException("El hosting no envió el correo.", inner: null, reply.Status);
    }

    private sealed record Reply(HttpStatusCode Status, bool Ok, string? Error, string? Cookie);

    private async Task<Reply> PostAsync(byte[] body, string? cookie, CancellationToken cancellationToken)
    {
        var date = timeProvider.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        using var request = new HttpRequestMessage(HttpMethod.Post, Url);
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Add("X-Aula-Fecha", date);
        request.Headers.Add("X-Aula-Firma", Sign(Key, date, body));
        if (cookie is not null) request.Headers.Add("Cookie", cookie);

        using var client = httpClientFactory.CreateClient(HttpClientName);
        using var response = await client.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            using var json = JsonDocument.Parse(text);
            if (json.RootElement.ValueKind == JsonValueKind.Object)
            {
                var ok = response.IsSuccessStatusCode && json.RootElement.TryGetProperty("ok", out var value) && value.ValueKind == JsonValueKind.True;
                var error = json.RootElement.TryGetProperty("error", out var code) && code.ValueKind == JsonValueKind.String ? code.GetString() : null;
                return new Reply(response.StatusCode, ok, ok ? null : error ?? "sin detalle", null);
            }
        }
        catch (JsonException)
        {
            // Not our PHP: the anti-bot page or an error page of the hosting.
        }

        var match = ChallengeCookie().Match(text);
        return new Reply(response.StatusCode, false, null, match.Success ? match.Groups[1].Value.Trim() : null);
    }

    /// <summary>HMAC-SHA256 of «date.body», as aula.php computes it.</summary>
    public static string Sign(string key, string date, byte[] body)
    {
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(key));
        hmac.AppendData(Encoding.ASCII.GetBytes(date + "."));
        hmac.AppendData(body);
        return Convert.ToHexStringLower(hmac.GetHashAndReset());
    }

    [GeneratedRegex("""document\.cookie\s*=\s*["']([A-Za-z0-9_\-]+=[A-Za-z0-9_\-]*)""")]
    private static partial Regex ChallengeCookie();
}
