using System.Collections.Concurrent;
using RpgxArchive.Core.Catalog;
using RpgxArchive.Core.Unity;

namespace RpgxArchive.Web;

public sealed record SpineScene(string Name, string Atlas, IReadOnlyList<string> Skeletons, IReadOnlyDictionary<string, string> Pages, bool R18);

public sealed class StageService
{
    private static readonly Dictionary<string, string[]> ImageRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bg"] = ["Adv/Bg/"],
        ["ev"] = ["Adv/Ev/", "Adv/Ev_r18/"],
        ["actor"] = ["Adv/Chr/", "Adv/Chr_r18/"],
        ["transition"] = ["Adv/Transition/"],
    };

    private static readonly Dictionary<string, string> AudioRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bgm"] = "Adv/Bgm/",
        ["se"] = "Adv/Se/",
    };

    private readonly AssetCatalog _catalog;
    private readonly AssetStore _store;
    private readonly Action<string> _log;
    private readonly Dictionary<string, Dictionary<string, AssetEntry>> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, int>> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AssetEntry> _audio = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _spineAtlases = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);

    public StageService(AssetCatalog catalog, AssetStore store, Action<string> log)
    {
        _catalog = catalog;
        _store = store;
        _log = log;

        foreach (var (kind, roots) in ImageRoots)
        {
            var textures = new Dictionary<string, AssetEntry>(StringComparer.OrdinalIgnoreCase);
            var folders = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var asset in catalog.Assets)
            {
                var root = roots.FirstOrDefault(r => asset.Path.StartsWith(r, StringComparison.OrdinalIgnoreCase));
                if (root is null)
                {
                    continue;
                }

                if (asset.Type == "Texture2D")
                {
                    textures.TryAdd(Path.GetFileNameWithoutExtension(asset.Path), asset);
                }

                var rest = asset.Path[root.Length..];
                var slash = rest.IndexOf('/');
                if (slash > 0)
                {
                    folders.TryAdd(rest[..slash], asset.Bundle);
                }
            }

            _textures[kind] = textures;
            _folders[kind] = folders;
        }

        foreach (var asset in catalog.Assets)
        {
            if (asset.Type == "AudioClip")
            {
                foreach (var (kind, root) in AudioRoots)
                {
                    if (asset.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    {
                        _audio.TryAdd($"{kind}/{Path.GetFileNameWithoutExtension(asset.Path)}", asset);
                    }
                }
            }
        }

        var spineAssets = catalog.Assets.Where(a => a.Path.StartsWith("EV_Spine/", StringComparison.OrdinalIgnoreCase)).ToList();
        var atlasesByFolder = spineAssets
            .Where(a => a.Path.EndsWith(".atlas.txt", StringComparison.OrdinalIgnoreCase))
            .GroupBy(a => a.Path[..(a.Path.LastIndexOf('/') + 1)], StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(a => a.Path).Distinct().Order(StringComparer.Ordinal).ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var (folder, atlases) in atlasesByFolder)
        {
            foreach (var atlas in atlases)
            {
                _spineAtlases.TryAdd(Path.GetFileName(atlas)[..^".atlas.txt".Length], atlas);
            }
        }

        foreach (var prefab in spineAssets.Where(a => a.Path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)))
        {
            var folder = prefab.Path[..(prefab.Path.LastIndexOf('/') + 1)];
            if (atlasesByFolder.TryGetValue(folder, out var atlases))
            {
                _spineAtlases.TryAdd(Path.GetFileNameWithoutExtension(prefab.Path), atlases[0]);
            }
        }
    }

    public static bool IsImageKind(string kind) => ImageRoots.ContainsKey(kind);

    public static bool IsAudioKind(string kind) => AudioRoots.ContainsKey(kind);

    public async Task<string?> ImageAsync(string kind, string name, CancellationToken cancellationToken)
    {
        if (_textures[kind].TryGetValue(name, out var texture) ||
            (string.Equals(kind, "ev", StringComparison.OrdinalIgnoreCase) && _textures["bg"].TryGetValue(name, out texture)))
        {
            return await _store.ImagePngAsync(texture.Path, cancellationToken);
        }

        var folders = _folders[kind];
        var candidate = name;
        while (candidate.Length >= 3 && !folders.ContainsKey(candidate))
        {
            candidate = candidate[..^1];
        }

        if (!folders.TryGetValue(candidate, out var bundleIndex))
        {
            return null;
        }

        var bundle = _catalog.Bundles[bundleIndex];
        if (string.Equals(kind, "actor", StringComparison.OrdinalIgnoreCase))
        {
            return await ComposedActorAsync(bundle, name, cancellationToken);
        }

        if (string.Equals(kind, "ev", StringComparison.OrdinalIgnoreCase))
        {
            var composed = await ComposedEventAsync(bundle, name, cancellationToken);
            if (composed is not null)
            {
                return composed;
            }
        }

        var target = SpritePath(bundle.Name, name);
        if (File.Exists(target))
        {
            return target;
        }

        var bundlePath = await _store.EnsureBundleAsync(bundle, cancellationToken);
        if (bundlePath is null)
        {
            return null;
        }

        var gate = _gates.GetOrAdd($"sprite:{bundle.Name}", _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(target))
            {
                var count = await Task.Run(() =>
                {
                    var targets = StageAssets.SpriteNames(bundlePath)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(n => n, n => SpritePath(bundle.Name, n), StringComparer.OrdinalIgnoreCase);
                    return StageAssets.ExportSpritesPng(bundlePath, targets);
                }, cancellationToken);
                _log($"  cut {count} sprites from {bundle.Name}");
            }
        }
        finally
        {
            gate.Release();
        }

        return File.Exists(target) ? target : null;
    }

    private async Task<string?> ComposedEventAsync(BundleEntry bundle, string name, CancellationToken cancellationToken)
    {
        var target = Path.Combine(_store.CacheRoot, "event", Safe(Path.GetFileNameWithoutExtension(bundle.Name)), Safe(name) + ".png");
        if (File.Exists(target))
        {
            return target;
        }

        var bundlePath = await _store.EnsureBundleAsync(bundle, cancellationToken);
        if (bundlePath is null)
        {
            return null;
        }

        var gate = _gates.GetOrAdd($"event:{bundle.Name}", _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(target))
            {
                await Task.Run(() => StageAssets.ComposeEventPng(bundlePath, name, target), cancellationToken);
            }
        }
        finally
        {
            gate.Release();
        }

        return File.Exists(target) ? target : null;
    }

    private async Task<string?> ComposedActorAsync(BundleEntry bundle, string name, CancellationToken cancellationToken)
    {
        var target = Path.Combine(_store.CacheRoot, "actor", Safe(Path.GetFileNameWithoutExtension(bundle.Name)), Safe(name) + ".png");
        if (File.Exists(target))
        {
            return target;
        }

        var bundlePath = await _store.EnsureBundleAsync(bundle, cancellationToken);
        if (bundlePath is null)
        {
            return null;
        }

        var gate = _gates.GetOrAdd($"actor:{bundle.Name}", _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(target) && !await Task.Run(() => StageAssets.ComposeActorPng(bundlePath, name, target), cancellationToken))
            {
                _log($"  could not compose actor {name}");
            }
        }
        finally
        {
            gate.Release();
        }

        return File.Exists(target) ? target : null;
    }

    public async Task<(string Path, string ContentType)?> AudioAsync(string kind, string name, CancellationToken cancellationToken)
    {
        if (!_audio.TryGetValue($"{kind}/{name}", out var asset))
        {
            return null;
        }

        var cacheBase = Path.Combine(_store.CacheRoot, "audio", kind, Safe(name));
        foreach (var (extension, type) in new[] { (".m4a", "audio/mp4"), (".ogg", "audio/ogg"), (".wav", "audio/wav") })
        {
            if (File.Exists(cacheBase + extension))
            {
                return (cacheBase + extension, type);
            }
        }

        var bundlePath = await _store.EnsureBundleAsync(_catalog.Bundles[asset.Bundle], cancellationToken);
        if (bundlePath is null)
        {
            return null;
        }

        var data = await Task.Run(() => StageAssets.ReadAudioClip(bundlePath, Path.GetFileNameWithoutExtension(asset.Path)), cancellationToken);
        if (data is null || data.Length < 12)
        {
            _log($"  could not read audio {asset.Path}");
            return null;
        }

        var (ext, contentType) = data.AsSpan(0, 4).SequenceEqual("OggS"u8) ? (".ogg", "audio/ogg")
            : data.AsSpan(0, 4).SequenceEqual("RIFF"u8) ? (".wav", "audio/wav")
            : (".m4a", "audio/mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(cacheBase)!);
        var file = cacheBase + ext;
        await File.WriteAllBytesAsync(file + ".tmp", data, cancellationToken);
        File.Move(file + ".tmp", file, overwrite: true);
        return (file, contentType);
    }

    public async Task<SpineScene?> SpineAsync(string name, CancellationToken cancellationToken)
    {
        if (!_spineAtlases.TryGetValue(name, out var atlasPath))
        {
            return null;
        }

        var folder = atlasPath[..(atlasPath.LastIndexOf('/') + 1)];
        var skeletons = _catalog.Assets
            .Where(a => a.Path.StartsWith(folder + name, StringComparison.OrdinalIgnoreCase) &&
                        a.Path.EndsWith(".skel.bytes", StringComparison.OrdinalIgnoreCase))
            .Select(a => a.Path)
            .Where(p => Path.GetFileName(p).Length - ".skel.bytes".Length is var length &&
                        (length == name.Length || Path.GetFileName(p)[name.Length] == '_'))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        var atlas = await _store.TextAssetAsync(atlasPath, cancellationToken);
        var pages = new Dictionary<string, string>(StringComparer.Ordinal);
        if (atlas is not null)
        {
            foreach (var line in System.Text.Encoding.UTF8.GetString(atlas).Split('\n'))
            {
                var page = line.Trim();
                if (page.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && !page.Contains(':'))
                {
                    pages[page] = folder + page;
                }
            }
        }

        var r18 = _catalog.Find(atlasPath).Any(a => _catalog.Bundles[a.Bundle].IsR18);
        return new SpineScene(name, atlasPath, skeletons, pages, r18);
    }

    public IEnumerable<string> AudioNames(string kind) =>
        _audio.Keys.Where(k => k.StartsWith(kind + "/", StringComparison.OrdinalIgnoreCase))
            .Select(k => k[(kind.Length + 1)..])
            .Order(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<string> SpineNames() => _spineAtlases.Keys.Order(StringComparer.OrdinalIgnoreCase);

    private string SpritePath(string bundleName, string spriteName) =>
        Path.Combine(_store.CacheRoot, "sprite", Safe(Path.GetFileNameWithoutExtension(bundleName)), Safe(spriteName) + ".png");

    private static string Safe(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}
