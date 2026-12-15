using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RpgxArchive.Core.Download;

public sealed class IndexRecord
{
    [JsonPropertyName("v")]
    public string Version { get; set; } = "";

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("missing")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Missing { get; set; }
}

public sealed class DownloadIndex
{
    private const string FileName = ".rpgx-archive-index.json";

    private readonly ConcurrentDictionary<string, IndexRecord> _records;
    private readonly string _path;
    private readonly object _saveLock = new();
    private int _dirtyCount;
    private int _savedCount;

    private DownloadIndex(string path, ConcurrentDictionary<string, IndexRecord> records)
    {
        _path = path;
        _records = records;
    }

    public static DownloadIndex Load(string rawRoot)
    {
        var path = Path.Combine(rawRoot, FileName);
        var records = new ConcurrentDictionary<string, IndexRecord>(StringComparer.Ordinal);

        if (File.Exists(path))
        {
            try
            {
                using var stream = File.OpenRead(path);
                foreach (var (key, value) in JsonSerializer.Deserialize<Dictionary<string, IndexRecord>>(stream) ?? [])
                {
                    records[key] = value;
                }
            }
            catch (JsonException)
            {
            }
        }

        return new DownloadIndex(path, records);
    }

    public bool HasUnsavedChanges => Volatile.Read(ref _dirtyCount) != Volatile.Read(ref _savedCount);

    public bool TryGet(string key, out IndexRecord record) => _records.TryGetValue(key, out record!);

    public void Record(string key, IndexRecord record)
    {
        _records[key] = record;

        if (Interlocked.Increment(ref _dirtyCount) % 2000 == 0)
        {
            Save();
        }
    }

    public void ForgetMissing()
    {
        foreach (var (key, value) in _records)
        {
            if (value.Missing)
            {
                _records.TryRemove(key, out _);
            }
        }
    }

    public void Save()
    {
        lock (_saveLock)
        {
            var dirty = Volatile.Read(ref _dirtyCount);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

            var snapshot = new SortedDictionary<string, IndexRecord>(StringComparer.Ordinal);
            foreach (var (key, value) in _records)
            {
                snapshot[key] = value;
            }

            var temporary = _path + ".tmp";
            using (var stream = File.Create(temporary))
            {
                JsonSerializer.Serialize(stream, snapshot);
            }

            File.Move(temporary, _path, overwrite: true);
            Volatile.Write(ref _savedCount, dirty);
        }
    }
}
