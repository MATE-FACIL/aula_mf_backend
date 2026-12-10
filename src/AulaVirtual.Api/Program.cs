using Asp.Versioning;
using AulaVirtual.Api.ExceptionHandling;
using AulaVirtual.Api.Public;
using AulaVirtual.Api.Security;
using AulaVirtual.Modules.Administration.Api;
using AulaVirtual.Modules.Attendance.Api;
using AulaVirtual.Modules.Auth.Api;
using AulaVirtual.Modules.Authorization.Api;
using AulaVirtual.Modules.Certificates.Api;
using AulaVirtual.Modules.Courses.Api;
using AulaVirtual.Modules.Enrollments.Api;
using AulaVirtual.Modules.Exams.Api;
using AulaVirtual.Modules.Users.Api;
using AulaVirtual.SharedKernel.Infrastructure.Storage;
using Scalar.AspNetCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
builder.AddApiHardening();

builder.Host.UseSerilog((_, loggerConfiguration) =>
    loggerConfiguration.WriteTo.Console());

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddHealthChecks();
builder.Services.AddControllers();
builder.Services.AddPublicApi(builder.Configuration);
builder.Services.AddOpenApi("v1");
builder.Services.AddFileStorage(builder.Configuration, builder.Environment.IsDevelopment());

builder.Services
    .AddApiVersioning(options =>
    {
        options.DefaultApiVersion = new ApiVersion(1);
        options.AssumeDefaultVersionWhenUnspecified = true;
        options.ReportApiVersions = true;
        options.ApiVersionReader = new UrlSegmentApiVersionReader();
    })
    .AddMvc()
    .AddApiExplorer(options =>
    {
        options.GroupNameFormat = "'v'VVV";
        options.SubstituteApiVersionInUrl = true;
    });

var allowedOrigins =
    builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];

builder.Services.AddCors(options =>
{
    options.AddPolicy("DevelopmentCors", policy =>
    {
        policy.WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

builder.Services
    .AddAuthModule(builder.Configuration)
    .AddUsersModule(builder.Configuration)
    .AddAuthorizationModule(builder.Configuration)
    .AddCoursesModule(builder.Configuration)
    .AddEnrollmentsModule(builder.Configuration)
    .AddExamsModule(builder.Configuration)
    .AddAttendanceModule(builder.Configuration)
    .AddCertificatesModule(builder.Configuration)
    .AddAdministrationModule(builder.Configuration);

var app = builder.Build();

app.UseForwardedHeadersIfTrusted();
app.UseExceptionHandler();
app.UseApiSecurityHeaders();
app.UseStatusCodePages();
app.UseSerilogRequestLogging(options =>
{
    // La IP que ve la API y la cadena X-Forwarded-For original: sirven para auditar y para comprobar
    // que los límites de uso cuentan por cliente real y no por el proxy.
    options.MessageTemplate =
        "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms ip={ClientIp} xff={OriginalFor} hdr={Hdrs}";
    options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
    {
        // TEMPORAL (diagnóstico del proxy de Render): cabeceras recibidas, sin credenciales.
        diagnosticContext.Set("Hdrs", string.Join(
            "; ",
            httpContext.Request.Headers
                .Where(h => !h.Key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase)
                    && !h.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase)
                    && !h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase))
                .Select(h => $"{h.Key}={h.Value}")));
        diagnosticContext.Set("ClientIp", httpContext.Connection.RemoteIpAddress?.ToString());
        var original = httpContext.Request.Headers["X-Original-For"].ToString();
        diagnosticContext.Set(
            "OriginalFor",
            original.Length > 0 ? original : httpContext.Request.Headers["X-Forwarded-For"].ToString());
    };
});
app.UseCors("DevelopmentCors");
app.UseAuthentication();
// Después de autenticar: el límite general cuenta por usuario y no solo por IP.
app.UseRateLimiter();
app.UseRequestTimeouts();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}

app.MapHealthChecks("/health");
app.MapControllers();

// Modo puntual para la base de demostración de Render: crea las cuentas de prueba y termina sin escuchar HTTP.
if (args.Contains("--seed-demo-accounts"))
{
    await AulaVirtual.Api.DemoAccounts.DemoAccountSeeder.RunAsync(app.Services);
    return;
}

app.Run();

public partial class Program;
