using AssetsTools.NET;
using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;

namespace RpgxArchive.Core.Unity;

public static class StageAssets
{
    public static byte[]? ReadAudioClip(string bundlePath, string name)
    {
        var manager = new AssetsManager();
        try
        {
            var bundle = manager.LoadBundleFile(bundlePath, true);
            foreach (var assets in AssetsFiles(manager, bundle))
            {
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.AudioClip))
                {
                    var field = manager.GetBaseField(assets, info);
                    if (!string.Equals(field["m_Name"].AsString, name, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var resource = field["m_Resource"];
                    var source = resource["m_Source"].AsString;
                    var offset = (long)resource["m_Offset"].AsULong;
                    var size = (int)resource["m_Size"].AsULong;
                    var data = BundleHelper.LoadAssetDataFromBundle(bundle.file, source[(source.LastIndexOf('/') + 1)..]);
                    return data is null || offset + size > data.Length ? null : data.AsSpan((int)offset, size).ToArray();
                }
            }

            return null;
        }
        finally
        {
            manager.UnloadAll(true);
        }
    }

    public static List<string> SpriteNames(string bundlePath)
    {
        var names = new List<string>();
        var manager = new AssetsManager();
        try
        {
            var bundle = manager.LoadBundleFile(bundlePath, true);
            foreach (var assets in AssetsFiles(manager, bundle))
            {
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.Sprite))
                {
                    names.Add(manager.GetBaseField(assets, info)["m_Name"].AsString);
                }
            }

