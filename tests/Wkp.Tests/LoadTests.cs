using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Wkp.Platform.Api;
using Wkp.Platform.Hosting;
using ModelContextProtocol.Protocol;
using Npgsql;

namespace Wkp.Tests;

/// <summary>What the service does when it is asked too much, or when the database does not answer.</summary>
public sealed class LoadTests(DatabaseServer server)
{
    private const string Question = "/api/v1/reference";

    [Fact]
    public async Task Refuses_what_is_too_much_and_keeps_a_place_for_the_others()
    {
        await using var database = await NewDatabase();
        // One caller gets one of the two turns, and one of its requests may wait.
        await using var host = await Start(database.ConnectionString, new() { Parallel = 2, Waiting = 2, TimeoutSeconds = 60 });
        using var busy = host.WithToken(PlatformHost.Token(["read"], user: "busy"));
        using var other = host.WithToken(PlatformHost.Token(["read"], user: "other"));
        List<Task<HttpResponseMessage>> asked;
        Task<HttpResponseMessage> another;
        await using (await Block(database))
        {
            asked = [.. Enumerable.Range(0, 3).Select(_ => busy.GetAsync(Question))];
            var refused = await Task.WhenAny(asked).WaitAsync(TimeSpan.FromSeconds(20));
            asked.Remove(refused);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await refused).StatusCode);
            Assert.NotNull((await refused).Headers.RetryAfter);
            Assert.Contains("Too many requests", await (await refused).Content.ReadAsStringAsync());

