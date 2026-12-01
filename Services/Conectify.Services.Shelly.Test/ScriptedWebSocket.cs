using System.Net.WebSockets;
using System.Text;

namespace Conectify.Services.Shelly.Test;

/// <summary>Plays the given messages as if a device had sent them, then closes.</summary>
internal sealed class ScriptedWebSocket(params string[] messages) : WebSocket
{
    private readonly Queue<byte[]> inbound = new(messages.Select(Encoding.UTF8.GetBytes));
    private WebSocketState state = WebSocketState.Open;

    public List<string> Sent { get; } = [];

    public override WebSocketCloseStatus? CloseStatus => state == WebSocketState.Open ? null : WebSocketCloseStatus.NormalClosure;
    public override string? CloseStatusDescription => null;
    public override WebSocketState State => state;
    public override string? SubProtocol => null;

    public override void Abort() => state = WebSocketState.Aborted;

    public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
    {
        state = WebSocketState.Closed;
        return Task.CompletedTask;
    }

    public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        => CloseAsync(closeStatus, statusDescription, cancellationToken);

    public override void Dispose()
    {
    }

    public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
    {
        if (!inbound.TryDequeue(out var message))
        {
            return Task.FromResult(new WebSocketReceiveResult(0, WebSocketMessageType.Close, true, WebSocketCloseStatus.NormalClosure, null));
        }

        if (message.Length > buffer.Count)
        {
            throw new InvalidOperationException("Test message does not fit the receive buffer");
        }

        message.CopyTo(buffer.Array!, buffer.Offset);
        return Task.FromResult(new WebSocketReceiveResult(message.Length, WebSocketMessageType.Text, true));
    }

    public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
    {
        Sent.Add(Encoding.UTF8.GetString(buffer));
        return Task.CompletedTask;
    }
}
