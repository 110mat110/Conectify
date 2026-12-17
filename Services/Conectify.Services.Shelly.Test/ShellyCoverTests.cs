using Conectify.Services.Library;
using Conectify.Services.Shelly.Models.Shelly;
using Conectify.Services.Shelly.Services;
using Conectify.Shared.Library.Models;
using Conectify.Shared.Library.Models.Services;
using Conectify.Shared.Library.Models.Values;
using Conectify.Shared.Library.Models.Websocket;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using DbEvent = Conectify.Database.Models.Values.Event;

namespace Conectify.Services.Shelly.Test;

/// <summary>
/// A 2PM in cover mode: position and slats the device reports reach their sensors, the tilt actuator turns the slats,
/// and all of it is linked to the "up" actuator, which the UI shows as the one cover control.
/// </summary>
public class ShellyCoverTests
{
    private readonly WebsocketCache cache = new(new ServiceCollection().BuildServiceProvider());
    private readonly IServicesWebsocketClient client = A.Fake<IServicesWebsocketClient>();
    private readonly IConnectorService connector = A.Fake<IConnectorService>();
    private readonly List<WebsocketEvent> sent = [];
    private readonly Shelly2PMG3 twoPm = new("Obyvacka", "shelly2pmg3-test");

    public ShellyCoverTests()
    {
        A.CallTo(() => client.SendMessageAsync(A<WebsocketEvent>._, A<CancellationToken>._))
            .Invokes((WebsocketEvent e, CancellationToken _) => sent.Add(e))
            .Returns(true);
        A.CallTo(() => connector.LoadLastValue(A<Guid>._, A<CancellationToken>._)).Returns((ApiEvent?)null);
    }

    private ShellyService Service() => new(null!, cache, client, connector, NullLogger<ShellyService>.Instance, null!);

    private ShellyDeviceCacheItem Register()
    {
        var item = new ShellyDeviceCacheItem { ShellyId = twoPm.Id, Shelly = twoPm };
        cache.Cache[twoPm.Id] = item;
        return item;
    }

    private async Task Connect(ShellyDeviceCacheItem device, params string[] messages)
    {
        var socket = new ScriptedWebSocket(messages);
        device.WebSocket = socket;
        await Service().ReceiveMessages(socket);
    }

    private static string Cover(string method, string cover) =>
        $$$"""{"src":"shelly2pmg3-test","dst":"conectify","method":"{{{method}}}","params":{"ts":1764590400.12,"cover:0":{{{cover}}}}}""";

    private List<float?> TiltReported() => sent.Where(e => e.SourceId == twoPm.Tilt!.SensorId).Select(e => e.NumericValue).ToList();

    private List<float?> PositionReported() => sent.Where(e => e.SourceId == twoPm.CoverPositionSensorId).Select(e => e.NumericValue).ToList();

    [Fact]
    public async Task CalibratedCover_ReportsItsPosition_AndARepeatOnReconnectIsNot()
    {
        var device = Register();

        await Connect(device,
            Cover("NotifyStatus", """{"id":0,"state":"closing","current_pos":80}"""),
            Cover("NotifyStatus", """{"id":0,"state":"stopped","current_pos":30}"""),
            Cover("NotifyStatus", """{"id":0,"apower":0}"""));
        await Connect(device, Cover("NotifyFullStatus", """{"id":0,"state":"stopped","current_pos":30}"""));

        Assert.Equal([80f, 30f], PositionReported());
    }

    [Fact]
    public async Task UncalibratedCover_ReportsNoPosition()
    {
        var device = Register();

        await Connect(device,
            Cover("NotifyFullStatus", """{"id":0,"state":"stopped","current_pos":null}"""),
            Cover("NotifyStatus", """{"id":0,"state":"open"}"""));

        Assert.Empty(PositionReported());
    }

