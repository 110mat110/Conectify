using Conectify.Database;
using Conectify.Database.Models.SmartThings;
using Conectify.Database.Models.Values;
using Conectify.Services.Library;
using Conectify.Services.SmartThings.Local;
using Conectify.Services.SmartThings.Models;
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
    private readonly IApplianceManager appliances = A.Fake<IApplianceManager>();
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

        A.CallTo(() => appliances.SendCommandAsync(A<Guid>._, A<string>._, A<string>._, A<CancellationToken>._)).Returns(true);
        A.CallTo(() => appliances.States()).Returns([]);
    }

    private SmartThingsService CreateService() => new(
        appliances,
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

    private static AirConditionerState Unit(Guid di, bool online = true, float? humidity = 50) => new()
    {
        Di = di.ToString(),
        Name = "Living room AC",
        Online = online,
        Power = "on",
        HvacMode = "cool",
        CurrentTemperature = 27.5f,
        TargetTemperature = 24,
        MinTemperature = 18,
        MaxTemperature = 30,
        TemperatureUnit = "C",
        Humidity = humidity,
    };

    [Theory]
    [InlineData(1f, "on")]
    [InlineData(100f, "on")]
    [InlineData(0f, "off")]
    public async Task ItShallSwitchThePowerAndReportTheNewState(float value, string expected)
    {
        var handled = await CreateService().HandleActionAsync(Action(powerId, value), default);

        Assert.True(handled);
        A.CallTo(() => appliances.SendCommandAsync(acDeviceId, "power", expected, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => websocket.SendMessageAsync(
            A<WebsocketEvent>.That.Matches(e => e.SourceId == powerId && e.Type == Constants.Events.Value && e.StringValue == expected && e.NumericValue == (expected == "on" ? 1 : 0)),
            A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task ItShallTurnThePowerOffWhenTheActionHasNoValue()
    {
        await CreateService().HandleActionAsync(Action(powerId, null), default);

        A.CallTo(() => appliances.SendCommandAsync(acDeviceId, "power", "off", A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task ItShallSetTheTargetTemperature()
    {
        var handled = await CreateService().HandleActionAsync(Action(targetId, 24.5f), default);

        Assert.True(handled);
        A.CallTo(() => appliances.SendCommandAsync(acDeviceId, "target_temperature", "24.5", A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => websocket.SendMessageAsync(
            A<WebsocketEvent>.That.Matches(e => e.SourceId == targetId && e.NumericValue == 24.5f),
            A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task ItShallIgnoreEventsThatAreNotActions()
    {
        var value = Action(powerId, 1);
        value.Type = Constants.Events.Value;

        Assert.False(await CreateService().HandleActionAsync(value, default));
        A.CallTo(() => appliances.SendCommandAsync(A<Guid>._, A<string>._, A<string>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task ItShallIgnoreActionsForOtherActuators()
    {
        Assert.False(await CreateService().HandleActionAsync(Action(Guid.NewGuid(), 1), default));
        A.CallTo(() => appliances.SendCommandAsync(A<Guid>._, A<string>._, A<string>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task ItShallIgnoreActionsForReadOnlyCapabilities()
    {
        Assert.False(await CreateService().HandleActionAsync(Action(temperatureId, 1), default));
        Assert.False(await CreateService().HandleActionAsync(Action(humidityId, 1), default));
        A.CallTo(() => appliances.SendCommandAsync(A<Guid>._, A<string>._, A<string>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task ItShallNotReportAStateTheUnitRefused()
    {
        A.CallTo(() => appliances.SendCommandAsync(A<Guid>._, A<string>._, A<string>._, A<CancellationToken>._)).Returns(false);

        Assert.False(await CreateService().HandleActionAsync(Action(powerId, 1), default));
        A.CallTo(() => websocket.SendMessageAsync(A<WebsocketEvent>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task ItShallRegisterTheAcWithItsSensorsAndControllableActuators()
    {
        var newAc = Guid.NewGuid();
        A.CallTo(() => appliances.States()).Returns([Unit(newAc)]);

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
        A.CallTo(() => connector.SendMetadataForActuator(
            A<List<Tuple<Guid, MetadataServiceConnector>>>.That.Matches(m =>
                m.Any(x => x.Item2.StringValue == "Linear" && x.Item2.MinVal == 18 && x.Item2.MaxVal == 30)
                && m.Any(x => x.Item2.StringValue == "Binary")),
            A<CancellationToken>._)).MustHaveHappenedOnceExactly();

        // The controllable capabilities are persisted so the service then accepts Actions for them.
        var power = await db.SmartThings.AsNoTracking().SingleAsync(x => x.DeviceId == newAc && x.Capability == "power");
        var target = await db.SmartThings.AsNoTracking().SingleAsync(x => x.DeviceId == newAc && x.Capability == "target_temperature");
        Assert.True(await CreateService().HandleActionAsync(Action(power.Id, 1), default));
        Assert.True(await CreateService().HandleActionAsync(Action(target.Id, 22), default));
    }

    [Fact]
    public async Task ItShallKeepTheCapabilityIdsWhenRegisteringAgain()
    {
        var newAc = Guid.NewGuid();
        A.CallTo(() => appliances.States()).Returns([Unit(newAc)]);

        await CreateService().RegisterAllDevices(default);
        await CreateService().RegisterAllDevices(default);

        Assert.Equal(5, await db.SmartThings.CountAsync(x => x.DeviceId == newAc));
    }

    [Fact]
    public async Task ItShallSkipTheHumiditySensorWhenTheUnitHasNone()
    {
        var newAc = Guid.NewGuid();
        A.CallTo(() => appliances.States()).Returns([Unit(newAc, humidity: null)]);

        await CreateService().RegisterAllDevices(default);

        Assert.False(await db.SmartThings.AsNoTracking().AnyAsync(x => x.DeviceId == newAc && x.Capability == "humidity"));
    }

    [Fact]
    public async Task ItShallReportEveryKnownCapabilityOnRefresh()
    {
        A.CallTo(() => appliances.States()).Returns([Unit(acDeviceId)]);

        await CreateService().RefreshAllCapabilities(default);

        AssertReportedEverything();
    }

    [Fact]
    public async Task ItShallNotReportStaleValuesOfAnOfflineUnit()
    {
        A.CallTo(() => appliances.States()).Returns([Unit(acDeviceId, online: false)]);

        await CreateService().RefreshAllCapabilities(default);
        await CreateService().ReportState(Unit(acDeviceId, online: false), default);

        A.CallTo(() => websocket.SendMessageAsync(A<WebsocketEvent>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task ItShallReportOneUnitWhenItChanges()
    {
        db.SmartThings.Add(new SmartThing { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), Capability = "power" });
        await db.SaveChangesAsync();

        await CreateService().ReportState(Unit(acDeviceId), default);

        AssertReportedEverything();
        A.CallTo(() => websocket.SendMessageAsync(A<WebsocketEvent>._, A<CancellationToken>._)).MustHaveHappened(5, Times.Exactly);
    }

    private void AssertReportedEverything()
    {
        A.CallTo(() => websocket.SendMessageAsync(A<WebsocketEvent>.That.Matches(e => e.SourceId == temperatureId && e.NumericValue == 27.5f && e.Unit == "°C"), A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => websocket.SendMessageAsync(A<WebsocketEvent>.That.Matches(e => e.SourceId == targetId && e.NumericValue == 24f), A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => websocket.SendMessageAsync(A<WebsocketEvent>.That.Matches(e => e.SourceId == humidityId && e.NumericValue == 50f && e.Unit == "%"), A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => websocket.SendMessageAsync(A<WebsocketEvent>.That.Matches(e => e.SourceId == powerId && e.NumericValue == 1 && e.StringValue == "on"), A<CancellationToken>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => websocket.SendMessageAsync(A<WebsocketEvent>.That.Matches(e => e.SourceId == modeId && e.StringValue == "cool"), A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }
}
