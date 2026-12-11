namespace AulaVirtual.Api.ExceptionHandling;

/// <summary>
/// El visitante cerró la conexión o su cliente se rindió (por ejemplo, el frontend cortó la espera a los 8 s):
/// la petición se cancela, y eso NO es un fallo del servidor. Responde 499 (código de nginx) y no deja subir la
/// excepción: si subiera, el registro de peticiones la anotaría como un error 500 y parecería una caída.
/// Va justo DESPUÉS del registro de peticiones (por dentro): el registro anota como error toda excepción que
/// ve pasar, así que hay que atraparla antes de que llegue. Los tiempos límite propios de la API no pasan por aquí: los
/// resuelve su propio middleware, más adentro.
/// </summary>
internal sealed class ClientAbortMiddleware(RequestDelegate next)
{
    public const int ClientClosedRequest = 499;

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested && !context.Response.HasStarted)
        {
            context.Response.StatusCode = ClientClosedRequest;
        }
    }
}
