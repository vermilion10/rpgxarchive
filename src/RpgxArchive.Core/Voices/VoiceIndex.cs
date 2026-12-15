using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using RpgxArchive.Core.Download;
using RpgxArchive.Core.Story;

namespace RpgxArchive.Core.Voices;

public sealed class VoiceEntry
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "";

    [JsonPropertyName("owner")]
    public string Owner { get; set; } = "";

    [JsonPropertyName("slot")]
    public string Slot { get; set; } = "";

    [JsonPropertyName("guess")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Guess { get; set; }

    public DownloadItem ToDownloadItem() => new(AssetSource.Cdn, Path, 0, "");
}

public static partial class VoiceIndex
{
    public const string Root = "DirectDownloadBundles/";

    private static readonly string[] ExtraSlots = ["flw", "lep", "ove", "shd"];
    private const int HomeLines = 7;
    private const int ExtraLines = 3;

    public static List<VoiceEntry> Build(Workspace workspace)
    {
        var entries = new List<VoiceEntry>();
        entries.AddRange(UnitVoices(workspace));
        entries.AddRange(StoryVoices(workspace));
        return entries
            .GroupBy(e => e.Path, StringComparer.Ordinal)
            .Select(g => g.OrderBy(e => e.Guess).First())
            .OrderBy(e => e.Path, StringComparer.Ordinal)
            .ToList();
    }

    public static void Save(string path, List<VoiceEntry> entries)
    {
        using var stream = File.Create(path);
        JsonSerializer.Serialize(stream, entries);
    }

    public static List<VoiceEntry> Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("No voice index yet; run refresh first.", path);
        }

        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<List<VoiceEntry>>(stream) ?? [];
    }

    public static string? StoryVoicePath(string voiceId)
    {
        var match = StoryVoiceId().Match(voiceId);
        if (!match.Success)
        {
            return null;
        }

        var folder = voiceId.EndsWith("_r18", StringComparison.Ordinal) ? "Adv/Voice_r18" : "Adv/Voice";
        return $"{Root}{folder}/{match.Groups["folder"].Value}/{voiceId}.ogg";
    }

    public static string UnitVoicePath(string unitId, string slot) =>
        $"{Root}Audio/Voice/{unitId}/{unitId}_{slot}.ogg";

    public static string UnitR18HomeVoicePath(string unitId, int line) =>
        $"{Root}Audio/Voice_r18/{unitId}_hom_r18_{line}.ogg";

    private static IEnumerable<VoiceEntry> UnitVoices(Workspace workspace)
    {
        var unitTable = ReadTable(workspace, "GameUnit");
        var clientTable = ReadTable(workspace, "GameClient");
        if (unitTable is null || clientTable is null)
        {
            yield break;
        }

        var slots = new List<string>();
        foreach (var voice in clientTable["Voices"]?.AsArray() ?? [])
        {
            if (voice?["IsDetailRef"]?.GetValue<long>() == 1)
            {
                continue;
            }

            var type = voice?["PathType"]?.GetValue<string>()?.ToLowerInvariant();
            var line = voice?["PathIndex"]?.GetValue<long>() ?? 0;
            if (!string.IsNullOrEmpty(type) && line > 0)
            {
                slots.Add($"{type}_{line}");
            }
        }

        slots = slots.Distinct().ToList();

        var details = (unitTable["UnitDetails"]?.AsArray() ?? [])
            .Where(d => d is not null)
            .GroupBy(d => d!["unit_id"]!.GetValue<string>())
            .ToDictionary(g => g.Key, g => g.First()!);

        var roots = (unitTable["Units"]?.AsArray() ?? [])
            .Select(u => u?["root_unit_id"]?.GetValue<string>())
            .Where(id => !string.IsNullOrEmpty(id))
            .Distinct()
            .Cast<string>();

        foreach (var unit in roots)
        {
            foreach (var slot in slots)
            {
                yield return new VoiceEntry { Path = UnitVoicePath(unit, slot), Kind = "unit", Owner = unit, Slot = slot };
            }

            foreach (var extra in ExtraSlots)
            {
                for (var line = 1; line <= ExtraLines; line++)
                {
                    yield return new VoiceEntry
                    {
                        Path = UnitVoicePath(unit, $"{extra}_{line}"), Kind = "unit", Owner = unit, Slot = $"{extra}_{line}", Guess = true,
                    };
                }
            }

            details.TryGetValue(unit, out var detail);
            for (var line = 1; line <= HomeLines; line++)
            {
                if (HasText(detail, $"voice{line}_text"))
                {
                    yield return new VoiceEntry { Path = UnitVoicePath(unit, $"hom_{line}"), Kind = "unit", Owner = unit, Slot = $"hom_{line}" };
                    yield return new VoiceEntry
                    {
                        Path = UnitVoicePath(unit, $"hom_v_{line}"), Kind = "unit", Owner = unit, Slot = $"hom_v_{line}", Guess = true,
                    };
                }

                if (HasText(detail, $"voice{line}_r18_text"))
                {
                    yield return new VoiceEntry
                    {
                        Path = UnitR18HomeVoicePath(unit, line), Kind = "unit", Owner = unit, Slot = $"hom_r18_{line}",
                    };
                }
            }
        }
    }

    private static IEnumerable<VoiceEntry> StoryVoices(Workspace workspace)
    {
        foreach (var (name, text) in ScenarioScripts.ReadAll(workspace))
        {
            foreach (Match match in VoiceCommand().Matches(text))
            {
                var voiceId = match.Groups["id"].Value;
                if (StoryVoicePath(voiceId) is { } path)
                {
                    yield return new VoiceEntry { Path = path, Kind = "story", Owner = name, Slot = voiceId };
                }
            }
        }
    }

    private static bool HasText(JsonNode? detail, string column) =>
        detail?[column] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0;

    private static JsonNode? ReadTable(Workspace workspace, string name)
    {
        var path = System.IO.Path.Combine(workspace.TablesRoot, name + ".json");
        if (!File.Exists(path))
        {
            return null;
        }

        using var stream = File.OpenRead(path);
        return JsonNode.Parse(stream);
    }

    [GeneratedRegex(@"<(?:BG_)?VOICE_PLAY>\s*(?<id>[A-Za-z0-9_\-]+)")]
    private static partial Regex VoiceCommand();

    [GeneratedRegex(@"^(?<folder>.+?)_\d{4}(?:_\d{2})?(?:_r18|_u\d+)?$")]
    private static partial Regex StoryVoiceId();
}
