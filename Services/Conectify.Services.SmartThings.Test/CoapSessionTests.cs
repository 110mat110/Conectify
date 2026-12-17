using Conectify.Services.SmartThings.Local;

namespace Conectify.Services.SmartThings.Test;

/// <summary>The session against a scripted unit that behaves like the TP1X_RAC boards.</summary>
public class CoapSessionTests
{
    private const byte Content = 0x45;  // 2.05
    private const byte Changed = 0x44;  // 2.04

    [Fact]
    public void ItShallPrimeTheBlockSizeAndReassembleALargeRepresentation()
    {
        var representation = Enumerable.Range(0, 1200).Select(i => (byte)i).ToArray();
        var unit = new FakeUnit();
        int? storedSzx = null;
        unit.Respond = request =>
        {
            var block2 = request.UInt(Coap.OptionBlock2);
            if (request.Type == Coap.NonConfirmable)
            {
                storedSzx = Coap.ParseBlock2(block2!.Value).Szx; // remembered, not answered
                return [];
            }

            var szx = storedSzx ?? 6;
            var size = 1 << (szx + 4);
            var number = block2 is uint value ? Coap.ParseBlock2(value).Number : 0;
            var offset = (int)number * size;
            var more = offset + size < representation.Length;
            var block = representation.AsSpan(offset, Math.Min(size, representation.Length - offset));
            return [Coap.Encode(Coap.Acknowledgement, Content, request.MessageId, request.Token,
                [new CoapOption(Coap.OptionBlock2, Coap.Block2(number, more, szx))], block)];
        };
        var session = new CoapSession(unit.Send, unit.Receive, CoapSession.PrimerSzx(1024));

        var response = session.Get("/oic/res");

        Assert.True(response.IsSuccess);
        Assert.Equal(representation, response.Payload);
        Assert.Equal(Coap.NonConfirmable, unit.Sent[0].Type);
        Assert.Equal((0u, false, 5), Coap.ParseBlock2(unit.Sent[0].UInt(Coap.OptionBlock2)!.Value));
        var gets = unit.Sent.Skip(1).ToList();
        Assert.Equal(3, gets.Count); // 512 + 512 + 176 bytes
        Assert.All(gets, x => Assert.Equal(Coap.Confirmable, x.Type));
        Assert.Null(gets[0].UInt(Coap.OptionBlock2));
        Assert.Equal(new uint[] { 1, 2 }, gets.Skip(1).Select(x => Coap.ParseBlock2(x.UInt(Coap.OptionBlock2)!.Value).Number));
    }

    [Fact]
    public void ItShallKeepANotificationThatArrivesInTheMiddleOfAnExchangeAndAcknowledgeIt()
    {
        var unit = new FakeUnit();
        byte[] observed = [1, 2, 3, 4, 5, 6, 7, 8];
        unit.Respond = request =>
        {
            if (request.Type != Coap.Confirmable || request.Code == Coap.Empty)
            {
                return []; // our ACK of the notification
            }
            return
            [
                Coap.Encode(Coap.Confirmable, Content, 0x0BAD, observed, [new CoapOption(Coap.OptionObserve, [7])], [0xA0]),
                Coap.Encode(Coap.Acknowledgement, Content, request.MessageId, request.Token, [], [0xA1]),
            ];
        };
        var session = new CoapSession(unit.Send, unit.Receive, primerSzx: null);

        var response = session.Get("/power/vs/0");
        var notification = session.Next(10);

        Assert.Equal(new byte[] { 0xA1 }, response.Payload);
        Assert.NotNull(notification);
        Assert.Equal(observed, notification.Token);
        Assert.Equal(7u, notification.UInt(Coap.OptionObserve));
        Assert.Contains(unit.Sent, x => x.Type == Coap.Acknowledgement && x.Code == Coap.Empty && x.MessageId == 0x0BAD);
    }

    [Fact]
    public void ItShallPostCborOnce()
    {
        var unit = new FakeUnit
        {
            Respond = request => [Coap.Encode(Coap.Acknowledgement, Changed, request.MessageId, request.Token, [], [])],
        };
        var session = new CoapSession(unit.Send, unit.Receive, CoapSession.PrimerSzx(1024));
        byte[] body = [0xA1, 0x61, 0x61, 0x61, 0x62];

        var response = session.Post("/power/vs/0", body);

        Assert.True(response.IsSuccess);
        var post = Assert.Single(unit.Sent);
        Assert.Equal(Coap.Confirmable, post.Type);
        Assert.Equal(Coap.Post, post.Code);
        Assert.Equal((uint)Coap.ContentFormatCbor, post.UInt(Coap.OptionContentFormat));
        Assert.Equal((uint)Coap.ContentFormatCbor, post.UInt(Coap.OptionAccept));
        Assert.Equal(new[] { "power", "vs", "0" }, post.Options.Where(x => x.Number == Coap.OptionUriPath).Select(x => System.Text.Encoding.UTF8.GetString(x.Value)));
        Assert.Equal(body, post.Payload);
    }

    [Fact]
    public void ItShallRegisterAndDeregisterAnObservation()
    {
        var unit = new FakeUnit
        {
            Respond = request => [Coap.Encode(Coap.Acknowledgement, Content, request.MessageId, request.Token, [new CoapOption(Coap.OptionObserve, [])], [])],
        };
        var session = new CoapSession(unit.Send, unit.Receive, primerSzx: null);
        byte[] token = [8, 7, 6, 5, 4, 3, 2, 1];

        session.Observe("/mode/vs/0", token, register: true);
        session.Observe("/mode/vs/0", token, register: false);

        Assert.Equal(0u, unit.Sent[0].UInt(Coap.OptionObserve));
        Assert.Equal(1u, unit.Sent[1].UInt(Coap.OptionObserve));
        Assert.All(unit.Sent, x => Assert.Equal(token, x.Token));
    }

    private sealed class FakeUnit
    {
        private readonly Queue<byte[]> inbox = new();

        public List<CoapMessage> Sent { get; } = [];

        public Func<CoapMessage, IEnumerable<byte[]>> Respond { get; set; } = _ => [];

        public void Send(byte[] datagram)
        {
            var message = Coap.Decode(datagram);
            Sent.Add(message);
            foreach (var reply in Respond(message))
            {
                inbox.Enqueue(reply);
            }
        }

        public int Receive(byte[] buffer, int waitMillis)
        {
            if (inbox.Count == 0)
            {
                Thread.Sleep(Math.Min(waitMillis, 5));
                return -1;
            }
            var datagram = inbox.Dequeue();
            datagram.CopyTo(buffer, 0);
            return datagram.Length;
        }
    }
}
