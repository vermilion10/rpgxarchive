using System.Globalization;
using System.Text;

namespace RpgxArchive.Web;

public static class Romaji
{
    private static readonly string[] Initials =
        ["k", "kk", "n", "t", "tt", "r", "m", "b", "pp", "s", "ss", "", "j", "jj", "ch", "k", "t", "p", "h"];

    private static readonly string[] Vowels =
        ["a", "e", "ya", "ye", "o", "e", "yo", "ye", "o", "wa", "we", "we", "yo", "u", "wo", "we", "wi", "yu", "u", "ui", "i"];

    private static readonly string[] Finals =
        ["", "ku", "ku", "ku", "n", "n", "n", "t", "ru", "ru", "ru", "ru", "ru", "ru", "ru", "ru", "mu", "pu", "pu", "t", "t", "n", "t", "t", "ku", "t", "pu", "t"];

    private static readonly Dictionary<string, string> Kana = BuildKana();

    public static string FromHangul(string text)
    {
        var words = new List<string>();
        foreach (var word in text.Split([' ', '　', '·', '・', '=', '＝'], StringSplitOptions.RemoveEmptyEntries))
        {
            var built = new StringBuilder();
            var doubleNext = false;
            var first = true;
            foreach (var ch in word)
            {
                if (ch < 0xAC00 || ch > 0xD7A3)
                {
                    built.Append(char.ToLowerInvariant(ch));
                    first = false;
                    continue;
                }

                var index = ch - 0xAC00;
                var initial = index / (21 * 28);
                var vowel = index % (21 * 28) / 28;
                var final = index % 28;
                var syllable = Syllable(initial, vowel, first);
                if (doubleNext && syllable.Length > 0 && !"aeiou".Contains(syllable[0]))
                {
                    built.Append(syllable[0] == 'c' ? 't' : syllable[0]);
                }

                built.Append(syllable);
                doubleNext = final is 19 or 20;
                if (!doubleNext)
                {
                    built.Append(Finals[final]);
                }

                first = false;
            }

            if (built.Length > 0)
            {
                words.Add(built.ToString());
            }
        }

        return Title(string.Join(' ', words));
    }

    public static string FromKana(string text)
    {
        var built = new StringBuilder();
        var doubleNext = false;
        var normalized = text.Normalize(NormalizationForm.FormKC);
        for (var i = 0; i < normalized.Length; i++)
        {
            var ch = normalized[i];
            if (ch is 'っ' or 'ッ')
            {
                doubleNext = true;
                continue;
            }

            if (ch == 'ー')
            {
                if (built.Length > 0 && "aeiou".Contains(built[^1]))
                {
                    built.Append(built[^1]);
                }

                continue;
            }

            string? piece = null;
            if (i + 1 < normalized.Length && Kana.TryGetValue(normalized.Substring(i, 2), out var pair))
            {
                piece = pair;
                i++;
            }
            else if (Kana.TryGetValue(ch.ToString(), out var single))
            {
                piece = single;
            }

            if (piece is null)
            {
                if (char.IsWhiteSpace(ch) || ch is '・' or '=' or '＝')
                {
                    if (built.Length > 0 && built[^1] != ' ')
                    {
                        built.Append(' ');
                    }
                }

                doubleNext = false;
                continue;
            }

            if (doubleNext && piece.Length > 0 && !"aeiou".Contains(piece[0]))
            {
                built.Append(piece[0] == 'c' ? 't' : piece[0]);
            }

            doubleNext = false;
            built.Append(piece);
        }

        return Title(built.ToString().Trim());
    }

    public static string Name(string japanese, string? korean)
    {
        var separators = new[] { ' ', '　', '・', '･', '=', '＝' };
        var japaneseWords = japanese.Split(separators, StringSplitOptions.RemoveEmptyEntries);
        var koreanWords = (korean ?? "").Split([' ', '　', '·', '・'], StringSplitOptions.RemoveEmptyEntries);
        bool IsKana(string word) => HasKana(word) && !HasKanji(word);

        if (japaneseWords.Length > 0 && japaneseWords.All(IsKana))
        {
            return FromKana(japanese);
        }

        if (koreanWords.Length == 0)
        {
            return "";
        }

        if (japaneseWords.Length != koreanWords.Length)
        {
            return FromHangul(korean!);
        }

        return string.Join(' ', japaneseWords.Select((word, i) => IsKana(word) ? FromKana(word) : FromHangul(koreanWords[i])))
            .Trim();
    }

