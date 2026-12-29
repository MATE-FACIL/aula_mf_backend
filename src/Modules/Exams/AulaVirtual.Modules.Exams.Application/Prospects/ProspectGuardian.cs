using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AulaVirtual.Modules.Exams.Application.Diagnostics;
using AulaVirtual.Modules.Exams.Domain.Prospects;

namespace AulaVirtual.Modules.Exams.Application.Prospects;

/// <summary>
/// Token of the parent's portal session (HMAC-SHA256), 8 hours. Format: <c>g.{prospectId:N}.{expiresUnix}.{signature}</c>.
/// Signed with the same secret as the exam (Exam__TokenSecret), with a prefix so it cannot be mistaken for an exam token.
/// </summary>
public sealed class ProspectGuardianTokens(string? secret)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);

    private readonly byte[]? key = string.IsNullOrWhiteSpace(secret) ? null : Encoding.UTF8.GetBytes(secret);

    public bool IsConfigured => key is not null;

    public string Issue(Guid prospectId, DateTimeOffset now)
    {
        if (key is null) throw new InvalidOperationException("Exam__TokenSecret no está configurado.");
        var payload = $"g.{prospectId:N}.{(now + Lifetime).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}";
        return $"{payload}.{Sign(key, payload)}";
    }

    /// <summary>The prospect the token belongs to, or null when it is invalid or expired.</summary>
    public Guid? Read(string? token, DateTimeOffset now)
    {
        if (key is null || string.IsNullOrEmpty(token)) return null;
        var parts = token.Split('.');
        if (parts.Length != 4 || parts[0] != "g") return null;

        var expected = Encoding.UTF8.GetBytes(Sign(key, $"{parts[0]}.{parts[1]}.{parts[2]}"));
        var given = Encoding.UTF8.GetBytes(parts[3]);
        if (!CryptographicOperations.FixedTimeEquals(expected, given)) return null;

        if (!Guid.TryParseExact(parts[1], "N", out var prospectId)) return null;
        if (!long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var expiresAt)) return null;
        return now.ToUnixTimeSeconds() < expiresAt ? prospectId : null;
    }

    private static string Sign(byte[] signingKey, string payload)
    {
        var hash = HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(payload));
        return Convert.ToBase64String(hash).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }
}

public sealed record GuardianSession(string Token, Guid ProspectId);

public sealed record GuardianChild(string Name, string Stage, string StageLabel, int Grade, string SchoolName);

public sealed record GuardianExam(string State, string StateLabel, DateTimeOffset? StartedAt, DateTimeOffset? EndsAt, DateTimeOffset? SubmittedAt);

public sealed record GuardianResult(int Score, string Level, string LevelLabel, DateTimeOffset ReleasedAt, bool PdfAvailable);

public sealed record GuardianPortal(GuardianChild Child, string Status, string StatusLabel, GuardianExam Exam, GuardianResult? Result, bool Enrolled);

/// <summary>
/// The parent's entry and portal (SCRUM-48, SCRUM-88). The parent signs in with the guardian's email and the access code
/// the registration showed; the report's email repeats them. The result shows once the exam is scored and the graphic report exists (no separate release).
/// </summary>
public sealed class ProspectGuardianUseCases(IProspectRepository repository, TimeProvider timeProvider, ProspectGuardianTokens tokens)
{
    private const string GenericFailure = "El correo o el código no coinciden, o el código ya venció.";
    private const string SessionRequired = "Tu sesión del portal no es válida o venció. Vuelve a entrar con el correo y el código.";

