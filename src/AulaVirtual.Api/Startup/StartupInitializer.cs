using System.Diagnostics;
using AulaVirtual.Api.DemoAccounts;
using AulaVirtual.Modules.Attendance.Infrastructure.Persistence;
using AulaVirtual.Modules.Auth.Application.Abstractions;
using AulaVirtual.Modules.Auth.Domain.Accounts;
using AulaVirtual.Modules.Auth.Infrastructure.Persistence;
using AulaVirtual.Modules.Authorization.Infrastructure.Persistence;
using AulaVirtual.Modules.Courses.Infrastructure.Persistence;
using AulaVirtual.Modules.Enrollments.Infrastructure.Persistence;
using AulaVirtual.Modules.Exams.Infrastructure.Persistence;
using AulaVirtual.Modules.Users.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AulaVirtual.Api.Startup;

/// <summary>
/// Prepara la base de datos ANTES de abrir el puerto, dentro del propio proceso de la API.
///
/// Por qué existe: en el plan gratuito de Render el servicio se apaga tras 15 minutos sin visitas y cada arranque
/// en frío corría <c>dotnet ef database update</c> siete veces (una por módulo). Cada una levantaba la aplicación
/// entera solo para comprobar que no había nada pendiente: 20 s por módulo, unos 2 min 30 s por arranque (el 90 %
/// del arranque). Aquí se usa el mismo mecanismo de migraciones (<see cref="DbContext.Database"/>) sin procesos
/// extra: con la base al día cada módulo solo comprueba su tabla de historial.
///
/// Se activa con <c>Startup:MigrateOnStartup</c> (variable <c>Startup__MigrateOnStartup=true</c>). Apagada, no
/// hace nada y rige el procedimiento anterior (<c>docker/migrate.sh</c>). Es seguro con varias instancias: EF
/// toma un bloqueo en la base mientras aplica una migración.
/// </summary>
internal static class StartupInitializer
{
    // Mismo orden que docker/migrate.sh.
    private static readonly (string Module, Type Context)[] Contexts =
    [
        ("Users", typeof(UsersDbContext)),
        ("Auth", typeof(AuthDbContext)),
        ("Authorization", typeof(AuthorizationDbContext)),
        ("Courses", typeof(CoursesDbContext)),
        ("Enrollments", typeof(EnrollmentsDbContext)),
        ("Attendance", typeof(AttendanceDbContext)),
        ("Exams", typeof(ExamsDbContext))
    ];

    public static async Task RunAsync(WebApplication app, CancellationToken cancellationToken = default)
    {
        var migrate = app.Configuration.GetValue<bool>("Startup:MigrateOnStartup");
        var seedDemoAccounts = app.Configuration.GetValue<bool>("Startup:SeedDemoAccounts");

        if (!migrate && !seedDemoAccounts)
        {
            return;
        }

        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("AulaVirtual.Startup");
        var total = Stopwatch.GetTimestamp();

        if (migrate)
        {
            await MigrateAllAsync(app.Services, logger, cancellationToken);
        }

        if (seedDemoAccounts)
        {
            // Mismo comportamiento que el modo `--seed-demo-accounts`: si falla, la API arranca igual.
            var step = Stopwatch.GetTimestamp();
            try
            {
                await DemoAccountSeeder.RunAsync(app.Services);
                logger.LogInformation(
                    "Cuentas de demostración listas en {Ms:F0} ms",
                    Stopwatch.GetElapsedTime(step).TotalMilliseconds);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Cuentas de demostración: falló; la API arranca igual");
            }
        }

        if (migrate)
        {
            await WarmUpLoginAsync(app.Services, logger, cancellationToken);
        }

        logger.LogInformation(
            "Arranque preparado en {Ms:F0} ms (puerto a punto de abrirse)",
            Stopwatch.GetElapsedTime(total).TotalMilliseconds);
    }

    private static async Task MigrateAllAsync(
        IServiceProvider root,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        foreach (var (module, contextType) in Contexts)
        {
            var step = Stopwatch.GetTimestamp();

            // Un ámbito por módulo: cada contexto se libera apenas termina.
            using var scope = root.CreateScope();
            var context = (DbContext)scope.ServiceProvider.GetRequiredService(contextType);
            var pending = (await context.Database.GetPendingMigrationsAsync(cancellationToken)).Count();

            if (pending > 0)
            {
                await context.Database.MigrateAsync(cancellationToken);
            }

            logger.LogInformation(
                "Migraciones {Module}: {Pending} aplicada(s) en {Ms:F0} ms",
                module,
                pending,
                Stopwatch.GetElapsedTime(step).TotalMilliseconds);
        }
    }

    /// <summary>
    /// Ejecuta una vez la consulta del ingreso (con un usuario que no existe) para que el primer ingreso real no
    /// pague el armado del modelo y de la consulta de EF ni la apertura de la primera conexión. En Render eso
    /// eran unos 10 s sobre el primer login. Es de mejor esfuerzo: si falla, el arranque sigue.
    /// </summary>
    private static async Task WarmUpLoginAsync(
        IServiceProvider root,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var step = Stopwatch.GetTimestamp();

        try
        {
            using var scope = root.CreateScope();
            var repository = scope.ServiceProvider.GetRequiredService<IAuthRepository>();
            await repository.FindAccountByIdentifierAsync(
                LoginType.Username,
                "CALENTAMIENTO-SIN-CUENTA",
                cancellationToken);

            logger.LogInformation(
                "Calentamiento de la consulta de ingreso: {Ms:F0} ms",
                Stopwatch.GetElapsedTime(step).TotalMilliseconds);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Calentamiento de la consulta de ingreso: falló (no es grave)");
        }
    }
}