    public static bool HasKanji(string text) =>
        text.Any(c => c is >= '一' and <= '鿿' or >= '㐀' and <= '䶿' or '々');

    public static bool HasKana(string text) =>
        text.Any(c => c is >= 'ぁ' and <= 'ゖ' or >= 'ァ' and <= 'ヺ');

    private static string Syllable(int initial, int vowel, bool first)
    {
        var consonant = !first && initial == 0 ? "g" : !first && initial == 3 ? "d" : Initials[initial];
        var sound = Vowels[vowel];
        var schwa = vowel == 18;
        var glide = sound is "ya" or "yu" or "yo";
        return initial switch
        {
            9 or 10 when sound == "i" => "shi",
            9 or 10 when glide => "sh" + sound[1..],
            10 or 13 when schwa => "tsu",
            12 or 13 when sound == "i" => "ji",
            12 or 13 when glide => "j" + sound[1..],
            12 when schwa => "zu",
            12 when sound is "a" or "e" or "o" or "u" => "z" + sound,
            17 when sound == "u" && first => "fu",
            14 when sound == "i" => "chi",
            14 when glide => "ch" + sound[1..],
            14 when schwa => "tsu",
            18 when sound == "u" => "fu",
            3 or 4 or 16 when schwa => consonant[..1] + "o",
            _ => consonant + sound,
        };
    }

    private static string Title(string text) =>
        CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text);

    private static Dictionary<string, string> BuildKana()
    {
        const string rows =
            "あa いi うu えe おo かka きki くku けke こko さsa しshi すsu せse そso たta ちchi つtsu てte とto " +
            "なna にni ぬnu ねne のno はha ひhi ふfu へhe ほho まma みmi むmu めme もmo やya ゆyu よyo " +
            "らra りri るru れre ろro わwa ゐi ゑe をo んn がga ぎgi ぐgu げge ごgo ざza じji ずzu ぜze ぞzo " +
            "だda ぢji づzu でde どdo ばba びbi ぶbu べbe ぼbo ぱpa ぴpi ぷpu ぺpe ぽpo ぁa ぃi ぅu ぇe ぉo ゃya ゅyu ょyo ゔvu";
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in rows.Split(' '))
        {
            var kana = entry[..1];
            var sound = entry[1..];
            map[kana] = sound;
            map[((char)(kana[0] + 0x60)).ToString()] = sound;
        }

        foreach (var (stem, consonant) in new[] { ("き", "ky"), ("し", "sh"), ("ち", "ch"), ("に", "ny"), ("ひ", "hy"), ("み", "my"), ("り", "ry"), ("ぎ", "gy"), ("じ", "j"), ("び", "by"), ("ぴ", "py") })
        {
            foreach (var (small, vowel) in new[] { ("ゃ", "a"), ("ゅ", "u"), ("ょ", "o") })
            {
                map[stem + small] = consonant + vowel;
                map[((char)(stem[0] + 0x60)).ToString() + (char)(small[0] + 0x60)] = consonant + vowel;
            }
        }

        foreach (var (pairText, sound) in new[] { ("ティ", "ti"), ("ディ", "di"), ("ファ", "fa"), ("フィ", "fi"), ("フェ", "fe"), ("フォ", "fo"), ("ウィ", "wi"), ("ウェ", "we"), ("ウォ", "wo"), ("ヴァ", "va"), ("ヴィ", "vi"), ("ヴェ", "ve"), ("ヴォ", "vo"), ("シェ", "she"), ("ジェ", "je"), ("チェ", "che"), ("トゥ", "tu"), ("ドゥ", "du") })
        {
            map[pairText] = sound;
        }

        return map;
    }
}
