using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace RpgxArchive.Core.Unity;

public sealed record TextAssetData(string Name, byte[] Data);

public static class BundleReader
{
    public static List<TextAssetData> ReadTextAssets(string bundlePath)
    {
        var manager = new AssetsManager();
        try
        {
            var bundle = manager.LoadBundleFile(bundlePath, true);
            var results = new List<TextAssetData>();
            var directories = bundle.file.BlockAndDirInfo.DirectoryInfos;

            for (var i = 0; i < directories.Count; i++)
            {
                if (!bundle.file.IsAssetsFile(i))
                {
                    continue;
                }

                var assets = manager.LoadAssetsFileFromBundle(bundle, i, false);
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.TextAsset))
                {
                    var field = manager.GetBaseField(assets, info);
                    results.Add(new TextAssetData(field["m_Name"].AsString, field["m_Script"].AsByteArray));
                }
            }

            return results;
        }
        finally
        {
            manager.UnloadAll(true);
        }
    }
}
