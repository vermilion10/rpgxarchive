namespace RpgxArchive.Core.Catalog;

public enum R18Mode
{
    Include,
    Exclude,
    Only,
}

public sealed class AssetFilter(IReadOnlySet<string> categories, IReadOnlyList<string> terms, R18Mode r18)
{
    public IReadOnlySet<string> Categories { get; } = categories;

    public bool Matches(string text) =>
        terms.All(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));

    public bool AllowsR18(bool isR18) => r18 switch
    {
        R18Mode.Exclude => !isR18,
        R18Mode.Only => isR18,
        _ => true,
    };

    public IEnumerable<AssetEntry> Assets(AssetCatalog catalog) =>
        catalog.Assets.Where(a =>
        {
            var bundle = catalog.Bundles[a.Bundle];
            return Categories.Contains(AssetCategories.Of(a.Path)) && AllowsR18(bundle.IsR18) && Matches(a.Path);
        });

    public IEnumerable<int> Bundles(AssetCatalog catalog)
    {
        var assetsByBundle = catalog.AssetsByBundle();
        for (var i = 0; i < catalog.Bundles.Count; i++)
        {
            var bundle = catalog.Bundles[i];
            if (!Categories.Contains(bundle.Category) || !AllowsR18(bundle.IsR18))
            {
                continue;
            }

            if (terms.Count == 0 || Matches(bundle.Name) || assetsByBundle[i].Any(a => Matches(a.Path)))
            {
                yield return i;
            }
        }
    }
}
