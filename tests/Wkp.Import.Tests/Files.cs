using System.Net;

namespace Wkp.Import.Tests;

/// <summary>A server with these files.</summary>
internal sealed class Files(Dictionary<string, byte[]> files) : HttpMessageHandler
{
    private int _asked;

    public int Failures { get; set; }

    public int Asked { get => _asked; set => _asked = value; }

    /// <summary>Whether it can send a part of a file.</summary>
    public bool KnowsRanges { get; init; } = true;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(Interlocked.Increment(ref _asked) <= Failures
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : files.TryGetValue(request.RequestUri!.AbsolutePath, out var file)
                ? new(HttpStatusCode.OK) { Content = Content(file, KnowsRanges ? request.Headers.Range?.Ranges.Single() : null) }
                : new(HttpStatusCode.NotFound));

    private static ByteArrayContent Content(byte[] file, System.Net.Http.Headers.RangeItemHeaderValue? range) =>
        range is null ? new(file) : new(file, (int)range.From!, (int)(range.To! - range.From! + 1));
}
