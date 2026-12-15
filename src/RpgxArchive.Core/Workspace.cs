namespace RpgxArchive.Core;

public sealed class Workspace(string dataDirectory, string outputDirectory)
{
    public string DataRoot { get; } = dataDirectory;

    public string OutputRoot { get; } = outputDirectory;

    public string RawRoot { get; } = Path.Combine(outputDirectory, "raw");

    public string CatalogsRoot => Path.Combine(DataRoot, "catalogs");

    public string ClientRoot => Path.Combine(DataRoot, "client");

    public string TablesRoot => Path.Combine(DataRoot, "tables");

    public string CatalogIndexPath => Path.Combine(DataRoot, "catalog.json");

    public string VoiceIndexPath => Path.Combine(DataRoot, "voices.json");

    public string RawPath(AssetSource source, string path) =>
        Path.Combine(RawRoot, source == AssetSource.Game ? "game" : "cdn", path.Replace('/', Path.DirectorySeparatorChar));
}
