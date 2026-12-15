using System.Text.Json.Nodes;
using MessagePack;

namespace RpgxArchive.Core.Tables;

public static class MessagePackJson
{
    public static JsonNode? Read(ReadOnlyMemory<byte> bytes)
    {
        var reader = new MessagePackReader(bytes);
        return ReadValue(ref reader);
    }

    private static JsonNode? ReadValue(ref MessagePackReader reader)
    {
        switch (reader.NextMessagePackType)
        {
            case MessagePackType.Nil:
                reader.TryReadNil();
                return null;

            case MessagePackType.Boolean:
                return JsonValue.Create(reader.ReadBoolean());

            case MessagePackType.Integer:
                return reader.TryPeek(out var integerCode) && integerCode == MessagePackCode.UInt64
                    ? JsonValue.Create(reader.ReadUInt64())
                    : JsonValue.Create(reader.ReadInt64());

            case MessagePackType.Float:
                return reader.TryPeek(out var floatCode) && floatCode == MessagePackCode.Float32
                    ? JsonValue.Create(reader.ReadSingle())
                    : JsonValue.Create(reader.ReadDouble());

            case MessagePackType.String:
                return JsonValue.Create(reader.ReadString());

            case MessagePackType.Binary:
                return JsonValue.Create(Convert.ToBase64String(reader.ReadBinary()));

            case MessagePackType.Array:
            {
                var count = reader.ReadArrayHeader();
                var array = new JsonArray();
                for (var i = 0; i < count; i++)
                {
                    array.Add(ReadValue(ref reader));
                }

                return array;
            }

            case MessagePackType.Map:
            {
                var count = reader.ReadMapHeader();
                var map = new JsonObject();
                for (var i = 0; i < count; i++)
                {
                    var key = ReadValue(ref reader)?.ToString() ?? "";
                    map[key] = ReadValue(ref reader);
                }

                return map;
            }

            case MessagePackType.Extension:
            {
                var (typeCode, length) = reader.ReadExtHeader();
                return JsonValue.Create($"ext:{typeCode}:{Convert.ToBase64String(reader.ReadRaw(length))}");
            }

            default:
                reader.Skip();
                return null;
        }
    }
}
