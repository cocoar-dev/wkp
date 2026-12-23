using System.ComponentModel;
using ModelContextProtocol.Server;
using Wkp.Platform.Store;

namespace Wkp.Platform.Agents;

/// <param name="Modification">How the values differ from what the source publishes.</param>
/// <param name="IssuedAt">When the source computed its forecast.</param>
/// <param name="Overdue">Whether a newer delivery should have come.</param>
public sealed record KnownSource(
    string Name, SourceKind Kind, string License, string LicenseUrl, string? Attribution, string? Modification, string? Release, DateTimeOffset? IssuedAt, DateTimeOffset? RetrievedAt,
    bool Overdue);

public sealed record Coverage(IReadOnlyList<KnownSource> Sources, IReadOnlyList<string> Notes);

/// <summary>The tools for agents. They ask the same as the HTTP API and only word the answer for a model.</summary>
internal sealed class AgentTools(Sources sources)
{
    public const string NoData = "The store has no weather data yet. It cannot say anything about the weather anywhere.";

    [McpServerTool(Name = "get_coverage", Title = "Get the coverage", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Lists the sources of the weather data with their licenses, whether they forecast days or tell what is typical for a month, and how old their data are.")]
    public async Task<Coverage> Coverage(CancellationToken cancellationToken = default)
    {
        var states = await sources.Read(cancellationToken);
        return new(
            [.. states.Select(s => new KnownSource(
                s.Source.Name, s.Source.Kind, s.Source.License, s.Source.LicenseUrl, s.Source.Attribution, s.Source.Modification,
                s.Delivery?.Release, s.Delivery?.IssuedAt, s.Delivery?.RetrievedAt, s.Overdue))],
            states.Any(s => s.Delivery is not null) ? [] : [NoData]);
    }
}
