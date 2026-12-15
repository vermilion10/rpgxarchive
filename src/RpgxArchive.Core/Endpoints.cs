using System.Text.Json;
using System.Text.Json.Serialization;

namespace RpgxArchive.Core;

public sealed record Endpoints(string GameRoot, string CdnRoot, string ServerType)
{
    public const string DefaultConfigFile = "rpgx-archive.local.json";
    public const string DefaultServerType = "LIVE";

    public static Endpoints Create(string gameRoot, string cdnRoot, string serverType) =>
        new(WithSlash(gameRoot), WithSlash(cdnRoot), serverType.Trim('/'));

    public static Endpoints Load(string configPath, string? gameRoot, string? cdnRoot, string? serverType)
    {
        var config = File.Exists(configPath)
            ? JsonSerializer.Deserialize<EndpointsConfig>(File.ReadAllText(configPath)) ?? new EndpointsConfig()
            : new EndpointsConfig();

        var resolvedGameRoot = Pick(gameRoot, config.GameRoot);
        var resolvedCdnRoot = Pick(cdnRoot, config.CdnRoot);
        if (resolvedGameRoot is null || resolvedCdnRoot is null)
        {
            throw new InvalidOperationException(
                $"Server addresses are not configured. Create {Path.GetFullPath(configPath)} from rpgx-archive.example.json, " +
                "or pass --game-root and --cdn-root.");
        }

        return Create(resolvedGameRoot, resolvedCdnRoot, Pick(serverType, config.ServerType) ?? DefaultServerType);
    }

    public static (string? DataDir, string? OutputDir) LoadDirectories(string configPath)
    {
        if (!File.Exists(configPath))
        {
            return (null, null);
        }

        var config = JsonSerializer.Deserialize<EndpointsConfig>(File.ReadAllText(configPath)) ?? new EndpointsConfig();
        return (Pick(config.DataDir, null), Pick(config.OutputDir, null));
    }

    public Uri Referrer => new(new Uri(GameRoot).GetLeftPart(UriPartial.Authority) + "/");

    public string CatalogUrl(string name, string extension) =>
        $"{CdnRoot}WebGL/{ServerType}/{name}.{extension}";

    public string Url(AssetSource source, string path) => source switch
    {
        AssetSource.Game => GameRoot + path,
        _ => CdnRoot + path,
    };

    public string ClientFileUrl(string fileName) => GameRoot + fileName;

    private static string? Pick(string? value, string? fallback) =>
        !string.IsNullOrWhiteSpace(value) ? value : !string.IsNullOrWhiteSpace(fallback) ? fallback : null;

    private static string WithSlash(string value) => value.EndsWith('/') ? value : value + "/";

    private sealed class EndpointsConfig
    {
        [JsonPropertyName("gameRoot")]
        public string? GameRoot { get; set; }

        [JsonPropertyName("cdnRoot")]
        public string? CdnRoot { get; set; }

        [JsonPropertyName("serverType")]
        public string? ServerType { get; set; }

        [JsonPropertyName("dataDir")]
        public string? DataDir { get; set; }

        [JsonPropertyName("outputDir")]
        public string? OutputDir { get; set; }
    }
}

public enum AssetSource
{
    Cdn,
    Game,
}
