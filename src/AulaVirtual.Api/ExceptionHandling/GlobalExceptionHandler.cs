using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace AulaVirtual.Api.ExceptionHandling;

internal sealed class GlobalExceptionHandler(
    IProblemDetailsService problemDetailsService,
    ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        // Cuerpo demasiado grande, cabeceras inválidas, etc.: es un error del cliente (4xx), no del servidor.
        if (exception is BadHttpRequestException badRequest)
        {
            logger.LogWarning(
                "Petición rechazada ({StatusCode}) {HttpMethod} {RequestPath}: {Message}",
                badRequest.StatusCode,
                httpContext.Request.Method,
                httpContext.Request.Path,
                badRequest.Message);

            httpContext.Response.StatusCode = badRequest.StatusCode;
            return await problemDetailsService.TryWriteAsync(
                new ProblemDetailsContext
                {
                    HttpContext = httpContext,
                    ProblemDetails = new ProblemDetails
                    {
                        Status = badRequest.StatusCode,
                        Title = badRequest.StatusCode == StatusCodes.Status413PayloadTooLarge
                            ? "The request body is too large."
                            : "The request is not valid.",
                        Instance = httpContext.Request.Path
                    }
                });
        }

        logger.LogError(
            exception,
            "An unhandled exception occurred while processing {HttpMethod} {RequestPath}. TraceId: {TraceId}.",
            httpContext.Request.Method,
            httpContext.Request.Path,
            httpContext.TraceIdentifier);

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;

        var problemDetails = new ProblemDetails
        {
            Status = StatusCodes.Status500InternalServerError,
            Title = "An unexpected error occurred.",
            Type = "https://tools.ietf.org/html/rfc9110#section-15.6.1",
            Instance = httpContext.Request.Path
        };
        problemDetails.Extensions["traceId"] =
            httpContext.TraceIdentifier;

        return await problemDetailsService.TryWriteAsync(
            new ProblemDetailsContext
            {
                HttpContext = httpContext,
                ProblemDetails = problemDetails
            });
    }
}
