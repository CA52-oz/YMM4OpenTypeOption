// このファイルは bluemistel（あおもや）様の YMM4-FontEffect (MIT License) を元に改変したものです。
// https://github.com/bluemistel/YMM4-FontEffect

using System.Globalization;
using System.Text;

namespace OpenTypeOption;

/// <summary>適用範囲として選べる文字の種類。</summary>
[Flags]
internal enum CharClasses
{
    None = 0,
    Hiragana = 1 << 0,
    Katakana = 1 << 1,
    Kanji = 1 << 2,
    Symbol = 1 << 3,
    Digit = 1 << 4,
    Alphabet = 1 << 5,
}

/// <summary>エフェクトの設定のうち、OpenType 機能の適用に関わる部分をまとめたもの。</summary>
internal sealed record FeatureSpec((string Tag, int Value)[] Global, CharClasses Scope, string CustomRules)
{
    public bool HasAny => Global.Length > 0 || !string.IsNullOrWhiteSpace(CustomRules);

    /// <summary>設定が変わったかどうかを調べるための文字列。</summary>
    public string Key => string.Join(",", Global.Select(f => $"{f.Tag}={f.Value}")) + "|" + (int)Scope + "|" + CustomRules;
}

/// <summary>個別指定の1項目。Text があれば文字列一致、なければ Start〜End 文字目（1始まり）。</summary>
internal sealed record FeatureRule(string? Text, int Start, int End, string Tag, int Value);

internal static class CharClassifier
{
    public static CharClasses Classify(Rune rune)
    {
        var v = rune.Value;

        if (v is 0x3005 or 0x3006 or 0x3007) return CharClasses.Kanji;      // 々 〆 〇
        if (v == 0x30FB) return CharClasses.Symbol;                          // ・
        if (v is 0x309B or 0x309C) return CharClasses.Symbol;               // ゛ ゜

        if (v is >= 0x3041 and <= 0x309F) return CharClasses.Hiragana;
        if (v is (>= 0x30A0 and <= 0x30FF) or (>= 0x31F0 and <= 0x31FF) or (>= 0xFF66 and <= 0xFF9F))
            return CharClasses.Katakana;
        if (v is (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF) or (>= 0x20000 and <= 0x323AF))
            return CharClasses.Kanji;

        var category = Rune.GetUnicodeCategory(rune);
        if (category == UnicodeCategory.DecimalDigitNumber) return CharClasses.Digit;

        if (v is (>= 0x41 and <= 0x5A) or (>= 0x61 and <= 0x7A) or (>= 0xC0 and <= 0x24F and not 0xD7 and not 0xF7)
            or (>= 0xFF21 and <= 0xFF3A) or (>= 0xFF41 and <= 0xFF5A))
            return CharClasses.Alphabet;

        if (v is >= 0x3000 and <= 0x303F) return CharClasses.Symbol;
        if (category is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation
            or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation
            or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation
            or UnicodeCategory.OtherPunctuation or UnicodeCategory.MathSymbol
            or UnicodeCategory.CurrencySymbol or UnicodeCategory.ModifierSymbol or UnicodeCategory.OtherSymbol)
            return CharClasses.Symbol;

        return CharClasses.None;
    }
}

/// <summary>個別指定の文字列（例: "100"=twid, 1-3=ital, 6=nalt 2）を解析する。</summary>
internal static class RuleParser
{
    public static List<FeatureRule> Parse(string input, List<string> errors)
    {
        var rules = new List<FeatureRule>();
        if (string.IsNullOrWhiteSpace(input)) return rules;

        foreach (var raw in SplitEntries(Normalize(input)))
        {
            var entry = raw.Trim();
            if (entry.Length == 0) continue;
            if (!TryParseEntry(entry, rules, out var error))
                errors.Add($"{entry} → {error}");
        }
        return rules;
    }

