using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Http.Timeouts;

namespace AulaVirtual.Api.Security;

/// <summary>
/// Límites de uso y de tiempo, y cabeceras de seguridad de la API.
/// Todo se ajusta en la sección «Api» de la configuración; los valores por defecto sirven para el plan gratuito de Render.
/// </summary>
internal static class ApiHardening
{
    /// <summary>Política de tiempo para subidas de archivos por la API (portada de curso).</summary>
    public const string UploadTimeoutPolicy = "upload";

    public static WebApplicationBuilder AddApiHardening(this WebApplicationBuilder builder)
    {
        var configuration = builder.Configuration;
        var permitLimit = Positive(configuration, "Api:RateLimit:PermitLimit", 300);
        var windowSeconds = Positive(configuration, "Api:RateLimit:WindowSeconds", 60);
        var timeoutSeconds = Positive(configuration, "Api:Limits:RequestTimeoutSeconds", 30);
        var uploadTimeoutSeconds = Positive(configuration, "Api:Limits:UploadTimeoutSeconds", 120);
        var maxBodyBytes = Positive(configuration, "Api:Limits:MaxRequestBodyMegabytes", 10) * 1024L * 1024L;

        // Tamaños y tiempos de lectura: una petición lenta o gigante no puede mantener un hilo ocupado.
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = maxBodyBytes;
            options.Limits.MaxRequestHeadersTotalSize = 32 * 1024;
            options.Limits.MaxRequestLineSize = 8 * 1024;
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
        });

        // Detrás de un proxy (Render) la IP de la conexión es la del proxy: sin esto todos los usuarios
        // compartirían el mismo límite de intentos. Solo se activa con Api:TrustForwardedHeaders=true,
        // porque si la API estuviera expuesta directamente el cliente podría falsificar su IP.
        builder.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1; // solo cuenta lo que añadió el proxy, no lo que escribió el cliente
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
        });

        builder.Services.AddRequestTimeouts(options =>
        {
            options.DefaultPolicy = new RequestTimeoutPolicy { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
            options.AddPolicy(UploadTimeoutPolicy, TimeSpan.FromSeconds(uploadTimeoutSeconds));
        });

        // Límite general por usuario (o por IP si no hay sesión). Se suma a los de login y API pública,
        // que siguen siendo más estrictos en sus rutas.
        builder.Services.AddRateLimiter(options =>
        {
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                if (context.Request.Path.StartsWithSegments("/health") ||
                    HttpMethods.IsOptions(context.Request.Method))
                {
                    return RateLimitPartition.GetNoLimiter("exento");
                }

                var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                    ?? context.User.FindFirstValue("sub");
                var key = userId is not null
                    ? $"usuario:{userId}"
                    : $"ip:{context.Connection.RemoteIpAddress}";

                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permitLimit,
                    Window = TimeSpan.FromSeconds(windowSeconds),
                    QueueLimit = 0,
                    AutoReplenishment = true
                });
            });
        });

        return builder;
    }

    /// <summary>Debe ir antes que cualquier otro middleware.</summary>
    public static WebApplication UseForwardedHeadersIfTrusted(this WebApplication app)
    {
        if (app.Configuration.GetValue("Api:TrustForwardedHeaders", false))
        {
            app.UseForwardedHeaders();
        }

        return app;
    }

    /// <summary>
    /// Detrás de Cloudflare + Render, X-Forwarded-For trae varios saltos (y el cliente puede escribir el primero),
    /// así que la IP real no está en una posición fija. Cloudflare sobrescribe siempre «CF-Connecting-IP» con la IP
    /// real del visitante, por lo que Api:ClientIpHeader=CF-Connecting-IP es la fuente fiable. Sin la cabecera
    /// (o con un valor que no sea una IP) se conserva la IP de la conexión.
    /// </summary>
    public static WebApplication UseClientIpFromHeader(this WebApplication app)
    {
        var headerName = app.Configuration["Api:ClientIpHeader"];
        if (string.IsNullOrWhiteSpace(headerName))
        {
            return app;
        }

        app.Use((context, next) =>
        {
            if (IPAddress.TryParse(context.Request.Headers[headerName].ToString().Trim(), out var clientIp))
            {
                context.Connection.RemoteIpAddress = clientIp;
            }

            return next();
        });

        return app;
    }

    public static IApplicationBuilder UseApiSecurityHeaders(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers["X-Content-Type-Options"] = "nosniff";
                headers["X-Frame-Options"] = "DENY";
                headers["Referrer-Policy"] = "no-referrer";
                headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";

                if (context.Request.IsHttps)
                {
                    headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
                }

                // Las respuestas de la API son JSON: no necesitan cargar nada. La documentación (/scalar) queda fuera.
                if (context.Request.Path.StartsWithSegments("/api"))
                {
                    headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
                }

                return Task.CompletedTask;
            });

            await next();
        });

    private static int Positive(IConfiguration configuration, string key, int fallback)
    {
        var value = configuration.GetValue(key, fallback);
        if (value < 1)
        {
            throw new InvalidOperationException($"{key} debe ser un entero positivo.");
        }

        return value;
    }
}
