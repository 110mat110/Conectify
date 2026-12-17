using Conectify.Database;
using Conectify.Services.Library;
using Conectify.Services.Shelly.Models.Gen1;
using Conectify.Services.Shelly.Models.Shelly;
using Conectify.Services.Shelly.Services;
using Conectify.Shared.Library.Models.Values;
using Conectify.Shared.Library.Models.Websocket;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;
using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using DbEvent = Conectify.Database.Models.Values.Event;
using DbShelly = Conectify.Database.Models.Shelly.Shelly;
using Params = Conectify.Services.Shelly.Models.Params;

namespace Conectify.Services.Shelly.Test;

/// <summary>
/// A Gen1 plug: added by address, stored, polled over HTTP - what it answers reaches the server the way a Gen2 status
/// does - and switched over HTTP. The HTTP side is a fake device answering the way the Gen1 API documents it.
/// </summary>
public sealed class ShellyGen1Tests : IAsyncDisposable
{
    private const string Address = "192.168.1.50";
    private const string Hostname = "shellyplug-s-c45bbe";

    private readonly WebsocketCache cache = new(new ServiceCollection().BuildServiceProvider());
    private readonly IServicesWebsocketClient client = A.Fake<IServicesWebsocketClient>();
    private readonly IConnectorService connector = A.Fake<IConnectorService>();
    private readonly ConcurrentQueue<WebsocketEvent> sent = new();
    private readonly FakeShelly device = new();
    private readonly ServiceProvider services;
    private readonly ShellyGen1Service gen1;

    public ShellyGen1Tests()
    {
        A.CallTo(() => client.SendMessageAsync(A<WebsocketEvent>._, A<CancellationToken>._))
            .Invokes((WebsocketEvent e, CancellationToken _) => sent.Enqueue(e))
            .Returns(true);
        A.CallTo(() => connector.LoadLastValue(A<Guid>._, A<CancellationToken>._)).Returns((ApiEvent?)null);

        var database = Guid.NewGuid().ToString();
        services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddTransient<Configuration>()
            .AddDbContext<ConectifyDb>(options => options.UseInMemoryDatabase(database))
            .AddSingleton(cache)
            .AddSingleton(client)
            .AddSingleton(connector)
            .AddSingleton(new ShellyGen1Client(new HttpClient(device)))
            .AddTransient<ShellyFactory>()
            .AddTransient<IShellyService, ShellyService>()
            .AddSingleton<ShellyGen1Service>()
            .BuildServiceProvider();
        gen1 = services.GetRequiredService<ShellyGen1Service>();
    }

    public async ValueTask DisposeAsync()
    {
        await gen1.StopAsync(CancellationToken.None);
        await services.DisposeAsync();
    }

    private static ShellyPlugGen1 Plug() => new("Kuchyna", Hostname) { Address = Address, Model = "SHPLG-S" };

    private ShellyDeviceCacheItem Register(ShellyGen1 plug)
    {
        var item = new ShellyDeviceCacheItem { ShellyId = plug.Id, Shelly = plug };
        cache.Cache[plug.Id] = item;
        return item;
    }

    private ShellyService Service() => new(null!, cache, client, connector, NullLogger<ShellyService>.Instance, gen1);

    private List<float?> SentFor(Guid sensorId) => sent.Where(e => e.SourceId == sensorId).Select(e => e.NumericValue).ToList();

    private static Params Status(string json) => JsonConvert.DeserializeObject<Gen1Status>(json)!.ToParams();

    /// <summary>A Plug S status as GET /status gives it - shortened to what the service reads, and a bit more.</summary>
    private static string PlugSStatus(bool ison, float power, bool meterValid = true) => $$"""
        {
          "wifi_sta": { "connected": true, "ssid": "Domov", "ip": "{{Address}}", "rssi": -58 },
          "cloud": { "enabled": true, "connected": true },
          "mqtt": { "connected": false },
          "time": "14:02", "unixtime": 1765890000, "serial": 4021, "has_update": false,
          "mac": "C45BBEC45BBE",
          "relays": [ { "ison": {{(ison ? "true" : "false")}}, "has_timer": false, "timer_started": 0, "timer_duration": 0,
                        "timer_remaining": 0, "overpower": false, "source": "http" } ],
          "meters": [ { "power": {{power.ToString(System.Globalization.CultureInfo.InvariantCulture)}}, "overpower": 0.00,
                        "is_valid": {{(meterValid ? "true" : "false")}}, "timestamp": 1765890000, "counters": [1.5, 2.0, 1.8], "total": 1234 } ],
          "temperature": 41.94, "overtemperature": false,
          "tmp": { "tC": 41.94, "tF": 107.5, "is_valid": true },
          "update": { "status": "idle", "has_update": false, "new_version": "20230913-114008/v1.14.0-gcb84623", "old_version": "20230913-114008/v1.14.0-gcb84623" },
          "ram_total": 50592, "ram_free": 37532, "fs_size": 233681, "fs_free": 166664, "uptime": 3600
        }
        """;

