using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RpgxArchive.Core;
using RpgxArchive.Core.Catalog;
using RpgxArchive.Core.Story;
using RpgxArchive.Core.Voices;

namespace RpgxArchive.Web;

public sealed record ViewerOptions(Workspace Workspace, Endpoints? Endpoints, int Port, bool Lan);

public static class ViewerServer
{
    private const int MaxPage = 500;

    public static async Task RunAsync(ViewerOptions options, Action<string> log, CancellationToken cancellationToken)
    {
        var workspace = options.Workspace;
        var catalog = AssetCatalog.Load(workspace.CatalogIndexPath);
        using var store = new AssetStore(workspace, options.Endpoints, catalog, log);
        using var data = new GameData(workspace);
        var images = new ImageIndex(catalog);
        var views = new ArchiveViews(workspace, data, images, store);
        var stage = new StageService(catalog, store, log);
        var thumbnails = new Thumbnails(store);
        var scriptsRoot = Path.Combine(ScenarioScripts.ScriptsRoot(workspace), "scenario");

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://{(options.Lan ? "0.0.0.0" : "127.0.0.1")}:{options.Port}");
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
            o.SerializerOptions.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        });

        var app = builder.Build();

        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (Exception ex) when (!context.RequestAborted.IsCancellationRequested)
            {
                log($"  error {context.Request.Path}: {ex.Message}");
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                }
            }
        });

        var site = new ManifestEmbeddedFileProvider(Assembly.GetExecutingAssembly(), "wwwroot");
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = site });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = site });

        app.MapGet("/api/summary", () => views.Summary(catalog.Assets.Count, catalog.Bundles.Count, catalog.TotalSize));
        app.MapGet("/api/units", () => views.Units());
        app.MapGet("/api/units/{id}", (string id) => views.Unit(id) is { } unit ? Results.Ok(unit) : Results.NotFound());
        app.MapGet("/api/cards", () => views.Cards());
        app.MapGet("/api/cards/{id}", (string id) => views.Card(id) is { } card ? Results.Ok(card) : Results.NotFound());
        app.MapGet("/api/runes", () => views.Runes());
        app.MapGet("/api/items", () => views.Items());
        app.MapGet("/api/stories", () => views.Stories());

        app.MapGet("/api/scripts/{name}", (string name) =>
        {
            var path = Path.Combine(scriptsRoot, Path.GetFileName(name) + ".txt");
            if (!File.Exists(path))
            {
                return Results.NotFound();
            }

            var parsed = ScriptParser.Parse(name, File.ReadAllText(path, Encoding.UTF8));
            var versions = views.SceneVersions(Path.GetFileName(name));
            return Results.Ok(new
            {
                parsed.Name,
                parsed.Notes,
                staticVersion = versions?.Static,
                animatedVersion = versions is { } pair && File.Exists(Path.Combine(scriptsRoot, pair.Animated + ".txt")) ? pair.Animated : null,
                messages = parsed.Messages.Select(m => new
                {
                    m.Index,
                    m.Speaker,
                    m.Text,
                    m.Voice,
                    voicePath = m.Voice is null ? null : VoiceIndex.StoryVoicePath(m.Voice),
                    commands = m.Commands.Select(c => new { c.Name, c.Args }),
                }),
            });
        });

        app.MapGet("/api/browse", (string? q, int? offset, int? limit) =>
        {
            var terms = (q ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var matches = catalog.Assets
                .Where(a => terms.All(t => a.Path.Contains(t, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            var page = Math.Clamp(limit ?? 200, 1, MaxPage);
            return new
            {
                total = matches.Count,
                items = matches.Skip(Math.Max(0, offset ?? 0)).Take(page).Select(a =>
                {
                    var bundle = catalog.Bundles[a.Bundle];
                    return new
                    {
                        path = a.Path,
                        type = a.Type,
                        category = bundle.Category,
                        bundle = bundle.Name,
                        size = bundle.Size,
                        local = store.IsBundleLocal(bundle),
                        r18 = bundle.IsR18,
                    };
                }),
            };
        });

        app.MapGet("/asset/{**path}", async (string path, HttpContext context) =>
        {
            var asset = catalog.Find(path).FirstOrDefault();
            if (asset is null)
            {
                return Results.NotFound();
            }

            if (asset.Type is "Texture2D" or "Sprite")
            {
                var png = await store.ImagePngAsync(path, context.RequestAborted);
                return png is null ? Results.NotFound() : CachedFile(context, png, "image/png");
            }

            if (asset.Type == "TextAsset")
            {
                var bytes = await store.TextAssetAsync(path, context.RequestAborted);
                var type = path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? "application/json" : "text/plain; charset=utf-8";
                return bytes is null ? Results.NotFound() : Results.Bytes(bytes, type);
            }

            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        });

        app.MapGet("/voice/{**path}", async (string path, HttpContext context) =>
        {
            if (!path.StartsWith(VoiceIndex.Root, StringComparison.Ordinal) || path.Contains("..", StringComparison.Ordinal))
            {
                return Results.BadRequest();
            }

            var file = await store.EnsureVoiceAsync(path, context.RequestAborted);
            return file is null ? Results.NotFound() : CachedFile(context, file, "audio/ogg");
        });

        app.MapGet("/stage/{kind}/{name}", async (string kind, string name, HttpContext context) =>
        {
            if (StageService.IsImageKind(kind))
            {
                var png = await stage.ImageAsync(kind, name, context.RequestAborted);
                return png is null ? Results.NotFound() : CachedFile(context, png, "image/png", revalidate: true);
            }

            if (StageService.IsAudioKind(kind))
            {
                var audio = await stage.AudioAsync(kind, name, context.RequestAborted);
                return audio is { } found ? CachedFile(context, found.Path, found.ContentType, revalidate: true) : Results.NotFound();
            }

            return Results.BadRequest();
        });

        app.MapGet("/thumb/{**path}", async (string path, HttpContext context) =>
        {
            if (!catalog.Find(path).Any(a => a.Type is "Texture2D" or "Sprite"))
            {
                return Results.NotFound();
            }

            var png = await thumbnails.PortraitAsync(path, context.RequestAborted);
            return png is null ? Results.NotFound() : CachedFile(context, png, "image/png", revalidate: true);
        });

        app.MapGet("/api/spine", () => stage.SpineNames());
        app.MapGet("/api/spine/{name}", async (string name, HttpContext context) =>
            await stage.SpineAsync(name, context.RequestAborted) is { } scene ? Results.Ok(scene) : Results.NotFound());

        app.MapGet("/raw/{**path}", async (string path, HttpContext context) =>
        {
            var asset = catalog.Find(path).FirstOrDefault(a => a.Type == "TextAsset");
            if (asset is null)
            {
                return Results.NotFound();
            }

            var bytes = await store.TextAssetAsync(path, context.RequestAborted);
            return bytes is null ? Results.NotFound() : Results.Bytes(bytes, "application/octet-stream");
        });

        log($"Viewer at http://localhost:{options.Port}/{(store.Offline ? " (offline: only files already mirrored)" : "")}");
        if (options.Lan)
        {
            foreach (var address in LanAddresses())
            {
                log($"  on your network: http://{address}:{options.Port}/");
            }
        }

        await app.StartAsync(cancellationToken);
        await app.WaitForShutdownAsync(cancellationToken);
    }

    private static IEnumerable<string> LanAddresses() =>
        System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up &&
                        n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            .Select(a => a.Address.ToString())
            .Distinct();

    private static IResult CachedFile(HttpContext context, string path, string contentType, bool revalidate = false)
    {
        var fullPath = Path.GetFullPath(path);
        context.Response.Headers.CacheControl = revalidate ? "no-cache" : "public, max-age=86400";
        return Results.File(fullPath, contentType, lastModified: File.GetLastWriteTimeUtc(fullPath), enableRangeProcessing: true);
    }
}
