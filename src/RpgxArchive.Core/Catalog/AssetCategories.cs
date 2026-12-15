using System.Text.RegularExpressions;

namespace RpgxArchive.Core.Catalog;

public static partial class AssetCategories
{
    public const string Voice = "voice";

    public static readonly IReadOnlyList<string> All =
    [
        "adv", "image", "spine", "live2d", "audio", Voice, "effect", "skill", "battle", "background", "ui", "system", "other",
    ];

    public static string Of(string assetPath)
    {
        var first = assetPath.Split('/', 2)[0];

        if (SpineFolder().IsMatch(first))
        {
            return "spine";
        }

        return first.ToLowerInvariant() switch
        {
            "ev_spine" => "spine",
            "adv" => "adv",
            "image" => "image",
            "audio" => "audio",
            "live2d" => "live2d",
            "effect" => "effect",
            "skillhr" => "skill",
            "battle" or "battlebg" => "battle",
            "background" => "background",
            "ui" => "ui",
            "system" or "table" => "system",
            _ => "other",
        };
    }

    public static IReadOnlySet<string> Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            return All.ToHashSet();
        }

        var requested = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.ToLowerInvariant())
            .ToHashSet();

        var unknown = requested.Except(All).ToList();
        if (unknown.Count > 0)
        {
            throw new ArgumentException($"Unknown categories: {string.Join(", ", unknown)}. Known: {string.Join(", ", All)}");
        }

        return requested;
    }

    [GeneratedRegex(@"^(Chr|Bos|Ene)_\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex SpineFolder();
}
