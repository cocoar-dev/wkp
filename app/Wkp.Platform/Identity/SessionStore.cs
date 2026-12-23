using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Wkp.Platform.Api;
using Wkp.Platform.Hosting;
using Wkp.Platform.Store;
using Microsoft.AspNetCore.Authentication;
using Npgsql;

namespace Wkp.Platform.Identity;

/// <summary>
/// Keeps sessions in the database. What identifies a session there and what seals its content both come from the key in the cookie, so
/// neither the database nor its backup opens a session, and the service has no key of its own to guard.
/// </summary>
internal sealed class SessionStore(NpgsqlDataSource database, DatabaseState state, TimeProvider clock)
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <summary>Writes a session, and forgets the ones that nobody continued.</summary>
    public async Task Open(string key, AuthenticationTicket ticket)
    {
        await using var connection = await Connect();
        await connection.Execute("delete from access.session where expires_at < $1", default, clock.GetUtcNow());
        await connection.Execute("""
            insert into access.session (id, content, expires_at) values ($1, $2, $3)
            on conflict (id) do update set content = excluded.content, expires_at = excluded.expires_at
            """, default, Derive(key, "id"), Seal(key, ticket), ticket.Properties.ExpiresUtc!.Value);
    }

    /// <returns>Null when there is none.</returns>
    public async Task<AuthenticationTicket?> Read(string key)
    {
        await using var connection = await Connect();
        var found = await connection.Query(
            "select content from access.session where id = $1 and expires_at >= $2", r => r.GetFieldValue<byte[]>(0), default, Derive(key, "id"), clock.GetUtcNow());
        return found is [var content] ? Unseal(key, content) : null;
    }

    /// <returns>False when the session ended in the meantime.</returns>
    public async Task<bool> Write(string key, AuthenticationTicket ticket)
    {
        await using var connection = await Connect();
        return await connection.Execute("update access.session set content = $2, expires_at = $3 where id = $1", default,
            Derive(key, "id"), Seal(key, ticket), ticket.Properties.ExpiresUtc!.Value) > 0;
    }

    public async Task Delete(string key)
    {
        await using var connection = await Connect();
        await connection.Execute("delete from access.session where id = $1", default, Derive(key, "id"));
    }

    private async Task<NpgsqlConnection> Connect() =>
        state.IsReady ? await database.OpenConnectionAsync() : throw ProblemException.Unavailable("The database is not ready yet.");

    private static byte[] Seal(string key, AuthenticationTicket ticket)
    {
        var content = TicketSerializer.Default.Serialize(ticket);
        var result = new byte[NonceSize + TagSize + content.Length];
        var nonce = result.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(Derive(key, "content"), TagSize);
        aes.Encrypt(nonce, content, result.AsSpan(NonceSize + TagSize), result.AsSpan(NonceSize, TagSize));
        return result;
    }

    private static AuthenticationTicket? Unseal(string key, byte[] sealedContent)
    {
        var content = new byte[sealedContent.Length - NonceSize - TagSize];
        using var aes = new AesGcm(Derive(key, "content"), TagSize);
        aes.Decrypt(sealedContent.AsSpan(0, NonceSize), sealedContent.AsSpan(NonceSize + TagSize), sealedContent.AsSpan(NonceSize, TagSize), content);
        return TicketSerializer.Default.Deserialize(content);
    }

    private static byte[] Derive(string key, string purpose) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, Base64Url.DecodeFromChars(key), 32, info: Encoding.UTF8.GetBytes($"wkp session {purpose}"));
}

/// <summary>The cookie of a session: nothing but its random key. It needs no protection, because nobody can guess one or change it into another.</summary>
internal sealed class SessionCookie : ISecureDataFormat<AuthenticationTicket>
{
    private const int KeySize = 32;

    /// <summary>The claim in which the cookie authentication of ASP.NET Core hands over the key.</summary>
    private const string KeyClaim = "Microsoft.AspNetCore.Authentication.Cookies-SessionId";

    public static string NewKey() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(KeySize));

    /// <summary>Whether a text is a key, in the one way to write it. In another one it would open the same session a second time.</summary>
    public static bool IsKey(string? text) =>
        Base64Url.IsValid(text, out var size) && size == KeySize && Base64Url.EncodeToString(Base64Url.DecodeFromChars(text)) == text;

    public string Protect(AuthenticationTicket data) => Protect(data, null);

    public string Protect(AuthenticationTicket data, string? purpose) =>
        data.Principal.FindFirstValue(KeyClaim) ?? throw new InvalidOperationException("The cookie of a session needs its key.");

    public AuthenticationTicket? Unprotect(string? protectedText) => Unprotect(protectedText, null);

    public AuthenticationTicket? Unprotect(string? protectedText, string? purpose) =>
        IsKey(protectedText) ? new(new(new ClaimsIdentity([new Claim(KeyClaim, protectedText!)])), IdentitySetup.Cookie) : null;
}
