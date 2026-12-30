using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using SupermercadoERP.Api.Services;

namespace SupermercadoERP.Api.Middleware;

/// <summary>
/// Manejador global de excepciones que devuelve RFC 7807 ProblemDetails consistente
/// y registra errores inesperados sin exponer stack traces en producción.
/// </summary>
public sealed class GlobalExceptionHandler : IExceptionHandler
{
    private readonly IHostEnvironment _env;

    public GlobalExceptionHandler(IHostEnvironment env)
    {
        _env = env;
    }

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var reqId = httpContext.Response.Headers["X-Request-Id"].FirstOrDefault()
                    ?? httpContext.TraceIdentifier;

        var (status, title, detail) = exception switch
        {
            KeyNotFoundException ex => (StatusCodes.Status404NotFound, "Recurso no encontrado", ex.Message),
            UnauthorizedAccessException ex => (StatusCodes.Status403Forbidden, "Acceso denegado", ex.Message),
            ArgumentException ex => (StatusCodes.Status400BadRequest, "Solicitud inválida", ex.Message),
            InvalidOperationException ex => (StatusCodes.Status409Conflict, "Conflicto de operación", ex.Message),
            PostgresException pg when pg.SqlState == "23505" => (StatusCodes.Status409Conflict, "Registro duplicado", "Ya existe un registro con los mismos datos únicos."),
            PostgresException pg when pg.SqlState == "23503" => (StatusCodes.Status400BadRequest, "Referencia inválida", "La operación hace referencia a un registro inexistente o en uso."),
            _ => (StatusCodes.Status500InternalServerError, "Error interno del servidor",
                  _env.IsDevelopment() ? exception.Message : "Ocurrió un error interno procesando la solicitud.")
        };

        if (status >= 500)
        {
            FileLogService.Escribir("ERROR", reqId,
                $"{httpContext.Request.Method} {httpContext.Request.Path} -> {exception.GetType().Name}: {exception.Message}");
        }

        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = detail,
            Instance = httpContext.Request.Path
        };
        problem.Extensions["requestId"] = reqId;
        problem.Extensions["mensaje"] = detail;

        httpContext.Response.StatusCode = status;
        httpContext.Response.ContentType = "application/problem+json";
        await httpContext.Response.WriteAsJsonAsync(problem, cancellationToken);
        return true;
    }
}
