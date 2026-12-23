using System.Net;
using System.Net.Http.Json;
using Wkp.Platform.Api;
using Wkp.Platform.Climate;
using Wkp.Platform.Importing;
using Wkp.Platform.Store;

namespace Wkp.Tests;

/// <summary>The way of a delivery from the intake to the published weather.</summary>
public sealed class DeliveryTests(DatabaseServer server) : IAsyncLifetime
{
    private const string Source = "dwd-climat";
    private readonly Platform _platform = new(server);
    private HttpClient _publisher = null!;

    public async ValueTask InitializeAsync()
    {
        await _platform.InitializeAsync();
        _publisher = _platform.Host.User("publish");
    }

    public ValueTask DisposeAsync() => _platform.DisposeAsync();

    [Fact]
    public async Task A_person_seals_and_publishes_what_a_tool_delivered()
    {
        var intake = await _platform.Fill(Source, new Row("temperature_max", 20), new Row("temperature_min", 10));
        var waiting = Assert.Single((await _publisher.GetFromJsonAsync<IntakeInfo[]>("/api/v1/intake", PlatformTests.Json))!);
        Assert.Equal((intake, Source, true, 1, 2), (waiting.Id, waiting.Source, waiting.Complete, waiting.Points, waiting.Values));

        var sealed_ = await Send<SealedDelivery>($"intake/{intake}/seal", null, HttpStatusCode.Created);
        Assert.Equal((DeliveryStatus.Checked, 1, 2, null), (sealed_.Status, sealed_.Points, sealed_.Values, sealed_.PublishedRevision));
        Assert.Empty(sealed_.Findings);
        Assert.Equal(0, await _platform.Scalar<long>("select count(*) from intake.point"));
        Assert.Null(await Temperature());

        var published = await Send<SealedDelivery>($"deliveries/{sealed_.Id}/publish", new { });
        Assert.Equal((DeliveryStatus.Published, "Test Editor"), (published.Status, published.DecidedBy?.Split(" (")[0]));
        Assert.Equal(20, await Temperature());
        Assert.Equal("import", await _platform.Scalar<string>($"select action from weather.revision where id = {published.PublishedRevision}"));

        await Refused($"deliveries/{sealed_.Id}/publish", HttpStatusCode.Conflict);
        await Refused($"deliveries/{sealed_.Id}/reject", HttpStatusCode.Conflict);
        await Refused($"intake/{intake}/seal", HttpStatusCode.NotFound);
        await Refused("deliveries/999/publish", HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Keeps_out_what_cannot_be_true()
    {
        var intake = await _platform.Fill(Source,
            new Row("temperature_max", 20, "good"),
            new Row("temperature_max", 99, "hot"),
            new Row("rain_day_share", float.NaN, "nan"),
            new Row("sunshine_hours", 5, "nowhere", Lat: 91),
            new Row("humidity", 5, "strange"),
            new Row("rain_amount", 5, "future") { Until = DateTime.UtcNow.Year },
            new Row("rain_amount", 5, "short") { Months = [1, 2, 3] },
            new Row("temperature_max", 5, "swapped"), new Row("temperature_min", 6, "swapped"));
        var delivery = await Send<SealedDelivery>($"intake/{intake}/seal", null, HttpStatusCode.Created);
        Assert.Equal((7, 1, DeliveryStatus.Checked), (delivery.Points, delivery.Values, delivery.Status));
        Assert.Equal([("invalid_point", 1), ("invalid_value", 8)], delivery.Findings.Select(f => (f.Code, f.Count)));
    }

    [Fact]
    public async Task Refuses_what_is_not_complete_or_not_known()
    {
        var open = await _platform.Scalar<long>("insert into intake.delivery (source_key, release, tool, retrieved_at) values ('dwd-climat', 'r', 't', now()) returning id");
        await Refused($"intake/{open}/seal", HttpStatusCode.Conflict);
        await Refused($"intake/{await _platform.Fill("unknown", new Row("rain_amount", 1))}/seal", HttpStatusCode.Conflict);
        var changed = await _platform.Fill(Source, new Row("rain_amount", 1));
        await _platform.Execute($"delete from intake.typical where delivery_id = {changed}");
        await Refused($"intake/{changed}/seal", HttpStatusCode.Conflict);
        Assert.Equal(0, await _platform.Scalar<long>("select count(*) from weather.delivery"));
    }

    [Fact]
    public async Task A_remarkable_change_needs_a_person_who_wants_it()
    {
        await _platform.Publish(Source, new Row("temperature_max", 20, "a"), new Row("temperature_max", 20, "b"));
        var delivery = await Send<SealedDelivery>($"intake/{await _platform.Fill(Source, new Row("temperature_max", 25, "a"))}/seal", null, HttpStatusCode.Created);
        Assert.Equal(DeliveryStatus.Blocked, delivery.Status);
        Assert.Equal(["fewer_values", "changed_values"], delivery.Findings.Select(f => f.Code));
        await Refused($"deliveries/{delivery.Id}/publish", HttpStatusCode.Conflict);
        Assert.Equal(20, await Temperature());

        var changes = (await _publisher.GetFromJsonAsync<DeliveryChanges>($"/api/v1/deliveries/{delivery.Id}/changes", PlatformTests.Json))!;
        Assert.Equal([new ComparedQuantity("temperatureMax", 2, 1, 1, 1, true)], changes.Quantities);
        var changed = Assert.Single(changes.Stations);
        Assert.Equal(("temperatureMax", "Station a", 20, 25), (changes.Field, changed.Name, changed.Before[11], changed.After[0]));

        // Whoever publishes it nevertheless has to say why, and that stays.
        Assert.Equal(HttpStatusCode.BadRequest, (await _publisher.PostAsJsonAsync($"/api/v1/deliveries/{delivery.Id}/publish", new { force = true })).StatusCode);
        var published = await Send<SealedDelivery>($"deliveries/{delivery.Id}/publish", new { force = true, note = "It was a hot decade" });
        Assert.Equal("It was a hot decade", published.DecisionNote);
        Assert.Equal(25, await Temperature());
        Assert.Equal(HttpStatusCode.Conflict, (await _publisher.GetAsync($"/api/v1/deliveries/{delivery.Id}/changes")).StatusCode);

        // Everybody sees what was decided, but not by whom.
        var decision = (await _platform.Editor.GetFromJsonAsync<SourcesAnswer>("/api/v1/sources", PlatformTests.Json))!.Decisions[0];
        Assert.Equal((true, false, "Test Editor", "It was a hot decade"), (decision.Published, decision.ByService, decision.By, decision.Note));
        var forReaders = (await _platform.Reader.GetFromJsonAsync<SourcesAnswer>("/api/v1/sources", PlatformTests.Json))!;
        Assert.Equal((null, null), (forReaders.Decisions[0].By, forReaders.Decisions[0].Note));
        var source = forReaders.Sources.Single(s => s.Source.Key == Source);
        Assert.Equal((1, false, null), (source.Published!.Points, source.Overdue, source.Published.NextExpectedAt));

        // Station b has nothing any more.
        Assert.Equal(1, await _platform.Scalar<long>("select count(*) from weather.typical"));
    }

    [Fact]
    public async Task Stations_that_did_not_change_are_there_to_compare()
    {
        await _platform.Publish(Source, new Row("temperature_max", 20, "a"), new Row("temperature_max", 20, "b", 49), new Row("rain_amount", 20, "b", 49));
        var id = (await Send<SealedDelivery>(
            $"intake/{await _platform.Fill(Source, new Row("temperature_max", 21, "a"), new Row("temperature_max", 30, "b", 49), new Row("rain_amount", 20, "b", 49))}/seal", null,
            HttpStatusCode.Created)).Id;
        var changes = (await _publisher.GetFromJsonAsync<DeliveryChanges>($"/api/v1/deliveries/{id}/changes", PlatformTests.Json))!;
        Assert.Equal(("Station b", 48d), (Assert.Single(changes.Stations).Name, Assert.Single(changes.Unchanged)[0]));
        Assert.Empty((await _publisher.GetFromJsonAsync<DeliveryChanges>($"/api/v1/deliveries/{id}/changes?field=rainAmount", PlatformTests.Json))!.Stations);
        Assert.Equal(HttpStatusCode.BadRequest, (await _publisher.GetAsync($"/api/v1/deliveries/{id}/changes?field=fog")).StatusCode);
    }

    [Fact]
    public async Task Another_source_stays_as_it_is()
    {
        await _platform.Publish("ghcn-daily", new Row("temperature_max", 18));
        await _platform.Publish(Source, new Row("rain_amount", 30));
        await _platform.Publish(Source, new Row("rain_amount", 31));
        Assert.Equal(18, await Temperature());
    }

    [Fact]
    public async Task A_delivery_that_was_checked_against_an_older_state_is_refused()
    {
        var first = await Seal(20);
        var second = await Seal(21);
        await Send<SealedDelivery>($"deliveries/{second}/publish", new { });
        await Refused($"deliveries/{first}/publish", HttpStatusCode.Conflict);
        Assert.Equal(21, await Temperature());
    }

    [Fact]
    public async Task A_rejected_delivery_keeps_its_reason_but_not_its_values()
    {
        var id = await Seal(20);
        var rejected = await Send<SealedDelivery>($"deliveries/{id}/reject", new { note = " Wrong year " });
        Assert.Equal((DeliveryStatus.Rejected, "Wrong year"), (rejected.Status, rejected.DecisionNote));
        Assert.Equal(0, await _platform.Scalar<long>("select count(*) from weather.delivered_typical"));
        await Refused($"deliveries/{id}/publish", HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Publishes_everything_or_nothing()
    {
        await _platform.Publish(Source, new Row("temperature_max", 20));
        var id = await Seal(21);
        // Fails after the published values are deleted.
        await _platform.Execute("alter table weather.typical add constraint broken check (months[1] < 21) not valid");
        Assert.Equal(HttpStatusCode.InternalServerError, (await _publisher.PostAsJsonAsync($"/api/v1/deliveries/{id}/publish", new { })).StatusCode);
        Assert.Equal(20, await Temperature());
        Assert.Equal(1, await _platform.Scalar<long>("select count(*) from weather.revision"));
    }

    [Fact]
    public async Task Keeps_the_rows_of_the_last_two_deliveries()
    {
        foreach (var value in new[] { 20, 20.5f, 21 })
        {
            await _platform.Publish(Source, new Row("temperature_max", value));
        }

        Assert.Equal(2, await _platform.Scalar<long>("select count(distinct delivery_id) from weather.delivered_typical"));
        Assert.Equal(3, await _platform.Scalar<long>("select count(*) from weather.delivery"));
    }

    private async Task<long> Seal(float value) =>
        (await Send<SealedDelivery>($"intake/{await _platform.Fill(Source, new Row("temperature_max", value))}/seal", null, HttpStatusCode.Created)).Id;

    private async Task<double?> Temperature() => (await _platform.Reader.GetFromJsonAsync<ClimateAnswer>(
        "/api/v1/climate?lat=48&lon=16&elevation=200", PlatformTests.Json))!.Months[0].Values.TemperatureMax;

    private async Task<T> Send<T>(string path, object? body, HttpStatusCode status = HttpStatusCode.OK)
    {
        var answer = await _publisher.PostAsync($"/api/v1/{path}", body is null ? null : JsonContent.Create(body));
        Assert.True(answer.StatusCode == status, $"{(int)answer.StatusCode} {await answer.Content.ReadAsStringAsync()}");
        return (await answer.Content.ReadFromJsonAsync<T>(PlatformTests.Json))!;
    }

    private async Task Refused(string path, HttpStatusCode status) =>
        Assert.Equal(status, (await _publisher.PostAsJsonAsync($"/api/v1/{path}", new { })).StatusCode);
}
