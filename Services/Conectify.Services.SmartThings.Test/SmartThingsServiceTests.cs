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
using Conectify.Shared.Library.Models.Websocket;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Conectify.Services.SmartThings.Test;

public class SmartThingsServiceTests
{
    private readonly Guid serviceDeviceId = Guid.NewGuid();
    private readonly Guid smartThingsDeviceId = Guid.NewGuid();
    private readonly Guid switchId = Guid.NewGuid();
    private readonly Guid temperatureId = Guid.NewGuid();
    private readonly IServicesWebsocketClient websocket = A.Fake<IServicesWebsocketClient>();
    private readonly IConnectorService connector = A.Fake<IConnectorService>();
    private readonly RecordingHandler handler = new();
    private readonly ConectifyDb db;
    private readonly SmartThingsConfiguration configuration;

    public SmartThingsServiceTests()
    {
        db = new ConectifyDb(new DbContextOptionsBuilder<ConectifyDb>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        // Valid for a day - no refresh, so no call to SmartThings for a token.
        db.SmartThingsTokens.Add(new SmartThingsToken { AccessToken = "token", RefreshToken = "refresh", ExpiresAt = DateTime.UtcNow.AddDays(1) });
        db.SmartThings.Add(new SmartThing { Id = switchId, DeviceId = smartThingsDeviceId, Capability = "switch" });
        db.SmartThings.Add(new SmartThing { Id = temperatureId, DeviceId = smartThingsDeviceId, Capability = "temperatureMeasurement" });
        db.SaveChanges();

        var settings = new Dictionary<string, string?>
        {
            ["DeviceId"] = serviceDeviceId.ToString(),
            ["ExternalAddress"] = "server.home:5019",
        };
        configuration = new SmartThingsConfiguration(new ConfigurationBuilder().AddInMemoryCollection(settings).Build())
        {
            ClientId = "client",
            ClientSecret = "secret",
        };
    }

    private SmartThingsService CreateService() => new(
        new HttpClient(handler) { BaseAddress = SmartThingsService.ApiAddress },
        configuration,
        websocket,
        connector,
        new SmartThingsAuthService(db),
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
    public async Task ItShallSwitchTheDeviceAndReportTheNewState(float value, string expected)
    {
        var handled = await CreateService().HandleActionAsync(Action(switchId, value), default);

        Assert.True(handled);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri(SmartThingsService.ApiAddress, $"devices/{smartThingsDeviceId}/commands"), request.Uri);
        Assert.Equal("Bearer token", request.Authorization);

        using var body = JsonDocument.Parse(request.Body!);
        var command = Assert.Single(body.RootElement.GetProperty("commands").EnumerateArray());
        Assert.Equal("main", command.GetProperty("component").GetString());
        Assert.Equal("switch", command.GetProperty("capability").GetString());
        Assert.Equal(expected, command.GetProperty("command").GetString());

        A.CallTo(() => websocket.SendMessageAsync(
            A<WebsocketEvent>.That.Matches(e => e.SourceId == switchId && e.Type == Constants.Events.Value && e.StringValue == expected && e.NumericValue == (expected == "on" ? 1 : 0)),
            A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task ItShallTurnTheSwitchOffWhenTheActionHasNoValue()
    {
        await CreateService().HandleActionAsync(Action(switchId, null), default);

        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body!);
        Assert.Equal("off", body.RootElement.GetProperty("commands")[0].GetProperty("command").GetString());
    }

    [Fact]
    public async Task ItShallIgnoreEventsThatAreNotActions()
    {
        var value = Action(switchId, 1);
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
    public async Task ItShallIgnoreActionsForCapabilitiesThatCannotBeSwitched()
    {
        Assert.False(await CreateService().HandleActionAsync(Action(temperatureId, 1), default));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ItShallNotReportAStateSmartThingsRefused()
    {
        handler.Respond = _ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("not allowed") };

        Assert.False(await CreateService().HandleActionAsync(Action(switchId, 1), default));
        A.CallTo(() => websocket.SendMessageAsync(A<WebsocketEvent>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task ItShallRegisterTheSwitchUnderTheServiceSoTheServerSendsItsCommandsHere()
    {
        var tvId = Guid.NewGuid();
        handler.Respond = _ => Json(new
        {
            items = new[]
            {
                new
                {
                    deviceId = tvId,
                    label = "TV",
                    name = "samsung-tv",
                    components = new[]
                    {
                        new { id = "main", capabilities = new[] { new { id = "switch", version = 1 }, new { id = "temperatureMeasurement", version = 1 } } },
                    },
                },
            },
        });

        await CreateService().RegisterAllDevices(default);

        A.CallTo(() => connector.RegisterDevice(
            A<ApiDevice>.That.Matches(d => d.Id == tvId && d.Name == "TV" && d.IPAdress == "server.home:5019"),
            A<IEnumerable<ApiSensor>>.That.Matches(s => s.Count() == 2 && s.All(x => x.SourceDeviceId == tvId)),
            A<IEnumerable<ApiActuator>>.That.Matches(a => a.Count() == 1
                && a.Single().SourceDeviceId == serviceDeviceId
                && a.Single().Name == "TV switch"
                && a.Single().SensorId == a.Single().Id),
            A<CancellationToken>._)).MustHaveHappenedOnceExactly();

        // The registered switch is one the service then accepts commands for.
        var switchCapability = await db.SmartThings.AsNoTracking().SingleAsync(x => x.DeviceId == tvId && x.Capability == "switch");
        handler.Respond = _ => Json(new { results = Array.Empty<object>() });
        Assert.True(await CreateService().HandleActionAsync(Action(switchCapability.Id, 1), default));
    }

    private static HttpResponseMessage Json(object content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(content), Encoding.UTF8, "application/json"),
    };

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<(HttpMethod Method, Uri? Uri, string? Authorization, string? Body)> Requests { get; } = [];

        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = _ => Json(new { results = Array.Empty<object>() });

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, request.RequestUri, request.Headers.Authorization?.ToString(), body));
            return Respond(request);
        }
    }
}