    [Fact]
    public async Task Poll_ReportsRelayAndPower_AndFillsTheDashboard()
    {
        var plug = Plug();
        var item = Register(plug);

        await Service().ReportPolledStatus(item, Status(PlugSStatus(ison: true, power: 42.5f)));

        Assert.Equal([100f], SentFor(plug.Switches[0].SensorId));
        Assert.Equal([42.5f], SentFor(plug.Switches[0].Power!.SensorId));
        Assert.True(item.SwitchOutputs[0]);
        Assert.Equal(42.5f, item.SwitchPower[0]);
        Assert.Equal(Address, item.IpAddress);
        Assert.Equal("Domov", item.Ssid);
        Assert.Equal(41.94, item.TemperatureC);
        Assert.Equal(TimeSpan.FromHours(1), item.Uptime);
    }

    [Fact]
    public async Task RepeatedPolls_ReportTheRelayOnlyWhenItChanges()
    {
        var plug = Plug();
        var item = Register(plug);

        foreach (var ison in new[] { true, true, true, false, false, true })
        {
            await Service().ReportPolledStatus(item, Status(PlugSStatus(ison, power: 0)));
        }

        Assert.Equal([100f, 0f, 100f], SentFor(plug.Switches[0].SensorId));
    }

    [Fact]
    public async Task FirstPollAfterARestart_DoesNotRepeatWhatTheServerHolds()
    {
        var plug = Plug();
        var item = Register(plug);
        A.CallTo(() => connector.LoadLastValue(plug.Switches[0].SensorId, A<CancellationToken>._)).Returns(new ApiEvent { NumericValue = 100 });

        await Service().ReportPolledStatus(item, Status(PlugSStatus(ison: true, power: 0)));

        Assert.Empty(SentFor(plug.Switches[0].SensorId));
    }

    [Fact]
    public async Task MeterReadingMarkedInvalid_IsNotReportedAsZero()
    {
        var plug = Plug();
        var item = Register(plug);

        await Service().ReportPolledStatus(item, Status(PlugSStatus(ison: true, power: 0, meterValid: false)));

        Assert.Empty(SentFor(plug.Switches[0].Power!.SensorId));
        Assert.False(item.SwitchPower.ContainsKey(0));
    }

    [Fact]
    public void PlugWithoutTemperature_HasNone()
    {
        var parameters = Status("""
            {"relays":[{"ison":false,"overpower":false,"source":"button"}],"meters":[{"power":0,"is_valid":true,"total":0}]}
            """);

        Assert.False(parameters.Switch0!.Output);
        Assert.Null(parameters.Switch0.Temperature);
        Assert.Null(parameters.Switch1);
    }

    [Theory]
    [InlineData(100f, "on")]
    [InlineData(1f, "on")]
    [InlineData(0f, "off")]
    public async Task Command_SwitchesTheRelayOverHttp(float value, string turn)
    {
        var plug = Plug();
        Register(plug);

        await Service().SendValueToShelly(new DbEvent { DestinationId = plug.Switches[0].ActuatorId, NumericValue = value });

        var request = Assert.Single(device.Requests);
        Assert.Equal($"http://{Address}/relay/0?turn={turn}", request.Url);
        Assert.True(request.ConnectionClose);
    }

    [Fact]
    public async Task Command_ToAPlugThatDoesNotAnswer_IsDroppedWithoutThrowing()
    {
        var plug = Plug();
        Register(plug);
        device.Fail = new HttpRequestException("No route to host");

        await Service().SendValueToShelly(new DbEvent { DestinationId = plug.Switches[0].ActuatorId, NumericValue = 100 });

        Assert.Empty(sent);
    }

