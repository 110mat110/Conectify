using Conectify.Services.Shelly.Services;
using Microsoft.AspNetCore.Mvc;

namespace Conectify.Services.Shelly.Controllers;
[Route("api/[controller]")]
[ApiController]
public class WebsocketController(IShellyService shellyService) : ControllerBase
{
    /// <summary>
    /// A device that loses power (or its wifi) does not close its socket - it just goes quiet, and nothing tells the
    /// server: the socket would stay open, and the device online, for good. So the device is pinged, and a socket
    /// whose pong does not come back in time is aborted. That ends its receive loop and the device shows offline,
    /// at most about ten minutes after it went away. Shelly firmware answers pings on its own.
    /// </summary>
    public static readonly TimeSpan KeepAliveInterval = TimeSpan.FromMinutes(10);

    /// <summary>How long the pong to a ping may take - on the LAN it comes back within milliseconds.</summary>
    public static readonly TimeSpan KeepAliveTimeout = TimeSpan.FromSeconds(30);

    [HttpGet("/ws")]
    public async Task Get(CancellationToken cancellationToken)
    {
        if (HttpContext.WebSockets.IsWebSocketRequest)
        {
            // The device dials in, so its LAN address is right here - it is what the dashboard
            // links to until the device reports its own wifi.sta_ip.
            var remote = HttpContext.Connection.RemoteIpAddress;
            if (remote is not null && remote.IsIPv4MappedToIPv6)
            {
                remote = remote.MapToIPv4();
            }

            using var webSocket = await HttpContext.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext
            {
                KeepAliveInterval = KeepAliveInterval,
                KeepAliveTimeout = KeepAliveTimeout,
            });
            await shellyService.ReceiveMessages(webSocket, remote?.ToString(), cancellationToken);
        }
        else
        {
            HttpContext.Response.StatusCode = 400;
        }
    }
}
