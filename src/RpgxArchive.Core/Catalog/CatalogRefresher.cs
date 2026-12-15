using AddressablesTools;
using RpgxArchive.Core.Http;

namespace RpgxArchive.Core.Catalog;

public sealed record CatalogRefreshResult(IReadOnlyList<string> Changed, AssetCatalog Catalog);

public static class CatalogRefresher
{
    public static readonly IReadOnlyList<string> CatalogNames =
        ["catalog_rpgx", "catalog_basicimage", "catalog_r18image", "catalog_table"];

    public static async Task<CatalogRefreshResult> RefreshAsync(
        Workspace workspace, Endpoints endpoints, bool force, Action<string> log, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(workspace.CatalogsRoot);
        var changed = new List<string>();
        var hashes = new Dictionary<string, string>();

        foreach (var name in CatalogNames)
        {
            var hash = await RpgxHttpClient.GetStringAsync(endpoints.CatalogUrl(name, "hash"), cancellationToken);
            var binPath = Path.Combine(workspace.CatalogsRoot, name + ".bin");
            var hashPath = Path.Combine(workspace.CatalogsRoot, name + ".hash");
            hashes[name] = hash;

            if (!force && File.Exists(binPath) && File.Exists(hashPath) && File.ReadAllText(hashPath).Trim() == hash)
            {
                log($"  {name}: {hash} (unchanged)");
                continue;
            }

            log($"  {name}: fetching {hash}");
            var bytes = await RpgxHttpClient.GetBytesAsync(endpoints.CatalogUrl(name, "bin"), cancellationToken);
            await File.WriteAllBytesAsync(binPath + ".tmp", bytes, cancellationToken);
            File.Move(binPath + ".tmp", binPath, overwrite: true);
            await File.WriteAllTextAsync(hashPath, hash, cancellationToken);
            changed.Add(name);
        }

        AssetCatalog catalog;
        if (changed.Count == 0 && File.Exists(workspace.CatalogIndexPath))
        {
            catalog = AssetCatalog.Load(workspace.CatalogIndexPath);
            if (CatalogNames.All(n => catalog.CatalogHashes.GetValueOrDefault(n) == hashes[n]))
            {
                return new CatalogRefreshResult(changed, catalog);
            }
        }

        log("  building catalog index");
        var builder = new CatalogBuilder(endpoints.ServerType);
        foreach (var name in CatalogNames)
        {
            var data = AddressablesCatalogFileParser.FromBinaryData(
                await File.ReadAllBytesAsync(Path.Combine(workspace.CatalogsRoot, name + ".bin"), cancellationToken));
            builder.Add(name, hashes[name], data);
        }

        catalog = builder.Build();
        catalog.Save(workspace.CatalogIndexPath);
        return new CatalogRefreshResult(changed, catalog);
    }
}
