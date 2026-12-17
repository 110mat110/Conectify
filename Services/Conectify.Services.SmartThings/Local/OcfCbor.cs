using System.Formats.Cbor;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Conectify.Services.SmartThings.Local;

/// <summary>
/// CBOR, the encoding of OCF representations, to and from <see cref="JsonNode"/> so the
/// air-conditioner mapping can work on a plain tree. Byte strings come back as hex text
/// (the mapping reads none of them) and tags are dropped.
/// </summary>
public static class OcfCbor
{
    public static JsonNode? Decode(ReadOnlyMemory<byte> data)
    {
        if (data.IsEmpty)
        {
            return null;
        }

        var reader = new CborReader(data, CborConformanceMode.Lax);
        return Read(reader);
    }

    public static byte[] Encode(JsonNode? node)
    {
        var writer = new CborWriter(CborConformanceMode.Lax);
        Write(writer, node);
        return writer.Encode();
    }

    private static JsonNode? Read(CborReader reader)
    {
        switch (reader.PeekState())
        {
            case CborReaderState.StartMap:
            {
                reader.ReadStartMap();
                var map = new JsonObject();
                while (reader.PeekState() != CborReaderState.EndMap)
                {
                    var key = Read(reader)?.ToString() ?? "null";
                    map[key] = Read(reader);
                }
                reader.ReadEndMap();
                return map;
            }
            case CborReaderState.StartArray:
            {
                reader.ReadStartArray();
                var array = new JsonArray();
                while (reader.PeekState() != CborReaderState.EndArray)
                {
                    array.Add(Read(reader));
                }
                reader.ReadEndArray();
                return array;
            }
            case CborReaderState.TextString:
            case CborReaderState.StartIndefiniteLengthTextString:
                return JsonValue.Create(reader.ReadTextString());
            case CborReaderState.ByteString:
            case CborReaderState.StartIndefiniteLengthByteString:
                return JsonValue.Create(Convert.ToHexString(reader.ReadByteString()));
            case CborReaderState.UnsignedInteger:
            case CborReaderState.NegativeInteger:
                return JsonValue.Create(reader.ReadInt64());
            case CborReaderState.HalfPrecisionFloat:
            case CborReaderState.SinglePrecisionFloat:
            case CborReaderState.DoublePrecisionFloat:
                return JsonValue.Create(reader.ReadDouble());
            case CborReaderState.Boolean:
                return JsonValue.Create(reader.ReadBoolean());
            case CborReaderState.Null:
                reader.ReadNull();
                return null;
            case CborReaderState.Tag:
                reader.ReadTag();
                return Read(reader);
            default:
                reader.SkipValue();
                return null;
        }
    }

    private static void Write(CborWriter writer, JsonNode? node)
    {
        switch (node)
        {
            case null:
                writer.WriteNull();
                break;
            case JsonObject map:
                writer.WriteStartMap(map.Count);
                foreach (var (key, value) in map)
                {
                    writer.WriteTextString(key);
                    Write(writer, value);
                }
                writer.WriteEndMap();
                break;
            case JsonArray array:
                writer.WriteStartArray(array.Count);
                foreach (var item in array)
                {
                    Write(writer, item);
                }
                writer.WriteEndArray();
                break;
            case JsonValue value:
                switch (value.GetValueKind())
                {
                    case JsonValueKind.String:
                        writer.WriteTextString(value.GetValue<string>());
                        break;
                    case JsonValueKind.True:
                        writer.WriteBoolean(true);
                        break;
                    case JsonValueKind.False:
                        writer.WriteBoolean(false);
                        break;
                    case JsonValueKind.Number when value.TryGetValue<long>(out var integer):
                        writer.WriteInt64(integer);
                        break;
                    case JsonValueKind.Number when value.TryGetValue<int>(out var small):
                        writer.WriteInt64(small);
                        break;
                    case JsonValueKind.Number:
                        writer.WriteDouble(double.Parse(value.ToJsonString(), CultureInfo.InvariantCulture));
                        break;
                    default:
                        writer.WriteNull();
                        break;
                }
                break;
        }
    }
}
