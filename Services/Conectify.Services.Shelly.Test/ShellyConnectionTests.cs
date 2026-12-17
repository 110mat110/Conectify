using Conectify.Services.Library;
using Conectify.Services.Shelly.Models.Shelly;
using Conectify.Services.Shelly.Services;
using Conectify.Shared.Library.Models.Values;
using Conectify.Shared.Library.Models.Websocket;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net.WebSockets;

namespace Conectify.Services.Shelly.Test;

/// <summary>When a device counts as online - above all, that one which has gone away stops counting as such.</summary>
public class ShellyConnectionTests
{
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(15);

    private readonly WebsocketCache cache = new(new ServiceCollection().BuildServiceProvider());
    private readonly IServicesWebsocketClient client = A.Fake<IServicesWebsocketClient>();
    private readonly IConnectorService connector = A.Fake<IConnectorService>();
    private readonly List<WebsocketEvent> sent = [];

    public ShellyConnectionTests()
    {
        A.CallTo(() => client.SendMessageAsync(A<WebsocketEvent>._, A<CancellationToken>._))
            .Invokes((WebsocketEvent e, CancellationToken _) => { lock (sent) sent.Add(e); })
            .Returns(true);
        A.CallTo(() => connector.LoadLastValue(A<Guid>._, A<CancellationToken>._)).Returns((ApiEvent?)null);
    }

    private ShellyService Service() => new(null!, cache, client, connector, NullLogger<ShellyService>.Instance, null!);

    private ShellyDeviceCacheItem Connected(IShelly model, WebSocket socket)
    {
        var item = new ShellyDeviceCacheItem { ShellyId = model.Id, Shelly = model, WebSocket = socket };
        cache.Cache[model.Id] = item;
        return item;
    }

    private int SentCount()
    {
        lock (sent)
        {
            return sent.Count;
        }
    }

    private static string SwitchOn(string src) =>
        $$$$"""{"src":"{{{{src}}}}","dst":"conectify","method":"NotifyStatus","params":{"ts":1764590400.12,"switch:0":{"id":0,"output":true,"source":"button"}}}""";

    private static string FullStatus(string src) =>
        $$$$"""{"src":"{{{{src}}}}","dst":"conectify","method":"NotifyFullStatus","params":{"ts":1764590400.12,"switch:0":{"id":0,"output":true,"source":"init"}}}""";

    [Fact]
    public async Task DeviceThatGoesQuiet_IsShownOffline_OnceItMissesAPong()
    {
        using var connection = await LoopbackConnection.Open(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(500));
        var pro3 = new Shelly3Pro("Garaz", "shellypro3-test");
        var device = Connected(pro3, connection.Server);
        var receiving = Service().ReceiveMessages(connection.Server);

        // The device reports, then loses power: no close, nothing more on the wire, no pongs.
        await connection.Send(SwitchOn(pro3.Id));

        await receiving.WaitAsync(GiveUpAfter);
        Assert.False(device.IsOnline);
        Assert.Equal(1, SentCount());
        Assert.True(cache.Cache.ContainsKey(pro3.Id));
    }

    [Fact]
    public async Task DeviceThatAnswersPings_StaysOnline_EvenWhileAMessageTakesLongToProcess()
    {
        using var connection = await LoopbackConnection.Open(TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(1));
        var pro3 = new Shelly3Pro("Garaz", "shellypro3-test");
        var device = Connected(pro3, connection.Server);

        // The server is slow to answer - meanwhile the service reads nothing from the socket, and the pongs still
        // have to be seen, or a slow server would knock every device offline.
        A.CallTo(() => connector.LoadLastValue(A<Guid>._, A<CancellationToken>._))
            .ReturnsLazily(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(3));
                return (ApiEvent?)null;
            });

        var receiving = Service().ReceiveMessages(connection.Server);
        var reading = connection.KeepReading();
        await connection.Send(FullStatus(pro3.Id));

        var waited = TimeSpan.Zero;
        while (SentCount() == 0 && waited < GiveUpAfter)
        {
            await Task.Delay(100);
            waited += TimeSpan.FromMilliseconds(100);
        }

        Assert.Equal(1, SentCount());
        Assert.True(device.IsOnline);
        Assert.False(receiving.IsCompleted);

        // The device closes the connection the regular way.
        await connection.Device.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await receiving.WaitAsync(GiveUpAfter);
        await reading.WaitAsync(GiveUpAfter);
        Assert.False(device.IsOnline);
    }

    [Fact]
    public async Task CommandForAnOfflineDevice_LeavesItOnTheDashboard()
    {
        var pro3 = new Shelly3Pro("Garaz", "shellypro3-test");
        var socket = new ScriptedWebSocket(SwitchOn(pro3.Id));
        var device = Connected(pro3, socket);
        await Service().ReceiveMessages(socket);
        Assert.False(device.IsOnline);

        await Service().SendValueToShelly(new Database.Models.Values.Event
        {
            DestinationId = pro3.Switches[0].ActuatorId,
            NumericValue = 0,
        });

        Assert.Same(device, cache.Cache[pro3.Id]);
        Assert.Empty(socket.Sent);
    }
}
