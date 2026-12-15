using RpgxArchive.Core.Http;

namespace RpgxArchive.Core.Download;

public sealed record DownloadItem(AssetSource Source, string Path, long Size, string Version)
{
    public string Key => (Source == AssetSource.Game ? "game/" : "cdn/") + Path;
}

public sealed record DownloadOptions(int Concurrency = 8, bool RetryMissing = false, bool DryRun = false);

public enum FetchOutcome
{
    Downloaded,
    Skipped,
    Missing,
    Failed,
}

public sealed record DownloadStats(int Downloaded, int Skipped, int Missing, int Failed, long Bytes)
{
    public int Done => Downloaded + Skipped + Missing + Failed;
}

public sealed class Downloader(Workspace workspace, Endpoints endpoints, DownloadIndex index, DownloadOptions options, Action<string> log)
{
    private int _downloaded;
    private int _skipped;
    private int _missing;
    private int _failed;
    private long _bytes;

    public async Task<DownloadStats> RunAsync(
        IReadOnlyList<DownloadItem> items, IProgress<DownloadStats>? progress, CancellationToken cancellationToken)
    {
        if (options.RetryMissing)
        {
            index.ForgetMissing();
        }

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, options.Concurrency),
            CancellationToken = cancellationToken,
        };

        try
        {
            await Parallel.ForEachAsync(items, parallelOptions, async (item, token) =>
            {
                switch (await FetchAsync(item, token))
                {
                    case FetchOutcome.Downloaded: Interlocked.Increment(ref _downloaded); break;
                    case FetchOutcome.Skipped: Interlocked.Increment(ref _skipped); break;
                    case FetchOutcome.Missing: Interlocked.Increment(ref _missing); break;
                    default: Interlocked.Increment(ref _failed); break;
                }

                progress?.Report(Snapshot());
            });
        }
        finally
        {
            if (!options.DryRun)
            {
                index.Save();
            }
        }

        return Snapshot();
    }

    public Task<FetchOutcome> FetchOneAsync(DownloadItem item, CancellationToken cancellationToken) =>
        FetchAsync(item, cancellationToken);

    private DownloadStats Snapshot() => new(
        Volatile.Read(ref _downloaded),
        Volatile.Read(ref _skipped),
        Volatile.Read(ref _missing),
        Volatile.Read(ref _failed),
        Interlocked.Read(ref _bytes));

    private async Task<FetchOutcome> FetchAsync(DownloadItem item, CancellationToken cancellationToken)
    {
        var destination = workspace.RawPath(item.Source, item.Path);

        if (index.TryGet(item.Key, out var record) && record.Version == item.Version)
        {
            if (record.Missing)
            {
                return FetchOutcome.Missing;
            }

            if (File.Exists(destination) && new FileInfo(destination).Length == record.Size)
            {
                return FetchOutcome.Skipped;
            }
        }

        if (options.DryRun)
        {
            return FetchOutcome.Downloaded;
        }

        try
        {
            using var response = await RpgxHttpClient.Instance.GetAsync(
                endpoints.Url(item.Source, item.Path), HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (RpgxHttpClient.IsMissing(response.StatusCode))
            {
                index.Record(item.Key, new IndexRecord { Version = item.Version, Missing = true });
                return FetchOutcome.Missing;
            }

            if (!response.IsSuccessStatusCode)
            {
                log($"  {(int)response.StatusCode} {item.Path}");
                return FetchOutcome.Failed;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

            var temporary = destination + ".part";
            long size;
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var target = File.Create(temporary))
            {
                await source.CopyToAsync(target, cancellationToken);
                size = target.Length;
            }

            if (item.Size > 0 && size != item.Size)
            {
                File.Delete(temporary);
                log($"  size mismatch {item.Path}: expected {item.Size}, got {size}");
                return FetchOutcome.Failed;
            }

            File.Move(temporary, destination, overwrite: true);
            index.Record(item.Key, new IndexRecord { Version = item.Version, Size = size });
            Interlocked.Add(ref _bytes, size);
            return FetchOutcome.Downloaded;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            log($"  error {item.Path}: {ex.Message}");
            return FetchOutcome.Failed;
        }
    }
}
