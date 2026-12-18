// Stands in for the Unicode security checks Godot's TextServer offers the GDScript front end
// (TextServer::FEATURE_UNICODE_SECURITY: is_confusable and spoof_check), which Godot answers with ICU's spoof checker.
// ICU is not available to a trimmed, AOT-compiled .NET library without a native dependency, so this approximates it:
// - spoof_check: ICU's "moderately restrictive" level of UTS #39 (an identifier may mix Latin with one other script,
//   except Cyrillic, Greek and Cherokee, plus the Han-based combinations of Japanese, Korean and Chinese);
// - is_confusable: UTS #39 skeletons for the characters that look like the ASCII letters of GDScript's keywords.
// TODO(issue): generate the full UTS #39 confusables and script tables from Unicode's data files, so every identifier ICU
// flags is flagged here too (Godot's own test scripts pass with this subset).

using System.Text;

namespace Codalus.GDScript;

internal static class UnicodeSecurity
{
    private enum Script
    {
        Common,
        Latin,
        Greek,
        Cyrillic,
        Cherokee,
        Han,
        Hiragana,
        Katakana,
        Hangul,
        Bopomofo,
        Other,
    }

    // Characters whose UTS #39 skeleton is an ASCII letter (prototype), for the letters GDScript keywords use.
    private static readonly Dictionary<int, char> s_confusables = new()
    {
        // Cyrillic.
        [0x0430] = 'a', [0x0435] = 'e', [0x043E] = 'o', [0x0440] = 'p', [0x0441] = 'c', [0x0443] = 'y', [0x0445] = 'x',
        [0x0456] = 'i', [0x0458] = 'j', [0x0455] = 's', [0x04BB] = 'h', [0x0501] = 'd', [0x051B] = 'q', [0x051D] = 'w',
        [0x0410] = 'A', [0x0412] = 'B', [0x0415] = 'E', [0x041A] = 'K', [0x041C] = 'M', [0x041D] = 'H', [0x041E] = 'O',
        [0x0420] = 'P', [0x0421] = 'C', [0x0422] = 'T', [0x0425] = 'X', [0x0406] = 'l', [0x0408] = 'J', [0x0405] = 'S',
        [0x04CF] = 'l', [0x0475] = 'v', [0x0461] = 'w', [0x0432] = 'B', [0x043A] = 'K', [0x043D] = 'H', [0x0442] = 'T',
        [0x0433] = 'r', [0x043F] = 'n', [0x0438] = 'u', [0x0491] = 'r',
        // Greek.
        [0x03BF] = 'o', [0x03B1] = 'a', [0x03BD] = 'v', [0x03C1] = 'p', [0x03B9] = 'i', [0x03C5] = 'u', [0x03BA] = 'K',
        [0x0391] = 'A', [0x0392] = 'B', [0x0395] = 'E', [0x0396] = 'Z', [0x0397] = 'H', [0x0399] = 'l', [0x039A] = 'K',
        [0x039C] = 'M', [0x039D] = 'N', [0x039F] = 'O', [0x03A1] = 'P', [0x03A4] = 'T', [0x03A5] = 'Y', [0x03A7] = 'X',
        [0x03F2] = 'c', [0x03F3] = 'j', [0x03C4] = 'T',
        // Latin look-alikes outside ASCII.
        [0x0251] = 'a', [0x0261] = 'g', [0x0131] = 'i', [0x0269] = 'i', [0x0237] = 'j', [0x026A] = 'l', [0x029F] = 'L',
        [0x1D00] = 'A', [0x1D04] = 'c', [0x1D05] = 'D', [0x1D07] = 'E', [0x1D0B] = 'K', [0x1D0D] = 'M', [0x1D0F] = 'o',
        [0x1D18] = 'P', [0x1D1B] = 'T', [0x1D1C] = 'u', [0x1D20] = 'v', [0x1D21] = 'w', [0x017F] = 'f',
    };

    /// <summary>
    /// Godot's <c>TextServer::is_confusable</c>: the index of the first word in <paramref name="dictionary"/> that
    /// <paramref name="text"/> is visually confusable with, or -1.
    /// </summary>
    public static int IsConfusable(string text, IReadOnlyList<string> dictionary)
    {
        var skeleton = Skeleton(text);
        for (var i = 0; i < dictionary.Count; i++)
        {
            if (string.Equals(skeleton, Skeleton(dictionary[i]), StringComparison.Ordinal))
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>Godot's <c>TextServer::spoof_check</c>: whether <paramref name="text"/> has misleading characters.</summary>
    public static bool SpoofCheck(string text)
    {
        var scripts = new HashSet<Script>();
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is 0x200B or 0x200C or 0x200D or 0x2060 or 0xFEFF or 0x00AD)
            {
                return true; // Invisible characters.
            }
            var script = GetScript(rune.Value);
            if (script != Script.Common)
            {
                scripts.Add(script);
            }
        }
        if (scripts.Count <= 1)
        {
            return false;
        }
        scripts.Remove(Script.Latin);
        // Highly restrictive: Latin with the Han-based scripts of one language.
        if (IsSubsetOf(scripts, Script.Han, Script.Hiragana, Script.Katakana)
            || IsSubsetOf(scripts, Script.Han, Script.Bopomofo)
            || IsSubsetOf(scripts, Script.Han, Script.Hangul))
        {
            return false;
        }
        // Moderately restrictive: Latin with one other script, except Cyrillic, Greek and Cherokee.
        if (scripts.Count == 1)
        {
            var other = scripts.First();
            return other is Script.Cyrillic or Script.Greek or Script.Cherokee;
        }
        return true;
    }

