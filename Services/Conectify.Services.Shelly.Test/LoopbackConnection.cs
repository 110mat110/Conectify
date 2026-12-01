using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;

namespace Conectify.Services.Shelly.Test;

/// <summary>
/// A real websocket over a real TCP connection on this machine: <see cref="Server"/> is the service's end, set up the
/// way the controller accepts a device, <see cref="Device"/> the device's. A device that stops reading answers no
/// pings - just like one that has lost power.
/// </summary>
internal sealed class LoopbackConnection : IDisposable
{
    private readonly TcpClient deviceClient;
    private readonly TcpClient serverClient;

    private LoopbackConnection(TcpClient deviceClient, TcpClient serverClient, TimeSpan keepAliveInterval, TimeSpan keepAliveTimeout)
    {
        this.deviceClient = deviceClient;
        this.serverClient = serverClient;

        Server = WebSocket.CreateFromStream(serverClient.GetStream(), new WebSocketCreationOptions
        {
            IsServer = true,
            KeepAliveInterval = keepAliveInterval,
            KeepAliveTimeout = keepAliveTimeout,
        });

        Device = WebSocket.CreateFromStream(deviceClient.GetStream(), new WebSocketCreationOptions
        {
            IsServer = false,
            KeepAliveInterval = Timeout.InfiniteTimeSpan,
        });
    }

    public WebSocket Server { get; }

    public WebSocket Device { get; }

    public static async Task<LoopbackConnection> Open(TimeSpan keepAliveInterval, TimeSpan keepAliveTimeout)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var deviceClient = new TcpClient();
            var accepting = listener.AcceptTcpClientAsync();
            await deviceClient.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            var serverClient = await accepting;

            return new LoopbackConnection(deviceClient, serverClient, keepAliveInterval, keepAliveTimeout);
        }
        finally
        {
            listener.Stop();
        }
    }

    public Task Send(string message) =>
        Device.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, CancellationToken.None);

    /// <summary>The device keeps reading - and so answers every ping - until the connection closes.</summary>
    public async Task KeepReading()
    {
        var buffer = new byte[4096];
        try
        {
            while (Device.State is WebSocketState.Open or WebSocketState.CloseSent)
            {
                var result = await Device.ReceiveAsync(buffer, CancellationToken.None);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }
            }
        }
        catch (WebSocketException)
        {
            // the server dropped the connection
        }
    }

    public void Dispose()
    {
        Device.Dispose();
        Server.Dispose();
        deviceClient.Dispose();
        serverClient.Dispose();
    }
}
