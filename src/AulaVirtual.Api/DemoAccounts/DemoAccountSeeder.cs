using AulaVirtual.Modules.Auth.Application.Abstractions;
using AulaVirtual.Modules.Auth.Domain.Accounts;
using AulaVirtual.Modules.Authorization.Application;
using AulaVirtual.Modules.Users.Application.Users.CreateUser;
using Microsoft.Extensions.DependencyInjection;

namespace AulaVirtual.Api.DemoAccounts;

// Solo para la base de demostración en Render (staging/render). Crea cuentas de prueba con una contraseña
// conocida, una por rol. Se ejecuta con `--seed-demo-accounts` (lo llama render-start.sh cuando
// SEED_DEMO_ACCOUNTS=true). Es seguro repetirlo: si la cuenta existe, no la recrea; solo le añade el correo
// de acceso que le falte y se asegura del rol. No borra nada.
//
// Cómo entra cada cuenta en el frontend:
// - Alumno: pestaña «Soy alumno», usuario + contraseña (POST /auth/student/login).
// - Equipo y familia: pestañas «Equipo» y «Soy familia», correo + contraseña (POST /auth/admin/login).
public static class DemoAccountSeeder
{
    private const string Password = "456123";

    private static readonly (string Username, string GivenNames, string Role, string? Email)[] Accounts =
    [
        ("admin", "Admin", Roles.Administrator, "admin@matefacil.pe"),
        ("profesor", "Profesor", Roles.Instructor, "profesor@matefacil.pe"),
        ("alumno", "Alumno", Roles.Student, null),
        ("familia", "Familia", Roles.Guardian, "familia@matefacil.pe")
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

        foreach (var (username, givenNames, role, email) in Accounts)
        {
            var now = timeProvider.GetUtcNow();
            var account = await authRepository.FindAccountByIdentifierAsync(
                LoginType.Username, username.ToUpperInvariant(), cancellationToken);

            if (account is not null)
            {
                Console.WriteLine($"[seed] {username}: la cuenta ya existe.");

                if (email is not null && account.Identifiers.All(identifier => identifier.LoginType != LoginType.Email))
                {
                    account.AddIdentifier(Guid.NewGuid(), LoginType.Email, email, now);
                    await authRepository.SaveChangesAsync(cancellationToken);
                    Console.WriteLine($"[seed] {username}: correo de acceso {email} añadido.");
                }

                // Devuelve false si el rol ya estaba asignado; no duplica nada.
                await authorization.AssignRoleAsync(account.UserId, role, cancellationToken);
                continue;
            }

            var userResult = await createUser.ExecuteAsync(
                new CreateUserCommand(givenNames, "Prueba", null, null, null, null),
                cancellationToken);
            if (userResult.Status != CreateUserStatus.Created || userResult.UserId is null)
                throw new InvalidOperationException($"[seed] {username}: no se pudo crear el usuario ({userResult.Status}).");

            var userId = userResult.UserId.Value;
            var newAccount = AuthAccount.Create(Guid.NewGuid(), userId, passwordHasher.Hash(Password), now);
            newAccount.AddIdentifier(Guid.NewGuid(), LoginType.Username, username, now);
            if (email is not null)
                newAccount.AddIdentifier(Guid.NewGuid(), LoginType.Email, email, now);

            authRepository.AddAccount(newAccount);
            await authRepository.SaveChangesAsync(cancellationToken);

            await authorization.AssignRoleAsync(userId, role, cancellationToken);
            Console.WriteLine($"[seed] {username}: creado con rol {role}{(email is null ? "" : $" y correo {email}")}.");
        }
    }
}
