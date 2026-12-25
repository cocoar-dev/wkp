using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Wkp.Platform.Api;
using Wkp.Platform.Hosting;
using Microsoft.Extensions.AI;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Wkp.Platform.Agents;

/// <summary>The weather store for agents, through the Model Context Protocol. It has the rules and the rights of the HTTP API.</summary>
internal static class AgentEndpoint
{
    public const string Path = "/mcp";
    public const string Title = "WKP weather store";

    private const string Instructions = $"""
        A store of weather data. It holds forecasts for the next days, what is typical for a month, which is never a forecast, and what was measured in the last ten years.
        get_weather answers for a place and some days: with a forecast for today and the nine days after it, and with what is typical beyond.
        get_climate has the twelve typical months of a place, and find_climate finds where the weather of a month is typically as wanted.
        get_history compares the same days of the last ten years, such as every February or every Christmas.
        Bring the coordinates of a place, and its elevation if you know it. {AgentTools.NotKnown}
        Read the notes of an answer before you use it. When you pass data on, name its sources with their attribution.
        """;

    public static void AddAgents(this IServiceCollection services)
    {
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        ApiJson.Configure(json);
        foreach (var tool in typeof(AgentTools).GetMethods().Where(m => m.IsDefined(typeof(McpServerToolAttribute), inherit: false)))
        {
            services.AddSingleton(provider => McpServerTool.Create(
                tool, provider.GetRequiredService<AgentTools>(), new() { SerializerOptions = json, SchemaCreateOptions = new() { TransformSchemaNode = RequireWhatIsKnown } }));
        }

        services.AddSingleton<AgentTools>()
            .AddHttpContextAccessor()
            .AddMcpServer(server =>
            {
                server.ServerInfo = new() { Name = "wkp", Title = Title, Version = typeof(AgentEndpoint).Assembly.GetName().Version!.ToString(3) };
                server.ServerInstructions = Instructions;
            })
            .WithHttpTransport(http => http.SessionMode = HttpServerSessionMode.Stateless)
            .WithRequestFilters(filters => filters.AddCallToolFilter(Call));
    }

    public static void MapAgents(this WebApplication app)
    {
        app.MapAgentSignIn();
        var agents = app.MapGroup(Path).RequireAuthorization(AgentSignIn.Policy).ExcludeFromDescription();
        agents.MapGroup("").LimitCalls().MapMcp();
        // Without a session there is nothing to listen to or to end, and clients expect this status.
        agents.MapMethods("", [HttpMethods.Get, HttpMethods.Delete], (HttpResponse response) =>
        {
            response.Headers.Allow = HttpMethods.Post;
            return Results.StatusCode(StatusCodes.Status405MethodNotAllowed);
        });
    }

    /// <summary>
    /// The schema would require every field, also those that an answer leaves out because nobody knows them. A client that checks
    /// the answer would then refuse it.
    /// </summary>
    private static JsonNode RequireWhatIsKnown(AIJsonSchemaCreateContext context, JsonNode schema)
    {
        if (context.TypeInfo.Kind == JsonTypeInfoKind.Object && schema is JsonObject type && type.Remove("required"))
        {
            type["required"] = new JsonArray([.. context.TypeInfo.Properties.Where(p => p.IsRequired).Select(p => (JsonNode)p.Name)]);
        }

        return schema;
    }

    /// <summary>Checks what a tool is called with, ends it in time, and says what went wrong in a way the model can use.</summary>
    private static McpRequestHandler<CallToolRequestParams, CallToolResult> Call(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (call, gone) =>
        {
            if (call.MatchedPrimitive is not McpServerTool tool)
            {
                return await next(call, gone);
            }

            var deadline = call.Services!.GetRequiredService<IHttpContextAccessor>().HttpContext!.Features.Get<Deadline>()!;
            try
            {
                AgentArguments.Check(tool.ProtocolTool, call.Params?.Arguments);
                return await next(call, deadline.Token);
            }
            catch (Exception exception) when (!gone.IsCancellationRequested)
            {
                var problem = deadline.Ended(exception)
                    ? Deadline.Problem()
                    : ApiErrors.Translate(exception, call.Services!.GetRequiredService<ILogger<AgentTools>>());
                return new() { IsError = true, Content = [new TextContentBlock { Text = problem.Message }] };
            }
        };
}
