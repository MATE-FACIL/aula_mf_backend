using AulaVirtual.Modules.Auth.Application.Abstractions;
using AulaVirtual.Modules.Auth.Domain.Accounts;
using AulaVirtual.Modules.Auth.Domain.Sessions;
using Microsoft.EntityFrameworkCore;

namespace AulaVirtual.Modules.Auth.Infrastructure.Persistence;

public sealed class AuthRepository(AuthDbContext dbContext) : IAuthRepository
{
    public async Task<AuthAccount?> FindAccountByIdentifierAsync(
        LoginType loginType,
        string normalizedLoginIdentifier,
        CancellationToken cancellationToken)
    {
        // Una sola consulta (antes eran dos) y sin sesiones ni tokens anteriores: el login solo añade una sesión
        // nueva y nunca lee las viejas, que crecen con cada ingreso. El identificador es único por tipo.
        return await dbContext.AuthAccounts
            .Include(account => account.Identifiers)
            .SingleOrDefaultAsync(
                account => account.Identifiers.Any(identifier =>
                    identifier.LoginType == loginType &&
                    identifier.NormalizedLoginIdentifier ==
                        normalizedLoginIdentifier),
                cancellationToken);
    }

    public Task<AuthAccount?> FindAccountByIdAsync(
        Guid authAccountId,
        CancellationToken cancellationToken)
    {
        return dbContext.AuthAccounts
            .Include(account => account.Identifiers)
            .SingleOrDefaultAsync(
                account => account.Id == authAccountId,
                cancellationToken);
    }

    public async Task<RefreshTokenContext?> FindRefreshTokenAsync(
        string tokenHash,
        CancellationToken cancellationToken)
    {
        // Una consulta con JOIN (antes eran tres, una de ellas con todos los tokens de la sesión). Solo hace falta
        // el token presentado: una sesión revocada invalida sus tokens y el emisor comprueba la sesión primero.
        // Las entidades de la proyección quedan rastreadas, así que los cambios se guardan igual.
        var row = await (
            from token in dbContext.RefreshTokens
            where token.TokenHash == tokenHash
            join session in dbContext.AuthSessions
                on token.SessionId equals session.Id
            join account in dbContext.AuthAccounts
                on session.AuthAccountId equals account.Id
            select new { token, session, account })
            .SingleOrDefaultAsync(cancellationToken);

        return row is null
            ? null
            : new RefreshTokenContext(row.token, row.session, row.account);
    }

    public async Task<IReadOnlyList<AuthSession>> GetSessionsAsync(
        Guid authAccountId,
        CancellationToken cancellationToken)
    {
        // Solo las sesiones que aún no están revocadas y sin su historial de tokens: cerrar la sesión basta para
        // invalidar sus tokens, y las ya cerradas no hay que volver a cargarlas.
        return await dbContext.AuthSessions
            .Where(session =>
                session.AuthAccountId == authAccountId &&
                session.RevokedAt == null)
            .ToListAsync(cancellationToken);
    }

    public void AddAccount(AuthAccount account)
    {
        dbContext.AuthAccounts.Add(account);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        return dbContext.SaveChangesAsync(cancellationToken);
    }
}
