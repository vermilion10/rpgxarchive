using RpgxArchive.Core.Catalog;

namespace RpgxArchive.Web;

public sealed class ImageIndex
{
    private readonly string[] _stems;
    private readonly string[] _paths;
    private readonly HashSet<string> _all;

    public ImageIndex(AssetCatalog catalog)
    {
        var images = catalog.Assets
            .Where(a => a.Path.StartsWith("Image/", StringComparison.Ordinal) && a.Type is "Texture2D" or "Sprite")
            .Select(a => a.Path)
            .Distinct(StringComparer.Ordinal)
            .Select(p => (Stem: Path.GetFileNameWithoutExtension(p).ToLowerInvariant(), Path: p))
            .OrderBy(x => x.Stem, StringComparer.Ordinal)
            .ThenBy(x => x.Path, StringComparer.Ordinal)
            .ToArray();

        _stems = images.Select(x => x.Stem).ToArray();
        _paths = images.Select(x => x.Path).ToArray();
        _all = new HashSet<string>(_paths, StringComparer.OrdinalIgnoreCase);
    }

    public bool Exists(string path) => _all.Contains(path);

    public string? FirstExisting(params string[] candidates) => candidates.FirstOrDefault(Exists);

    public IEnumerable<string> WithStemPrefix(string prefix)
    {
        var key = prefix.ToLowerInvariant();
        var start = Array.BinarySearch(_stems, key, StringComparer.Ordinal);
        if (start < 0)
        {
            start = ~start;
        }
        else
        {
            while (start > 0 && _stems[start - 1] == key)
            {
                start--;
            }
        }

        for (var i = start; i < _stems.Length && _stems[i].StartsWith(key, StringComparison.Ordinal); i++)
        {
            yield return _paths[i];
        }
    }

    public IEnumerable<string> WithStem(string stem) =>
        WithStemPrefix(stem).Where(p => Path.GetFileNameWithoutExtension(p).Equals(stem, StringComparison.OrdinalIgnoreCase));
}