    // 引用符の外にある全角記号を半角にそろえる。引用符の中の文字は、そのまま残す
    static string Normalize(string input)
    {
        var sb = new StringBuilder(input.Length);
        var inQuote = false;
        foreach (var c in input)
        {
            if (c is '"' or '“' or '”' or '＂')
            {
                inQuote = !inQuote;
                sb.Append('"');
                continue;
            }
            if (inQuote)
            {
                sb.Append(c);
                continue;
            }

            sb.Append(c switch
            {
                '、' or '，' or '；' or ';' or '\r' or '\n' => ',',
                '－' or '−' or '～' or '〜' => '-',
                '　' => ' ',
                >= '！' and <= '～' => (char)(c - 0xFEE0),
                _ => c,
            });
        }
        return sb.ToString();
    }

    // 引用符の外にある , で区切る
    static IEnumerable<string> SplitEntries(string s)
    {
        var sb = new StringBuilder();
        var inQuote = false;
        foreach (var c in s)
        {
            if (c == '"') inQuote = !inQuote;
            if (c == ',' && !inQuote)
            {
                yield return sb.ToString();
                sb.Clear();
                continue;
            }
            sb.Append(c);
        }
        yield return sb.ToString();
    }

    static bool TryParseEntry(string entry, List<FeatureRule> rules, out string error)
    {
        error = "";
        string? literal = null;
        int start = 0, end = 0;
        string rest;

        if (entry[0] == '"')
        {
            var close = entry.IndexOf('"', 1);
            if (close < 0) { error = "閉じる \" がありません"; return false; }
            literal = entry.Substring(1, close - 1);
            if (literal.Length == 0) { error = "文字列が空です"; return false; }
            rest = entry.Substring(close + 1).TrimStart();
            if (!rest.StartsWith('=')) { error = "= がありません"; return false; }
            rest = rest.Substring(1);
        }
        else
        {
            var eq = entry.IndexOf('=');
            if (eq < 0) { error = "= がありません"; return false; }
            var selector = entry.Substring(0, eq).Replace(" ", "");
            rest = entry.Substring(eq + 1);
            if (!TryParseRange(selector, out start, out end))
            {
                error = "文字位置は 3 / 1-3 / 2- / -3 の形で指定してください";
                return false;
            }
        }

        // 機能は「タグ 値」の形。+ でつなげると、複数の機能を同じ範囲に指定できる
        var parsed = new List<(string Tag, int Value)>();
        foreach (var part in rest.Split('+'))
        {
            var tokens = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) { error = "機能名がありません"; return false; }
            if (tokens.Length > 2) { error = "機能名のあとは、数字を1つだけ書けます"; return false; }

            var tag = tokens[0];
            if (tag.Length != 4 || !tag.All(char.IsAsciiLetterOrDigit))
            {
                error = $"機能名「{tag}」は、英数字4文字で指定してください";
                return false;
            }

            var value = 1;
            if (tokens.Length == 2 && !int.TryParse(tokens[1], NumberStyles.None, CultureInfo.InvariantCulture, out value))
            {
                error = $"「{tokens[1]}」は数字として読めません";
                return false;
            }
            parsed.Add((tag, value));
        }

        foreach (var (tag, value) in parsed)
            rules.Add(new FeatureRule(literal, start, end, tag, value));
        return true;
    }

    // 3 / 1-3 / 2- / -3 を読む。位置は1始まり
    static bool TryParseRange(string selector, out int start, out int end)
    {
        start = 0;
        end = 0;
        var dash = selector.IndexOf('-');
        if (dash < 0)
        {
            if (!int.TryParse(selector, NumberStyles.None, CultureInfo.InvariantCulture, out start)) return false;
            end = start;
            return start >= 1;
        }

        var a = selector.Substring(0, dash);
        var b = selector.Substring(dash + 1);
        start = 1;
        end = int.MaxValue;
        if (a.Length > 0 && !int.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out start)) return false;
        if (b.Length > 0 && !int.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out end)) return false;
        return start >= 1 && end >= start;
    }
}