    [Fact]
    public async Task AddedPlug_IsRegisteredStoredAndPolled()
    {
        device.Status = PlugSStatus(ison: true, power: 60);

        var result = await gen1.Add($" http://{Address}/ ");

        Assert.True(result.Success, result.Message);
        var item = Assert.Single(cache.Cache.Values);
        var plug = Assert.IsType<ShellyPlugGen1>(item.Shelly);
        Assert.Equal(Hostname, item.ShellyId);
        Assert.Equal("Kuchyna", plug.Name);
        Assert.Equal(Address, plug.Address);
        Assert.Equal("SHPLG-S", plug.Model);
        A.CallTo(connector).Where(call => call.Method.Name == nameof(IConnectorService.RegisterActuators)).MustHaveHappened();

        await WaitFor(() => SentFor(plug.Switches[0].SensorId).Count == 1);
        Assert.True(item.IsOnline);
        Assert.Equal([100f], SentFor(plug.Switches[0].SensorId));

        using var scope = services.CreateScope();
        var stored = ShellyFactory.ReadGen1(Assert.Single(scope.ServiceProvider.GetRequiredService<ConectifyDb>().Shellys));
        Assert.Equal(Address, stored?.Address);
        Assert.Equal(plug.Switches[0].ActuatorId, stored?.Switches[0].ActuatorId);
    }

    [Fact]
    public async Task StoredPlug_IsPolledAfterARestart_AndAChangeOnTheDeviceIsReported()
    {
        var plug = Plug();
        await Store(plug);
        A.CallTo(() => connector.LoadLastValue(plug.Switches[0].SensorId, A<CancellationToken>._)).Returns(new ApiEvent { NumericValue = 100 });
        device.Status = PlugSStatus(ison: true, power: 0);

        await gen1.StartAsync(CancellationToken.None);
        await WaitFor(() => cache.Cache.TryGetValue(Hostname, out var item) && item.IsOnline);

        // Switched off by its button; the action URL makes the service poll at once.
        device.Status = PlugSStatus(ison: false, power: 0);
        gen1.PollAllNow();
        await WaitFor(() => SentFor(plug.Switches[0].SensorId).Count == 1);

        // The "on" the server held already was not reported again.
        Assert.Equal([0f], SentFor(plug.Switches[0].SensorId));
    }

    [Fact]
    public async Task StoredPlugThatDoesNotAnswer_ShowsOfflineWithTheReason()
    {
        await Store(Plug());
        device.Fail = new HttpRequestException("No route to host");

        await gen1.StartAsync(CancellationToken.None);
        await WaitFor(() => cache.Cache.TryGetValue(Hostname, out var item) && item.PollError is not null);

        var item = cache.Cache[Hostname];
        Assert.False(item.IsOnline);
        Assert.Contains("No route to host", item.PollError);
    }

    [Theory]
    [InlineData("""{"name":null,"id":"shellyplus1-a8032ab12345","mac":"A8032AB12345","model":"SNSW-001X16EU","gen":2,"auth_en":false}""", "Gen2")]
    [InlineData("""{"type":"SHSW-1","mac":"C45BBEC45BBE","auth":false,"fw":"20230913-112003/v1.14.0-gcb84623"}""", "SHSW-1")]
    [InlineData("""{"type":"SHPLG-S","mac":"C45BBEC45BBE","auth":true,"fw":"20230913-114008/v1.14.0-gcb84623"}""", "restricted login")]
    [InlineData("""{"hello":"world"}""", "not answer like a Shelly")]
    public async Task Add_RefusesWhatItCannotPoll(string deviceInfo, string reason)
    {
        device.DeviceInfo = deviceInfo;

        var result = await gen1.Add(Address);

        Assert.False(result.Success);
        Assert.Contains(reason, result.Message);
        Assert.Empty(cache.Cache);
    }

    [Fact]
    public async Task Add_NothingAnswering_SaysSo()
    {
        device.Fail = new HttpRequestException("Connection refused");

        var result = await gen1.Add(Address);

        Assert.False(result.Success);
        Assert.Contains("Connection refused", result.Message);
        Assert.Empty(cache.Cache);
    }

