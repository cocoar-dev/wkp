using System.Globalization;
using System.Security.Claims;
using Wkp.Platform.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Net.Http.Headers;
using Npgsql;

namespace Wkp.Platform.Identity;

/// <summary>
/// The sessions of the user interface. The ones in use are in memory, and all of them in the <see cref="SessionStore"/>. While somebody
/// works, the provider is asked every minute what that person may do. It ends the session of an account that is locked.
/// </summary>
internal sealed class Sessions(SessionStore store, ProviderClient provider, TimeProvider clock, ILogger<Sessions> log) : ITicketStore, IDisposable
{
    /// <summary>The moment of the sign-in. Every ticket of a session has it, and none that comes from a sign-in.</summary>
    private const string SignedIn = "signed_in";

    /// <summary>When the provider last said what the person may do.</summary>
    private const string Answered = "answered";

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>How long a request waits for the provider. After that the last permissions hold until it answers.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    /// <summary>How long the provider may take. Its answer holds the only refresh token that still counts, so it is worth the wait.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    /// <summary>How long the last permissions hold without an answer. After that nobody knows whether the account is locked.</summary>
    private static readonly TimeSpan Trust = TimeSpan.FromHours(8);

    /// <summary>How long a session stays in memory that nobody uses.</summary>
    private static readonly TimeSpan Unused = TimeSpan.FromHours(1);

    private readonly MemoryCache _used = new(new MemoryCacheOptions());

