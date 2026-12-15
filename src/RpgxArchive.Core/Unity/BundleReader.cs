using AssetsTools.NET;
using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;

namespace RpgxArchive.Core.Unity;

public sealed record TextAssetData(string Name, byte[] Data);

public static class BundleReader
{
    public static List<TextAssetData> ReadTextAssets(string bundlePath)
    {
        var results = new List<TextAssetData>();
        Visit(bundlePath, AssetClassID.TextAsset, (manager, assets, info) =>
        {
            var field = manager.GetBaseField(assets, info);
            results.Add(new TextAssetData(field["m_Name"].AsString, field["m_Script"].AsByteArray));
            return false;
        });
        return results;
    }

    public static byte[]? ReadTextAsset(string bundlePath, string name)
    {
        byte[]? result = null;
        Visit(bundlePath, AssetClassID.TextAsset, (manager, assets, info) =>
        {
            var field = manager.GetBaseField(assets, info);
            if (!string.Equals(field["m_Name"].AsString, name, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            result = field["m_Script"].AsByteArray;
            return true;
        });
        return result;
    }

    public static bool ExportTexturePng(string bundlePath, string name, Stream output)
    {
        var exported = false;
        AssetTypeValueField? fallback = null;
        AssetsFileInstance? fallbackFile = null;

        Visit(bundlePath, AssetClassID.Texture2D, (manager, assets, info) =>
        {
            var field = manager.GetBaseField(assets, info);
            if (string.Equals(field["m_Name"].AsString, name, StringComparison.OrdinalIgnoreCase))
            {
                exported = WritePng(field, assets, output);
                return true;
            }

            fallback ??= field;
            fallbackFile ??= assets;
            return false;
        }, keepOpen: manager =>
        {
            if (!exported && fallback is not null && fallbackFile is not null)
            {
                exported = WritePng(fallback, fallbackFile, output);
            }
        });

        return exported;
    }

    public static int ExportTexturesPng(string bundlePath, IReadOnlyDictionary<string, string> targets)
    {
        var exported = 0;
        Visit(bundlePath, AssetClassID.Texture2D, (manager, assets, info) =>
        {
            var field = manager.GetBaseField(assets, info);
            if (!targets.TryGetValue(field["m_Name"].AsString, out var target) || File.Exists(target))
            {
                return false;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temporary = target + ".tmp";
            bool written;
            using (var output = File.Create(temporary))
            {
                written = WritePng(field, assets, output);
            }

            if (written)
            {
                File.Move(temporary, target, overwrite: true);
                exported++;
            }
            else
            {
                File.Delete(temporary);
            }

            return false;
        });
        return exported;
    }

    private static bool WritePng(AssetTypeValueField field, AssetsFileInstance assets, Stream output)
    {
        var texture = TextureFile.ReadTextureFile(field);
        var encoded = texture.FillPictureData(assets);
        return texture.DecodeTextureImage(encoded, output, ImageExportType.Png, 100);
    }

    private static void Visit(
        string bundlePath,
        AssetClassID type,
        Func<AssetsManager, AssetsFileInstance, AssetFileInfo, bool> visitor,
        Action<AssetsManager>? keepOpen = null)
    {
        var manager = new AssetsManager();
        try
        {
            var bundle = manager.LoadBundleFile(bundlePath, true);
            var directories = bundle.file.BlockAndDirInfo.DirectoryInfos;

            for (var i = 0; i < directories.Count; i++)
            {
                if (!bundle.file.IsAssetsFile(i))
                {
                    continue;
                }

                var assets = manager.LoadAssetsFileFromBundle(bundle, i, false);
                foreach (var info in assets.file.GetAssetsOfType(type))
                {
                    if (visitor(manager, assets, info))
                    {
                        return;
                    }
                }
            }

            keepOpen?.Invoke(manager);
        }
        finally
        {
            manager.UnloadAll(true);
        }
    }
}