            return names;
        }
        finally
        {
            manager.UnloadAll(true);
        }
    }

    public static int ExportSpritesPng(string bundlePath, IReadOnlyDictionary<string, string> targets)
    {
        var exported = 0;
        var manager = new AssetsManager();
        try
        {
            var bundle = manager.LoadBundleFile(bundlePath, true);
            foreach (var assets in AssetsFiles(manager, bundle))
            {
                var decoded = new Dictionary<long, (byte[] Pixels, int Width, int Height)?>();
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.Sprite))
                {
                    var sprite = manager.GetBaseField(assets, info);
                    if (!targets.TryGetValue(sprite["m_Name"].AsString, out var target) || File.Exists(target))
                    {
                        continue;
                    }

                    var renderData = sprite["m_RD"];
                    var texturePointer = renderData["texture"];
                    if (texturePointer["m_FileID"].AsInt != 0)
                    {
                        continue;
                    }

                    var pathId = texturePointer["m_PathID"].AsLong;
                    if (!decoded.TryGetValue(pathId, out var texture))
                    {
                        texture = DecodeTexture(manager, assets, pathId);
                        decoded[pathId] = texture;
                    }

                    if (texture is null)
                    {
                        continue;
                    }

                    var rect = renderData["textureRect"];
                    var pixels = Crop(texture.Value, rect["x"].AsFloat, rect["y"].AsFloat, rect["width"].AsFloat, rect["height"].AsFloat,
                        out var width, out var height);
                    if (pixels is null)
                    {
                        continue;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    var temporary = target + ".tmp";
                    bool written;
                    using (var output = File.Create(temporary))
                    {
                        written = TextureOperations.WriteRawImage(pixels, width, height, output, ImageExportType.Png, 100);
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
                }
            }

            return exported;
        }
        finally
        {
            manager.UnloadAll(true);
        }
    }

    public static bool ComposeActorPng(string bundlePath, string name, string target, int canvasSize = 1024)
    {
        var manager = new AssetsManager();
        try
        {
            var bundle = manager.LoadBundleFile(bundlePath, true);
            foreach (var assets in AssetsFiles(manager, bundle))
            {
                var sprites = new Dictionary<long, AssetTypeValueField>();
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.Sprite))
                {
                    sprites[info.PathId] = manager.GetBaseField(assets, info);
                }

                if (sprites.Count == 0)
                {
                    continue;
                }

                var transforms = new Dictionary<long, (float X, float Y, long Father)>();
                var transformByObject = new Dictionary<long, long>();
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.Transform))
                {
                    var field = manager.GetBaseField(assets, info);
                    var position = field["m_LocalPosition"];
                    transforms[info.PathId] = (position["x"].AsFloat, position["y"].AsFloat, field["m_Father"]["m_PathID"].AsLong);
                    transformByObject[field["m_GameObject"]["m_PathID"].AsLong] = info.PathId;
                }

                var widgets = new List<(long Sprite, float X, float Y, int Width, int Height, int Depth)>();
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.MonoBehaviour))
                {
                    AssetTypeValueField field;
                    try
                    {
                        field = manager.GetBaseField(assets, info);
                    }
                    catch
                    {
                        continue;
                    }

                    var spriteField = field["mSprite"];
                    if (spriteField.IsDummy || !sprites.ContainsKey(spriteField["m_PathID"].AsLong))
                    {
                        continue;
                    }

                    float x = 0, y = 0;
                    if (transformByObject.TryGetValue(field["m_GameObject"]["m_PathID"].AsLong, out var transformId))
                    {
                        var current = transformId;
                        while (transforms.TryGetValue(current, out var node))
                        {
                            if (!transforms.ContainsKey(node.Father))
                            {
                                break;
                            }

                            x += node.X;
                            y += node.Y;
                            current = node.Father;
                        }
                    }

                    widgets.Add((spriteField["m_PathID"].AsLong, x, y, field["mWidth"].AsInt, field["mHeight"].AsInt, field["mDepth"].AsInt));
                }

                var named = sprites.FirstOrDefault(s => string.Equals(s.Value["m_Name"].AsString, name, StringComparison.OrdinalIgnoreCase));
                if (named.Value is null)
                {
                    return false;
                }

                var body = widgets.Where(w => w.Depth == widgets.Min(v => v.Depth)).OrderByDescending(w => w.Width * w.Height).FirstOrDefault();
                var face = widgets.FirstOrDefault(w => w.Sprite == named.Key);
                var layers = new List<(long Sprite, float X, float Y, int Width, int Height, int Depth)>();
                if (body.Width > 0)
                {
                    layers.Add(body);
                }

                if (face.Width > 0 && face.Sprite != body.Sprite)
                {
                    layers.Add(face);
                }

                if (layers.Count == 0)
                {
                    layers.Add((named.Key, 0, 0, (int)named.Value["m_Rect"]["width"].AsFloat, (int)named.Value["m_Rect"]["height"].AsFloat, 0));
                }

                var decoded = new Dictionary<long, (byte[] Pixels, int Width, int Height)?>();
                var canvas = new byte[canvasSize * canvasSize * 4];
                var bottom = layers[0].Y - layers[0].Height / 2f;
                var shift = -canvasSize / 2f - bottom;
                foreach (var layer in layers)
                {
                    var sprite = sprites[layer.Sprite];
                    var pathId = sprite["m_RD"]["texture"]["m_PathID"].AsLong;
                    if (!decoded.TryGetValue(pathId, out var texture))
                    {
                        texture = DecodeTexture(manager, assets, pathId);
                        decoded[pathId] = texture;
                    }

                    if (texture is null)
                    {
                        continue;
                    }

                    var rect = sprite["m_RD"]["textureRect"];
                    var pixels = Crop(texture.Value, rect["x"].AsFloat, rect["y"].AsFloat, rect["width"].AsFloat, rect["height"].AsFloat,
                        out var width, out var height);
                    if (pixels is null)
                    {
                        continue;
                    }

                    var left = (int)MathF.Round(canvasSize / 2f + layer.X - width / 2f);
                    var top = (int)MathF.Round(canvasSize / 2f - (layer.Y + shift) - height / 2f);
                    Blend(canvas, canvasSize, pixels, width, height, left, top);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var temporary = target + ".tmp";
                bool written;
                using (var output = File.Create(temporary))
                {
                    written = TextureOperations.WriteRawImage(canvas, canvasSize, canvasSize, output, ImageExportType.Png, 100);
                }

                if (written)
                {
                    File.Move(temporary, target, overwrite: true);
                }
                else
                {
                    File.Delete(temporary);
                }

                return written;
            }

            return false;
        }
        finally
        {
            manager.UnloadAll(true);
        }
    }

    public static bool ComposeEventPng(string bundlePath, string name, string target)
    {
        var manager = new AssetsManager();
        try
        {
            var bundle = manager.LoadBundleFile(bundlePath, true);
            foreach (var assets in AssetsFiles(manager, bundle))
            {
                var sprites = new Dictionary<long, AssetTypeValueField>();
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.Sprite))
                {
                    sprites[info.PathId] = manager.GetBaseField(assets, info);
                }

                if (sprites.Count == 0)
                {
                    continue;
                }

                var objectNames = new Dictionary<long, string>();
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.GameObject))
                {
                    objectNames[info.PathId] = manager.GetBaseField(assets, info)["m_Name"].AsString;
                }

                var transforms = new Dictionary<long, (long GameObject, long Father, float X, float Y)>();
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.Transform))
                {
                    var field = manager.GetBaseField(assets, info);
                    var position = field["m_LocalPosition"];
                    transforms[info.PathId] = (field["m_GameObject"]["m_PathID"].AsLong, field["m_Father"]["m_PathID"].AsLong,
                        position["x"].AsFloat, position["y"].AsFloat);
                }

                var node = transforms
                    .Where(t => string.Equals(objectNames.GetValueOrDefault(t.Value.GameObject), name, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(t => transforms.ContainsKey(t.Value.Father) && transforms.ContainsKey(transforms[t.Value.Father].Father) ? 1 : 0)
                    .Select(t => (long?)t.Key)
                    .FirstOrDefault();
                if (node is null)
                {
                    continue;
                }

                var widgets = new Dictionary<long, (long Sprite, int Depth)>();
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.MonoBehaviour))
                {
                    AssetTypeValueField field;
                    try
                    {
                        field = manager.GetBaseField(assets, info);
                    }
                    catch
                    {
                        continue;
                    }

                    var spriteField = field["mSprite"];
                    if (spriteField.IsDummy || !sprites.ContainsKey(spriteField["m_PathID"].AsLong))
                    {
                        continue;
                    }

                    widgets[field["m_GameObject"]["m_PathID"].AsLong] = (spriteField["m_PathID"].AsLong, field["mDepth"].AsInt);
                }

                var layers = new List<(long Sprite, int Depth, float X, float Y, int Order)>();
                void Collect(long transformId, float x, float y)
                {
                    var current = transforms[transformId];
                    if (widgets.TryGetValue(current.GameObject, out var widget))
                    {
                        layers.Add((widget.Sprite, widget.Depth, x, y, layers.Count));
                    }

                    foreach (var child in transforms.Where(t => t.Value.Father == transformId))
                    {
                        Collect(child.Key, x + child.Value.X, y + child.Value.Y);
                    }
                }

                Collect(node.Value, 0, 0);
                if (layers.Count == 0)
                {
                    return false;
                }

                var decoded = new Dictionary<long, (byte[] Pixels, int Width, int Height)?>();
                var pieces = new List<(byte[] Pixels, int Width, int Height, float X, float Y)>();
                foreach (var layer in layers.OrderBy(l => l.Depth).ThenBy(l => l.Order))
                {
                    var sprite = sprites[layer.Sprite];
                    var renderData = sprite["m_RD"];
                    if (renderData["texture"]["m_FileID"].AsInt != 0)
                    {
                        continue;
                    }

                    var pathId = renderData["texture"]["m_PathID"].AsLong;
                    if (!decoded.TryGetValue(pathId, out var texture))
                    {
                        texture = DecodeTexture(manager, assets, pathId);
                        decoded[pathId] = texture;
                    }

                    if (texture is null)
                    {
                        continue;
                    }

                    var rect = renderData["textureRect"];
                    var pixels = Crop(texture.Value, rect["x"].AsFloat, rect["y"].AsFloat, rect["width"].AsFloat, rect["height"].AsFloat,
                        out var width, out var height);
                    if (pixels is not null)
                    {
                        pieces.Add((pixels, width, height, layer.X, layer.Y));
                    }
                }

                if (pieces.Count == 0)
                {
                    return false;
                }

                var canvasWidth = pieces.Max(p => p.Width);
                var canvasHeight = pieces.Max(p => p.Height);
                var canvas = new byte[canvasWidth * canvasHeight * 4];
                foreach (var piece in pieces)
                {
                    var left = (int)MathF.Round(canvasWidth / 2f + piece.X - piece.Width / 2f);
                    var top = (int)MathF.Round(canvasHeight / 2f - piece.Y - piece.Height / 2f);
                    Blend(canvas, canvasWidth, canvasHeight, piece.Pixels, piece.Width, piece.Height, left, top);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var temporary = target + ".tmp";
                bool written;
                using (var output = File.Create(temporary))
                {
                    written = TextureOperations.WriteRawImage(canvas, canvasWidth, canvasHeight, output, ImageExportType.Png, 100);
                }

                if (written)
                {
                    File.Move(temporary, target, overwrite: true);
                }
                else
                {
                    File.Delete(temporary);
                }

                return written;
            }

            return false;
        }
        finally
        {
            manager.UnloadAll(true);
        }
    }

    private static void Blend(byte[] canvas, int size, byte[] pixels, int width, int height, int left, int top) =>
        Blend(canvas, size, size, pixels, width, height, left, top);

    private static void Blend(byte[] canvas, int canvasWidth, int canvasHeight, byte[] pixels, int width, int height, int left, int top)
    {
        for (var row = 0; row < height; row++)
        {
            var y = top + row;
            if (y < 0 || y >= canvasHeight)
            {
                continue;
            }

            for (var column = 0; column < width; column++)
            {
                var x = left + column;
                if (x < 0 || x >= canvasWidth)
                {
                    continue;
                }

                var source = (row * width + column) * 4;
                var destination = (y * canvasWidth + x) * 4;
                var alpha = pixels[source + 3] / 255f;
                if (alpha <= 0)
                {
                    continue;
                }

                var under = canvas[destination + 3] / 255f;
                var outAlpha = alpha + under * (1 - alpha);
                for (var channel = 0; channel < 3; channel++)
                {
                    var value = (pixels[source + channel] * alpha + canvas[destination + channel] * under * (1 - alpha)) / outAlpha;
                    canvas[destination + channel] = (byte)Math.Clamp(MathF.Round(value), 0, 255);
                }

                canvas[destination + 3] = (byte)Math.Clamp(MathF.Round(outAlpha * 255), 0, 255);
            }
        }
    }

    private static (byte[] Pixels, int Width, int Height)? DecodeTexture(AssetsManager manager, AssetsFileInstance assets, long pathId)
    {
        var info = assets.file.GetAssetInfo(pathId);
        if (info is null)
        {
            return null;
        }

        var texture = TextureFile.ReadTextureFile(manager.GetBaseField(assets, info));
        var encoded = texture.FillPictureData(assets);
        var pixels = texture.DecodeTextureRaw(encoded, false);
        return pixels is null ? null : (pixels, texture.m_Width, texture.m_Height);
    }

    private static byte[]? Crop((byte[] Pixels, int Width, int Height) texture, float x, float y, float w, float h, out int width, out int height)
    {
        var left = Math.Clamp((int)MathF.Round(x), 0, texture.Width);
        var bottom = Math.Clamp((int)MathF.Round(y), 0, texture.Height);
        width = Math.Clamp((int)MathF.Round(w), 0, texture.Width - left);
        height = Math.Clamp((int)MathF.Round(h), 0, texture.Height - bottom);
        if (width == 0 || height == 0)
        {
            return null;
        }

        var result = new byte[width * height * 4];
        for (var row = 0; row < height; row++)
        {
            var sourceRow = bottom + height - 1 - row;
            Buffer.BlockCopy(texture.Pixels, (sourceRow * texture.Width + left) * 4, result, row * width * 4, width * 4);
        }

        return result;
    }

    private static IEnumerable<AssetsFileInstance> AssetsFiles(AssetsManager manager, BundleFileInstance bundle)
    {
        var directories = bundle.file.BlockAndDirInfo.DirectoryInfos;
        for (var i = 0; i < directories.Count; i++)
        {
            if (bundle.file.IsAssetsFile(i))
            {
                yield return manager.LoadAssetsFileFromBundle(bundle, i, false);
            }
        }
    }
}
