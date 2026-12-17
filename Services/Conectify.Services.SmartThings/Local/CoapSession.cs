using System.Security.Cryptography;
using System.Text;

namespace Conectify.Services.SmartThings.Local;

/// <summary>
/// CoAP over one DTLS session to one air conditioner: confirmable GET / POST, OBSERVE and ping,
/// with the quirks of Samsung's OCF stack built in. Blocking and single-threaded - its owner (one
/// <see cref="ApplianceWorker"/> thread) is the only caller.
///
/// Quirks, all seen on the hardware (AR60F09C1AWNEU, TP1X_RAC family):
/// <list type="bullet">
/// <item>Sends are paced at least 200 ms apart; faster bursts are dropped.</item>
/// <item>A representation over ~990 bytes does not fit the 1024-byte DTLS fragment limit, and the
///   unit kills the session instead of switching to blocks. A NON GET carrying Block2 NUM 0 with a
///   smaller SZX first stores that block size for the token (it draws no reply); the plain GET that
///   follows is then answered in blocks of that size.</item>
/// <item>A POST is sent once and not retransmitted: a repeated write can be applied twice.</item>
/// <item>OBSERVE notifications arrive as CON or NON, also in the middle of another exchange; they are
///   queued for <see cref="Next"/> and confirmables are acknowledged.</item>
/// </list>
/// </summary>
public sealed class CoapSession(Action<byte[]> send, Func<byte[], int, int> receive, int? primerSzx)
{
    private const int PacingMs = 200;
    private const int PrimerWaitMs = 300;
    private const int MaxBlocks = 128;

    private readonly Queue<CoapMessage> unsolicited = new();
    private readonly byte[] buffer = new byte[16384];
    private ushort messageId = (ushort)Random.Shared.Next(ushort.MaxValue);
    private long lastSend;

    /// <summary>When anything last arrived from the unit (Environment.TickCount64).</summary>
    public long LastHeard { get; private set; } = Environment.TickCount64;

    /// <summary>
    /// The largest Block2 SZX whose response (header, token, options and block) still fits the
    /// negotiated DTLS fragment limit; null when a full 1024-byte block fits or nothing was negotiated,
    /// so no primer is needed.
    /// </summary>
    public static int? PrimerSzx(int? fragmentLimit)
    {
        if (fragmentLimit is null)
        {
            return null;
        }

        for (var szx = 6; szx >= 0; szx--)
        {
            if ((1 << (szx + 4)) + 40 <= fragmentLimit)
            {
                return szx == 6 ? null : szx;
            }
        }
        throw new InvalidOperationException($"No Block2 size fits a {fragmentLimit}-byte fragment.");
    }

    public static string[] Segments(string href) => href.Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>A whole representation, reassembled from Block2 blocks when the unit sends it in parts.</summary>
    /// <exception cref="TimeoutException">The unit did not answer; the session is most likely dead.</exception>
    public CoapMessage Get(string href)
    {
        var token = RandomNumberGenerator.GetBytes(4);
        using var body = new MemoryStream();
        uint block = 0;
        var szx = primerSzx ?? 6;
        var stale = 0;
        while (true)
        {
            var options = PathOptions(href);
            options.Add(new CoapOption(Coap.OptionAccept, [Coap.ContentFormatCbor]));

            CoapMessage? response = null;
            if (block == 0 && primerSzx is int primer)
            {
                Pace();
                send(Coap.Encode(Coap.NonConfirmable, Coap.Get, ++messageId, token,
                    [.. options, new CoapOption(Coap.OptionBlock2, Coap.Block2(0, false, primer))]));
                // Usually silent; a unit that answers the NON straight away is taken at its word.
                response = WaitForToken(token, PrimerWaitMs);
            }
            if (block > 0)
            {
                options.Add(new CoapOption(Coap.OptionBlock2, Coap.Block2(block, false, szx)));
            }
            response ??= Exchange(Coap.Get, options, token);
            if (!response.IsSuccess)
            {
                return response;
            }

            if (response.UInt(Coap.OptionBlock2) is not uint value)
            {
                body.Write(response.Payload);
                return response with { Payload = body.ToArray() };
            }

            var (number, more, size) = Coap.ParseBlock2(value);
            if (number != block)
            {
                // A late answer to an earlier block: ask again for the one wanted.
                if (++stale > 5)
                {
                    throw new IOException($"GET {href}: the unit keeps sending block {number} instead of {block}.");
                }
                continue;
            }
            body.Write(response.Payload);
            szx = size;
            if (!more)
            {
                return response with { Payload = body.ToArray() };
            }
            if (++block > MaxBlocks)
            {
                throw new IOException($"GET {href}: more than {MaxBlocks} blocks.");
            }
        }
    }

    /// <summary>One confirmable POST with a CBOR body, sent once, waiting up to 8 s for the answer.</summary>
    public CoapMessage Post(string href, byte[] cbor)
    {
        var token = RandomNumberGenerator.GetBytes(4);
        var options = PathOptions(href);
        options.Add(new CoapOption(Coap.OptionContentFormat, [Coap.ContentFormatCbor]));
        options.Add(new CoapOption(Coap.OptionAccept, [Coap.ContentFormatCbor]));
        return Exchange(Coap.Post, options, token, cbor, attempts: 1, firstWaitMs: 8000);
    }

