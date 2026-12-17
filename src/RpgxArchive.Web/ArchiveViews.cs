using System.Text.Json;
using System.Text.RegularExpressions;
using RpgxArchive.Core;
using RpgxArchive.Core.Voices;
using static RpgxArchive.Web.GameData;

namespace RpgxArchive.Web;

public sealed partial class ArchiveViews
{
    private static readonly string[] ElementKeys =
        ["", "eUnitElement_Superhuman", "eUnitElement_Devilish", "eUnitElement_Spiritual", "eUnitElement_Natural", "eUnitElement_Science"];

    private static readonly string[] RarityNames = ["", "N", "R", "HR", "SR", "UR", "LR"];

    private static readonly Dictionary<long, string> StoryTypes = new()
    {
        [1] = "Main story",
        [2] = "Event story",
        [3] = "Raid event",
        [4] = "Map event",
        [5] = "Other",
        [6] = "Digest",
    };

    private static readonly string[] StatNames = ["hp", "sp", "atk", "def", "spd", "luck"];

    private readonly GameData _data;
    private readonly ImageIndex _images;
    private readonly AssetStore _store;
    private readonly ILookup<string, VoiceEntry> _unitVoices;
    private readonly Dictionary<string, string> _voiceLabels;
    private readonly Lazy<List<UnitSummary>> _units;
    private readonly Lazy<Dictionary<string, (string Static, string Animated)>> _sceneVersions;

    public ArchiveViews(Workspace workspace, GameData data, ImageIndex images, AssetStore store)
    {
        _data = data;
        _images = images;
        _store = store;

        var voices = File.Exists(workspace.VoiceIndexPath) ? VoiceIndex.Load(workspace.VoiceIndexPath) : [];
        _unitVoices = voices.Where(v => v.Kind == "unit").ToLookup(v => v.Owner, StringComparer.Ordinal);

        _voiceLabels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in data.Rows("GameClient", "Voices"))
        {
            var type = Str(row, "PathType").ToLowerInvariant();
            var index = Int(row, "PathIndex");
            if (index > 0)
            {
                _voiceLabels.TryAdd($"{type}_{index}", data.Text(Str(row, "Name")));
            }
            else if (type == "hom")
            {
                _voiceLabels.TryAdd("hom", data.Text(Str(row, "Name")));
            }
        }