    private static bool IsSubsetOf(HashSet<Script> scripts, params Script[] allowed) => scripts.All(allowed.Contains);

    private static string Skeleton(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            var c = rune.Value;
            if (s_confusables.TryGetValue(c, out var prototype))
            {
                c = prototype;
            }
            else if (c is >= 0xFF21 and <= 0xFF3A or >= 0xFF41 and <= 0xFF5A)
            {
                c -= 0xFEE0; // Fullwidth Latin.
            }
            // Within ASCII, UTS #39 confuses I, l, 1 and | and O with 0.
            c = c switch
            {
                'I' or '1' or '|' => 'l',
                '0' => 'O',
                _ => c,
            };
            builder.Append(char.ConvertFromUtf32(c));
        }
        return builder.ToString().Replace("rn", "m", StringComparison.Ordinal);
    }

    private static Script GetScript(int c)
    {
        if (c < 0x80)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ? Script.Latin : Script.Common;
        }
        if (!Rune.IsValid(c))
        {
            return Script.Common;
        }
        var category = Rune.GetUnicodeCategory(new Rune(c));
        if (category is System.Globalization.UnicodeCategory.NonSpacingMark
            or System.Globalization.UnicodeCategory.SpacingCombiningMark
            or System.Globalization.UnicodeCategory.EnclosingMark
            or System.Globalization.UnicodeCategory.DecimalDigitNumber
            or System.Globalization.UnicodeCategory.ConnectorPunctuation
            or System.Globalization.UnicodeCategory.Format)
        {
            return Script.Common; // Common or Inherited: they take the script of their neighbours.
        }
        return c switch
        {
            0x00AA or 0x00BA or (>= 0x00C0 and <= 0x024F and not 0x00D7 and not 0x00F7) or (>= 0x0250 and <= 0x02AF)
                or (>= 0x1D00 and <= 0x1D7F) or (>= 0x1E00 and <= 0x1EFF) or (>= 0x2C60 and <= 0x2C7F)
                or (>= 0xA720 and <= 0xA7FF) or (>= 0xAB30 and <= 0xAB6F) or (>= 0xFF21 and <= 0xFF3A)
                or (>= 0xFF41 and <= 0xFF5A) => Script.Latin,
            (>= 0x0370 and <= 0x03FF) or (>= 0x1F00 and <= 0x1FFF) => Script.Greek,
            (>= 0x0400 and <= 0x052F) or (>= 0x1C80 and <= 0x1C8F) or (>= 0x2DE0 and <= 0x2DFF)
                or (>= 0xA640 and <= 0xA69F) => Script.Cyrillic,
            (>= 0x13A0 and <= 0x13FF) or (>= 0xAB70 and <= 0xABBF) => Script.Cherokee,
            (>= 0x2E80 and <= 0x2FDF) or 0x3005 or 0x3007 or (>= 0x3021 and <= 0x3029) or (>= 0x3400 and <= 0x4DBF)
                or (>= 0x4E00 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF) or (>= 0x20000 and <= 0x3FFFF) => Script.Han,
            (>= 0x3040 and <= 0x309F) => Script.Hiragana,
            (>= 0x30A0 and <= 0x30FF) or (>= 0x31F0 and <= 0x31FF) or (>= 0xFF66 and <= 0xFF9F) => Script.Katakana,
            (>= 0x1100 and <= 0x11FF) or (>= 0x3130 and <= 0x318F) or (>= 0xA960 and <= 0xA97F)
                or (>= 0xAC00 and <= 0xD7FF) => Script.Hangul,
            (>= 0x3100 and <= 0x312F) or (>= 0x31A0 and <= 0x31BF) => Script.Bopomofo,
            _ when category is System.Globalization.UnicodeCategory.UppercaseLetter
                or System.Globalization.UnicodeCategory.LowercaseLetter
                or System.Globalization.UnicodeCategory.TitlecaseLetter
                or System.Globalization.UnicodeCategory.ModifierLetter
                or System.Globalization.UnicodeCategory.OtherLetter
                or System.Globalization.UnicodeCategory.LetterNumber => Script.Other,
            _ => Script.Common,
        };
    }
}
