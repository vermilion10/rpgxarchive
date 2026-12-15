using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using RpgxArchive.Core;
using RpgxArchive.Core.Catalog;
using RpgxArchive.Core.Story;
using RpgxArchive.Core.Voices;

namespace RpgxArchive.Web;

public sealed record ExtractOptions(
    Workspace Workspace,
    Endpoints? Endpoints,
    string Target,
    IReadOnlyCollection<string> Sections,
    IReadOnlyList<string> Match,
    R18Mode R18,
    bool StoryVoices,
    int Concurrency);

public sealed class Extractor : IDisposable
{
    public static readonly string[] AllSections =
        ["units", "cards", "stories", "cg", "backgrounds", "music", "sounds", "spine", "items", "runes", "data"];

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    private static readonly HashSet<string> StageCommands = new(StringComparer.Ordinal)
    {
        "BG", "BG_OUT", "EV", "EV_OUT", "BGM_PLAY", "BGM_STOP", "SPINE", "SPINE_ANIMATOR", "SE_PLAY",
    };

    private readonly ExtractOptions _options;
    private readonly Action<string> _log;
    private readonly AssetCatalog _catalog;
    private readonly AssetStore _store;
    private readonly GameData _data;
    private readonly ArchiveViews _views;
    private readonly StageService _stage;
    private readonly string _scriptsRoot;
    private int _written;
    private int _skipped;
    private int _missing;

    public Extractor(ExtractOptions options, Action<string> log)
    {
        _options = options;
        _log = log;
        var workspace = options.Workspace;
        _catalog = AssetCatalog.Load(workspace.CatalogIndexPath);
        _store = new AssetStore(workspace, options.Endpoints, _catalog, log);
        _data = new GameData(workspace);
        _views = new ArchiveViews(workspace, _data, new ImageIndex(_catalog), _store);
        _stage = new StageService(_catalog, _store, log);
        _scriptsRoot = Path.Combine(ScenarioScripts.ScriptsRoot(workspace), "scenario");
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        foreach (var section in AllSections.Where(s => _options.Sections.Contains(s)))
        {
            _written = _skipped = _missing = 0;
            _log($"{section}:");
            var work = section switch
            {
                "units" => Units(),
                "cards" => Cards(),
                "stories" => Stories(),
                "cg" => Cgs(),
                "backgrounds" => Backgrounds(),
                "music" => Audio("bgm", "music"),
                "sounds" => Audio("se", "sounds"),
                "spine" => Spine(),
                "items" => Items(),
                "runes" => Runes(),
                "data" => DataFiles(),
                _ => [],
            };

            var done = 0;
            await Parallel.ForEachAsync(work, new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, _options.Concurrency),
                CancellationToken = cancellationToken,
            }, async (job, token) =>
            {
                try
                {
                    await job(token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Interlocked.Increment(ref _missing);
                    _log($"  error: {ex.Message}");
                }

                var count = Interlocked.Increment(ref done);
                if (count % 250 == 0)
                {
                    _log($"  {count} done");
                }
            });

            _store.SaveIndex();
            _log($"  {_written} written, {_skipped} already present, {_missing} unavailable");
        }