    public async Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        var key = SessionCookie.NewKey();
        await Open(key, ticket);
        return key;
    }

    /// <summary>Prolongs a session. A sign-in opens a new one, see <see cref="Leave"/>.</summary>
    public async Task RenewAsync(string key, AuthenticationTicket ticket)
    {
        if (!ticket.Properties.Items.ContainsKey(SignedIn))
        {
            throw new InvalidOperationException("A sign-in needs a session of its own.");
        }

        if (await Find(key) is { } session)
        {
            await Change(key, session, now => Ticket(now.Principal, now.Properties, ticket.Properties.IssuedUtc, ticket.Properties.ExpiresUtc));
        }
    }

    /// <returns>Null when the session ended.</returns>
    public async Task<AuthenticationTicket?> RetrieveAsync(string key)
    {
        if (await Find(key) is not { } session)
        {
            return null;
        }

        Task check;
        lock (session)
        {
            // Requests at the same time wait for one answer: a refresh token counts only once.
            var now = clock.GetUtcNow();
            if (session.Ticket?.Properties.GetTokenValue(ProviderClient.RefreshToken) is not null && now - session.CheckedAt >= Interval)
            {
                (session.CheckedAt, session.Check) = (now, Wait(Check(key, session)));
            }

            check = session.Check;
        }

        await check;
        return session.Ticket is { } ticket && ticket.Properties.GetTokenValue(ProviderClient.RefreshToken) is not null && clock.GetUtcNow() - session.AnsweredAt > Trust
            ? throw IdentitySetup.ProviderUnavailable()
            : session.Ticket;
    }

    /// <summary>The page itself opens without the database and the provider. Everything else says that one is away, because that is no sign-out.</summary>
    public async Task<AuthenticationTicket?> RetrieveAsync(string key, HttpContext http, CancellationToken cancellationToken)
    {
        try
        {
            return await RetrieveAsync(key);
        }
        catch (Exception exception) when (exception is NpgsqlException or ProblemException
            && HttpMethods.IsGet(http.Request.Method) && http.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            return null;
        }
    }

    public async Task RemoveAsync(string key)
    {
        var session = await Find(key);
        await store.Delete(key);
        _used.Remove(key);
        if (session is { Ticket: { } ticket })
        {
            session.Ticket = null;
            await Wait(provider.Revoke(ticket.Properties.GetTokenValue(ProviderClient.RefreshToken)));
        }
    }

    /// <summary>
    /// Ends the session that a browser has, before somebody signs in there. The next one gets a key of its own: whoever copied the one
    /// before does not get into it, and a late answer of the provider about it changes nothing.
    /// </summary>
    public async Task Leave(HttpContext http)
    {
        if (http.Request.Cookies[IdentitySetup.SessionName] is { } key && SessionCookie.IsKey(key))
        {
            await RemoveAsync(key);
        }

        // The cookie authentication would go on with the key that it finds there.
        http.Request.Headers.Remove(HeaderNames.Cookie);
    }

    /// <summary>Whether somebody signed in just now, and not only has a session. A session can last for weeks.</summary>
    public bool IsRecent(AuthenticationProperties? session, TimeSpan limit) => session is not null && clock.GetUtcNow() - Moment(session, SignedIn) <= limit;

    public void Dispose() => _used.Dispose();

    private async Task Open(string key, AuthenticationTicket ticket)
    {
        var now = clock.GetUtcNow();
        var opened = Ticket(ticket.Principal, ticket.Properties, ticket.Properties.IssuedUtc, ticket.Properties.ExpiresUtc);
        opened.Properties.Items[SignedIn] = opened.Properties.Items[Answered] = now.ToString("O", CultureInfo.InvariantCulture);
        await store.Open(key, opened);
        lock (_used)
        {
            Keep(key, Task.FromResult<Session?>(new(opened, now, now)));
        }
    }

    private async Task<Session?> Find(string key)
    {
        Task<Session?> found;
        lock (_used)
        {
            // Requests at the same time have to share one session, see the refresh token above.
            if (_used.TryGetValue(key, out Task<Session?>? known) && known is { IsFaulted: false })
            {
                found = known;
            }
            else
            {
                Keep(key, found = Read(key));
            }
        }

        Session? session = null;
        try
        {
            return session = await found;
        }
        finally
        {
            if (session is null)
            {
                lock (_used)
                {
                    // Another request may have found it since.
                    if (_used.TryGetValue(key, out Task<Session?>? now) && now == found)
                    {
                        _used.Remove(key);
                    }
                }
            }
        }
    }

    private void Keep(string key, Task<Session?> session) => _used.Set(key, session, new MemoryCacheEntryOptions { SlidingExpiration = Unused });

    // Nobody asked the provider for a while, so the first request does.
    private async Task<Session?> Read(string key) => await store.Read(key) is { } ticket ? new(ticket, DateTimeOffset.MinValue, Moment(ticket.Properties, Answered)) : null;

    private static DateTimeOffset Moment(AuthenticationProperties properties, string item) =>
        DateTimeOffset.ParseExact(properties.Items[item]!, "O", CultureInfo.InvariantCulture);

    /// <summary>Changes a session here and in the database, one change after the other: only the last refresh token counts.</summary>
    private async Task Change(string key, Session session, Func<AuthenticationTicket, AuthenticationTicket> change)
    {
        await session.Turn.WaitAsync();
        try
        {
            if (session.Ticket is not { } ticket)
            {
                return;
            }

            session.Ticket = change(ticket);
            session.Ticket.Properties.Items[Answered] = session.AnsweredAt.ToString("O", CultureInfo.InvariantCulture);
            if (!await store.Write(key, session.Ticket))
            {
                (ticket, session.Ticket) = (session.Ticket, null);
                await provider.Revoke(ticket.Properties.GetTokenValue(ProviderClient.RefreshToken));
            }
        }
        catch (Exception exception) when (exception is NpgsqlException or ProblemException)
        {
            log.LogWarning("A session is not written ({Kind}). It goes on, but would not outlast a restart of the service.", exception.GetType().Name);
        }
        finally
        {
            session.Turn.Release();
        }
    }

    private async Task Wait(Task work)
    {
        try
        {
            await work.WaitAsync(Patience);
        }
        catch (TimeoutException)
        {
            log.LogWarning("The provider takes long to answer. A session goes on with its last permissions until then.");
        }
    }

    private async Task Check(string key, Session session)
    {
        using var end = new CancellationTokenSource(Limit);
        try
        {
            if (session.Ticket is not { } before)
            {
                return;
            }

            var answer = await provider.Refresh(before.Properties.GetTokenValue(ProviderClient.RefreshToken)!, end.Token);
            if (answer.Error == "invalid_grant")
            {
                await End(key, session);
                return;
            }

            answer.EnsureSuccess();
            // Kept before anything else can fail, because the one before may not count any more.
            await Change(key, session, now => Ticket(now.Principal, WithTokens(now.Properties, answer), now.Properties.IssuedUtc, now.Properties.ExpiresUtc));
            var user = await provider.Person(answer.Text(ProviderClient.AccessToken) ?? "", end.Token);
            if (user.Identifier() != before.Principal.Identifier())
            {
                await End(key, session);
                return;
            }

            session.AnsweredAt = clock.GetUtcNow();
            if (!Says(user).SetEquals(Says(before.Principal)))
            {
                await Change(key, session, now => Ticket(user, now.Properties, now.Properties.IssuedUtc, now.Properties.ExpiresUtc));
            }
        }
        catch (Exception exception) when (ProviderClient.IsMissing(exception))
        {
            log.LogWarning("The provider did not say again what somebody may do ({Kind}). The last permissions hold.", exception.GetType().Name);
        }
    }

    private async Task End(string key, Session session)
    {
        session.Ticket = null;
        try
        {
            await store.Delete(key);
            _used.Remove(key);
        }
        catch (Exception exception) when (exception is NpgsqlException or ProblemException)
        {
            // It is over here, and after a restart the provider refuses it again.
            log.LogWarning("An ended session is not deleted yet ({Kind}).", exception.GetType().Name);
        }
    }

    /// <summary>A session holds two tokens and its moments. The sign-in leaves more behind.</summary>
    private static AuthenticationTicket Ticket(ClaimsPrincipal user, AuthenticationProperties from, DateTimeOffset? issued, DateTimeOffset? expires)
    {
        var properties = new AuthenticationProperties { IssuedUtc = issued, ExpiresUtc = expires, IsPersistent = from.IsPersistent, AllowRefresh = from.AllowRefresh };
        properties.StoreTokens(from.GetTokens().Where(t => t.Name is ProviderClient.AccessToken or ProviderClient.RefreshToken && t.Value.Length > 0));
        foreach (var moment in new[] { SignedIn, Answered })
        {
            if (from.Items.TryGetValue(moment, out var known))
            {
                properties.Items[moment] = known;
            }
        }

        return new(user, properties, IdentitySetup.Cookie);
    }

    private static AuthenticationProperties WithTokens(AuthenticationProperties now, ProviderAnswer answer)
    {
        var result = now.Clone();
        result.StoreTokens(
        [
            new() { Name = ProviderClient.AccessToken, Value = answer.Text(ProviderClient.AccessToken) ?? "" },
            new() { Name = ProviderClient.RefreshToken, Value = answer.Text(ProviderClient.RefreshToken) ?? now.GetTokenValue(ProviderClient.RefreshToken)! },
        ]);
        return result;
    }

    private static HashSet<(string, string)> Says(ClaimsPrincipal user) => [.. user.Claims.Select(claim => (claim.Type, claim.Value))];

    private sealed class Session(AuthenticationTicket ticket, DateTimeOffset checkedAt, DateTimeOffset answeredAt)
    {
        /// <summary>Null when the session ended. Requests that already found it still see that.</summary>
        public AuthenticationTicket? Ticket { get; set; } = ticket;

        /// <summary>When somebody last asked the provider.</summary>
        public DateTimeOffset CheckedAt { get; set; } = checkedAt;

        /// <summary>When the provider last answered. Written with the next change, which is a minute later at most.</summary>
        public DateTimeOffset AnsweredAt { get; set; } = answeredAt;

        public Task Check { get; set; } = Task.CompletedTask;

        public SemaphoreSlim Turn { get; } = new(1);
    }
}
