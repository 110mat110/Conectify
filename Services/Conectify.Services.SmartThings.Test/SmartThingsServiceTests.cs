using System.Net;
using System.Text;
using System.Text.Json;
using Conectify.Database;
using Conectify.Database.Models.SmartThings;
using Conectify.Database.Models.Values;
using Conectify.Services.Library;
using Conectify.Services.SmartThings.Services;
using Conectify.Shared.Library;
using Conectify.Shared.Library.Models;
using Conectify.Shared.Library.Models.Services;
using Conectify.Shared.Library.Models.Websocket;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Conectify.Services.SmartThings.Test;

public class SmartThingsServiceTests
{
    private readonly Guid serviceDeviceId = Guid.NewGuid();
    private readonly Guid acDeviceId = Guid.NewGuid();   // the air conditioner, as an OCF device id (uuid)
    private readonly Guid powerId = Guid.NewGuid();
    private readonly Guid targetId = Guid.NewGuid();
    private readonly Guid temperatureId = Guid.NewGuid();
    private readonly Guid humidityId = Guid.NewGuid();
    private readonly Guid modeId = Guid.NewGuid();
    private readonly IServicesWebsocketClient websocket = A.Fake<IServicesWebsocketClient>();
    private readonly IConnectorService connector = A.Fake<IConnectorService>();
    private readonly RecordingHandler handler = new();
    private readonly ConectifyDb db;
    private readonly SmartThingsConfiguration configuration;

