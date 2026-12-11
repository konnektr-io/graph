using AgeDigitalTwins.Exceptions;
using DTDLParser;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace AgeDigitalTwins.ApiService;

/// <summary>
/// Global exception → HTTP mapping for the REST API. Response shape is always
/// RFC 7807 ProblemDetails (<c>type</c> = exception type name, <c>detail</c> =
/// exception message).
/// <list type="bullet">
/// <item><see cref="AgeDigitalTwinsException"/> → its <see cref="AgeDigitalTwinsException.StatusCode"/>
/// (400 validation/query/DTDL, 404 not-found family, 409 model conflicts,
/// <b>412 <see cref="PreconditionFailedException"/></b>, 503 pgvector unavailable).</item>
/// <item>Npgsql "No suitable host was found" → 503 (PostgreSQL unreachable/failover).</item>
/// <item><see cref="ArgumentException"/>, DTDL <c>ResolutionException</c>, <see cref="PostgresException"/> → 400.</item>
/// <item>Anything else → 500.</item>
/// </list>
/// Endpoint-local handlers may still return their own ProblemDetails (for example
/// import-job resume maps <see cref="PreconditionFailedException"/> to 412 and other
/// resume failures to 400/500) — those take precedence because they are caught first.
/// Full table: docs "Errors &amp; Failure Modes".
/// </summary>
public class ExceptionHandler : Microsoft.AspNetCore.Diagnostics.IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken
    )
    {
        if (exception is AgeDigitalTwinsException ageException)
        {
            httpContext.Response.StatusCode = (int)ageException.StatusCode;
        }
        else if (
            exception is NpgsqlException npgsqlEx
            && npgsqlEx.Message.Contains("No suitable host was found")
        )
        {
            httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        }
        else if (exception is ArgumentException or ResolutionException or PostgresException)
        {
            httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
        }
        else
        {
            httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        }
        await httpContext.Response.WriteAsJsonAsync(
            new ProblemDetails
            {
                Title = "An error occurred",
                Detail = $"{exception.Message}",
                Type = exception.GetType().Name,
                Status = httpContext.Response.StatusCode,
            },
            cancellationToken: cancellationToken
        );

        return true;
    }
}
