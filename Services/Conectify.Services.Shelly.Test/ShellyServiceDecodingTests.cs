using Conectify.Services.Library;
using Conectify.Services.Shelly.Models.Shelly;
using Conectify.Services.Shelly.Services;
using Conectify.Shared.Library.Models.Values;
using Conectify.Shared.Library.Models.Websocket;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Conectify.Services.Shelly.Test;

/// <summary>
/// Feeds messages shaped like the ones the devices send (a NotifyStatus carries only what changed) through the
/// service and checks what reaches the server.
/// </summary>
public class ShellyServiceDecodingTests
{
    private readonly WebsocketCache cache = new(new ServiceCollection().BuildServiceProvider());
    private readonly IServicesWebsocketClient client = A.Fake<IServicesWebsocketClient>();
    private readonly IConnectorService connector = A.Fake<IConnectorService>();
    private readonly List<WebsocketEvent> sent = [];

    public ShellyServiceDecodingTests()
    {
        A.CallTo(() => client.SendMessageAsync(A<WebsocketEvent>._, A<CancellationToken>._))
            .Invokes((WebsocketEvent e, CancellationToken _) => sent.Add(e))
            .Returns(true);
        A.CallTo(() => connector.LoadLastValue(A<Guid>._, A<CancellationToken>._)).Returns((ApiEvent?)null);
    }

    private ShellyDeviceCacheItem Register(IShelly model)
    {
        var item = new ShellyDeviceCacheItem { ShellyId = model.Id, Shelly = model };
        cache.Cache[model.Id] = item;
        return item;
    }

    /// <summary>One connection of the device: the messages, then it closes.</summary>
    private async Task Connect(ShellyDeviceCacheItem device, params string[] messages)
    {
        var socket = new ScriptedWebSocket(messages);
        device.WebSocket = socket;
        var service = new ShellyService(null!, cache, client, connector, NullLogger<ShellyService>.Instance, null!);
        await service.ReceiveMessages(socket);
    }

    private static string Notify(string src, string components) =>
        $$$"""{"src":"{{{src}}}","dst":"conectify","method":"NotifyStatus","params":{"ts":1764590400.12,{{{components}}}}}""";

    private static string FullStatus(string src, string components) =>
        $$$"""{"src":"{{{src}}}","dst":"conectify","method":"NotifyFullStatus","params":{"ts":1764590400.12,{{{components}}}}}""";

    private static string StatusReply(string src, string components) =>
        $$$"""{"id":7,"src":"{{{src}}}","dst":"conectify","result":{{{{components}}}}}""";

    private List<WebsocketEvent> SentFor(Guid sensorId) => sent.Where(e => e.SourceId == sensorId).ToList();

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Pro3_TemperatureOnlyUpdate_DoesNotTurnTheRelayOff(int channel)
    {
        var pro3 = new Shelly3Pro("Garaz", "shellypro3-test");
        var device = Register(pro3);

        await Connect(device,
            Notify(pro3.Id, $$$"""
                "switch:{{{channel}}}":{"id":{{{channel}}},"output":true,"source":"button"}
                """),
            Notify(pro3.Id, $$$"""
                "switch:{{{channel}}}":{"id":{{{channel}}},"temperature":{"tC":45.3,"tF":113.5}}
                """));

        var reported = SentFor(pro3.Switches[channel].SensorId);
        Assert.Equal([100f], reported.Select(e => e.NumericValue));
        Assert.True(device.SwitchOutputs[channel]);
    }

    [Fact]
    public async Task UnreadTemperature_DoesNotDropTheRelayState()
    {
        var pro3 = new Shelly3Pro("Garaz", "shellypro3-test");
        var device = Register(pro3);

        await Connect(device, Notify(pro3.Id, """
            "switch:1":{"id":1,"output":true,"source":"WS_in","temperature":{"tC":null,"tF":null}}
            """));

        Assert.Equal([100f], SentFor(pro3.Switches[1].SensorId).Select(e => e.NumericValue));
    }

    [Fact]
    public async Task Reconnect_WithTheStateTheServerAlreadyHolds_ReportsNothing()
    {
        var pro3 = new Shelly3Pro("Garaz", "shellypro3-test");
        var device = Register(pro3);
        A.CallTo(() => connector.LoadLastValue(pro3.Switches[0].SensorId, A<CancellationToken>._))
            .Returns(new ApiEvent { NumericValue = 0 });

        // The service has just started; the device connects and repeats its state twice.
        await Connect(device,
            FullStatus(pro3.Id, """ "switch:0":{"id":0,"output":false,"source":"init"} """),
            StatusReply(pro3.Id, """ "switch:0":{"id":0,"output":false,"source":"init"} """));

        Assert.Empty(SentFor(pro3.Switches[0].SensorId));

        // A real change goes out, and a later reconnect that repeats it does not.
        await Connect(device, Notify(pro3.Id, """ "switch:0":{"id":0,"output":true,"source":"button"} """));
        await Connect(device, FullStatus(pro3.Id, """ "switch:0":{"id":0,"output":true,"source":"button"} """));

        Assert.Equal([100f], SentFor(pro3.Switches[0].SensorId).Select(e => e.NumericValue));
    }