        _units = new Lazy<List<UnitSummary>>(BuildUnits);
        _sceneVersions = new Lazy<Dictionary<string, (string Static, string Animated)>>(BuildSceneVersions);
    }

    public sealed record UnitSummary(
        string Id, long CharacterId, string Name, string? Romaji, string Title, long Element, string ElementName,
        long Rarity, string RarityName, string? Icon, string? Released, bool Limited,
        string? Portrait, IReadOnlyList<string> Traits, string Availability, IReadOnlyList<string> Themes,
        int? Year, bool HasSkin, bool HasAnimatedScene);

    private const long SharedCharacterId = 999;

    private static readonly (string Name, Regex Pattern)[] Themes =
    [
        ("New Year", new Regex("正月|新年|ニューイヤー|初詣|晴着|新春", RegexOptions.Compiled)),
        ("Valentine", new Regex("バレンタイン|チョコ", RegexOptions.Compiled)),
        ("White Day", new Regex("ホワイトデー", RegexOptions.Compiled)),
        ("Bunny", new Regex("バニー", RegexOptions.Compiled)),
        ("June Bride", new Regex("花嫁|ブライド|ウェディング", RegexOptions.Compiled)),
        ("Summer", new Regex("水着|夏|サマー|ビーチ", RegexOptions.Compiled)),
        ("Yukata", new Regex("浴衣", RegexOptions.Compiled)),
        ("Oct 10", new Regex("10月10日|１０月１０日", RegexOptions.Compiled)),
        ("Halloween", new Regex("ハロウィン", RegexOptions.Compiled)),
        ("Christmas", new Regex("クリスマス|サンタ|聖夜", RegexOptions.Compiled)),
        ("Maid", new Regex("メイド", RegexOptions.Compiled)),
    ];

    public string ElementName(long element) =>
        element > 0 && element < ElementKeys.Length ? _data.Text(ElementKeys[element]) : element.ToString();

    public static string RarityName(long rarity) =>
        rarity > 0 && rarity < RarityNames.Length ? RarityNames[rarity] : rarity.ToString();

    public object Summary(int assets, int bundles, long size) => new
    {
        assets,
        bundles,
        size,
        units = _units.Value.Count,
        cards = _data.Rows("GameEtc", "BattleArenas").Count(),
        runes = _data.Rows("GameUnit", "Runes").Count(),
        items = _data.Rows("GameItem", "Items").Count(),
        stories = _data.Rows("GameEtc", "LibraryInfos").Count(),
        tablesUpdated = _data.UpdatedAt,
        offline = _store.Offline,
        elements = Enumerable.Range(1, 5).Select(e => new { id = e, name = ElementName(e) }),
        rarities = Enumerable.Range(1, 6).Select(r => new { id = r, name = RarityName(r) }),
    };

    public IReadOnlyList<UnitSummary> Units() => _units.Value;

    private static string? RomajiName(string japanese, string? korean)
    {
        var romaji = Romaji.Name(japanese, korean);
        return romaji.Length > 0 ? romaji : null;
    }

    public (string Static, string Animated)? SceneVersions(string script) =>
        _sceneVersions.Value.TryGetValue(script, out var pair) ? pair : null;

    private Dictionary<string, (string Static, string Animated)> BuildSceneVersions()
    {
        var pairs = new Dictionary<string, (string Static, string Animated)>(StringComparer.OrdinalIgnoreCase);
        foreach (var scene in _data.Rows("GameUnit", "UnitScenes"))
        {
            var script = Str(scene, "script_file");
            var animated = Str(scene, "spine_script_file");
            if (script.Length == 0 || animated.Length == 0 || string.Equals(script, animated, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            pairs.TryAdd(script, (script, animated));
            pairs.TryAdd(animated, (script, animated));
        }

        return pairs;
    }

    public object? Unit(string rootId)
    {
        var forms = _data.Rows("GameUnit", "Units")
            .Where(u => Str(u, "root_unit_id") == rootId)
            .OrderBy(u => Int(u, "evolution_cnt"))
            .ToList();
        if (forms.Count == 0)
        {
            return null;
        }

        var summary = _units.Value.FirstOrDefault(u => u.Id == rootId);
        var detail = _data.Rows("GameUnit", "UnitDetails").FirstOrDefault(d => Str(d, "unit_id") == rootId);
        var hasDetail = detail.ValueKind == JsonValueKind.Object;

        var skillIds = forms
            .SelectMany(f => Enumerable.Range(1, 4).Select(i => Int(f, $"skill_{i}_id")))
            .Where(id => id > 0)
            .ToHashSet();
        var skills = _data.Rows("GameUnit", "UnitSkills")
            .Where(s => skillIds.Contains(Int(s, "unit_skill_id")))
            .GroupBy(s => Int(s, "unit_skill_id"))
            .ToDictionary(g => g.Key, g => g.OrderBy(s => Int(s, "skill_level")).ToList());

        var leaderIds = forms.Select(f => Int(f, "leader_skill_id")).Where(id => id > 0).ToHashSet();
        var leaders = _data.Rows("GameUnit", "UnitLeaderSkills")
            .Where(l => leaderIds.Contains(Int(l, "unit_leader_skill_id")))
            .ToDictionary(l => Int(l, "unit_leader_skill_id"));

        var graphicIds = forms.SelectMany(f => new[] { Str(f, "graphic_id"), Str(f, "r18_graphic_id") })
            .Where(g => g.Length > 0)
            .Distinct()
            .ToList();
        var images = graphicIds
            .SelectMany(g => _images.WithStemPrefix(g + "_").Concat(_images.WithStem(g)))
            .Where(p => !p.StartsWith("Image/Customize/", StringComparison.Ordinal))
            .Distinct()
            .OrderBy(p => ImageRank(p))
            .ThenBy(p => p, StringComparer.Ordinal)
            .Select(p => new { path = p, folder = p.Split('/')[^2], r18 = p.Contains("_r18", StringComparison.Ordinal) })
            .ToList();

        return new
        {
            id = rootId,
            name = summary?.Name,
            romaji = summary?.Romaji,
            title = summary?.Title,
            characterId = summary?.CharacterId,
            element = summary?.Element,
            elementName = summary?.ElementName,
            released = summary?.Released,
            limited = summary?.Limited,
            profile = hasDetail ? _data.Text(Str(detail, "profile")) : null,
            illustrator = hasDetail ? _data.Text(Str(detail, "illustrator")) : null,
            voiceActor = hasDetail ? _data.Text(Str(detail, "voice_actor")) : null,
            forms = forms.Select(f => new
            {
                id = Str(f, "unit_id"),
                evolution = Int(f, "evolution_cnt"),
                rarity = Int(f, "rarity"),
                rarityName = RarityName(Int(f, "rarity")),
                levelMax = Int(f, "level_max"),
                spCharge = Int(f, "sp_charge"),
                graphicId = Str(f, "graphic_id"),
                r18GraphicId = Str(f, "r18_graphic_id"),
                spineId = Str(f, "spine_id"),
                stats = StatNames.ToDictionary(s => s, s => new[] { Int(f, s + "_min"), Int(f, s + "_max") }),
                leaderSkill = leaders.TryGetValue(Int(f, "leader_skill_id"), out var leader)
                    ? new { name = _data.Text(Str(leader, "name")), detail = _data.Text(Str(leader, "detail")) }
                    : null,
                skills = Enumerable.Range(1, 4)
                    .Select(i => (Slot: i, Id: Int(f, $"skill_{i}_id"), CutIn: Int(f, $"skill_{i}_cutin_flg")))
                    .Where(s => s.Id > 0 && skills.ContainsKey(s.Id))
                    .Select(s => Skill(s.Slot, skills[s.Id], s.CutIn == 1)),
            }),
            traits = summary?.Traits,
            availability = summary?.Availability,
            themes = summary?.Themes,
            versions = _units.Value
                .Where(u => summary is not null && u.Id != rootId &&
                    ((u.CharacterId == summary.CharacterId && summary.CharacterId != SharedCharacterId) || u.Name == summary.Name))
                .OrderBy(u => u.Released ?? "", StringComparer.Ordinal)
                .ToList(),
            voices = hasDetail ? Voices(rootId, detail) : [],
            scenes = Scenes(rootId),
            images,
        };
    }

    public IEnumerable<object> Cards() =>
        _data.Rows("GameEtc", "BattleArenas").Select(c =>
        {
            var id = Str(c, "card_id");
            return (object)new
            {
                id,
                name = _data.Text(Str(c, "name")),
                title = _data.Text(Str(c, "w2_name")),
                union = Int(c, "union"),
                rarity = Int(c, "rarity"),
                rarityName = RarityName(Int(c, "rarity")),
                illustrator = _data.Text(Str(c, "illustrator")),
                voiceActor = _data.Text(Str(c, "voiceActor")),
                icon = _images.FirstExisting($"Image/Kar_r18/S/kar_{id}_r18_s.png") ?? _images.WithStemPrefix($"kar_{id}_").FirstOrDefault(),
            };
        });

    public object? Card(string id)
    {
        var card = _data.Rows("GameEtc", "BattleArenas").FirstOrDefault(c => Str(c, "card_id") == id);
        if (card.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var stills = _data.Rows("GameEtc", "BattleArenaStills")
            .Where(s => Str(s, "card_id") == id)
            .Select(s => new { script = Str(s, "script"), image = StillImage(Str(s, "graphic_id")) })
            .ToList();
        var scripts = new[] { Str(card, "scene_script1"), Str(card, "scene_script2") }
            .Concat(stills.Select(s => s.script))
            .Where(s => s.Length > 0)
            .Distinct()
            .ToList();

        return new
        {
            id,
            name = _data.Text(Str(card, "name")),
            title = _data.Text(Str(card, "w2_name")),
            union = Int(card, "union"),
            rarity = Int(card, "rarity"),
            rarityName = RarityName(Int(card, "rarity")),
            illustrator = _data.Text(Str(card, "illustrator")),
            voiceActor = _data.Text(Str(card, "voiceActor")),
            images = _images.WithStemPrefix($"kar_{id}_").Where(p => !p.StartsWith("Image/AdvStill/", StringComparison.Ordinal)).OrderBy(p => p),
            scenes = scripts.Select(script => new
            {
                script,
                stills = stills.Where(s => s.script == script && s.image is not null).Select(s => s.image),
            }),
            schedules = _data.Rows("GameEtc", "BattleArenaSchedules")
                .Where(s => Str(s, "card_id") == id)
                .Select(s => new { start = Date(Str(s, "period_start")), end = Date(Str(s, "period_end")) })
                .Distinct()
                .OrderBy(s => s.start),
        };
    }

    public IEnumerable<object> Runes()
    {
        var groupEffects = _data.Rows("GameUnit", "RuneGroupEffects")
            .GroupBy(e => Int(e, "rune_group_effect_id"))
            .ToDictionary(g => g.Key, g => _data.Text(Str(g.First(), "effect_description")));
        var groups = _data.Rows("GameUnit", "RuneGroups")
            .GroupBy(g => Int(g, "rune_group_id"))
            .ToDictionary(g => g.Key, g => (Condition: Int(g.First(), "effect_condision"), Effect: Int(g.First(), "rune_group_effect_id")));

        return _data.Rows("GameUnit", "Runes").Select(r =>
        {
            var graphic = Str(r, "graphic_id");
            groups.TryGetValue(Int(r, "rune_group_id"), out var group);
            return (object)new
            {
                id = Str(r, "rune_id"),
                name = _data.Text(Str(r, "name")),
                description = _data.Text(Str(r, "description")),
                rarity = Int(r, "rarity"),
                rarityName = RarityName(Int(r, "rarity")),
                type = Int(r, "rune_type"),
                series = Int(r, "series_id"),
                group = Int(r, "rune_group_id"),
                setCount = group.Condition,
                setEffect = groupEffects.GetValueOrDefault(group.Effect),
                icon = _images.FirstExisting($"Image/Rune/S/{graphic}_s.png"),
                image = _images.FirstExisting($"Image/Rune/BL/{graphic}_bl.png"),
            };
        });
    }

    public IEnumerable<object> Items() =>
        _data.Rows("GameItem", "Items").Select(i =>
        {
            var resource = Str(i, "resource_id");
            return (object)new
            {
                id = Str(i, "item_id"),
                name = _data.Text(Str(i, "name")),
                reading = Str(i, "read_name"),
                type = Str(i, "type"),
                description = _data.Text(Str(i, "description")),
                sellGold = Int(i, "sell_gold"),
                icon = _images.FirstExisting($"Image/Item/S/{resource}_s.png", $"Image/Item/SS/{resource}_ss.png"),
            };
        });

    public IEnumerable<object> Stories()
    {
        var events = EventPeriods();

        return _data.Rows("GameEtc", "LibraryInfos")
            .Select(l => (Row: l, Type: Int(l, "type"), Script: Str(l, "scenario")))
            .GroupBy(x => (x.Type, Key: GroupKey(x.Type, x.Script, _data.Text(Str(x.Row, "title")))))
            .Select(g =>
            {
                var episodes = g.OrderBy(x => Int(x.Row, "order")).ThenBy(x => Int(x.Row, "episode_id")).ToList();
                var first = episodes[0].Row;
                var banner = episodes.Select(e => Str(e.Row, "banner_id")).FirstOrDefault(b => b.Length > 0);
                events.TryGetValue(g.Key.Key, out var period);
                return new
                {
                    key = g.Key.Key,
                    type = g.Key.Type,
                    typeName = StoryTypes.GetValueOrDefault(g.Key.Type, g.Key.Type.ToString()),
                    title = _data.Text(Str(first, "title")),
                    released = Date(episodes.Select(e => Str(e.Row, "release_date")).Min() ?? ""),
                    banner = banner is null ? null : BannerImage(banner),
                    period,
                    episodes = episodes.Select(e => new
                    {
                        id = Int(e.Row, "library_id"),
                        episode = Int(e.Row, "episode_id"),
                        title = _data.Text(Str(e.Row, "title")),
                        script = e.Script,
                        released = Date(Str(e.Row, "release_date")),
                    }),
                };
            })
            .OrderBy(s => s.type)
            .ThenBy(s => s.released)
            .ThenBy(s => s.key, StringComparer.Ordinal)
            .Cast<object>();
    }

    private List<UnitSummary> BuildUnits()
    {
        var characters = _data.Rows("GameUnit", "Characters")
            .ToDictionary(c => Int(c, "character_id"), c => Str(c, "name"));
        var contents = _data.Rows("GameUnit", "ContentsInfoByUnits")
            .GroupBy(c => Str(c, "unit_id"))
            .ToDictionary(g => g.Key, g => g.First());
        var traits = _data.Rows("GameUnit", "UnitAttributes")
            .Where(a => Int(a, "is_display") == 1)
            .GroupBy(a => Str(a, "root_unit_id"))
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.OrderBy(a => Int(a, "order"))
                .Select(a => _data.Text($"Tbl_AttributeName_{Int(a, "attribute_id")}"))
                .Where(t => t.Length > 0)
                .Distinct()
                .ToList());
        var skins = _data.Rows("GameUnit", "UnitSkins").Select(s => Str(s, "root_unit_id")).ToHashSet(StringComparer.Ordinal);
        var animated = _data.Rows("GameUnit", "UnitScenes")
            .Where(s => Str(s, "spine_script_file").Length > 0)
            .Select(s => Str(s, "root_unit_id"))
            .ToHashSet(StringComparer.Ordinal);

        return _data.Rows("GameUnit", "Units")
            .GroupBy(u => Str(u, "root_unit_id"))
            .Where(g => g.Key.Length > 0)
            .Select(g =>
            {
                var forms = g.OrderBy(u => Int(u, "evolution_cnt")).ToList();
                var root = forms.FirstOrDefault(u => Str(u, "unit_id") == g.Key);
                if (root.ValueKind != JsonValueKind.Object)
                {
                    root = forms[0];
                }

                var top = forms[^1];
                var graphic = Str(root, "graphic_id");
                var nameKey = Str(root, "name");
                if (nameKey.Length == 0)
                {
                    characters.TryGetValue(Int(root, "character_id"), out nameKey);
                }

                contents.TryGetValue(g.Key, out var content);
                var hasContent = content.ValueKind == JsonValueKind.Object;
                var title = _data.Text(Str(root, "w2_name"));
                var themes = Themes.Where(t => t.Pattern.IsMatch(title)).Select(t => t.Name).ToList();
                if (Int(root, "version_flg") == 999)
                {
                    themes.Add("Collab");
                }

                var released = hasContent ? Date(Str(content, "release_at")) : null;
                var availability = !hasContent ? "Unknown" : Int(content, "limited_flg") switch
                {
                    0 => "Standard",
                    1 => "Limited",
                    2 => "Event",
                    _ => "Unknown",
                };

                return new UnitSummary(
                    g.Key,
                    Int(root, "character_id"),
                    _data.Text(nameKey),
                    RomajiName(_data.Text(nameKey), _data.TextKo(nameKey)),
                    _data.Text(Str(root, "w2_name")),
                    Int(root, "element"),
                    ElementName(Int(root, "element")),
                    Int(top, "rarity"),
                    RarityName(Int(top, "rarity")),
                    _images.FirstExisting($"Image/Chr/S/{graphic}_s.png", $"Image/Chr/M/{graphic}_m.png"),
                    released,
                    hasContent && Int(content, "limited_flg") == 1,
                    _images.FirstExisting($"Image/Chr/L/{graphic}_l_1.png", $"Image/Chr/L/{graphic}_l_2.png", $"Image/Chr/M/{graphic}_m.png"),
                    traits.GetValueOrDefault(g.Key, []),
                    availability,
                    themes,
                    released is { Length: >= 4 } && int.TryParse(released[..4], out var year) ? year : null,
                    skins.Contains(g.Key),
                    animated.Contains(g.Key));
            })
            .OrderBy(u => u.Id, StringComparer.Ordinal)
            .ToList();
    }

    private object Skill(int slot, List<JsonElement> levels, bool cutIn)
    {
        var max = levels[^1];
        return new
        {
            slot,
            id = Int(max, "unit_skill_id"),
            name = _data.Text(Str(max, "name")),
            detail = _data.Text(Str(max, "detail")),
            type = Int(max, "skill_type"),
            useSp = Int(max, "use_sp"),
            levels = levels.Count,
            cutIn,
        };
    }

    private IEnumerable<object> Voices(string rootId, JsonElement detail)
    {
        foreach (var voice in _unitVoices[rootId].OrderBy(v => VoiceRank(v.Slot)).ThenBy(v => v.Slot, StringComparer.Ordinal))
        {
            if (_store.IsKnownMissing(AssetSource.Cdn, voice.Path))
            {
                continue;
            }

            var (label, textColumn) = VoiceSlot(voice.Slot);
            yield return new
            {
                slot = voice.Slot,
                label,
                text = textColumn is null ? null : _data.Text(Str(detail, textColumn)),
                path = voice.Path,
                r18 = voice.Slot.Contains("r18", StringComparison.Ordinal),
                guess = voice.Guess,
            };
        }
    }

    private (string Label, string? TextColumn) VoiceSlot(string slot)
    {
        var home = HomeSlot().Match(slot);
        if (home.Success)
        {
            var line = home.Groups["line"].Value;
            var baseLabel = _voiceLabels.GetValueOrDefault("hom", "Home");
            return home.Groups["kind"].Value switch
            {
                "_r18" => ($"{baseLabel} {line} (R18)", $"voice{line}_r18_text"),
                "_v" => ($"{baseLabel} {line} (alt)", $"voice{line}_text"),
                _ => ($"{baseLabel} {line}", $"voice{line}_text"),
            };
        }

        if (slot == "new_1")
        {
            return (_voiceLabels.GetValueOrDefault(slot, slot), "voice_new_text");
        }

        return (_voiceLabels.GetValueOrDefault(slot, slot), null);
    }

    private IEnumerable<object> Scenes(string rootId)
    {
        var trust = _data.Rows("GameUnit", "UnitTrustRewards")
            .Where(t => Str(t, "root_unit_id") == rootId && Int(t, "unit_scene_id") > 0)
            .GroupBy(t => Int(t, "unit_scene_id"))
            .ToDictionary(g => g.Key, g => Int(g.First(), "need_trust"));
        var stills = _data.Rows("GameUnit", "UnitStills")
            .GroupBy(s => Int(s, "unit_scene_id"))
            .ToDictionary(g => g.Key, g => g.Select(s => Str(s, "graphic_id")).ToList());

        return _data.Rows("GameUnit", "UnitScenes")
            .Where(s => Str(s, "root_unit_id") == rootId)
            .OrderBy(s => Int(s, "unit_scene_id"))
            .Select(s =>
            {
                var id = Int(s, "unit_scene_id");
                return (object)new
                {
                    id,
                    script = Str(s, "script_file"),
                    spineScript = Str(s, "spine_script_file"),
                    detail = _data.Text(Str(s, "detail")),
                    trust = trust.TryGetValue(id, out var need) ? need : (long?)null,
                    stills = stills.GetValueOrDefault(id, []).Select(StillImage).Where(p => p is not null),
                };
            })
            .ToList();
    }

    private Dictionary<string, object> EventPeriods()
    {
        var periods = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var e in _data.Rows("GameBTEvent", "EventStorys"))
        {
            periods[$"es{Int(e, "chapter"):D3}"] = new
            {
                start = Date(Str(e, "period_start")),
                end = Date(Str(e, "period_end")),
                description = _data.Text(Str(e, "description")),
            };
        }

        foreach (var e in _data.Rows("GameBTEvent", "EventRaids"))
        {
            periods[$"er{Int(e, "chapter"):D3}"] = new
            {
                start = Date(Str(e, "period_start")),
                end = Date(Str(e, "period_end")),
                description = _data.Text(Str(e, "description")),
            };
        }

        return periods;
    }

    private string? StillImage(string graphicId) =>
        graphicId.Length == 0 ? null : _images.WithStem(graphicId).FirstOrDefault();

    private string? BannerImage(string bannerId) =>
        _images.FirstExisting($"Image/Banner/L/{bannerId}_l.png", $"Image/Banner/S/{bannerId}_s.png", $"Image/Banner/T/{bannerId}_t.png")
        ?? _images.WithStemPrefix(bannerId).FirstOrDefault();

    private static string GroupKey(long type, string script, string title)
    {
        var match = ScriptGroup().Match(script);
        return type is 5 || !match.Success ? $"{type}:{title}" : match.Groups[1].Value;
    }

    private static int ImageRank(string path) => path.Split('/')[^2] switch
    {
        "XL" => 0,
        "L" => 1,
        "LDiff" => 2,
        "M" => 3,
        "S" => 4,
        "Bt" => 5,
        "Gc" => 6,
        _ => 7,
    };

    private static int VoiceRank(string slot) => slot.Split('_')[0] switch
    {
        "new" => 0,
        "hom" => 1,
        "rdy" => 2,
        "wav" => 3,
        "atk" => 4,
        "msr" => 5,
        "dmg" => 6,
        "res" => 7,
        "evo" => 8,
        "lup" => 9,
        _ => 10,
    };

    [GeneratedRegex(@"^hom(?<kind>_r18|_v)?_(?<line>\d+)$")]
    private static partial Regex HomeSlot();

    [GeneratedRegex(@"^([a-z]+\d{2,4})_")]
    private static partial Regex ScriptGroup();
}
