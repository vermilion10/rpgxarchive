using System.Text.Json;
using System.Text.RegularExpressions;
using RpgxArchive.Core;

namespace RpgxArchive.Web;

public sealed partial class GameData : IDisposable
{
    private static readonly string[] TableNames = ["GameUnit", "GameEtc", "GameItem", "GameBTEvent", "GameClient"];

    private readonly Dictionary<string, JsonDocument> _tables = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Jp, string En, string Ko)> _strings = new(StringComparer.Ordinal);

    public GameData(Workspace workspace)
    {
        foreach (var name in TableNames)
        {
            var path = Path.Combine(workspace.TablesRoot, name + ".json");
            if (File.Exists(path))
            {
                using var stream = File.OpenRead(path);
                _tables[name] = JsonDocument.Parse(stream);
            }
        }

        var stringsPath = Path.Combine(workspace.TablesRoot, "String.json");
        if (File.Exists(stringsPath))
        {
            using var stream = File.OpenRead(stringsPath);
            using var strings = JsonDocument.Parse(stream);
            foreach (var row in strings.RootElement.GetProperty("Strings").EnumerateArray())
            {
                var id = Str(row, "ID");
                if (id.Length > 0)
                {
                    _strings[id] = (Str(row, "Text_JPN"), Str(row, "Text_ENG"), Str(row, "Text_KOR"));
                }
            }
        }

        UpdatedAt = File.Exists(stringsPath) ? File.GetLastWriteTimeUtc(stringsPath) : null;
    }

    public DateTime? UpdatedAt { get; }

    public bool IsLoaded => _tables.Count > 0;

    public IEnumerable<JsonElement> Rows(string table, string list)
    {
        if (_tables.TryGetValue(table, out var document)
            && document.RootElement.TryGetProperty(list, out var rows)
            && rows.ValueKind == JsonValueKind.Array)
        {
            return rows.EnumerateArray();
        }

        return [];
    }

    public string Text(string? key) => Resolve(key, english: false, depth: 0);

    public string? TextKo(string? key) =>
        !string.IsNullOrEmpty(key) && _strings.TryGetValue(key, out var entry) && entry.Ko.Length > 0 && !entry.Ko.Contains("[&", StringComparison.Ordinal)
            ? entry.Ko
            : null;

    public string? TextEn(string? key)
    {
        var english = Resolve(key, english: true, depth: 0);
        return english.Length == 0 || english == key ? null : english;
    }

    public void Dispose()
    {
        foreach (var document in _tables.Values)
        {
            document.Dispose();
        }
    }

    public static string Str(JsonElement row, string column) =>
        row.TryGetProperty(column, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() ?? "",
                JsonValueKind.Number => value.GetRawText(),
                _ => "",
            }
            : "";

    public static long Int(JsonElement row, string column) =>
        row.TryGetProperty(column, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out var parsed) ? parsed : 0;

    public static double Num(JsonElement row, string column) =>
        row.TryGetProperty(column, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;

    public static string? Date(string value) =>
        value.Length >= 12 && long.TryParse(value, out _)
            ? $"{value[..4]}-{value[4..6]}-{value[6..8]} {value[8..10]}:{value[10..12]}"
            : null;

    private string Resolve(string? key, bool english, int depth)
    {
        if (string.IsNullOrEmpty(key))
        {
            return "";
        }

        if (!_strings.TryGetValue(key, out var entry))
        {
            return key;
        }

        var text = english ? entry.En : entry.Jp;
        if (depth > 4 || !text.Contains("[&", StringComparison.Ordinal))
        {
            return text;
        }

        return Reference().Replace(text, match => Resolve(match.Groups[1].Value, english, depth + 1));
    }

    [GeneratedRegex(@"\[&([^\]]+)\]")]
    private static partial Regex Reference();
}