    public async Task<ProspectOutcome<GuardianSession>> SignInAsync(string? email, string? accessCode, CancellationToken cancellationToken)
    {
        if (!tokens.IsConfigured)
            return ProspectOutcome<GuardianSession>.Unavailable("El portal no está listo en el servidor: falta configurar Exam__TokenSecret.");
        var now = timeProvider.GetUtcNow();
        var mail = ProspectText.NormalizeEmail(email);
        var code = ProspectAccessCodes.Normalize(accessCode);
        if (mail.Length == 0 || code.Length == 0)
            return ProspectOutcome<GuardianSession>.Invalid("Escribe el correo del padre y el código de acceso.");

        var prospect = await repository.FindByAccessCodeAsync(code, cancellationToken);
        if (prospect is null || prospect.AccessCodeExpiresAt <= now || ProspectText.NormalizeEmail(prospect.GuardianEmail) != mail)
            return ProspectOutcome<GuardianSession>.Unauthorized(GenericFailure);

        return ProspectOutcome<GuardianSession>.Ok(new GuardianSession(tokens.Issue(prospect.Id, now), prospect.Id));
    }

    public async Task<ProspectOutcome<GuardianPortal>> PortalAsync(string? token, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var prospectId = tokens.Read(token, now);
        if (prospectId is null) return ProspectOutcome<GuardianPortal>.Unauthorized(SessionRequired);

        var prospect = await repository.GetProspectAsync(prospectId.Value, cancellationToken);
        if (prospect is null) return ProspectOutcome<GuardianPortal>.NotFound("No encontramos ese registro.");
        var attempt = await repository.GetAttemptForProspectAsync(prospect.Id, cancellationToken);
        var report = (await repository.GetReportMetaAsync([prospect.Id], cancellationToken)).FirstOrDefault();

        var child = new GuardianChild(prospect.StudentName, prospect.Stage, DiagnosticLabels.Stage(prospect.Stage), prospect.Grade, prospect.SchoolName);
        var exam = ExamOf(attempt, now);
        GuardianResult? result = null;
        // The parent sees the result once the exam is scored AND the graphic report exists. No separate release step.
        if (attempt is { IsOpen: false, Score: not null } && report is not null && attempt.Level is { } level)
        {
            result = new GuardianResult(attempt.Score.Value, level, DiagnosticLabels.Level(level), report.GeneratedAt,
                PdfAvailable: true);
        }

        return ProspectOutcome<GuardianPortal>.Ok(new GuardianPortal(child, prospect.Status, StatusLabel(prospect.Status), exam, result,
            Enrolled: prospect.Status == ProspectStatuses.Enrolled));
    }

    /// <summary>The PDF of the report, for the parent. Available once the report exists.</summary>
    public async Task<ProspectOutcome<ReportFile>> ReportAsync(string? token, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var prospectId = tokens.Read(token, now);
        if (prospectId is null) return ProspectOutcome<ReportFile>.Unauthorized(SessionRequired);
        var report = await repository.GetReportAsync(prospectId.Value, cancellationToken);
        if (report is null) return ProspectOutcome<ReportFile>.NotFound("El resultado todavía no está listo.");
        return ProspectOutcome<ReportFile>.Ok(new ReportFile(report.Content, $"diagnostico-{prospectId.Value:N}.pdf"));
    }

    private static GuardianExam ExamOf(ProspectAttempt? attempt, DateTimeOffset now)
    {
        if (attempt is null) return new GuardianExam("pending", "Pendiente de iniciar", null, null, null);
        if (!attempt.IsOpen || attempt.IsExpired(now))
            return new GuardianExam("finished", "Terminado", attempt.StartedAt, attempt.EndsAt, attempt.SubmittedAt);
        return new GuardianExam("in_progress", "En curso", attempt.StartedAt, attempt.EndsAt, null);
    }

    private static string StatusLabel(string status) => status switch
    {
        ProspectStatuses.Registered => "Registrado",
        ProspectStatuses.InTest => "En prueba",
        ProspectStatuses.WithResult => "Con resultado",
        ProspectStatuses.ReportGenerated => "Informe generado",
        ProspectStatuses.ReportSent => "Informe enviado",
        ProspectStatuses.Enrolled => "Matriculado",
        _ => status
    };
}