    [Fact]
    public async Task CoverMode_LinksDownTiltAndPositionToTheUpActuator()
    {
        List<Tuple<Guid, MetadataServiceConnector>> written = [];
        A.CallTo(() => connector.LoadActuatorMetadata(A<Guid>._, A<CancellationToken>._)).Returns(Enumerable.Empty<ApiMetadata>());
        A.CallTo(() => connector.SendMetadataForActuator(A<List<Tuple<Guid, MetadataServiceConnector>>>._, A<CancellationToken>._))
            .Invokes((List<Tuple<Guid, MetadataServiceConnector>> metadata, CancellationToken _) => written.AddRange(metadata))
            .Returns(true);
        var device = Register();

        await Connect(device, Cover("NotifyFullStatus", """{"id":0,"state":"stopped","current_pos":30}"""));

        Assert.All(written, w => Assert.Equal(twoPm.Switches[0].ActuatorId, w.Item1));
        var links = written.ToDictionary(w => w.Item2.MetadataName, w => w.Item2.StringValue);
        Assert.Equal("Cover", links["IOType"]);
        Assert.Equal(twoPm.Switches[1].ActuatorId.ToString(), links["CoverDown"]);
        Assert.Equal(twoPm.Tilt!.ActuatorId.ToString(), links["CoverTilt"]);
        Assert.Equal(twoPm.CoverPositionSensorId.ToString(), links["CoverPosition"]);
    }

    [Fact]
    public async Task SlatPosition_IsReportedToTheTiltSensor_AndARepeatOnReconnectIsNot()
    {
        var device = Register();

        await Connect(device,
            Cover("NotifyStatus", """{"id":0,"state":"stopped","current_pos":0,"slat_pos":40}"""),
            Cover("NotifyStatus", """{"id":0,"apower":0}"""));
        await Connect(device, Cover("NotifyFullStatus", """{"id":0,"state":"closed","current_pos":0,"slat_pos":40}"""));

        Assert.Equal([40f], TiltReported());
        Assert.Equal(40f, device.SlatPosition);
        Assert.All(sent.Where(e => e.SourceId == twoPm.Tilt!.SensorId), e => Assert.Equal("%", e.Unit));
    }

    [Fact]
    public async Task CoverWithoutSlatControl_ReportsNoTilt()
    {
        var device = Register();

        await Connect(device,
            Cover("NotifyFullStatus", """{"id":0,"state":"closed","current_pos":0}"""),
            Cover("NotifyStatus", """{"id":0,"state":"stopped","slat_pos":null}"""));

        Assert.Empty(TiltReported());
        Assert.Null(device.SlatPosition);
    }

    [Theory]
    [InlineData(42.6f, 43)]
    [InlineData(0f, 0)]
    [InlineData(150f, 100)]
    [InlineData(-5f, 0)]
    public async Task TiltCommand_TurnsOnlyTheSlats(float value, int expected)
    {
        var device = Register();
        device.IsCover = true;
        var socket = new ScriptedWebSocket();
        device.WebSocket = socket;

        await Service().SendValueToShelly(new DbEvent { DestinationId = twoPm.Tilt!.ActuatorId, NumericValue = value });

        var command = JObject.Parse(Assert.Single(socket.Sent));
        Assert.Equal("Cover.GoToPosition", (string?)command["method"]);
        Assert.Equal(expected, (int?)command["params"]!["slat_pos"]);
        Assert.Equal(0, (int?)command["params"]!["id"]);
        Assert.Null(command["params"]!["pos"]);
    }

    [Fact]
    public async Task TiltCommand_InSwitchMode_IsNotSent()
    {
        var device = Register();
        var socket = new ScriptedWebSocket();
        device.WebSocket = socket;

        await Service().SendValueToShelly(new DbEvent { DestinationId = twoPm.Tilt!.ActuatorId, NumericValue = 50 });

        Assert.Empty(socket.Sent);
    }

    [Fact]
    public async Task TiltCommand_WithoutAValue_IsNotSent()
    {
        var device = Register();
        device.IsCover = true;
        var socket = new ScriptedWebSocket();
        device.WebSocket = socket;

        await Service().SendValueToShelly(new DbEvent { DestinationId = twoPm.Tilt!.ActuatorId, NumericValue = null });

        Assert.Empty(socket.Sent);
    }

    [Fact]
    public async Task UpDownCommands_StillDriveTheCover()
    {
        var device = Register();
        device.IsCover = true;
        var socket = new ScriptedWebSocket();
        device.WebSocket = socket;

        await Service().SendValueToShelly(new DbEvent { DestinationId = twoPm.Switches[1].ActuatorId, NumericValue = 100 });

        Assert.Equal("Cover.Close", (string?)JObject.Parse(Assert.Single(socket.Sent))["method"]);
    }
}
