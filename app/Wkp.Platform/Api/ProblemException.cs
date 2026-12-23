namespace Wkp.Platform.Api;

/// <summary>A request that cannot be fulfilled, with the status and the <c>code</c> the client gets.</summary>
public sealed class ProblemException(int status, string code, string detail) : Exception(detail)
{
    public int Status { get; } = status;
    public string Code { get; } = code;

    /// <summary>In seconds, when it is known how long to wait.</summary>
    public int? RetryAfter { get; init; }

    public static ProblemException Invalid(string detail) => new(StatusCodes.Status400BadRequest, "invalid", detail);

    public static ProblemException NotFound(string detail) => new(StatusCodes.Status404NotFound, "not_found", detail);

    public static ProblemException Conflict(string detail) => new(StatusCodes.Status409Conflict, "conflict", detail);

    /// <param name="retryAfter">In seconds, when somebody knows.</param>
    public static ProblemException RateLimited(int? retryAfter) =>
        new(StatusCodes.Status429TooManyRequests, "rate_limited", "Too many attempts. Try again later.") { RetryAfter = retryAfter ?? 60 };

    public static ProblemException Unavailable(string detail) => new(StatusCodes.Status503ServiceUnavailable, "unavailable", detail);
}
