using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Diagnostics;
using Npgsql;

namespace Wkp.Platform.Api;

/// <summary>Turns every failure into a problem with a <c>code</c>.</summary>
internal sealed partial class ApiErrors(IProblemDetailsService problems, ILogger<ApiErrors> log) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken cancellationToken)
    {
        if (http.RequestAborted.IsCancellationRequested)
        {
            http.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            return true;
        }

        var problem = Translate(exception, log);
        http.Response.StatusCode = problem.Status;
        if ((problem.RetryAfter ?? (problem.Status == StatusCodes.Status503ServiceUnavailable ? 2 : null)) is { } seconds)
        {
            http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        }

        return await problems.TryWriteAsync(new()
        {
            HttpContext = http,
            ProblemDetails = { Status = problem.Status, Detail = problem.Message, Extensions = { ["code"] = problem.Code } },
        });
    }

    /// <summary>What the caller gets to know of a failure. The rest goes to the log.</summary>
    internal static ProblemException Translate(Exception exception, ILogger log)
    {
        switch (exception)
        {
            case ProblemException problem:
                return problem;
            case BadHttpRequestException { StatusCode: StatusCodes.Status400BadRequest } bad:
                return ProblemException.Invalid(bad.InnerException is JsonException json ? json.Message : WithoutValue(bad.Message));
            case BadHttpRequestException bad:
                return new(bad.StatusCode, "invalid", bad.Message);
            // The message of a connection error names host and user, so only its kind is logged.
            case NpgsqlException database when IsUnavailable(database):
                log.LogWarning("The database is not available ({Kind}).", database.SqlState ?? database.InnerException?.GetType().Name);
                return ProblemException.Unavailable("The database is not available.");
            default:
                log.LogError(exception, "A request failed.");
                return new(StatusCodes.Status500InternalServerError, "failed", "The request failed. The log of the service says why.");
        }
    }

    /// <summary>
    /// The message for a parameter ends with the value it has, which can be a position or a period:
    /// <c>Failed to bind parameter "double lat" from "48,2".</c>
    /// </summary>
    private static string WithoutValue(string message) => Value().Replace(message, ".");

    [GeneratedRegex("""(?<=^Failed to bind parameter "[^"]*") from ".*$""", RegexOptions.Singleline)]
    private static partial Regex Value();

    /// <summary>Whether the connection failed and not the statement.</summary>
    internal static bool IsUnavailable(NpgsqlException exception) =>
        exception is not PostgresException { SqlState: var state } || state[..2] is "08" or "28" or "3D" or "53" or "57";
}
