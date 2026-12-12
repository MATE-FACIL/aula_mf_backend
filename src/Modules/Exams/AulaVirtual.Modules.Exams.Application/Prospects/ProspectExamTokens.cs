using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace AulaVirtual.Modules.Exams.Application.Prospects;

/// <summary>
/// Signed token of one exam session (HMAC-SHA256). Format: <c>{attemptId:N}.{expiresUnix}.{signature}</c>.
/// The secret comes from configuration (Exam__TokenSecret) and is never stored in code. Without it, no session can start.
/// The token expires one day after the exam ends, so an expired exam can still be closed by the server.
/// </summary>
public sealed class ProspectExamTokens(string? secret)
{
    public const string CookieName = "pd_examen";
    public const string CookiePath = "/prueba-de-entrada";
    public static readonly TimeSpan GraceAfterEnd = TimeSpan.FromDays(1);

    private readonly byte[]? key = string.IsNullOrWhiteSpace(secret) ? null : Encoding.UTF8.GetBytes(secret);

    public bool IsConfigured => key is not null;

    public string Issue(Guid attemptId, DateTimeOffset endsAt)
    {
        if (key is null) throw new InvalidOperationException("Exam__TokenSecret no está configurado.");
        var payload = $"{attemptId:N}.{(endsAt + GraceAfterEnd).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}";
        return $"{payload}.{Sign(key, payload)}";
    }

    public bool IsValid(string? token, Guid attemptId, DateTimeOffset now)
    {
        if (key is null || string.IsNullOrEmpty(token)) return false;
        var parts = token.Split('.');
        if (parts.Length != 3) return false;

        var expected = Encoding.UTF8.GetBytes(Sign(key, $"{parts[0]}.{parts[1]}"));
        var given = Encoding.UTF8.GetBytes(parts[2]);
        if (!CryptographicOperations.FixedTimeEquals(expected, given)) return false;

        if (!Guid.TryParseExact(parts[0], "N", out var id) || id != attemptId) return false;
        if (!long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var expiresAt)) return false;
        return now.ToUnixTimeSeconds() < expiresAt;
    }

    private static string Sign(byte[] signingKey, string payload)
    {
        var hash = HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(payload));
        return Convert.ToBase64String(hash).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }
}