    [Fact]
    public async Task Reconnect_WithAStateThatChangedMeanwhile_IsReported()
    {
        var pro3 = new Shelly3Pro("Garaz", "shellypro3-test");
        var device = Register(pro3);
        A.CallTo(() => connector.LoadLastValue(pro3.Switches[2].SensorId, A<CancellationToken>._))
            .Returns(new ApiEvent { NumericValue = 100 });

        await Connect(device, FullStatus(pro3.Id, """ "switch:2":{"id":2,"output":false,"source":"init"} """));

        Assert.Equal([0f], SentFor(pro3.Switches[2].SensorId).Select(e => e.NumericValue));
    }

    [Fact]
    public async Task RealChange_IsReportedWithoutAskingTheServer()
    {
        var pro3 = new Shelly3Pro("Garaz", "shellypro3-test");
        var device = Register(pro3);

        await Connect(device, Notify(pro3.Id, """ "switch:0":{"id":0,"output":false,"source":"button"} """));

        Assert.Equal([0f], SentFor(pro3.Switches[0].SensorId).Select(e => e.NumericValue));
        A.CallTo(() => connector.LoadLastValue(A<Guid>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task EmUpdateWithoutTotalPower_IsNotReadAsZeroWatts()
    {
        var em = new Shelly3EM("Dom", "shelly3em63g3-test");
        var device = Register(em);

        await Connect(device,
            Notify(em.Id, """ "em:0":{"id":0,"a_act_power":200.1,"b_act_power":150.2,"c_act_power":173.1,"total_act_power":523.4} """),
            Notify(em.Id, """ "em:0":{"id":0,"a_voltage":231.1} """),
            Notify(em.Id, """ "em:0":{"id":0,"total_act_power":null} """));

        Assert.Equal([523.4f], SentFor(em.Powers[0].SensorId).Select(e => e.NumericValue));
        Assert.Equal(523.4f, device.MeterPower[0]);
    }

    [Fact]
    public async Task SwitchPower_SwitchOffIsReportedAtOnce_EnergyOnlyUpdatesAreNotReadings()
    {
        var pro1pm = new Shelly1PMPro("Pracka", "shellypro1pm-test");
        var device = Register(pro1pm);
        var power = pro1pm.Switches[0].Power!.SensorId;

        await Connect(device,
            Notify(pro1pm.Id, """ "switch:0":{"id":0,"apower":1850.5,"current":8.1} """),
            Notify(pro1pm.Id, """ "switch:0":{"id":0,"aenergy":{"by_minute":[30500.1,30400.2,0],"minute_ts":1764590400,"total":120.5}} """),
            Notify(pro1pm.Id, """ "switch:0":{"id":0,"apower":0.3,"current":0.01} """));

        Assert.Equal([1850.5f, 0.3f], SentFor(power).Select(e => e.NumericValue));
    }

    [Fact]
    public async Task ButtonEvents_AreMatchedByInputId_AndEveryEventInTheMessageCounts()
    {
        var pro1pm = new Shelly1PMPro("Pracka", "shellypro1pm-test");
        var device = Register(pro1pm);

        await Connect(device, $$$"""
            {"src":"{{{pro1pm.Id}}}","dst":"conectify","method":"NotifyEvent","params":{"ts":1764590400.5,"events":[
              {"component":"input:1","id":1,"event":"single_push","ts":1764590400.4},
              {"component":"sys","event":"scheduled_restart","ts":1764590400.4},
              {"component":"input:0","id":0,"event":"long_push","ts":1764590400.5}]}}
            """);

        Assert.Equal(["single_push"], SentFor(pro1pm.DetachedInputs[1].SensorId).Select(e => e.Type));
        Assert.Equal(["long_push"], SentFor(pro1pm.DetachedInputs[0].SensorId).Select(e => e.Type));
        Assert.Equal(2, sent.Count);
    }

    [Fact]
    public async Task ButtonEvent_OnAnInputWithoutSensor_IsIgnored()
    {
        var pm = new ShellyPmG3("Lednicka", "shellypmminig3-test");
        var device = Register(pm);

        await Connect(device, $$$"""
            {"src":"{{{pm.Id}}}","method":"NotifyEvent","params":{"ts":1764590400.5,"events":[{"component":"input:0","id":0,"event":"single_push","ts":1764590400.4}]}}
            """);

        Assert.Empty(sent);
    }
}