            another = other.GetAsync(Question);
            Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/health/ready")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await busy.GetAsync("/api/v1/me")).StatusCode);
            Assert.DoesNotContain([.. asked, another], request => request.IsCompleted);
        }

        Assert.All(await Task.WhenAll([.. asked, another]), answer => Assert.Equal(HttpStatusCode.OK, answer.StatusCode));
    }

    [Fact]
    public async Task Each_of_several_questions_takes_a_turn()
    {
        await using var database = await NewDatabase();
        await using var host = await Start(database.ConnectionString, new() { Parallel = 1, Waiting = 0, TimeoutSeconds = 60 });
        using var client = host.User("read");
        var day = DateOnly.FromDateTime(host.Clock.GetUtcNow().UtcDateTime).AddDays(20);
        var questions = Enumerable.Repeat(new { lat = 48, lon = 16, from = day, until = day }, 3);
        Task<HttpResponseMessage> asked;
        await using (await Block(database))
        {
            asked = client.PostAsJsonAsync("/api/v1/weather/query", new { questions });
            await UntilWaiting(database, asked);

            // The one that waits has the only turn.
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync(Question)).StatusCode);
        }

        var results = (await (await asked).Content.ReadFromJsonAsync<WeatherQueryAnswer>(PlatformTests.Json))!.Results;
        Assert.Contains(results, r => r.Answer is not null);
        Assert.All(results.Where(r => r.Answer is null), r => Assert.Equal((503, "unavailable"), (r.Error!.Status, r.Error.Code)));
        Assert.Contains(results, r => r.Error is not null);
    }

    [Fact]
    public async Task A_question_ends_after_its_time()
    {
        await using var database = await NewDatabase();
        await using var host = await Start(database.ConnectionString, new() { TimeoutSeconds = 1 });
        using var client = host.User("read");
        await using (await Block(database))
        {
            var late = await client.GetAsync(Question).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, late.StatusCode);
            Assert.Contains("takes too long", await late.Content.ReadAsStringAsync());
        }

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Question)).StatusCode);
    }

    [Theory]
    [InlineData("2026-07-28")]
    [InlineData("2025-11-25")]
    public async Task The_limits_hold_for_agents(string version)
    {
        await using var database = await NewDatabase();
        await using var host = await Start(database.ConnectionString, new() { Parallel = 1, Waiting = 0, TimeoutSeconds = 5 });
        // Nothing may wait here, so each request has to come after the end of the one before.
        using var client = host.CreateDefaultClient(new Uri("https://localhost"), new WholeAnswers());
        client.DefaultRequestHeaders.Authorization = new("Bearer", PlatformHost.Token(["read"]));
        await using var agent = await host.Agent(client, version);
        await using (await Block(database))
        {
            var asked = agent.CallToolAsync("get_coverage").AsTask();
            // From here on it has the only turn.
            await UntilWaiting(database, asked);

            var refused = await Assert.ThrowsAsync<HttpRequestException>(() => agent.CallToolAsync("get_coverage").AsTask());
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);

            var late = await asked.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.True(late.IsError);
            Assert.Contains("takes too long", Assert.IsType<TextContentBlock>(Assert.Single(late.Content)).Text);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        }

        Assert.NotEqual(true, (await agent.CallToolAsync("get_coverage")).IsError);
    }

    [Fact]
    public async Task Says_soon_that_the_database_hangs_and_continues_afterwards()
    {
        await using var database = await NewDatabase();
        await using var line = new Line(database.ConnectionString);
        await using var host = await Start(line.ConnectionString, new() { TimeoutSeconds = 1 });
        using var client = host.User("read");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Question)).StatusCode);

        line.Freeze();
        var watch = Stopwatch.StartNew();
        var answers = await Task.WhenAll(Enumerable.Range(0, 20).SelectMany(_ => new[] { client.GetAsync("/health/ready"), client.GetAsync(Question) }))
            .WaitAsync(TimeSpan.FromSeconds(40));
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"The answers took {watch.Elapsed}.");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);

        line.Continue();
        Assert.Equal(HttpStatusCode.OK, (await host.WaitUntilReady()).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Question)).StatusCode);
    }

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(1, -1, 1)]
    [InlineData(1, 1, 0)]
    public async Task Does_not_start_with_limits_that_let_nobody_in(int parallel, int waiting, int seconds)
    {
        await using var host = new PlatformHost("Host=localhost") { Load = new() { Parallel = parallel, Waiting = waiting, TimeoutSeconds = seconds } };
        Assert.Contains("Load:Parallel", Assert.Throws<InvalidOperationException>(() => host.Server).Message);
    }

    private static async Task<PlatformHost> Start(string connection, LoadSettings load)
    {
        var host = new PlatformHost(connection) { Load = load };
        Assert.Equal(HttpStatusCode.OK, (await host.WaitUntilReady()).StatusCode);
        return host;
    }

    private async Task<NpgsqlDataSource> NewDatabase()
    {
        var name = DatabaseServer.NewName();
        await server.Create(name);
        // With the password, which the data source would otherwise keep to itself.
        return NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(server.Name(name)) { PersistSecurityInfo = true });
    }

    /// <summary>Lets every question about the sources wait until the result is disposed.</summary>
    private static async Task<NpgsqlConnection> Block(NpgsqlDataSource database)
    {
        var connection = await database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("begin; lock table weather.source in access exclusive mode", connection);
        await command.ExecuteNonQueryAsync();
        return connection;
    }

    /// <summary>Until the question waits in the database. The service also looks for new forecasts there, which does not count.</summary>
    private static async Task UntilWaiting(NpgsqlDataSource database, Task asked)
    {
        await using var waiting = database.CreateCommand("""
            select count(*) from pg_stat_activity
            where datname = current_database() and wait_event_type = 'Lock' and query not like '%intake.delivery%'
            """);
        while ((long)(await waiting.ExecuteScalarAsync())! == 0)
        {
            Assert.False(asked.IsCompleted);
            await Task.Delay(20);
        }
    }

    /// <summary>
    /// Hands out an answer once the service is done with the request. An agent reads its answer as it comes, and its next request would
    /// otherwise meet the turn that the one before is about to give back.
    /// </summary>
    private sealed class WholeAnswers : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var answer = await base.SendAsync(request, cancellationToken);
            await answer.Content.LoadIntoBufferAsync(cancellationToken);
            return answer;
        }
    }

    /// <summary>A line to the database that can stop to carry anything, without being closed.</summary>
    private sealed class Line : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _end = new();
        private readonly NpgsqlConnectionStringBuilder _target;
        private volatile TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Line(string connection)
        {
            _target = new(connection);
            _open.SetResult();
            _listener.Start();
            ConnectionString = new NpgsqlConnectionStringBuilder(connection) { Host = "127.0.0.1", Port = ((IPEndPoint)_listener.LocalEndpoint).Port }.ConnectionString;
            _ = Accept();
        }

        public string ConnectionString { get; }

        public void Freeze() => _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Continue() => _open.TrySetResult();

        public async ValueTask DisposeAsync()
        {
            Continue();
            await _end.CancelAsync();
            _listener.Dispose();
            _end.Dispose();
        }

        private async Task Accept()
        {
            while (true)
            {
                _ = Carry(await _listener.AcceptTcpClientAsync(_end.Token));
            }
        }

        private async Task Carry(TcpClient client)
        {
            using var _ = client;
            using var database = new TcpClient();
            await database.ConnectAsync(_target.Host!, _target.Port, _end.Token);
            await Task.WhenAny(Copy(client.GetStream(), database.GetStream()), Copy(database.GetStream(), client.GetStream()));
        }

        private async Task Copy(NetworkStream from, NetworkStream to)
        {
            var buffer = new byte[16_384];
            while (await from.ReadAsync(buffer, _end.Token) is > 0 and var count)
            {
                await _open.Task;
                await to.WriteAsync(buffer.AsMemory(0, count), _end.Token);
            }
        }
    }
}