        _log($"Extracted to {Path.GetFullPath(_options.Target)}");
    }

    private List<Func<CancellationToken, Task>> Units()
    {
        var jobs = new List<Func<CancellationToken, Task>>();
        foreach (var unit in _views.Units().Where(u => Matches(u.Id, u.Name, u.NameEn, u.Title)))
        {
            jobs.Add(async token =>
            {
                if (_views.Unit(unit.Id) is not { } view)
                {
                    return;
                }

                var info = JsonSerializer.SerializeToElement(view, Json);
                var root = Section("units", $"{unit.Id} {unit.Name}");
                await WriteText(Path.Combine(root, "info.json"), JsonSerializer.Serialize(info, Json), token);
                await WriteText(Path.Combine(root, "profile.txt"), UnitProfile(info), token);

                foreach (var image in Array(info, "images"))
                {
                    var path = Str(image, "path");
                    if (Allowed(Bool(image, "r18")))
                    {
                        await Copy(await _store.ImagePngAsync(path, token), Path.Combine(root, "art", Str(image, "folder"), FileName(path)), token);
                    }
                }

                var voiceLines = new StringBuilder();
                foreach (var voice in Array(info, "voices"))
                {
                    if (!Allowed(Bool(voice, "r18")))
                    {
                        continue;
                    }

                    var path = Str(voice, "path");
                    var file = await _store.EnsureVoiceAsync(path, token);
                    if (file is null)
                    {
                        if (!Bool(voice, "guess"))
                        {
                            Interlocked.Increment(ref _missing);
                        }

                        continue;
                    }

                    await Copy(file, Path.Combine(root, "voices", FileName(path)), token);
                    voiceLines.Append(FileName(path)).Append('\t').Append(Str(voice, "label")).Append('\t')
                        .AppendLine(Str(voice, "text").ReplaceLineEndings(" "));
                }

                if (voiceLines.Length > 0)
                {
                    await WriteText(Path.Combine(root, "voices", "voices.txt"), voiceLines.ToString(), token);
                }

                foreach (var scene in Array(info, "scenes"))
                {
                    await SceneFiles(scene, Path.Combine(root, "scenes"), token);
                }
            });
        }

        return jobs;
    }

    private List<Func<CancellationToken, Task>> Cards()
    {
        if (!Allowed(true))
        {
            return [];
        }

        var jobs = new List<Func<CancellationToken, Task>>();
        foreach (var summary in _views.Cards().Select(c => JsonSerializer.SerializeToElement(c, Json)))
        {
            var id = Str(summary, "id");
            if (!Matches(id, Str(summary, "name"), Str(summary, "title"), Str(summary, "illustrator")))
            {
                continue;
            }

            jobs.Add(async token =>
            {
                if (_views.Card(id) is not { } view)
                {
                    return;
                }

                var info = JsonSerializer.SerializeToElement(view, Json);
                var root = Section("cards", $"{id} {Str(info, "name")}");
                await WriteText(Path.Combine(root, "info.json"), JsonSerializer.Serialize(info, Json), token);
                foreach (var image in Array(info, "images").Select(i => i.GetString() ?? ""))
                {
                    await Copy(await _store.ImagePngAsync(image, token), Path.Combine(root, "art", image.Split('/')[^2], FileName(image)), token);
                }

                foreach (var scene in Array(info, "scenes"))
                {
                    await SceneFiles(scene, Path.Combine(root, "scenes"), token);
                }
            });
        }

        return jobs;
    }

    private async Task SceneFiles(JsonElement scene, string folder, CancellationToken token)
    {
        var script = Str(scene, "script");
        if (script.Length == 0 || !Allowed(IsR18Name(script)))
        {
            return;
        }

        var parsed = await Transcript(script, Path.Combine(folder, $"{script}.txt"), token);
        await ScriptVoices(parsed, Path.Combine(folder, script), token);
        foreach (var still in Array(scene, "stills").Select(s => s.GetString() ?? "").Where(s => s.Length > 0))
        {
            await Copy(await _store.ImagePngAsync(still, token), Path.Combine(folder, FileName(still)), token);
        }
    }

    private List<Func<CancellationToken, Task>> Stories()
    {
        var jobs = new List<Func<CancellationToken, Task>>();
        foreach (var story in _views.Stories().Select(s => JsonSerializer.SerializeToElement(s, Json)))
        {
            var key = Str(story, "key");
            var title = Str(story, "title");
            var released = Str(story, "released");
            var folder = Path.Combine(
                Section("stories", Str(story, "typeName")),
                Safe($"{(released.Length >= 10 ? released[..10] + " " : "")}{key} {title}"));

            foreach (var episode in Array(story, "episodes"))
            {
                var script = Str(episode, "script");
                var episodeTitle = Str(episode, "title");
                if (script.Length == 0 || !Allowed(IsR18Name(script)) ||
                    !Matches(key, title, script, episodeTitle, Str(story, "typeName")))
                {
                    continue;
                }

                var number = episode.TryGetProperty("episode", out var n) && n.TryGetInt64(out var value) ? value : 0;
                jobs.Add(async token =>
                {
                    var name = Safe($"{number:D2} {script} {episodeTitle}".Trim());
                    var parsed = await Transcript(script, Path.Combine(folder, name + ".txt"), token);
                    await ScriptVoices(parsed, Path.Combine(folder, name), token);
                });
            }
        }

        return jobs;
    }

    private async Task ScriptVoices(ParsedScript? parsed, string folder, CancellationToken token)
    {
        if (!_options.StoryVoices || parsed is null)
        {
            return;
        }

        foreach (var voice in parsed.Messages.Select(m => m.Voice).OfType<string>().Distinct())
        {
            if (VoiceIndex.StoryVoicePath(voice) is not { } path)
            {
                continue;
            }

            var file = await _store.EnsureVoiceAsync(path, token);
            if (file is null)
            {
                Interlocked.Increment(ref _missing);
                continue;
            }

            await Copy(file, Path.Combine(folder, FileName(path)), token);
        }
    }

    private List<Func<CancellationToken, Task>> Cgs()
    {
        var firstScript = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(_scriptsRoot, "*.txt").Order(StringComparer.Ordinal))
        {
            var script = Path.GetFileNameWithoutExtension(path);
            foreach (var line in File.ReadLines(path))
            {
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("<EV>", StringComparison.Ordinal))
                {
                    var name = trimmed[4..].Split(',')[0].Trim();
                    if (name.Length > 0)
                    {
                        firstScript.TryAdd(name, script);
                    }
                }
            }
        }

        return firstScript
            .Where(e => Allowed(IsR18Name(e.Key) || IsR18Name(e.Value)) && Matches(e.Key, e.Value))
            .Select<KeyValuePair<string, string>, Func<CancellationToken, Task>>(e => async token =>
            {
                var target = Path.Combine(Section("cg", e.Value), Safe(e.Key) + ".png");
                if (File.Exists(target))
                {
                    Interlocked.Increment(ref _skipped);
                    return;
                }

                await Copy(await _stage.ImageAsync("ev", e.Key, token), target, token);
            })
            .ToList();
    }

    private List<Func<CancellationToken, Task>> Backgrounds() =>
        _catalog.Assets
            .Where(a => a.Type == "Texture2D" && a.Path.StartsWith("Adv/Bg/", StringComparison.OrdinalIgnoreCase))
            .Select(a => a.Path)
            .Distinct()
            .Where(p => Matches(Path.GetFileNameWithoutExtension(p)))
            .Select<string, Func<CancellationToken, Task>>(path => async token =>
            {
                var target = Path.Combine(_options.Target, "backgrounds", FileName(path));
                if (File.Exists(target))
                {
                    Interlocked.Increment(ref _skipped);
                    return;
                }

                await Copy(await _store.ImagePngAsync(path, token), target, token);
            })
            .ToList();

    private List<Func<CancellationToken, Task>> Audio(string kind, string folder) =>
        _stage.AudioNames(kind)
            .Where(n => Matches(n))
            .Select<string, Func<CancellationToken, Task>>(name => async token =>
            {
                var existing = Directory.Exists(Path.Combine(_options.Target, folder))
                    ? Directory.EnumerateFiles(Path.Combine(_options.Target, folder), Safe(name) + ".*").FirstOrDefault()
                    : null;
                if (existing is not null)
                {
                    Interlocked.Increment(ref _skipped);
                    return;
                }

                var audio = await _stage.AudioAsync(kind, name, token);
                await Copy(audio?.Path, audio is { } found
                    ? Path.Combine(_options.Target, folder, Safe(name) + Path.GetExtension(found.Path))
                    : null, token);
            })
            .ToList();

    private List<Func<CancellationToken, Task>> Spine()
    {
        if (!Allowed(true))
        {
            return [];
        }

        return _stage.SpineNames()
            .Where(n => Matches(n))
            .Select<string, Func<CancellationToken, Task>>(name => async token =>
            {
                var scene = await _stage.SpineAsync(name, token);
                if (scene is null || scene.Skeletons.Count == 0)
                {
                    return;
                }

                var folder = Section("spine", name);
                var atlas = await _store.TextAssetAsync(scene.Atlas, token);
                await WriteBytes(Path.Combine(folder, FileName(scene.Atlas)[..^".txt".Length]), atlas, token);
                foreach (var skeleton in scene.Skeletons)
                {
                    var target = Path.Combine(folder, FileName(skeleton)[..^".bytes".Length]);
                    if (File.Exists(target))
                    {
                        Interlocked.Increment(ref _skipped);
                        continue;
                    }

                    await WriteBytes(target, await _store.TextAssetAsync(skeleton, token), token);
                }

                foreach (var (page, path) in scene.Pages)
                {
                    await Copy(await _store.ImagePngAsync(path, token), Path.Combine(folder, page), token);
                }
            })
            .ToList();
    }

    private List<Func<CancellationToken, Task>> Items()
    {
        var items = _views.Items().Select(i => JsonSerializer.SerializeToElement(i, Json))
            .Where(i => Matches(Str(i, "id"), Str(i, "name"), Str(i, "type")))
            .ToList();
        var jobs = new List<Func<CancellationToken, Task>>
        {
            token => WriteText(Path.Combine(_options.Target, "items", "items.csv"), Csv(
                ["id", "name", "reading", "type", "description", "sell_gold", "icon"],
                items.Select(i => new[]
                {
                    Str(i, "id"), Str(i, "name"), Str(i, "reading"), Str(i, "type"), Str(i, "description"),
                    i.GetProperty("sellGold").ToString(), IconName(Str(i, "id"), Str(i, "icon")),
                })), token, bom: true),
        };

        jobs.AddRange(items.Where(i => Str(i, "icon").Length > 0).Select<JsonElement, Func<CancellationToken, Task>>(i => async token =>
            await CopyIcon(Str(i, "icon"), Path.Combine(_options.Target, "items", "icons", IconName(Str(i, "id"), Str(i, "icon"))), token)));
        return jobs;
    }

    private List<Func<CancellationToken, Task>> Runes()
    {
        var runes = _views.Runes().Select(r => JsonSerializer.SerializeToElement(r, Json))
            .Where(r => Matches(Str(r, "id"), Str(r, "name"), Str(r, "setEffect")))
            .ToList();
        string Image(JsonElement r) => Str(r, "image").Length > 0 ? Str(r, "image") : Str(r, "icon");
        var jobs = new List<Func<CancellationToken, Task>>
        {
            token => WriteText(Path.Combine(_options.Target, "runes", "runes.csv"), Csv(
                ["id", "name", "rarity", "slot", "set_count", "set_effect", "description", "image"],
                runes.Select(r => new[]
                {
                    Str(r, "id"), Str(r, "name"), Str(r, "rarityName"), r.GetProperty("type").ToString(),
                    r.GetProperty("setCount").ToString(), Str(r, "setEffect"), Str(r, "description"), IconName(Str(r, "id"), Image(r)),
                })), token, bom: true),
        };

        jobs.AddRange(runes.Where(r => Image(r).Length > 0).Select<JsonElement, Func<CancellationToken, Task>>(r => async token =>
            await CopyIcon(Image(r), Path.Combine(_options.Target, "runes", "images", IconName(Str(r, "id"), Image(r))), token)));
        return jobs;
    }

    private List<Func<CancellationToken, Task>> DataFiles()
    {
        var sources = new List<(string Source, string Target)>();
        if (Directory.Exists(_options.Workspace.TablesRoot))
        {
            sources.AddRange(Directory.EnumerateFiles(_options.Workspace.TablesRoot, "*.json")
                .Select(f => (f, Path.Combine(_options.Target, "data", "tables", Path.GetFileName(f)))));
        }

        var scriptsRoot = ScenarioScripts.ScriptsRoot(_options.Workspace);
        if (Directory.Exists(scriptsRoot))
        {
            sources.AddRange(Directory.EnumerateFiles(scriptsRoot, "*", SearchOption.AllDirectories)
                .Where(f => Allowed(IsR18Name(Path.GetFileName(f))))
                .Select(f => (f, Path.Combine(_options.Target, "data", "scripts", Path.GetRelativePath(scriptsRoot, f)))));
        }

        return sources
            .Where(s => Matches(Path.GetFileName(s.Source)))
            .Select<(string Source, string Target), Func<CancellationToken, Task>>(s => token =>
            {
                if (File.Exists(s.Target) && File.GetLastWriteTimeUtc(s.Target) >= File.GetLastWriteTimeUtc(s.Source))
                {
                    Interlocked.Increment(ref _skipped);
                    return Task.CompletedTask;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(s.Target)!);
                File.Copy(s.Source, s.Target, overwrite: true);
                Interlocked.Increment(ref _written);
                return Task.CompletedTask;
            })
            .ToList();
    }

    private async Task<ParsedScript?> Transcript(string script, string target, CancellationToken token)
    {
        var source = Path.Combine(_scriptsRoot, script + ".txt");
        if (!File.Exists(source))
        {
            Interlocked.Increment(ref _missing);
            return null;
        }

        var parsed = ScriptParser.Parse(script, await File.ReadAllTextAsync(source, Encoding.UTF8, token));
        var text = new StringBuilder();
        text.AppendLine(script);
        foreach (var note in parsed.Notes)
        {
            text.AppendLine(note);
        }

        text.AppendLine();
        foreach (var message in parsed.Messages)
        {
            var stage = message.Commands
                .Where(c => StageCommands.Contains(c.Name))
                .Select(c => c.Args.Count > 0 && !c.Name.EndsWith("_OUT", StringComparison.Ordinal) && c.Name != "BGM_STOP"
                    ? $"{c.Name} {c.Args[0].Trim()}"
                    : c.Name)
                .ToList();
            if (stage.Count > 0)
            {
                text.Append("  [").Append(string.Join(" · ", stage)).AppendLine("]");
            }

            if (string.IsNullOrWhiteSpace(message.Text))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(message.Speaker))
            {
                text.Append('【').Append(message.Speaker).Append('】');
            }

            text.Append(message.Text.ReplaceLineEndings(Environment.NewLine));
            if (message.Voice is not null)
            {
                text.Append("  <").Append(message.Voice).Append('>');
            }

            text.AppendLine();
        }

        await WriteText(target, text.ToString(), token);
        return parsed;
    }

    private static string UnitProfile(JsonElement info)
    {
        var text = new StringBuilder();
        text.AppendLine($"{Str(info, "title")} {Str(info, "name")}".Trim());
        if (Str(info, "nameEn").Length > 0)
        {
            text.AppendLine(Str(info, "nameEn"));
        }

        text.AppendLine();
        text.AppendLine($"Id: {Str(info, "id")}");
        text.AppendLine($"Element: {Str(info, "elementName")}");
        text.AppendLine($"Voice: {Str(info, "voiceActor")}");
        text.AppendLine($"Illustrator: {Str(info, "illustrator")}");
        text.AppendLine($"Released: {Str(info, "released")}");
        if (Str(info, "profile").Length > 0)
        {
            text.AppendLine().AppendLine(Str(info, "profile"));
        }

        foreach (var form in Array(info, "forms"))
        {
            text.AppendLine().AppendLine($"== {Str(form, "rarityName")} ({Str(form, "id")}), max level {form.GetProperty("levelMax")}");
            foreach (var stat in form.GetProperty("stats").EnumerateObject())
            {
                text.AppendLine($"  {stat.Name.ToUpperInvariant(),-4} {stat.Value[0],8} -> {stat.Value[1]}");
            }

            if (form.TryGetProperty("leaderSkill", out var leader) && leader.ValueKind == JsonValueKind.Object)
            {
                text.AppendLine($"  Leader: {Str(leader, "name")} - {Str(leader, "detail")}");
            }

            foreach (var skill in Array(form, "skills"))
            {
                text.AppendLine($"  Skill: {Str(skill, "name")} - {Str(skill, "detail")}");
            }
        }

        return text.ToString();
    }

    private async Task CopyIcon(string assetPath, string target, CancellationToken token)
    {
        if (File.Exists(target))
        {
            Interlocked.Increment(ref _skipped);
            return;
        }

        await Copy(await _store.ImagePngAsync(assetPath, token), target, token);
    }

    private async Task Copy(string? source, string? target, CancellationToken token)
    {
        if (source is null || target is null)
        {
            Interlocked.Increment(ref _missing);
            return;
        }

        if (File.Exists(target) && new FileInfo(target).Length == new FileInfo(source).Length)
        {
            Interlocked.Increment(ref _skipped);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await using (var input = File.OpenRead(source))
        await using (var output = File.Create(target + ".part"))
        {
            await input.CopyToAsync(output, token);
        }

        File.Move(target + ".part", target, overwrite: true);
        Interlocked.Increment(ref _written);
    }

    private async Task WriteText(string target, string text, CancellationToken token, bool bom = false)
    {
        var bytes = (bom ? Encoding.UTF8.GetPreamble() : []).Concat(Encoding.UTF8.GetBytes(text)).ToArray();
        await WriteBytes(target, bytes, token);
    }

    private async Task WriteBytes(string target, byte[]? bytes, CancellationToken token)
    {
        if (bytes is null)
        {
            Interlocked.Increment(ref _missing);
            return;
        }

        if (File.Exists(target) && new FileInfo(target).Length == bytes.Length && (await File.ReadAllBytesAsync(target, token)).AsSpan().SequenceEqual(bytes))
        {
            Interlocked.Increment(ref _skipped);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await File.WriteAllBytesAsync(target, bytes, token);
        Interlocked.Increment(ref _written);
    }

    private string Section(string section, string name) => Path.Combine(_options.Target, section, Safe(name));

    private bool Allowed(bool isR18) => _options.R18 switch
    {
        R18Mode.Exclude => !isR18,
        R18Mode.Only => isR18,
        _ => true,
    };

    private bool Matches(params string?[] fields) =>
        _options.Match.Count == 0 ||
        _options.Match.All(term => fields.Any(f => f?.Contains(term, StringComparison.OrdinalIgnoreCase) == true));

    private static bool IsR18Name(string name) => name.Contains("_r18", StringComparison.OrdinalIgnoreCase);

    private static string IconName(string id, string assetPath) =>
        assetPath.Length == 0 ? "" : Safe(id) + Path.GetExtension(assetPath);

    private static string FileName(string assetPath) => assetPath[(assetPath.LastIndexOf('/') + 1)..];

    private static string Csv(string[] header, IEnumerable<string[]> rows)
    {
        static string Cell(string value) =>
            value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;

        var text = new StringBuilder();
        text.AppendLine(string.Join(',', header.Select(Cell)));
        foreach (var row in rows)
        {
            text.AppendLine(string.Join(',', row.Select(Cell)));
        }

        return text.ToString();
    }

    private static string Safe(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (cleaned.Length > 90)
        {
            cleaned = cleaned[..90].TrimEnd('.', ' ');
        }

        return cleaned.Length == 0 ? "_" : cleaned;
    }

    private static string Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString()
            : "";

    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static IEnumerable<JsonElement> Array(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

    public void Dispose()
    {
        _store.Dispose();
        _data.Dispose();
    }
}
