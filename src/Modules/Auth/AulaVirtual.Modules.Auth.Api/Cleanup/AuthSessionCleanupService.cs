using AulaVirtual.Modules.Auth.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AulaVirtual.Modules.Auth.Api.Cleanup;

/// <summary>
/// Borra de forma periódica las sesiones y los refresh tokens que ya no sirven (vencidos o revocados hace más de
/// «RetentionDays» días). Cada renovación de sesión añade un token y cada ingreso una sesión: sin esto las tablas
/// crecen sin límite. Ajustes en «Authentication:Cleanup»: IntervalHours (6), RetentionDays (7), InitialDelayMinutes (2).
/// </summary>
internal sealed class AuthSessionCleanupService(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    IConfiguration configuration,
    ILogger<AuthSessionCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromHours(Setting("IntervalHours", 6, minimum: 1));
        var retention = TimeSpan.FromDays(Setting("RetentionDays", 7, minimum: 0));
        var initialDelay = TimeSpan.FromMinutes(Setting("InitialDelayMinutes", 2, minimum: 0));

        try
        {
            // Espera inicial: no compite con el arranque, que en el plan gratuito va con muy poca CPU.
            await Task.Delay(initialDelay, stoppingToken);

            using var timer = new PeriodicTimer(interval);
            do
            {
                await PurgeAsync(retention, stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Apagado normal.
        }
    }

    private async Task PurgeAsync(TimeSpan retention, CancellationToken cancellationToken)
    {
        try
        {
            var cutoff = timeProvider.GetUtcNow() - retention;

            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            // Tokens vencidos, o de una sesión vencida/revocada hace más de la retención.
            var expiredTokens = db.RefreshTokens.Where(token =>
                token.ExpiresAt < cutoff ||
                db.AuthSessions.Any(session =>
                    session.Id == token.SessionId &&
                    (session.ExpiresAt < cutoff || session.RevokedAt < cutoff)));

            // La cadena de rotación se enlaza token -> reemplazo con ON DELETE RESTRICT: se suelta el enlace de los
            // que se van a borrar para que el orden de borrado no importe.
            await expiredTokens.ExecuteUpdateAsync(
                setters => setters.SetProperty(token => token.ReplacedByTokenId, (Guid?)null),
                cancellationToken);
            var tokens = await expiredTokens.ExecuteDeleteAsync(cancellationToken);

            // Sesiones vencidas o revocadas que ya no tienen tokens.
            var sessions = await db.AuthSessions
                .Where(session =>
                    (session.ExpiresAt < cutoff || session.RevokedAt < cutoff) &&
                    !db.RefreshTokens.Any(token => token.SessionId == session.Id))
                .ExecuteDeleteAsync(cancellationToken);

            await transaction.CommitAsync(cancellationToken);

            if (tokens > 0 || sessions > 0)
            {
                logger.LogInformation(
                    "Limpieza de sesiones: {Tokens} refresh tokens y {Sessions} sesiones eliminados.",
                    tokens,
                    sessions);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Una limpieza fallida no debe tumbar la API: se reintenta en el siguiente ciclo.
            logger.LogWarning(exception, "No se pudo limpiar las sesiones vencidas; se reintentará.");
        }
    }

    private int Setting(string name, int fallback, int minimum)
    {
        var value = configuration.GetValue($"Authentication:Cleanup:{name}", fallback);
        if (value < minimum)
        {
            throw new InvalidOperationException(
                $"Authentication:Cleanup:{name} debe ser al menos {minimum}.");
        }

        return value;
    }
}
