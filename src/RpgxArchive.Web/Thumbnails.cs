using System.Collections.Concurrent;
using StbImageSharp;
using StbImageWriteSharp;

namespace RpgxArchive.Web;

public sealed class Thumbnails(AssetStore store)
{
    private const int Width = 300;
    private const int Height = 400;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);

    public async Task<string?> PortraitAsync(string assetPath, CancellationToken cancellationToken)
    {
        var target = Path.Combine(store.CacheRoot, "portrait", assetPath.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(target))
        {
            return target;
        }

        var source = await store.ImagePngAsync(assetPath, cancellationToken);
        if (source is null)
        {
            return null;
        }

        var facePath = FaceIconPath(assetPath);
        var face = facePath is null ? null : await store.ImagePngAsync(facePath, cancellationToken);

        var gate = _gates.GetOrAdd(target, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(target))
            {
                await Task.Run(() => Write(source, face, target), cancellationToken);
            }
        }
        finally
        {
            gate.Release();
        }

        return File.Exists(target) ? target : null;
    }

    private static string? FaceIconPath(string assetPath)
    {
        var match = System.Text.RegularExpressions.Regex.Match(assetPath, @"^Image/Chr/(?:L|XL|M)/(.+?)_(?:l|xl|m)(?:_\d+)?\.png$");
        return match.Success ? $"Image/Chr/S/{match.Groups[1].Value}_s.png" : null;
    }

    private static void Write(string source, string? face, string target)
    {
        var image = ImageResult.FromMemory(File.ReadAllBytes(source), StbImageSharp.ColorComponents.RedGreenBlueAlpha);
        var located = face is null ? null : LocateFace(image, ImageResult.FromMemory(File.ReadAllBytes(face), StbImageSharp.ColorComponents.RedGreenBlueAlpha));
        var (left, top, side) = located is { } box
            ? (box.X + box.Side / 2 - box.Side, box.Y - box.Side * 35 / 100, box.Side * 2)
            : PortraitCrop(image);
        var pixels = Resample(image, left, top, side, Width, Height);

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + ".tmp";
        using (var output = File.Create(temporary))
        {
            new ImageWriter().WritePng(pixels, Width, Height, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, output);
        }

        File.Move(temporary, target, overwrite: true);
    }

    private static (int X, int Y, int Side)? LocateFace(ImageResult image, ImageResult icon)
    {
        const int factor = 8;
        var width = image.Width / factor;
        var height = image.Height / factor;
        var small = Luminance(Resample(image, 0, 0, width * factor, width, height), width, height);
        (double Score, int X, int Y, int Side)? best = null;
        for (var side = 12; side <= 38 && side < height; side += 2)
        {
            var template = Luminance(Resample(icon, 0, 0, icon.Width, side, side), side, side);
            for (var y = 0; y + side <= height; y++)
            {
                for (var x = 0; x + side <= width; x++)
                {
                    double sum = 0;
                    for (var ty = 0; ty < side; ty++)
                    {
                        var row = (y + ty) * width + x;
                        var trow = ty * side;
                        for (var tx = 0; tx < side; tx++)
                        {
                            var d = small[row + tx] - template[trow + tx];
                            sum += d * d;
                        }
                    }

                    var score = sum / (side * side);
                    if (best is null || score < best.Value.Score)
                    {
                        best = (score, x, y, side);
                    }
                }
            }
        }

        return best is { } found && found.Score < 1500
            ? (found.X * factor, found.Y * factor, found.Side * factor)
            : null;
    }

    private static float[] Luminance(byte[] rgba, int width, int height)
    {
        var result = new float[width * height];
        for (var i = 0; i < result.Length; i++)
        {
            var o = i * 4;
            result[i] = (rgba[o] + rgba[o + 1] + rgba[o + 2]) / 3f * (rgba[o + 3] / 255f);
        }

        return result;
    }

    private static (int Left, int Top, int CropWidth) PortraitCrop(ImageResult image)
    {
        int minX = image.Width, minY = image.Height, maxX = -1, maxY = -1;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                if (image.Data[(y * image.Width + x) * 4 + 3] > 24)
                {
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y);
                    maxY = Math.Max(maxY, y);
                }
            }
        }

        if (maxX < 0)
        {
            var whole = Math.Min(image.Width, image.Height);
            return ((image.Width - whole) / 2, (image.Height - whole) / 2, whole);
        }

        var width = maxX - minX + 1;
        var height = maxY - minY + 1;
        var portrait = (int)(height * 0.5);
        var headBottom = minY + height / 6;
        long sum = 0, count = 0;
        for (var y = minY; y < headBottom; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                if (image.Data[(y * image.Width + x) * 4 + 3] > 24)
                {
                    sum += x;
                    count++;
                }
            }
        }

        var centre = count > 0 ? (int)(sum / count) : minX + width / 2;
        return (centre - portrait / 2, Math.Max(0, minY - portrait / 25), portrait);
    }

    private static byte[] Resample(ImageResult image, int left, int top, int cropWidth, int width, int height)
    {
        var result = new byte[width * height * 4];
        var scale = cropWidth / (double)width;
        for (var y = 0; y < height; y++)
        {
            var y0 = top + y * scale;
            var y1 = y0 + scale;
            for (var x = 0; x < width; x++)
            {
                var x0 = left + x * scale;
                var x1 = x0 + scale;
                double r = 0, g = 0, b = 0, a = 0, weight = 0;
                for (var sy = (int)Math.Floor(y0); sy < Math.Ceiling(y1); sy++)
                {
                    var wy = Math.Min(y1, sy + 1) - Math.Max(y0, sy);
                    for (var sx = (int)Math.Floor(x0); sx < Math.Ceiling(x1); sx++)
                    {
                        var w = wy * (Math.Min(x1, sx + 1) - Math.Max(x0, sx));
                        weight += w;
                        if (sx < 0 || sy < 0 || sx >= image.Width || sy >= image.Height)
                        {
                            continue;
                        }

                        var i = (sy * image.Width + sx) * 4;
                        var alpha = image.Data[i + 3] * w;
                        r += image.Data[i] * alpha;
                        g += image.Data[i + 1] * alpha;
                        b += image.Data[i + 2] * alpha;
                        a += alpha;
                    }
                }

                var o = (y * width + x) * 4;
                if (a > 0)
                {
                    result[o] = (byte)Math.Round(r / a);
                    result[o + 1] = (byte)Math.Round(g / a);
                    result[o + 2] = (byte)Math.Round(b / a);
                    result[o + 3] = (byte)Math.Round(Math.Min(255, a / weight));
                }
            }
        }

        return result;
    }
}
