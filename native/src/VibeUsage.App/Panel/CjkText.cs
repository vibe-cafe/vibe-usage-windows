using System.Collections.Generic;
using System.Text;

namespace VibeUsage.App.Panel;

/// <summary>
/// Where a string's Chinese is (#167). Neither bundled typeface nor the classic
/// panel's system face has Chinese; Windows draws it in Microsoft YaHei UI,
/// which has light, regular and bold faces only. Asked for semibold (600) it
/// gives the regular face with a faint synthetic emboldening, where the Mac's
/// PingFang has a true semibold and the frozen Tauri panel's browser picks
/// YaHei Bold for CSS 600. So the Chinese of a semibold text is asked for bold
/// (700), and only the Chinese: Latin letters, digits and symbols keep their
/// semibold face. Pure, for the tests.
/// </summary>
internal static class CjkText
{
    /// <summary>
    /// Han ideographs, CJK punctuation and symbols, kana, bopomofo and the full-width forms. Hangul
    /// (compatibility jamo U+3130–318F, syllables from U+AC00) is left out: no Korean reaches a
    /// semibold text, and YaHei is not what draws it.
    /// </summary>
    public static bool IsCjk(int codePoint) => codePoint switch
    {
        >= 0x2E80 and <= 0x2FDF => true,   // radicals
        >= 0x3000 and <= 0x30FF => true,   // CJK symbols and punctuation, hiragana, katakana
        >= 0x3100 and <= 0x312F => true,   // bopomofo
        >= 0x3190 and <= 0x31FF => true,   // kanbun, bopomofo extended, CJK strokes, katakana extensions
        >= 0x3200 and <= 0x33FF => true,   // enclosed letters, compatibility
        >= 0x3400 and <= 0x4DBF => true,   // extension A
        >= 0x4E00 and <= 0x9FFF => true,   // unified ideographs
        >= 0xF900 and <= 0xFAFF => true,   // compatibility ideographs
        >= 0xFE30 and <= 0xFE4F => true,   // compatibility forms
        >= 0xFF00 and <= 0xFFEF => true,   // half-width and full-width forms (，：（）…)
        >= 0x20000 and <= 0x3FFFF => true, // extensions B and on
        _ => false,
    };

    /// <summary>Whether <paramref name="text"/> has any Chinese at all (none in null).</summary>
    public static bool Has(string? text)
    {
        if (text == null) return false;
        for (int i = 0; i < text.Length; i++)
        {
            if (IsCjk(CodePointAt(text, ref i))) return true;
        }
        return false;
    }

    /// <summary>
    /// <paramref name="text"/> cut into its Chinese and other stretches, in order,
    /// joined back they give the text unchanged.
    /// </summary>
    public static IReadOnlyList<(string Text, bool Cjk)> Split(string? text)
    {
        var parts = new List<(string, bool)>();
        if (text == null) return parts;
        var current = new StringBuilder();
        bool? currentCjk = null;
        for (int i = 0; i < text.Length; i++)
        {
            int start = i;
            bool cjk = IsCjk(CodePointAt(text, ref i));
            if (currentCjk is bool was && was != cjk)
            {
                parts.Add((current.ToString(), was));
                current.Clear();
            }
            currentCjk = cjk;
            current.Append(text, start, i - start + 1);
        }
        if (currentCjk is bool last) parts.Add((current.ToString(), last));
        return parts;
    }

    /// <summary>The code point at <paramref name="i"/>, stepping over a surrogate pair's second half; a lone surrogate is itself.</summary>
    private static int CodePointAt(string text, ref int i)
    {
        if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
        {
            int cp = char.ConvertToUtf32(text[i], text[i + 1]);
            i++;
            return cp;
        }
        return text[i];
    }
}
