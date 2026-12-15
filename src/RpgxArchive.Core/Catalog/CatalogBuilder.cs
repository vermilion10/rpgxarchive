using AddressablesTools.Catalog;
using AddressablesTools.Classes;

namespace RpgxArchive.Core.Catalog;

public sealed class CatalogBuilder(string serverType)
{
    private const string RuntimePathPrefix = "{UnityEngine.AddressableAssets.Addressables.RuntimePath}/";
    private const string ServerTypeToken = "TargetServerType";

    private readonly Dictionary<string, int> _bundleIndex = new(StringComparer.Ordinal);
    private readonly HashSet<(string Path, int Bundle)> _seenAssets = [];
    private readonly AssetCatalog _catalog = new();

    public void Add(string name, string hash, ContentCatalogData data)
    {
        _catalog.CatalogHashes[name] = hash;

        foreach (var locations in data.Resources.Values)
        {
            foreach (var location in locations)
            {
                if (IsBundleProvider(location.ProviderId))
                {
                    RegisterBundle(location);
                    continue;
                }

                if (!location.ProviderId.EndsWith("BundledAssetProvider", StringComparison.Ordinal)
                    || location.Dependencies is not { Count: > 0 }
                    || string.IsNullOrEmpty(location.PrimaryKey))
                {
                    continue;
                }

                var dependencies = location.Dependencies.Select(RegisterBundle).ToArray();
                if (!_seenAssets.Add((location.PrimaryKey, dependencies[0])))
                {
                    continue;
                }

                _catalog.Assets.Add(new AssetEntry
                {
                    Path = location.PrimaryKey,
                    Type = ShortTypeName(location.Type?.ClassName),
                    Bundle = dependencies[0],
                    Dependencies = dependencies.Length > 1 ? dependencies[1..] : null,
                });
            }
        }
    }

    public AssetCatalog Build()
    {
        foreach (var group in _catalog.Assets.GroupBy(a => a.Bundle))
        {
            _catalog.Bundles[group.Key].Category = group
                .GroupBy(a => AssetCategories.Of(a.Path))
                .OrderByDescending(g => g.Count())
                .First().Key;
        }

        foreach (var bundle in _catalog.Bundles.Where(b => b.Category.Length == 0))
        {
            bundle.Category = "other";
        }

        _catalog.Assets.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return _catalog;
    }

    private int RegisterBundle(ResourceLocation location)
    {
        var internalId = location.InternalId;
        if (_bundleIndex.TryGetValue(internalId, out var existing))
        {
            var known = _catalog.Bundles[existing];
            if (known.Size == 0 && Options(location) is { } late)
            {
                known.Size = late.BundleSize;
                known.Hash = late.Hash ?? "";
            }

            return existing;
        }

        var (source, path, group) = Resolve(internalId);
        var options = Options(location);
        var entry = new BundleEntry
        {
            Name = path[(path.LastIndexOf('/') + 1)..],
            Source = source,
            Path = path,
            Group = group,
            Size = options?.BundleSize ?? 0,
            Hash = options?.Hash ?? "",
        };

        _catalog.Bundles.Add(entry);
        _bundleIndex[internalId] = _catalog.Bundles.Count - 1;
        return _catalog.Bundles.Count - 1;
    }

    private (AssetSource Source, string Path, string Group) Resolve(string internalId)
    {
        if (internalId.StartsWith(RuntimePathPrefix, StringComparison.Ordinal))
        {
            return (AssetSource.Game, "StreamingAssets/aa/" + internalId[RuntimePathPrefix.Length..], "Local");
        }

        var marker = internalId.IndexOf("/WebGL/", StringComparison.Ordinal);
        if (marker < 0)
        {
            throw new InvalidDataException($"Unrecognised bundle location: {internalId}");
        }

        var path = internalId[(marker + 1)..].Replace(ServerTypeToken, serverType, StringComparison.Ordinal);
        var parts = path.Split('/');
        var group = parts.Length >= 4 ? parts[2] : "";
        return (AssetSource.Cdn, path, group);
    }

    private static AssetBundleRequestOptions? Options(ResourceLocation location) =>
        (location.Data as WrappedSerializedObject)?.Object as AssetBundleRequestOptions;

    private static bool IsBundleProvider(string providerId) =>
        providerId.EndsWith(".AssetBundleProvider", StringComparison.Ordinal);

    private static string ShortTypeName(string? className) =>
        string.IsNullOrEmpty(className) ? "" : className[(className.LastIndexOf('.') + 1)..];
}
