using System.Text;
using RpgxArchive.Core.Catalog;
using RpgxArchive.Core.Download;
using RpgxArchive.Core.Unity;

namespace RpgxArchive.Core.Story;

public static class ScenarioScripts
{
    private static readonly string[] ScriptFolders = ["Adv/Scenario/", "Adv/Scenario_r18/", "Adv/json/", "Adv/json_r18/"];

    public static string ScriptsRoot(Workspace workspace) => Path.Combine(workspace.DataRoot, "scripts");

    public static async Task<int> ExtractAsync(
        Workspace workspace, Endpoints endpoints, AssetCatalog catalog, Action<string> log, CancellationToken cancellationToken)
    {
        var bundles = catalog.Assets
            .Where(a => ScriptFolders.Any(f => a.Path.StartsWith(f, StringComparison.Ordinal)))
            .Select(a => a.Bundle)
            .Distinct()
            .Select(i => catalog.Bundles[i])
            .ToList();

        var index = DownloadIndex.Load(workspace.RawRoot);
        var downloader = new Downloader(workspace, endpoints, index, new DownloadOptions(), log);
        var items = bundles.Select(b => new DownloadItem(b.Source, b.Path, b.Size, b.Hash)).ToList();
        var stats = await downloader.RunAsync(items, null, cancellationToken);
        if (stats.Failed + stats.Missing > 0)
        {
            log($"  warning: {stats.Failed + stats.Missing} script bundles could not be fetched");
        }

        var root = ScriptsRoot(workspace);
        var count = 0;

        foreach (var bundle in bundles)
        {
            var path = workspace.RawPath(bundle.Source, bundle.Path);
            if (!File.Exists(path))
            {
                continue;
            }

            foreach (var asset in BundleReader.ReadTextAssets(path))
            {
                var isJson = IsJson(asset.Data);
                var target = Path.Combine(root, isJson ? "json" : "scenario");
                Directory.CreateDirectory(target);
                await File.WriteAllBytesAsync(
                    Path.Combine(target, asset.Name + (isJson ? ".json" : ".txt")), asset.Data, cancellationToken);
                count++;
            }
        }

        return count;
    }

    private static bool IsJson(byte[] data)
    {
        var start = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
        for (var i = start; i < data.Length; i++)
        {
            if (!char.IsWhiteSpace((char)data[i]))
            {
                return data[i] is (byte)'{' or (byte)'[';
            }
        }

        return false;
    }

    public static IEnumerable<(string Name, string Text)> ReadAll(Workspace workspace)
    {
        var folder = Path.Combine(ScriptsRoot(workspace), "scenario");
        if (!Directory.Exists(folder))
        {
            yield break;
        }

        foreach (var file in Directory.EnumerateFiles(folder, "*.txt").Order(StringComparer.Ordinal))
        {
            yield return (Path.GetFileNameWithoutExtension(file), File.ReadAllText(file, Encoding.UTF8));
        }
    }
}
