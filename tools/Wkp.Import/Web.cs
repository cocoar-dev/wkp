using System.Net;

namespace Wkp.Import;

/// <summary>Reads files of a source, and tries again when the line breaks.</summary>
internal sealed class Web : IDisposable
{
    private const int Attempts = 4;

    private readonly HttpClient _http;

    public Web(HttpMessageHandler? handler = null)
    {
        // A download may take long. What does not even answer is given up.
        _http = new(handler ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(30) }) { Timeout = Timeout.InfiniteTimeSpan };
        // Some servers refuse requests without any.
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("dotnet-httpclient");
    }

    /// <summary>The delay before the second attempt. Each further one waits longer.</summary>
    internal TimeSpan Delay { get; init; } = TimeSpan.FromSeconds(3);

    public void Dispose() => _http.Dispose();

    /// <param name="read">Starts anew with each attempt, so it must not keep anything of the one before.</param>
    public async Task<T> Read<T>(string url, Func<Stream, Task<T>> read)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var answer = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                answer.EnsureSuccessStatusCode();
                await using var content = await answer.Content.ReadAsStreamAsync();
                return await read(content);
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException && attempt < Attempts && !IsFinal(exception))
            {
                await Task.Delay(Delay * attempt);
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException)
            {
                throw new IOException($"{url} could not be read: {exception.Message}", exception);
            }
        }
    }

    public Task<byte[]> Bytes(string url) => Read(url, async stream =>
    {
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    });

    private static bool IsFinal(Exception exception) =>
        exception is HttpRequestException { StatusCode: >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError and not HttpStatusCode.TooManyRequests };
}