    [Fact]
    public async Task Add_NotAnAddress_AsksNothing()
    {
        var result = await gen1.Add($"{Address}/status");

        Assert.False(result.Success);
        Assert.Empty(device.Requests);
    }

    [Theory]
    [InlineData("192.168.1.50", "192.168.1.50")]
    [InlineData("  http://192.168.1.50/ ", "192.168.1.50")]
    [InlineData("HTTP://192.168.1.50:8080", "192.168.1.50:8080")]
    [InlineData("shellyplug-s-C45BBE.local", "shellyplug-s-c45bbe.local")]
    [InlineData("", null)]
    [InlineData("http://", null)]
    [InlineData("192.168.1.50/status", null)]
    [InlineData("192.168.1.50?x=1", null)]
    [InlineData("admin:secret@192.168.1.50", null)]
    [InlineData("not an address", null)]
    public void NormalizeAddress(string input, string? expected)
    {
        Assert.Equal(expected, ShellyGen1Client.NormalizeAddress(input));
    }

    [Fact]
    public void StoredRows_OnlyGen1DevicesAreReadAsSuch()
    {
        var plug = Plug();

        var read = ShellyFactory.ReadGen1(new DbShelly { ShellyId = plug.Id, Json = JsonConvert.SerializeObject(plug) });

        var readPlug = Assert.IsType<ShellyPlugGen1>(read);
        Assert.Equal(Address, readPlug.Address);
        Assert.Equal(plug.Switches[0].SensorId, readPlug.Switches[0].SensorId);
        Assert.Equal(plug.Switches[0].Power!.SensorId, readPlug.Switches[0].Power!.SensorId);

        var gen3 = new Shelly1G3("Schody", "shelly1minig3-543204654c5c");
        Assert.Null(ShellyFactory.ReadGen1(new DbShelly { ShellyId = gen3.Id, Json = JsonConvert.SerializeObject(gen3) }));
        Assert.Null(ShellyFactory.ReadGen1(new DbShelly { ShellyId = "broken", Json = "{not json" }));
    }

    [Fact]
    public void Gen1Device_IsOnlineWhileItAnswers_WithoutASocket()
    {
        var item = Register(Plug());

        Assert.False(item.IsOnline);
        item.Reachable = true;
        Assert.True(item.IsOnline);
    }

    private async Task Store(ShellyGen1 plug)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ConectifyDb>();
        db.Shellys.Add(new DbShelly { ShellyId = plug.Id, Json = JsonConvert.SerializeObject(plug) });
        await db.SaveChangesAsync();
    }

    private static async Task WaitFor(Func<bool> condition, [CallerArgumentExpression(nameof(condition))] string? what = null)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Timed out waiting for {what}");
            }

            await Task.Delay(20);
        }
    }

    /// <summary>A Gen1 Plug S on the other end of the HTTP client.</summary>
    private sealed class FakeShelly : HttpMessageHandler
    {
        public string DeviceInfo { get; set; } = """{"type":"SHPLG-S","mac":"C45BBEC45BBE","auth":false,"fw":"20230913-114008/v1.14.0-gcb84623","longid":1,"discoverable":true}""";
        public string Settings { get; set; } = $$"""{"device":{"type":"SHPLG-S","mac":"C45BBEC45BBE","hostname":"{{Hostname}}"},"name":"Kuchyna","max_power":2500}""";
        public string Status { get; set; } = PlugSStatus(ison: false, power: 0);

        /// <summary>When set, every request fails with it - the device is off or away.</summary>
        public Exception? Fail { get; set; }

        public ConcurrentQueue<(string Url, bool? ConnectionClose)> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue((request.RequestUri!.ToString(), request.Headers.ConnectionClose));
            if (Fail is not null)
            {
                return Task.FromException<HttpResponseMessage>(Fail);
            }

            var body = request.RequestUri.AbsolutePath switch
            {
                "/shelly" => DeviceInfo,
                "/settings" => Settings,
                "/status" => Status,
                "/relay/0" => $$"""{"ison":{{(request.RequestUri.Query == "?turn=on" ? "true" : "false")}},"has_timer":false,"timer_started":0,"timer_duration":0,"timer_remaining":0,"overpower":false,"source":"http"}""",
                _ => null,
            };

            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
