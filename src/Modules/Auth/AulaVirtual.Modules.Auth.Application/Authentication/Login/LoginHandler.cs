using AulaVirtual.Modules.Auth.Application.Abstractions;
using AulaVirtual.Modules.Auth.Domain.Accounts;
using System.Diagnostics;
using FluentValidation;
using Microsoft.Extensions.Logging;

namespace AulaVirtual.Modules.Auth.Application.Authentication.Login;

public sealed class LoginHandler(
    IAuthRepository repository,
    IPasswordHasher passwordHasher,
    IRefreshTokenService refreshTokenService,
    IAccessTokenService accessTokenService,
    IValidator<LoginCommand> validator,
    TimeProvider timeProvider,
    AuthenticationSettings settings,
    ILogger<LoginHandler> logger)
{
    /// <summary>
    /// Tiempo de cada etapa, en milisegundos. Sirve para saber DÓNDE se va la espera de un ingreso
    /// (búsqueda de la cuenta, contraseña, tokens o guardado) sin adivinar. Nunca incluye datos personales.
    /// </summary>
    private sealed class Timings
    {
        public double FindMs;
        public double VerifyMs;
        public double TokensMs;
        public double SaveMs;
    }

    private static double Since(long start) => Stopwatch.GetElapsedTime(start).TotalMilliseconds;

    public async Task<AuthenticationResult> ExecuteAsync(
        LoginCommand command,
        CancellationToken cancellationToken)
    {
        var total = Stopwatch.GetTimestamp();
        var timings = new Timings();

        var result = await ExecuteCoreAsync(command, timings, cancellationToken);

        logger.LogInformation(
            "Ingreso {LoginType} {Status} en {TotalMs:F0} ms (cuenta {FindMs:F0}, contraseña {VerifyMs:F0}, tokens {TokensMs:F0}, guardado {SaveMs:F0})",
            command.LoginType,
            result.Status,
            Since(total),
            timings.FindMs,
            timings.VerifyMs,
            timings.TokensMs,
            timings.SaveMs);

        return result;
    }

    private async Task<AuthenticationResult> ExecuteCoreAsync(
        LoginCommand command,
        Timings timings,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(command, cancellationToken);

        if (!validation.IsValid)
        {
            return new AuthenticationResult(
                AuthenticationStatus.InvalidRequest);
        }

        var normalizedIdentifier =
            command.Identifier.Trim().ToUpperInvariant();

        var step = Stopwatch.GetTimestamp();
        var account = await repository.FindAccountByIdentifierAsync(
            command.LoginType,
            normalizedIdentifier,
            cancellationToken);
        timings.FindMs = Since(step);

        if (account is null || account.Status != AccountStatus.Active)
        {
            return new AuthenticationResult(
                AuthenticationStatus.InvalidCredentials);
        }

        var now = timeProvider.GetUtcNow();

        if (account.IsLocked(now))
        {
            return new AuthenticationResult(AuthenticationStatus.Locked);
        }

        step = Stopwatch.GetTimestamp();
        var passwordIsValid = passwordHasher.Verify(command.Password, account.PasswordHash);
        timings.VerifyMs = Since(step);

        if (!passwordIsValid)
        {
            account.RegisterFailedLogin(
                now,
                settings.MaximumFailedLoginAttempts,
                TimeSpan.FromMinutes(settings.LockoutMinutes));

            step = Stopwatch.GetTimestamp();
            await repository.SaveChangesAsync(cancellationToken);
            timings.SaveMs = Since(step);

            return new AuthenticationResult(
                AuthenticationStatus.InvalidCredentials);
        }

        step = Stopwatch.GetTimestamp();
        account.RegisterSuccessfulLogin(now);

        var refreshTokenValue = refreshTokenService.Generate();
        var refreshTokenHash =
            refreshTokenService.ComputeHash(refreshTokenValue);
        var refreshTokenExpiration =
            now.AddDays(settings.RefreshTokenDays);

        var session = account.StartSession(
            Guid.NewGuid(),
            now,
            refreshTokenExpiration);

        session.AddRefreshToken(
            Guid.NewGuid(),
            refreshTokenHash,
            now,
            refreshTokenExpiration);

        var accessToken = accessTokenService.Generate(account);
        timings.TokensMs = Since(step);

        step = Stopwatch.GetTimestamp();
        await repository.SaveChangesAsync(cancellationToken);
        timings.SaveMs = Since(step);

        return new AuthenticationResult(
            AuthenticationStatus.Succeeded,
            accessToken.Value,
            accessToken.TokenType,
            accessToken.ExpiresIn,
            refreshTokenValue);
    }
}
