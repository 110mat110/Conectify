namespace Conectify.Services.SmartThings.Local;

/// <summary>One CoAP option (RFC 7252 §3.1): its number and its raw value.</summary>
public readonly record struct CoapOption(int Number, byte[] Value);

/// <summary>One CoAP message (RFC 7252 §3).</summary>
public sealed record CoapMessage(int Type, byte Code, ushort MessageId, byte[] Token, IReadOnlyList<CoapOption> Options, byte[] Payload)
{
    public bool IsSuccess => Code >> 5 == 2;

    public string CodeText => Coap.CodeText(Code);

    /// <summary>The first option with this number as an unsigned integer, or null when absent.</summary>
    public uint? UInt(int number)
    {
        foreach (var option in Options)
        {
            if (option.Number == number)
            {
                return Coap.ReadUInt(option.Value);
            }
        }
        return null;
    }
}

/// <summary>The few parts of RFC 7252 (CoAP) and RFC 7959 (Block2) the air conditioners need.</summary>
public static class Coap
{
    public const int Confirmable = 0, NonConfirmable = 1, Acknowledgement = 2, Reset = 3;

    public const byte Empty = 0x00, Get = 0x01, Post = 0x02;

    public const int OptionObserve = 6, OptionUriPath = 11, OptionContentFormat = 12, OptionUriQuery = 15, OptionAccept = 17, OptionBlock2 = 23;

    /// <summary>Content-Format / Accept value of application/cbor (RFC 7049).</summary>
    public const byte ContentFormatCbor = 60;

    public static string CodeText(byte code) => $"{code >> 5}.{code & 31:D2}";

    public static byte[] Encode(int type, byte code, ushort messageId, ReadOnlySpan<byte> token, IEnumerable<CoapOption> options, ReadOnlySpan<byte> payload = default)
    {
        if (token.Length > 8)
        {
            throw new ArgumentException("A CoAP token is at most 8 bytes.", nameof(token));
        }

        using var stream = new MemoryStream();
        stream.WriteByte((byte)(0x40 | (type << 4) | token.Length));
        stream.WriteByte(code);
        stream.WriteByte((byte)(messageId >> 8));
        stream.WriteByte((byte)messageId);
        stream.Write(token);

        var previous = 0;
        // OrderBy is stable, so repeated options (the Uri-Path segments) keep their order.
        foreach (var option in options.OrderBy(o => o.Number))
        {
            var (deltaNibble, deltaExtension) = Nibble(option.Number - previous);
            var (lengthNibble, lengthExtension) = Nibble(option.Value.Length);
            previous = option.Number;
            stream.WriteByte((byte)((deltaNibble << 4) | lengthNibble));
            stream.Write(deltaExtension);
            stream.Write(lengthExtension);
            stream.Write(option.Value);
        }

        if (!payload.IsEmpty)
        {
            stream.WriteByte(0xFF);
            stream.Write(payload);
        }
        return stream.ToArray();
    }

    public static CoapMessage Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] >> 6 != 1)
        {
            throw new FormatException("Not a CoAP version 1 message.");
        }

        var type = (data[0] >> 4) & 3;
        var tokenLength = data[0] & 0xF;
        if (tokenLength > 8 || data.Length < 4 + tokenLength)
        {
            throw new FormatException("Bad CoAP token length.");
        }

        var code = data[1];
        var messageId = (ushort)((data[2] << 8) | data[3]);
        var token = data.Slice(4, tokenLength).ToArray();
        var i = 4 + tokenLength;
        var options = new List<CoapOption>();
        var number = 0;
        byte[] payload = [];
        while (i < data.Length)
        {
            if (data[i] == 0xFF)
            {
                payload = data[(i + 1)..].ToArray();
                break;
            }

            var deltaNibble = data[i] >> 4;
            var lengthNibble = data[i] & 0xF;
            i++;
            number += Extended(data, ref i, deltaNibble);
            var length = Extended(data, ref i, lengthNibble);
            if (i + length > data.Length)
            {
                throw new FormatException("CoAP option runs past the end of the message.");
            }
            options.Add(new CoapOption(number, data.Slice(i, length).ToArray()));
            i += length;
        }
        return new CoapMessage(type, code, messageId, token, options, payload);
    }

    /// <summary>Block2 option value: NUM, the M (more) flag and SZX (block size 2^(SZX+4)).</summary>
    public static byte[] Block2(uint number, bool more, int szx) => EncodeUInt((number << 4) | (more ? 8u : 0u) | (uint)szx);

    public static (uint Number, bool More, int Szx) ParseBlock2(uint value) => (value >> 4, ((value >> 3) & 1) == 1, (int)(value & 7));

    /// <summary>The shortest big-endian encoding of an unsigned option value (zero is no bytes).</summary>
    public static byte[] EncodeUInt(uint value)
    {
        if (value == 0) return [];
        if (value < 0x100) return [(byte)value];
        if (value < 0x10000) return [(byte)(value >> 8), (byte)value];
        if (value < 0x1000000) return [(byte)(value >> 16), (byte)(value >> 8), (byte)value];
        return [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
    }

    public static uint ReadUInt(ReadOnlySpan<byte> value)
    {
        uint result = 0;
        foreach (var b in value)
        {
            result = (result << 8) | b;
        }
        return result;
    }

    private static (int Nibble, byte[] Extension) Nibble(int value) => value switch
    {
        < 13 => (value, []),
        < 269 => (13, [(byte)(value - 13)]),
        _ => (14, [(byte)((value - 269) >> 8), (byte)(value - 269)]),
    };

    private static int Extended(ReadOnlySpan<byte> data, ref int i, int nibble)
    {
        switch (nibble)
        {
            case 13:
                if (i >= data.Length) throw new FormatException("Truncated CoAP option.");
                return data[i++] + 13;
            case 14:
            {
                if (i + 1 >= data.Length) throw new FormatException("Truncated CoAP option.");
                var value = (data[i] << 8) | data[i + 1];
                i += 2;
                return value + 269;
            }
            case 15:
                throw new FormatException("Reserved CoAP option nibble.");
            default:
                return nibble;
        }
    }
}
