using System.IO.Compression;
using System.Text;
using System.Text.Json;
using RpgxArchive.Core.Http;

namespace RpgxArchive.Core.Client;

public sealed record ClientBuildResult(bool Changed, string Version, string MetadataPath);

public static class ClientBuild
{
    private const string DataFileName = "Webgl.data.unityweb";
    private const string MetadataEntry = "Il2CppData/Metadata/global-metadata.dat";

    public static string MetadataPath(Workspace workspace) => Path.Combine(workspace.ClientRoot, "global-metadata.dat");

    public static async Task<ClientBuildResult> RefreshAsync(
        Workspace workspace, Endpoints endpoints, bool force, Action<string> log, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(workspace.ClientRoot);
        var statePath = Path.Combine(workspace.ClientRoot, "build.json");
        var metadataPath = MetadataPath(workspace);
        var previous = File.Exists(statePath)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(statePath, cancellationToken)) ?? []
            : [];

        var url = endpoints.ClientFileUrl(DataFileName);
        using var head = await RpgxHttpClient.Instance.SendAsync(new HttpRequestMessage(HttpMethod.Head, url), cancellationToken);
        head.EnsureSuccessStatusCode();
        var version = head.Headers.ETag?.Tag ?? head.Content.Headers.LastModified?.ToString("O") ?? "";

        if (!force && File.Exists(metadataPath) && version.Length > 0 && previous.GetValueOrDefault("version") == version)
        {
            log($"  client data: {version} (unchanged)");
            return new ClientBuildResult(false, version, metadataPath);
        }

        log($"  client data: fetching {version}");
        var compressed = await RpgxHttpClient.GetBytesAsync(url, cancellationToken);
        var data = Decompress(compressed);
        var metadata = ExtractEntry(data, MetadataEntry);

        await File.WriteAllBytesAsync(metadataPath + ".tmp", metadata, cancellationToken);
        File.Move(metadataPath + ".tmp", metadataPath, overwrite: true);
        await File.WriteAllTextAsync(
            statePath,
            JsonSerializer.Serialize(new Dictionary<string, string> { ["version"] = version, ["fetched"] = DateTimeOffset.UtcNow.ToString("O") }),
            cancellationToken);

        return new ClientBuildResult(true, version, metadataPath);
    }

    private static byte[] Decompress(byte[] bytes)
    {
        if (bytes.Length > 2 && bytes[0] == 0x1f && bytes[1] == 0x8b)
        {
            using var gzip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
            using var output = new MemoryStream();
            gzip.CopyTo(output);
            return output.ToArray();
        }

        if (StartsWithUnityWebData(bytes))
        {
            return bytes;
        }

        try
        {
            using var brotli = new BrotliStream(new MemoryStream(bytes), CompressionMode.Decompress);
            using var output = new MemoryStream();
            brotli.CopyTo(output);
            return output.ToArray();
        }
        catch (InvalidDataException)
        {
            throw new InvalidDataException("Webgl.data.unityweb is neither gzip, brotli nor raw UnityWebData.");
        }
    }

    private static bool StartsWithUnityWebData(byte[] bytes) =>
        bytes.Length > 16 && Encoding.ASCII.GetString(bytes, 0, 12) == "UnityWebData";

    private static byte[] ExtractEntry(byte[] data, string entryName)
    {
        if (!StartsWithUnityWebData(data))
        {
            throw new InvalidDataException("Client data is not a UnityWebData archive.");
        }

        var headerSize = BitConverter.ToInt32(data, 16);
        var position = 20;
        while (position < headerSize)
        {
            var offset = BitConverter.ToInt32(data, position);
            var size = BitConverter.ToInt32(data, position + 4);
            var nameLength = BitConverter.ToInt32(data, position + 8);
            var name = Encoding.UTF8.GetString(data, position + 12, nameLength);
            position += 12 + nameLength;

            if (name == entryName)
            {
                return data.AsSpan(offset, size).ToArray();
            }
        }

        throw new InvalidDataException($"{entryName} not found in client data.");
    }
}
