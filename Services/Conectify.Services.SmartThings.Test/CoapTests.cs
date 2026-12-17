using System.Text;
using System.Text.Json.Nodes;
using Conectify.Services.SmartThings.Local;

namespace Conectify.Services.SmartThings.Test;

public class CoapTests
{
    [Fact]
    public void ItShallEncodeAGetAsRfc7252Says()
    {
        var bytes = Coap.Encode(Coap.Confirmable, Coap.Get, 0x1234, [1, 2, 3, 4],
        [
            new CoapOption(Coap.OptionAccept, [Coap.ContentFormatCbor]),
            new CoapOption(Coap.OptionUriPath, "power"u8.ToArray()),
            new CoapOption(Coap.OptionUriPath, "vs"u8.ToArray()),
            new CoapOption(Coap.OptionUriPath, "0"u8.ToArray()),
        ]);

        byte[] expected =
        [
            0x44, 0x01, 0x12, 0x34, 1, 2, 3, 4,      // ver 1, CON, TKL 4; GET; message id; token
            0xB5, .. "power"u8, 0x02, .. "vs"u8, 0x01, .. "0"u8, // Uri-Path (11), in order
            0x61, 0x3C,                               // Accept (17) = 60, application/cbor
        ];
        Assert.Equal(expected, bytes);
    }

    [Fact]
    public void ItShallRoundTripOptionsThatNeedExtendedDeltasAndLengths()
    {
        var longSegment = new string('x', 300);
        var bytes = Coap.Encode(Coap.NonConfirmable, Coap.Post, 7, [9],
        [
            new CoapOption(Coap.OptionUriPath, Encoding.UTF8.GetBytes(longSegment)),
            new CoapOption(Coap.OptionBlock2, Coap.Block2(70, true, 5)),
            new CoapOption(2049, [1]),
        ], [0xA0]);

        var message = Coap.Decode(bytes);

        Assert.Equal(Coap.NonConfirmable, message.Type);
        Assert.Equal(Coap.Post, message.Code);
        Assert.Equal(7, message.MessageId);
        Assert.Equal(new byte[] { 9 }, message.Token);
        Assert.Equal(longSegment, Encoding.UTF8.GetString(message.Options[0].Value));
        Assert.Equal((70u, true, 5), Coap.ParseBlock2(message.UInt(Coap.OptionBlock2)!.Value));
        Assert.Equal(2049, message.Options[2].Number);
        Assert.Equal(new byte[] { 0xA0 }, message.Payload);
    }

    [Theory]
    [InlineData(1024, 5)]   // what the units negotiate: 512-byte blocks
    [InlineData(512, 4)]
    [InlineData(4096, null)] // a full 1024-byte block fits
    [InlineData(null, null)]
    public void ItShallPickTheLargestBlockThatFitsTheFragmentLimit(int? limit, int? expected)
    {
        Assert.Equal(expected, CoapSession.PrimerSzx(limit));
    }

    [Fact]
    public void ItShallRefuseAMessageThatIsNotCoap()
    {
        Assert.Throws<FormatException>(() => Coap.Decode([0x00, 0x01]));
        Assert.Throws<FormatException>(() => Coap.Decode([0x44, 0x01, 0x00, 0x01, 0x01])); // token cut short
    }

    [Fact]
    public void ItShallRoundTripCbor()
    {
        var node = JsonNode.Parse("""{"a":"text","b":[1,-2,2.5,true,false,null],"c":{"d":"e"}}""");

        Assert.Equal(node!.ToJsonString(), OcfCbor.Decode(OcfCbor.Encode(node))!.ToJsonString());
    }
}
