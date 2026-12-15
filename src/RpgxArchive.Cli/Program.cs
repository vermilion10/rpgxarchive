using System.CommandLine;
using RpgxArchive.Core;
using RpgxArchive.Core.Catalog;
using RpgxArchive.Core.Client;
using RpgxArchive.Core.Download;
using RpgxArchive.Core.Http;
using RpgxArchive.Core.Story;
using RpgxArchive.Core.Tables;
using RpgxArchive.Core.Voices;
using RpgxArchive.Web;

namespace RpgxArchive.Cli;

public static class Program
{
    private static readonly Option<string?> DataOption = new("--data")
    {
        Description = "Directory for catalogs, client metadata and exported tables (default: dataDir from the config file, else data)",
        Recursive = true,
    };

    private static readonly Option<string?> OutputOption = new("--output")
    {
        Description = "Output directory; the raw mirror lives in <output>/raw (default: outputDir from the config file, else output)",
        Recursive = true,
    };

    private static readonly Option<string> ConfigOption = new("--config")
    {
        Description = "Local file with the server addresses (gameRoot, cdnRoot, serverType)",
        DefaultValueFactory = _ => Endpoints.DefaultConfigFile,
        Recursive = true,
    };

    private static readonly Option<string?> GameRootOption = new("--game-root")
    {
        Description = "Game build URL (Unity WebGL build and StreamingAssets); overrides the config file",
        Recursive = true,
    };

    private static readonly Option<string?> CdnRootOption = new("--cdn-root")
    {
        Description = "Asset bundle CDN root URL; overrides the config file",
        Recursive = true,
    };

    private static readonly Option<string?> ServerTypeOption = new("--server-type")
    {
        Description = "CDN server folder that replaces TargetServerType in catalog URLs; overrides the config file",
        Recursive = true,
    };

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        var root = new RootCommand("Download and archive RPGX assets, stories and game data.");
        root.Options.Add(DataOption);
        root.Options.Add(OutputOption);
        root.Options.Add(ConfigOption);
        root.Options.Add(GameRootOption);
        root.Options.Add(CdnRootOption);
        root.Options.Add(ServerTypeOption);

        root.Subcommands.Add(BuildRefreshCommand());
        root.Subcommands.Add(BuildListCommand());
        root.Subcommands.Add(BuildDownloadCommand());
        root.Subcommands.Add(BuildTablesCommand());
        root.Subcommands.Add(BuildServeCommand());
        root.Subcommands.Add(BuildExtractCommand());

        try
        {
            return await root.Parse(args).InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
        }
        catch (Exception ex) when (ex is InvalidOperationException or FileNotFoundException or ArgumentException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static Workspace WorkspaceFrom(ParseResult parseResult)
    {
        var (dataDir, outputDir) = Endpoints.LoadDirectories(parseResult.GetValue(ConfigOption)!);
        return new Workspace(
            parseResult.GetValue(DataOption) ?? dataDir ?? "data",
            parseResult.GetValue(OutputOption) ?? outputDir ?? "output");
    }

    private static Endpoints EndpointsFrom(ParseResult parseResult)
    {
        var endpoints = Endpoints.Load(
            parseResult.GetValue(ConfigOption)!,
            parseResult.GetValue(GameRootOption),
            parseResult.GetValue(CdnRootOption),
            parseResult.GetValue(ServerTypeOption));
        RpgxHttpClient.UseReferrer(endpoints.Referrer);
        return endpoints;
    }

    private static Argument<string[]> FiltersArgument() => new("filters")
    {
        Description = "Case-insensitive substrings; an asset path or bundle name must contain all of them",
        Arity = ArgumentArity.ZeroOrMore,
    };

    private static Option<string> CategoriesOption() => new("--categories")
    {
        Description = "Comma-separated: " + string.Join(", ", AssetCategories.All),
        DefaultValueFactory = _ => "all",
    };

    private static Option<R18Mode> R18Option() => new("--r18")
    {
        Description = "Include, Exclude or Only R18 bundles",
        DefaultValueFactory = _ => R18Mode.Include,
    };

    private static Command BuildRefreshCommand()
    {
        var forceOption = new Option<bool>("--force") { Description = "Refetch catalogs and client data even when unchanged" };
        var command = new Command("refresh", "Update the asset catalogs, client metadata and game data tables");
        command.Options.Add(forceOption);

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var workspace = WorkspaceFrom(parseResult);
            var endpoints = EndpointsFrom(parseResult);
            var force = parseResult.GetValue(forceOption);

            Console.WriteLine($"Refreshing into {Path.GetFullPath(workspace.DataRoot)}");
            Console.WriteLine("Catalogs:");
            var catalogResult = await CatalogRefresher.RefreshAsync(workspace, endpoints, force, Console.WriteLine, cancellationToken);
            var catalog = catalogResult.Catalog;
            Console.WriteLine($"  {catalog.Assets.Count} assets in {catalog.Bundles.Count} bundles, {Human(catalog.TotalSize)}");

            Console.WriteLine("Client:");
            var client = await ClientBuild.RefreshAsync(workspace, endpoints, force, Console.WriteLine, cancellationToken);
            var schemaPath = TableSchema.PathIn(workspace);
            if (client.Changed || !File.Exists(schemaPath))
            {
                var metadata = Il2CppMetadata.Load(client.MetadataPath);
                var schema = TableSchema.Build(metadata, TableExporter.TableNames(catalog));
                schema.Save(schemaPath);
                Console.WriteLine($"  metadata v{metadata.Version}: {metadata.TypeCount} types, {schema.Tables.Count} table layouts");
            }

            Console.WriteLine("Tables:");
            await ExportTablesAsync(workspace, endpoints, catalog, cancellationToken);

            Console.WriteLine("Scripts:");
            var scripts = await ScenarioScripts.ExtractAsync(workspace, endpoints, catalog, Console.WriteLine, cancellationToken);
            Console.WriteLine($"  {scripts} scripts in {Path.GetFullPath(ScenarioScripts.ScriptsRoot(workspace))}");

            Console.WriteLine("Voices:");
            var voices = VoiceIndex.Build(workspace);
            VoiceIndex.Save(workspace.VoiceIndexPath, voices);
            foreach (var kind in voices.GroupBy(v => v.Kind))
            {
                Console.WriteLine($"  {kind.Key,-6} {kind.Count(),7} files ({kind.Count(v => v.Guess)} probable)");
            }

            return 0;
        });