    /// <summary>
    /// OBSERVE register (Observe 0) or deregister (Observe 1) on the given token. Use 8-byte random
    /// tokens: a short one can collide with a relation the unit still holds from an earlier session
    /// and its notifications are then dropped in silence.
    /// </summary>
    public CoapMessage Observe(string href, byte[] token, bool register)
    {
        var options = PathOptions(href);
        options.Add(new CoapOption(Coap.OptionObserve, register ? [] : [1]));
        options.Add(new CoapOption(Coap.OptionAccept, [Coap.ContentFormatCbor]));
        return Exchange(Coap.Get, options, token, attempts: 2);
    }

    /// <summary>CoAP ping - an empty CON, which the unit answers with RST. Keeps the DTLS session and
    /// any NAT mapping in front of it alive, so the unit can keep pushing notifications.</summary>
    public void Ping()
    {
        Pace();
        send(Coap.Encode(Coap.Confirmable, Coap.Empty, ++messageId, [], []));
    }

    /// <summary>The next unsolicited message (a notification), acknowledging confirmables; null when
    /// nothing came within <paramref name="waitMs"/>.</summary>
    public CoapMessage? Next(int waitMs)
    {
        if (unsolicited.Count > 0)
        {
            return unsolicited.Dequeue();
        }

        var message = ReceiveOne(waitMs);
        if (message is null)
        {
            return null;
        }
        return message.Code != Coap.Empty && message.Type != Coap.Acknowledgement ? message : null;
    }

    private static List<CoapOption> PathOptions(string href) =>
        Segments(href).Select(segment => new CoapOption(Coap.OptionUriPath, Encoding.UTF8.GetBytes(segment))).ToList();

    private void Pace()
    {
        var wait = lastSend + PacingMs - Environment.TickCount64;
        if (wait > 0)
        {
            Thread.Sleep((int)wait);
        }
        lastSend = Environment.TickCount64;
    }

    /// <summary>One datagram, parsed; confirmables are acknowledged on the spot. Null on timeout or junk.</summary>
    private CoapMessage? ReceiveOne(int waitMs)
    {
        var length = receive(buffer, Math.Max(1, waitMs));
        if (length < 4)
        {
            return null;
        }

        LastHeard = Environment.TickCount64;
        CoapMessage message;
        try
        {
            message = Coap.Decode(buffer.AsSpan(0, length));
        }
        catch (FormatException)
        {
            return null;
        }

        if (message.Type == Coap.Confirmable && message.Code != Coap.Empty)
        {
            send(Coap.Encode(Coap.Acknowledgement, Coap.Empty, message.MessageId, [], []));
        }
        return message;
    }

    private CoapMessage? WaitForToken(byte[] token, int waitMs)
    {
        var deadline = Environment.TickCount64 + waitMs;
        while (true)
        {
            var left = deadline - Environment.TickCount64;
            if (left <= 0)
            {
                return null;
            }

            var message = ReceiveOne((int)left);
            if (message is null || message.Code == Coap.Empty)
            {
                continue;
            }
            if (message.Token.AsSpan().SequenceEqual(token))
            {
                return message;
            }
            if (message.Type != Coap.Acknowledgement)
            {
                unsolicited.Enqueue(message);
            }
        }
    }

    private CoapMessage Exchange(byte method, List<CoapOption> options, byte[] token, byte[]? payload = null, int attempts = 3, int firstWaitMs = 2000)
    {
        var id = ++messageId;
        var request = Coap.Encode(Coap.Confirmable, method, id, token, options, payload);
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            Pace();
            send(request);
            var deadline = Environment.TickCount64 + (long)firstWaitMs * (1 << attempt);
            var acknowledged = false;
            while (Environment.TickCount64 < deadline)
            {
                var message = ReceiveOne((int)Math.Max(1, deadline - Environment.TickCount64));
                if (message is null)
                {
                    continue;
                }

                if (message.Type == Coap.Acknowledgement && message.MessageId == id)
                {
                    if (message.Code == Coap.Empty)
                    {
                        // Empty ACK: the response follows separately.
                        acknowledged = true;
                        deadline = Environment.TickCount64 + 10_000;
                        continue;
                    }
                    if (message.Token.AsSpan().SequenceEqual(token))
                    {
                        return message;
                    }
                }

                if (message.Type is Coap.Confirmable or Coap.NonConfirmable && message.Code != Coap.Empty)
                {
                    if (message.Token.AsSpan().SequenceEqual(token))
                    {
                        return message;
                    }
                    unsolicited.Enqueue(message); // someone else's notification - kept for Next()
                }
            }
            if (acknowledged)
            {
                throw new TimeoutException("The separate CoAP response never arrived.");
            }
        }
        throw new TimeoutException($"No CoAP response after {attempts} attempt(s).");
    }
}