    public SmartThingsServiceTests()
    {
        db = new ConectifyDb(new DbContextOptionsBuilder<ConectifyDb>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.SmartThings.Add(new SmartThing { Id = powerId, DeviceId = acDeviceId, Capability = "power" });
        db.SmartThings.Add(new SmartThing { Id = targetId, DeviceId = acDeviceId, Capability = "target_temperature" });
        db.SmartThings.Add(new SmartThing { Id = temperatureId, DeviceId = acDeviceId, Capability = "current_temperature" });
        db.SmartThings.Add(new SmartThing { Id = humidityId, DeviceId = acDeviceId, Capability = "humidity" });
        db.SmartThings.Add(new SmartThing { Id = modeId, DeviceId = acDeviceId, Capability = "hvac_mode" });
        db.SaveChanges();

        var settings = new Dictionary<string, string?>
        {
            ["DeviceId"] = serviceDeviceId.ToString(),
            ["ExternalAddress"] = "server.home:5019",
        };
        configuration = new SmartThingsConfiguration(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
    }

    private SmartThingsService CreateService() => new(
        new HttpClient(handler) { BaseAddress = new Uri("http://bridge/") },
        configuration,
        websocket,
        connector,
        db,
        NullLogger<SmartThingsService>.Instance);

    private Event Action(Guid destinationId, float? value) => new()
    {
        Id = Guid.NewGuid(),
        Type = Constants.Events.Action,
        SourceId = Guid.NewGuid(),
        DestinationId = destinationId,
        NumericValue = value,
    };

    [Theory]
    [InlineData(1f, "on")]
    [InlineData(100f, "on")]
    [InlineData(0f, "off")]
    public async Task ItShallSwitchThePowerAndReportTheNewState(float value, string expected)
    {
        var handled = await CreateService().HandleActionAsync(Action(powerId, value), default);

        Assert.True(handled);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri($"http://bridge/devices/{acDeviceId}/cmd/power"), request.Uri);
        Assert.Equal(expected, request.Body);

        A.CallTo(() => websocket.SendMessageAsync(
            A<WebsocketEvent>.That.Matches(e => e.SourceId == powerId && e.Type == Constants.Events.Value && e.StringValue == expected && e.NumericValue == (expected == "on" ? 1 : 0)),
            A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task ItShallTurnThePowerOffWhenTheActionHasNoValue()
    {
        await CreateService().HandleActionAsync(Action(powerId, null), default);

        Assert.Equal("off", Assert.Single(handler.Requests).Body);
    }

    [Fact]
    public async Task ItShallSetTheTargetTemperature()
    {
        var handled = await CreateService().HandleActionAsync(Action(targetId, 24f), default);

        Assert.True(handled);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(new Uri($"http://bridge/devices/{acDeviceId}/cmd/target_temperature"), request.Uri);
        Assert.Equal("24", request.Body);
        A.CallTo(() => websocket.SendMessageAsync(
            A<WebsocketEvent>.That.Matches(e => e.SourceId == targetId && e.NumericValue == 24f),
            A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task ItShallIgnoreEventsThatAreNotActions()
    {
        var value = Action(powerId, 1);
        value.Type = Constants.Events.Value;

        Assert.False(await CreateService().HandleActionAsync(value, default));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ItShallIgnoreActionsForOtherActuators()
    {
        Assert.False(await CreateService().HandleActionAsync(Action(Guid.NewGuid(), 1), default));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ItShallIgnoreActionsForReadOnlyCapabilities()
    {
        Assert.False(await CreateService().HandleActionAsync(Action(temperatureId, 1), default));
        Assert.False(await CreateService().HandleActionAsync(Action(humidityId, 1), default));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ItShallNotReportAStateTheBridgeRefused()
    {
        handler.Respond = _ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("remote control off") };

        Assert.False(await CreateService().HandleActionAsync(Action(powerId, 1), default));
        A.CallTo(() => websocket.SendMessageAsync(A<WebsocketEvent>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task ItShallRegisterTheAcWithItsSensorsAndControllableActuators()
    {
        var newAc = Guid.NewGuid();
        handler.Respond = _ => Json(new[]
        {
            new
            {
                di = newAc.ToString(),
                name = "Living room AC",
                online = true,
                power = "on",
                hvac_mode = "cool",
                current_temperature = 27.5,
                target_temperature = 24.0,
                min_temperature = 18.0,
                max_temperature = 30.0,
                temperature_unit = "C",
                humidity = 50.0,
            },
        });

        await CreateService().RegisterAllDevices(default);

        A.CallTo(() => connector.RegisterDevice(
            A<ApiDevice>.That.Matches(d => d.Id == newAc && d.Name == "Living room AC" && d.IPAdress == "server.home:5019"),
            A<IEnumerable<ApiSensor>>.That.Matches(s =>
                s.All(x => x.SourceDeviceId == newAc)
                && s.Count() == 5),  // current_temperature, hvac_mode, humidity, power, target_temperature
            A<IEnumerable<ApiActuator>>.That.Matches(a =>
                a.Count() == 2
                && a.All(x => x.SourceDeviceId == serviceDeviceId && x.SensorId == x.Id)),
            A<CancellationToken>._)).MustHaveHappenedOnceExactly();

        // The controllable capabilities are persisted so the service then accepts Actions for them.
        var power = await db.SmartThings.AsNoTracking().SingleAsync(x => x.DeviceId == newAc && x.Capability == "power");
        var target = await db.SmartThings.AsNoTracking().SingleAsync(x => x.DeviceId == newAc && x.Capability == "target_temperature");
        Assert.True(await CreateService().HandleActionAsync(Action(power.Id, 1), default));
        Assert.True(await CreateService().HandleActionAsync(Action(target.Id, 22), default));
    }

    [Fact]
    public async Task ItShallSkipTheHumiditySensorWhenTheUnitHasNone()
    {
        var newAc = Guid.NewGuid();
        handler.Respond = _ => Json(new[]
        {
            new { di = newAc.ToString(), name = "AC", online = true, power = "off", hvac_mode = "cool", current_temperature = 25.0, target_temperature = 24.0 },
        });

        await CreateService().RegisterAllDevices(default);

        Assert.False(await db.SmartThings.AsNoTracking().AnyAsync(x => x.DeviceId == newAc && x.Capability == "humidity"));
    }

    [Fact]
    public async Task ItShallReportEveryKnownCapabilityOnRefresh()
    {
        handler.Respond = _ => Json(new[]
        {
            new
            {
                di = acDeviceId.ToString(),
                name = "AC",
                online = true,
                power = "on",
                hvac_mode = "cool",
                current_temperature = 27.5,
                target_temperature = 24.0,
                temperature_unit = "C",
                humidity = 50.0,
            },
        });

        await CreateService().RefreshAllCapabilities(default);

        A.CallTo(() => websocket.SendMessageAsync(A<WebsocketEvent>.That.Matches(e => e.SourceId == temperatureId && e.NumericValue == 27.5f && e.Unit == "°C"), A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => websocket.SendMessageAsync(A<WebsocketEvent>.That.Matches(e => e.SourceId == targetId && e.NumericValue == 24f), A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => websocket.SendMessageAsync(A<WebsocketEvent>.That.Matches(e => e.SourceId == humidityId && e.NumericValue == 50f && e.Unit == "%"), A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => websocket.SendMessageAsync(A<WebsocketEvent>.That.Matches(e => e.SourceId == powerId && e.NumericValue == 1 && e.StringValue == "on"), A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => websocket.SendMessageAsync(A<WebsocketEvent>.That.Matches(e => e.SourceId == modeId && e.StringValue == "cool"), A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    private static HttpResponseMessage Json(object content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(content), Encoding.UTF8, "application/json"),
    };

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<(HttpMethod Method, Uri? Uri, string? Authorization, string? Body)> Requests { get; } = [];

        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = _ => Json(Array.Empty<object>());

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, request.RequestUri, request.Headers.Authorization?.ToString(), body));
            return Respond(request);
        }
    }
}