        return command;
    }

    private static Command BuildTablesCommand()
    {
        var command = new Command("tables", "Export the game data tables to JSON from the current catalog and schema");

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var workspace = WorkspaceFrom(parseResult);
            var catalog = AssetCatalog.Load(workspace.CatalogIndexPath);
            await ExportTablesAsync(workspace, EndpointsFrom(parseResult), catalog, cancellationToken);
            return 0;
        });

        return command;
    }

    private static Command BuildServeCommand()
    {
        var portOption = new Option<int>("--port")
        {
            Description = "Port to listen on",
            DefaultValueFactory = _ => 5190,
        };
        var offlineOption = new Option<bool>("--offline") { Description = "Serve only files already in the raw mirror" };
        var lanOption = new Option<bool>("--lan") { Description = "Listen on every network interface instead of localhost only" };

        var command = new Command("serve", "Start the local archive viewer");
        command.Options.Add(portOption);
        command.Options.Add(offlineOption);
        command.Options.Add(lanOption);

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var endpoints = parseResult.GetValue(offlineOption) ? null : EndpointsFrom(parseResult);
            var options = new ViewerOptions(
                WorkspaceFrom(parseResult), endpoints, parseResult.GetValue(portOption), parseResult.GetValue(lanOption));
            await ViewerServer.RunAsync(options, Console.WriteLine, cancellationToken);
            return 0;
        });

        return command;
    }

    private static Command BuildExtractCommand()
    {
        var sectionsArgument = new Argument<string[]>("sections")
        {
            Description = "What to extract: " + string.Join(", ", Extractor.AllSections) + ", or all",
            Arity = ArgumentArity.ZeroOrMore,
        };
        var matchOption = new Option<string[]>("--match")
        {
            Description = "Only entries whose id, name, title or script contains every given term",
            AllowMultipleArgumentsPerToken = true,
        };
        var toOption = new Option<string?>("--to") { Description = "Destination folder (default: <output>/extract)" };
        var r18Option = R18Option();
        var voicesOption = new Option<bool>("--voices") { Description = "Also copy the voice files used by story episodes and unit or card scenes" };
        var offlineOption = new Option<bool>("--offline") { Description = "Use only bundles already in the raw mirror" };
        var concurrencyOption = new Option<int>("--concurrency")
        {
            Description = "Entries processed in parallel",
            DefaultValueFactory = _ => 6,
        };

        var command = new Command("extract", "Write organised, ready-to-browse files: art, voices, transcripts, CGs, music and data");
        command.Arguments.Add(sectionsArgument);
        command.Options.Add(matchOption);
        command.Options.Add(toOption);
        command.Options.Add(r18Option);
        command.Options.Add(voicesOption);
        command.Options.Add(offlineOption);
        command.Options.Add(concurrencyOption);

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var requested = parseResult.GetValue(sectionsArgument) ?? [];
            var sections = requested.Length == 0 || requested.Any(s => s.Equals("all", StringComparison.OrdinalIgnoreCase))
                ? Extractor.AllSections.ToHashSet(StringComparer.OrdinalIgnoreCase)
                : requested.Select(s => s.ToLowerInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unknown = sections.Except(Extractor.AllSections, StringComparer.OrdinalIgnoreCase).ToList();
            if (unknown.Count > 0)
            {
                throw new ArgumentException($"Unknown section: {string.Join(", ", unknown)}. Choose from {string.Join(", ", Extractor.AllSections)} or all.");
            }

            var workspace = WorkspaceFrom(parseResult);
            var options = new ExtractOptions(
                workspace,
                parseResult.GetValue(offlineOption) ? null : EndpointsFrom(parseResult),
                parseResult.GetValue(toOption) ?? Path.Combine(workspace.OutputRoot, "extract"),
                sections,
                parseResult.GetValue(matchOption) ?? [],
                parseResult.GetValue(r18Option),
                parseResult.GetValue(voicesOption),
                parseResult.GetValue(concurrencyOption));

            using var extractor = new Extractor(options, Console.WriteLine);
            await extractor.RunAsync(cancellationToken);
            return 0;
        });

        return command;
    }

    private static async Task ExportTablesAsync(Workspace workspace, Endpoints endpoints, AssetCatalog catalog, CancellationToken cancellationToken)
    {
        var schemaPath = TableSchema.PathIn(workspace);
        var schema = File.Exists(schemaPath) ? TableSchema.Load(schemaPath) : new TableSchema();
        var results = await TableExporter.ExportAsync(workspace, endpoints, catalog, schema, Console.WriteLine, cancellationToken);

        foreach (var result in results.OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            Console.WriteLine($"  {result.Name,-18} {result.Fields,3} lists {result.Rows,8} rows");
            foreach (var warning in result.Warnings)
            {
                Console.WriteLine($"    warning: {warning}");
            }
        }

        Console.WriteLine($"  written to {Path.GetFullPath(workspace.TablesRoot)}");
    }

    private static Command BuildListCommand()
    {
        var filtersArgument = FiltersArgument();
        var categoriesOption = CategoriesOption();
        var r18Option = R18Option();
        var bundlesOption = new Option<bool>("--bundles") { Description = "List bundles instead of asset paths" };
        var statsOption = new Option<bool>("--stats") { Description = "Print counts per folder instead of paths" };
        var depthOption = new Option<int>("--depth")
        {
            Description = "Folder depth for --stats",
            DefaultValueFactory = _ => 2,
        };

        var command = new Command("list", "Print asset paths or bundles from the catalog index");
        command.Arguments.Add(filtersArgument);
        command.Options.Add(categoriesOption);
        command.Options.Add(r18Option);
        command.Options.Add(bundlesOption);
        command.Options.Add(statsOption);
        command.Options.Add(depthOption);

        command.SetAction(parseResult =>
        {
            var catalog = AssetCatalog.Load(WorkspaceFrom(parseResult).CatalogIndexPath);
            var filter = new AssetFilter(
                AssetCategories.Parse(parseResult.GetValue(categoriesOption)),
                parseResult.GetValue(filtersArgument) ?? [],
                parseResult.GetValue(r18Option));

            if (parseResult.GetValue(bundlesOption))
            {
                var bundles = filter.Bundles(catalog).Select(i => catalog.Bundles[i]).ToList();
                if (parseResult.GetValue(statsOption))
                {
                    foreach (var group in bundles.GroupBy(b => $"{b.Category}/{b.Group}").OrderByDescending(g => g.Sum(b => b.Size)))
                    {
                        Console.WriteLine($"{group.Count(),8}  {Human(group.Sum(b => b.Size)),10}  {group.Key}");
                    }
                }
                else
                {
                    foreach (var bundle in bundles)
                    {
                        Console.WriteLine($"{Human(bundle.Size),10}  {bundle.Category,-10} {bundle.Path}");
                    }
                }

                Console.WriteLine($"{bundles.Count,8}  bundles, {Human(bundles.Sum(b => b.Size))}");
                return 0;
            }

            var assets = filter.Assets(catalog).ToList();
            if (parseResult.GetValue(statsOption))
            {
                var depth = Math.Max(1, parseResult.GetValue(depthOption));
                var groups = assets
                    .GroupBy(a => string.Join('/', a.Path.Split('/').SkipLast(1).Take(depth)))
                    .OrderByDescending(g => g.Count());

                foreach (var group in groups)
                {
                    Console.WriteLine($"{group.Count(),8}  {group.Key}/");
                }
            }
            else
            {
                foreach (var asset in assets)
                {
                    Console.WriteLine($"{asset.Path}  [{asset.Type}]");
                }
            }

            Console.WriteLine($"{assets.Count,8}  assets");
            return 0;
        });

        return command;
    }

    private static Command BuildDownloadCommand()
    {
        var filtersArgument = FiltersArgument();
        var categoriesOption = CategoriesOption();
        var r18Option = R18Option();
        var concurrencyOption = new Option<int>("--concurrency")
        {
            Description = "Parallel requests",
            DefaultValueFactory = _ => 8,
        };
        var dryRunOption = new Option<bool>("--dry-run") { Description = "Report what would be fetched without downloading" };
        var retryMissingOption = new Option<bool>("--retry-missing") { Description = "Retry files the CDN reported missing" };

        var command = new Command("download", "Mirror bundles into <output>/raw");
        command.Arguments.Add(filtersArgument);
        command.Options.Add(categoriesOption);
        command.Options.Add(r18Option);
        command.Options.Add(concurrencyOption);
        command.Options.Add(dryRunOption);
        command.Options.Add(retryMissingOption);

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var workspace = WorkspaceFrom(parseResult);
            var endpoints = EndpointsFrom(parseResult);
            var catalog = AssetCatalog.Load(workspace.CatalogIndexPath);
            var filter = new AssetFilter(
                AssetCategories.Parse(parseResult.GetValue(categoriesOption)),
                parseResult.GetValue(filtersArgument) ?? [],
                parseResult.GetValue(r18Option));

            var items = filter.Bundles(catalog)
                .Select(i => catalog.Bundles[i])
                .Select(b => new DownloadItem(b.Source, b.Path, b.Size, b.Hash))
                .ToList();

            if (filter.Categories.Contains(AssetCategories.Voice) && File.Exists(workspace.VoiceIndexPath))
            {
                items.AddRange(VoiceIndex.Load(workspace.VoiceIndexPath)
                    .Where(v => filter.AllowsR18(v.Path.Contains("_r18", StringComparison.Ordinal)))
                    .Where(v => filter.Matches(v.Path) || filter.Matches(v.Owner))
                    .Select(v => v.ToDownloadItem()));
            }

            var dryRun = parseResult.GetValue(dryRunOption);
            Console.WriteLine($"{items.Count} files, {Human(items.Sum(i => i.Size))} listed{(dryRun ? " (dry run)" : "")}");

            var index = DownloadIndex.Load(workspace.RawRoot);
            var options = new DownloadOptions(
                parseResult.GetValue(concurrencyOption),
                parseResult.GetValue(retryMissingOption),
                dryRun);
            var downloader = new Downloader(workspace, endpoints, index, options, Console.WriteLine);
            var stats = await downloader.RunAsync(items, new ConsoleProgress(items.Count), cancellationToken);

            Console.WriteLine();
            Console.WriteLine(
                $"Downloaded {stats.Downloaded} ({Human(stats.Bytes)}), skipped {stats.Skipped}, missing {stats.Missing}, failed {stats.Failed}");
            return stats.Failed > 0 ? 1 : 0;
        });

        return command;
    }

    internal static string Human(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{value:0.##} {units[unit]}";
    }

    private sealed class ConsoleProgress(int total) : IProgress<DownloadStats>
    {
        private long _lastReport;

        public void Report(DownloadStats value)
        {
            var now = Environment.TickCount64;
            if (value.Done != total && now - Interlocked.Read(ref _lastReport) < 500)
            {
                return;
            }

            Interlocked.Exchange(ref _lastReport, now);
            var line = $"\r  {value.Done}/{total}  new {value.Downloaded} ({Human(value.Bytes)})  skipped {value.Skipped}  missing {value.Missing}  failed {value.Failed}";
            if (Console.IsOutputRedirected)
            {
                if (value.Done == total)
                {
                    Console.WriteLine(line.TrimStart('\r'));
                }

                return;
            }

            Console.Write(line.PadRight(Math.Min(Console.BufferWidth - 1, 100)));
        }
    }
}
