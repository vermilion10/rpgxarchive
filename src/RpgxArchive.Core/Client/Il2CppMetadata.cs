using System.Buffers.Binary;
using System.Text;

namespace RpgxArchive.Core.Client;

public sealed class Il2CppMetadata
{
    private const uint Sanity = 0xFAB11BAF;
    private const int FieldDefinitionSize = 12;
    private const int TypeDefinitionSize = 88;

    private const int StringSection = 2;
    private const int FieldSection = 11;
    private const int NestedTypeSection = 15;
    private const int TypeDefinitionSection = 19;

    private readonly byte[] _data;
    private readonly (int Offset, int Size)[] _sections;
    private readonly Dictionary<int, int> _declaringType = [];

    public Il2CppMetadata(byte[] data)
    {
        _data = data;

        if (ReadUInt(0) != Sanity)
        {
            throw new InvalidDataException("Not an IL2CPP global-metadata file.");
        }

        Version = ReadInt(4);
        if (Version < 29)
        {
            throw new NotSupportedException($"IL2CPP metadata v{Version} is older than this reader supports (29+).");
        }

        _sections = new (int, int)[32];
        for (var i = 0; i < _sections.Length; i++)
        {
            _sections[i] = (ReadInt(8 + i * 8), ReadInt(12 + i * 8));
        }

        var typeSection = _sections[TypeDefinitionSection];
        if (typeSection.Size % TypeDefinitionSize != 0)
        {
            throw new NotSupportedException($"Unexpected type definition layout in metadata v{Version}.");
        }

        TypeCount = typeSection.Size / TypeDefinitionSize;
        for (var type = 0; type < TypeCount; type++)
        {
            foreach (var nested in NestedTypes(type))
            {
                _declaringType[nested] = type;
            }
        }
    }

    public int Version { get; }

    public int TypeCount { get; }

    public static Il2CppMetadata Load(string path) => new(File.ReadAllBytes(path));

    public string TypeName(int type) => String(TypeInt(type, 0));

    public int? DeclaringType(int type) => _declaringType.TryGetValue(type, out var parent) ? parent : null;

    public string FullName(int type)
    {
        var parts = new List<string>();
        for (int? current = type; current is { } t; current = DeclaringType(t))
        {
            parts.Add(TypeName(t));
        }

        parts.Reverse();
        return string.Join('+', parts);
    }

    public IEnumerable<int> FindTopLevelTypes(string name)
    {
        for (var type = 0; type < TypeCount; type++)
        {
            if (DeclaringType(type) is null && TypeName(type) == name)
            {
                yield return type;
            }
        }
    }

    public IReadOnlyList<string> FieldNames(int type)
    {
        var start = TypeInt(type, 8);
        var count = TypeUShort(type, 2);
        var names = new List<string>(count);
        var section = _sections[FieldSection].Offset;

        for (var i = 0; i < count; i++)
        {
            names.Add(String(ReadInt(section + (start + i) * FieldDefinitionSize)));
        }

        return names;
    }

    public IReadOnlyList<int> NestedTypes(int type)
    {
        var start = TypeInt(type, 12);
        var count = TypeUShort(type, 4);
        var section = _sections[NestedTypeSection].Offset;
        var nested = new int[count];

        for (var i = 0; i < count; i++)
        {
            nested[i] = ReadInt(section + (start + i) * 4);
        }

        return nested;
    }

    private int TypeInt(int type, int index) =>
        ReadInt(_sections[TypeDefinitionSection].Offset + type * TypeDefinitionSize + index * 4);

    private ushort TypeUShort(int type, int index) =>
        BinaryPrimitives.ReadUInt16LittleEndian(
            _data.AsSpan(_sections[TypeDefinitionSection].Offset + type * TypeDefinitionSize + 64 + index * 2));

    private string String(int index)
    {
        var start = _sections[StringSection].Offset + index;
        var end = Array.IndexOf(_data, (byte)0, start);
        return Encoding.UTF8.GetString(_data, start, end - start);
    }

    private int ReadInt(int offset) => BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(offset));

    private uint ReadUInt(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(offset));
}
