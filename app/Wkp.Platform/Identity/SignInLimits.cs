using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Wkp.Platform.Api;

namespace Wkp.Platform.Identity;

/// <summary>
/// Limits what people who are not signed in make this service ask the provider. Modgud counts the proofs that a client redeems together
/// with its questions about sessions, 60 a minute. Without a limit here, a flood of wrong codes would keep it from saying that an account
/// is locked. It also sends 600 codes an hour for a client, and few browsers must not use them up for everybody.
/// </summary>
internal sealed class SignInLimits : IDisposable
{
    private readonly PartitionedRateLimiter<HttpContext> _steps = ForEachBrowser(10, TimeSpan.FromSeconds(10));

    private readonly PartitionedRateLimiter<HttpContext> _codes = ForEachBrowser(5, TimeSpan.FromMinutes(3));

    private readonly TokenBucketRateLimiter _proofs = new(Bucket(30, TimeSpan.FromSeconds(2)));

    /// <summary>One step of a sign-in in one browser.</summary>
    public void Step(HttpContext http) => Take(_steps.AttemptAcquire(http));

    /// <summary>A code that one browser asks for. All of them together have no limit here: it would only be used up in place of the one of the provider.</summary>
    public void Code(HttpContext http) => Take(_codes.AttemptAcquire(http));

    /// <summary>A proof that the provider has to look at, from all browsers together.</summary>
    public void Proof() => Take(_proofs.AttemptAcquire());

    public void Dispose()
    {
        _steps.Dispose();
        _codes.Dispose();
        _proofs.Dispose();
    }

    private static void Take(RateLimitLease lease)
    {
        using (lease)
        {
            if (!lease.IsAcquired)
            {
                throw ProblemException.RateLimited(lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? (int)Math.Ceiling(wait.TotalSeconds) : null);
            }
        }
    }

    private static PartitionedRateLimiter<HttpContext> ForEachBrowser(int atOnce, TimeSpan period) => PartitionedRateLimiter.Create<HttpContext, IPAddress>(
        http => RateLimitPartition.GetTokenBucketLimiter(Network(http.Connection.RemoteIpAddress), _ => Bucket(atOnce, period)));

    /// <summary>This many at once, and then one more after each period.</summary>
    private static TokenBucketRateLimiterOptions Bucket(int atOnce, TimeSpan period) =>
        new() { TokenLimit = atOnce, TokensPerPeriod = 1, ReplenishmentPeriod = period, QueueLimit = 0 };

    /// <summary>Whoever has an IPv6 address has all of its network.</summary>
    private static IPAddress Network(IPAddress? address)
    {
        if (address is null || address.AddressFamily != AddressFamily.InterNetworkV6 || address.IsIPv4MappedToIPv6)
        {
            return address?.MapToIPv4() ?? IPAddress.None;
        }

        var bytes = address.GetAddressBytes();
        bytes.AsSpan(8).Clear();
        return new(bytes);
    }
}
