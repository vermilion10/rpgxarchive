using System.Collections.Concurrent;
using RpgxArchive.Core;
using RpgxArchive.Core.Catalog;
using RpgxArchive.Core.Download;
using RpgxArchive.Core.Unity;

namespace RpgxArchive.Web;

public sealed class AssetStore : IDisposable
{
    private readonly Workspace _workspace;
    private readonly AssetCatalog _catalog;
    private readonly DownloadIndex _index;
    private readonly Downloader _downloader;
    private readonly Action<string> _log;
    private readonly ConcurrentDictionary<string, Lazy<Task<bool>>> _fetches = new(StringComparer.Ordinal);
    private readonly Dictionary<int, List<string>> _texturesByBundle;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _conversions = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _decodeSlots = new(Math.Max(2, Environment.ProcessorCount / 2));
    private readonly Timer _saveTimer;

    public AssetStore(Workspace workspace, Endpoints? endpoints, AssetCatalog catalog, Action<string> log)
    {
        _workspace = workspace;
        _catalog = catalog;
        _log = log;
        Offline = endpoints is null;
        _index = DownloadIndex.Load(workspace.RawRoot);
        _downloader = new Downloader(workspace, endpoints ?? Endpoints.Create("http://localhost/", "http://localhost/", "LIVE"), _index, new DownloadOptions(), log);
        _texturesByBundle = catalog.Assets
            .Where(a => a.Type == "Texture2D")
            .GroupBy(a => a.Bundle)
            .ToDictionary(g => g.Key, g => g.Select(a => a.Path).Distinct(StringComparer.Ordinal).ToList());
        _saveTimer = new Timer(_ => SaveIndex(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
    }

    public bool Offline { get; }

    public string CacheRoot => Path.Combine(_workspace.OutputRoot, "cache");

    public bool IsBundleLocal(BundleEntry bundle)
    {
        var path = _workspace.RawPath(bundle.Source, bundle.Path);
        return File.Exists(path) && (bundle.Size == 0 || new FileInfo(path).Length == bundle.Size);
    }

    public bool IsKnownMissing(AssetSource source, string path) =>
        _index.TryGet(new DownloadItem(source, path, 0, "").Key, out var record) && record.Missing;

    public async Task<string?> EnsureBundleAsync(BundleEntry bundle, CancellationToken cancellationToken)
    {
        var path = _workspace.RawPath(bundle.Source, bundle.Path);
        if (IsBundleLocal(bundle))
        {
            return path;
        }

        return await FetchAsync(new DownloadItem(bundle.Source, bundle.Path, bundle.Size, bundle.Hash), cancellationToken) ? path : null;
    }

    public async Task<string?> EnsureVoiceAsync(string path, CancellationToken cancellationToken)
    {
        var local = _workspace.RawPath(AssetSource.Cdn, path);
        if (File.Exists(local))
        {
            return local;
        }

        return await FetchAsync(new DownloadItem(AssetSource.Cdn, path, 0, ""), cancellationToken) ? local : null;
    }

    public async Task<string?> ImagePngAsync(string assetPath, CancellationToken cancellationToken)
    {
        var cachePath = CachePath(assetPath);
        if (File.Exists(cachePath))
        {
            return cachePath;
        }

        var asset = _catalog.Find(assetPath)
            .OrderBy(a => a.Type == "Texture2D" ? 0 : 1)
            .FirstOrDefault();
        if (asset is null)
        {
            return null;
        }

        var bundlePath = await EnsureBundleAsync(_catalog.Bundles[asset.Bundle], cancellationToken);
        if (bundlePath is null)
        {
            return null;
        }

        var siblings = _texturesByBundle.GetValueOrDefault(asset.Bundle, []);
        var shared = siblings.Count > 1;
        var gateKey = shared ? $"bundle:{asset.Bundle}" : cachePath;
        var gate = _conversions.GetOrAdd(gateKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        await _decodeSlots.WaitAsync(cancellationToken);
        try
        {
            if (File.Exists(cachePath))
            {
                return cachePath;
            }

            if (shared)
            {
                var targets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var sibling in siblings)
                {
                    var target = CachePath(sibling);
                    if (!File.Exists(target))
                    {
                        targets.TryAdd(Path.GetFileNameWithoutExtension(sibling), target);
                    }
                }

                var count = await Task.Run(() => BundleReader.ExportTexturesPng(bundlePath, targets), cancellationToken);
                _log($"  decoded {count} textures from {_catalog.Bundles[asset.Bundle].Name}");
                return File.Exists(cachePath) ? cachePath : null;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            var temporary = cachePath + ".tmp";
            bool exported;
            await using (var output = File.Create(temporary))
            {
                exported = await Task.Run(
                    () => BundleReader.ExportTexturePng(bundlePath, Path.GetFileNameWithoutExtension(assetPath), output), cancellationToken);
            }

            if (!exported)
            {
                File.Delete(temporary);
                _log($"  could not decode {assetPath}");
                return null;
            }

            File.Move(temporary, cachePath, overwrite: true);
            return cachePath;
        }
        finally
        {
            _decodeSlots.Release();
            gate.Release();
        }
    }

    private string CachePath(string assetPath)
    {
        var path = Path.Combine(CacheRoot, "png", assetPath.Replace('/', Path.DirectorySeparatorChar));
        return path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? path : path + ".png";
    }

    public async Task<byte[]?> TextAssetAsync(string assetPath, CancellationToken cancellationToken)
    {
        var asset = _catalog.Find(assetPath).FirstOrDefault(a => a.Type == "TextAsset");
        if (asset is null)
        {
            return null;
        }

        var bundlePath = await EnsureBundleAsync(_catalog.Bundles[asset.Bundle], cancellationToken);
        return bundlePath is null ? null : BundleReader.ReadTextAsset(bundlePath, Path.GetFileNameWithoutExtension(assetPath));
    }

    public void SaveIndex()
    {
        try
        {
            if (_index.HasUnsavedChanges)
            {
                _index.Save();
            }
        }
        catch (IOException ex)
        {
            _log($"  could not save download index: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _saveTimer.Dispose();
        SaveIndex();
    }

    private async Task<bool> FetchAsync(DownloadItem item, CancellationToken cancellationToken)
    {
        if (Offline)
        {
            return false;
        }

        var lazy = _fetches.GetOrAdd(item.Key, _ => new Lazy<Task<bool>>(() => FetchOnceAsync(item)));
        try
        {
            return await lazy.Value.WaitAsync(cancellationToken);
        }
        finally
        {
            if (lazy.Value.IsCompleted)
            {
                _fetches.TryRemove(new KeyValuePair<string, Lazy<Task<bool>>>(item.Key, lazy));
            }
        }
    }

    private async Task<bool> FetchOnceAsync(DownloadItem item)
    {
        var outcome = await _downloader.FetchOneAsync(item, CancellationToken.None);
        return outcome is FetchOutcome.Downloaded or FetchOutcome.Skipped;
    }
}
