using System.Text.Json;
using System.Text.Json.Serialization;

namespace RpgxArchive.Core.Catalog;

public sealed class BundleEntry
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("source")]
    public AssetSource Source { get; set; }

    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    [JsonPropertyName("group")]
    public string Group { get; set; } = "";

    [JsonPropertyName("category")]
    public string Category { get; set; } = "";

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("hash")]
    public string Hash { get; set; } = "";

    [JsonIgnore]
    public bool IsR18 => Group == "R18";
}

public sealed class AssetEntry
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    [JsonPropertyName("type")]
    public string Type { get; set; } = "";

    [JsonPropertyName("bundle")]
    public int Bundle { get; set; }

    [JsonPropertyName("deps")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? Dependencies { get; set; }
}

public sealed class AssetCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private Dictionary<string, List<AssetEntry>>? _byPath;

    [JsonPropertyName("catalogs")]
    public Dictionary<string, string> CatalogHashes { get; set; } = [];

    [JsonPropertyName("bundles")]
    public List<BundleEntry> Bundles { get; set; } = [];

    [JsonPropertyName("assets")]
    public List<AssetEntry> Assets { get; set; } = [];

    [JsonIgnore]
    public long TotalSize => Bundles.Sum(b => b.Size);

    public IReadOnlyList<AssetEntry> Find(string path)
    {
        _byPath ??= Assets
            .GroupBy(a => a.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        return _byPath.TryGetValue(path, out var entries) ? entries : [];
    }

    public ILookup<int, AssetEntry> AssetsByBundle() => Assets.ToLookup(a => a.Bundle);

    public static AssetCatalog Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("No catalog index yet; run refresh first.", path);
        }

        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<AssetCatalog>(stream, JsonOptions)
            ?? throw new InvalidDataException($"Empty catalog index: {path}");
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        var temporary = path + ".tmp";
        using (var stream = File.Create(temporary))
        {
            JsonSerializer.Serialize(stream, this, JsonOptions);
        }

        File.Move(temporary, path, overwrite: true);
    }
}
