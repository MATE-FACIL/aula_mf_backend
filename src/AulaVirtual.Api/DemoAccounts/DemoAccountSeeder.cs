using AulaVirtual.Modules.Auth.Application.Abstractions;
using AulaVirtual.Modules.Auth.Domain.Accounts;
using AulaVirtual.Modules.Authorization.Application;
using AulaVirtual.Modules.Users.Application.Users.CreateUser;
using Microsoft.Extensions.DependencyInjection;

namespace AulaVirtual.Api.DemoAccounts;

// Solo para la base de demostración en Render (staging/render). Crea cuatro cuentas de prueba con una
// contraseña conocida, una por rol. Se ejecuta con `--seed-demo-accounts` (lo llama render-start.sh cuando
// SEED_DEMO_ACCOUNTS=true). Si una cuenta ya existe, la omite: es seguro repetirlo. No borra nada.
public static class DemoAccountSeeder
{
    private const string Password = "456123";

    private static readonly (string Username, string GivenNames, string Role)[] Accounts =
    [
        ("admin", "Admin", Roles.Administrator),
        ("profesor", "Profesor", Roles.Instructor),
        ("alumno", "Alumno", Roles.Student),
        ("familia", "Familia", Roles.Guardian)
    ];

    public static async Task RunAsync(IServiceProvider root)
    {
        using var scope = root.CreateScope();
        var services = scope.ServiceProvider;
        var cancellationToken = CancellationToken.None;

        // Garantiza que existan los roles y permisos antes de asignarlos (es idempotente).
        await services.GetRequiredService<CatalogProvisioner>().ProvisionAsync(cancellationToken);

        var authRepository = services.GetRequiredService<IAuthRepository>();
        var createUser = services.GetRequiredService<ICreateUser>();
        var passwordHasher = services.GetRequiredService<IPasswordHasher>();
        var authorization = services.GetRequiredService<AuthorizationUseCases>();
        var timeProvider = services.GetRequiredService<TimeProvider>();

        foreach (var (username, givenNames, role) in Accounts)
        {
            var existing = await authRepository.FindAccountByIdentifierAsync(
                LoginType.Username, username.ToUpperInvariant(), cancellationToken);
            if (existing is not null)
            {
                Console.WriteLine($"[seed] {username}: ya existe, se omite.");
                continue;
            }

            var userResult = await createUser.ExecuteAsync(
                new CreateUserCommand(givenNames, "Prueba", null, null, null, null),
                cancellationToken);
            if (userResult.Status != CreateUserStatus.Created || userResult.UserId is null)
                throw new InvalidOperationException($"[seed] {username}: no se pudo crear el usuario ({userResult.Status}).");

            var userId = userResult.UserId.Value;
            var now = timeProvider.GetUtcNow();
            var account = AuthAccount.Create(Guid.NewGuid(), userId, passwordHasher.Hash(Password), now);
            account.AddIdentifier(Guid.NewGuid(), LoginType.Username, username, now);
            authRepository.AddAccount(account);
            await authRepository.SaveChangesAsync(cancellationToken);

            await authorization.AssignRoleAsync(userId, role, cancellationToken);
            Console.WriteLine($"[seed] {username}: creado con rol {role}.");
        }
    }
}
