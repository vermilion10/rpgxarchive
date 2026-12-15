using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using RpgxArchive.Core.Catalog;
using RpgxArchive.Core.Client;
using RpgxArchive.Core.Download;
using RpgxArchive.Core.Unity;

namespace RpgxArchive.Core.Tables;

public sealed record TableExportResult(string Name, int Fields, int Rows, IReadOnlyList<string> Warnings);

public static class TableExporter
{
    private const string TablePrefix = "Table/";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static IReadOnlyList<BundleEntry> TableBundles(AssetCatalog catalog) =>
        catalog.Assets
            .Where(a => a.Path.StartsWith(TablePrefix, StringComparison.Ordinal) && a.Path.EndsWith(".bytes", StringComparison.Ordinal))
            .Select(a => a.Bundle)
            .Distinct()
            .Select(i => catalog.Bundles[i])
            .ToList();

    public static IEnumerable<string> TableNames(AssetCatalog catalog) =>
        catalog.Assets
            .Where(a => a.Path.StartsWith(TablePrefix, StringComparison.Ordinal) && a.Path.EndsWith(".bytes", StringComparison.Ordinal))
            .Select(a => Path.GetFileNameWithoutExtension(a.Path))
            .Distinct();

    public static async Task<List<TableExportResult>> ExportAsync(
        Workspace workspace, Endpoints endpoints, AssetCatalog catalog, TableSchema schema, Action<string> log, CancellationToken cancellationToken)
    {
        var index = DownloadIndex.Load(workspace.RawRoot);
        var downloader = new Downloader(workspace, endpoints, index, new DownloadOptions(), log);
        var results = new List<TableExportResult>();
        var rawTables = Path.Combine(workspace.TablesRoot, "raw");
        Directory.CreateDirectory(rawTables);

        foreach (var bundle in TableBundles(catalog))
        {
            var item = new DownloadItem(bundle.Source, bundle.Path, bundle.Size, bundle.Hash);
            var outcome = await downloader.FetchOneAsync(item, cancellationToken);
            if (outcome is FetchOutcome.Missing or FetchOutcome.Failed)
            {
                throw new InvalidOperationException($"Could not fetch table bundle {bundle.Path} ({outcome}).");
            }

            index.Save();

            foreach (var asset in BundleReader.ReadTextAssets(workspace.RawPath(bundle.Source, bundle.Path)))
            {
                await File.WriteAllBytesAsync(Path.Combine(rawTables, asset.Name + ".bytes"), asset.Data, cancellationToken);
                var result = ExportOne(workspace, asset, schema.Tables.GetValueOrDefault(asset.Name));
                results.Add(result);
            }
        }

        return results;
    }

    public static TableExportResult ExportOne(Workspace workspace, TextAssetData asset, TableDefinition? definition)
    {
        var warnings = new List<string>();
        if (definition is null)
        {
            warnings.Add("no schema; columns are positional");
        }

        var decoded = MessagePackJson.Read(asset.Data) as JsonArray
            ?? throw new InvalidDataException($"{asset.Name}: expected a MessagePack array at the top level.");

        if (definition is not null && definition.Fields.Count != decoded.Count)
        {
            warnings.Add($"schema has {definition.Fields.Count} fields, data has {decoded.Count}");
        }

        var output = new JsonObject();
        var rows = 0;

        for (var i = 0; i < decoded.Count; i++)
        {
            var field = definition is not null && i < definition.Fields.Count ? definition.Fields[i] : null;
            var name = field?.Name ?? $"_field{i}";
            var value = decoded[i];
            decoded[i] = null;

            if (field is { Columns.Count: > 0 } && value is JsonArray list)
            {
                if (list.Count > 0 && list.All(r => r is JsonArray))
                {
                    var named = new JsonArray();
                    var mismatched = 0;
                    foreach (var row in list.Cast<JsonArray>().ToList())
                    {
                        if (row.Count != field.Columns.Count)
                        {
                            mismatched++;
                        }

                        named.Add(NameRow(row, field.Columns));
                    }

                    if (mismatched > 0)
                    {
                        warnings.Add($"{name}: {mismatched} rows do not have {field.Columns.Count} columns");
                    }

                    rows += named.Count;
                    output[name] = named;
                    continue;
                }

                if (list.Count == field.Columns.Count && list.All(r => r is not JsonArray))
                {
                    output[name] = NameRow(list, field.Columns);
                    rows++;
                    continue;
                }
            }

            rows += value is JsonArray plain ? plain.Count : 1;
            output[name] = value;
        }

        var path = Path.Combine(workspace.TablesRoot, asset.Name + ".json");
        using (var stream = File.Create(path))
        {
            JsonSerializer.Serialize(stream, output, JsonOptions);
        }

        return new TableExportResult(asset.Name, decoded.Count, rows, warnings);
    }

    private static JsonObject NameRow(JsonArray row, IReadOnlyList<string> columns)
    {
        var values = row.ToList();
        row.Clear();
        var named = new JsonObject();
        for (var c = 0; c < values.Count; c++)
        {
            named[c < columns.Count ? columns[c] : $"_col{c}"] = values[c];
        }

        return named;
    }
}
