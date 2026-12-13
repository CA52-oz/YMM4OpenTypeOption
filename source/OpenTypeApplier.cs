// このファイルは bluemistel（あおもや）様の YMM4-FontEffect (MIT License) を元に改変したものです。
// https://github.com/bluemistel/YMM4-FontEffect

using System.IO;
using System.Reflection;
using System.Text;
using Vortice.DirectWrite;

namespace OpenTypeOption;

/// <summary>
/// YMM4 の TextSource が持つテキストレイアウトに、リフレクションで OpenType 機能を設定する。
/// Harmony のようなメソッド書き換えは使わない。
/// </summary>
/// <remarks>
/// TextSource は「レイアウトを作る→すぐ描画」を1回の Update で行うため、
/// 最初の Update では機能なしで描かれる。新しいレイアウトができたら機能を設定し、
/// TextSource 内部の underline の記憶を食い違わせて、次の Update で再描画させる。
/// 機能は文字ごとに決め、同じ組み合わせが続く範囲ごとに SetTypography する。
/// </remarks>
internal sealed class OpenTypeApplier
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly;

    sealed record Fields(FieldInfo TextLayout, FieldInfo Factory, FieldInfo? TextFormat, FieldInfo Underline, FieldInfo? Description);

    sealed record Glyph(int Start, int Length, Rune Rune);

    static readonly Dictionary<Type, Fields?> cache = [];
    static int logCount;

    static readonly TextRange AllText = new() { StartPosition = 0, Length = int.MaxValue };

    object? lastLayout;

    public void Reset() => lastLayout = null;

    /// <summary>
    /// 新しいレイアウトに spec の機能を設定し、再描画の準備をしたら true。
    /// true のときは、呼び出し側がもう一度 Update する。
    /// </summary>
    public bool TryApply(object source, bool itemUnderline, FeatureSpec spec)
    {
        try
        {
            var fields = GetFields(source.GetType());
            if (fields is null) return false;

            if (fields.TextLayout.GetValue(source) is not IDWriteTextLayout layout) return false;
            if (ReferenceEquals(layout, lastLayout)) return false;   // 同じレイアウトには、設定済み

            if (fields.Factory.GetValue(source) is not IDWriteFactory factory) return false;

            var format = fields.TextFormat?.GetValue(source) as IDWriteTextFormat;
            var isVertical = format?.ReadingDirection == ReadingDirection.TopToBottom;

            var before = layout.Metrics;
            var runs = Apply(fields, source, factory, layout, spec, isVertical);
            var after = layout.Metrics;

            if (logCount++ < 30)
                Log($"適用: 縦書き={isVertical}, 範囲数={runs}, 全体機能={string.Join(",", spec.Global.Select(f => $"{f.Tag}={f.Value}"))}, " +
                    $"適用前 W={before.Width:F2} H={before.Height:F2}, 適用後 W={after.Width:F2} H={after.Height:F2}");

            lastLayout = layout;

            // 次の Update で「下線の設定が変わった」と判断させ、装飾の処理と再描画をやり直させる
            fields.Underline.SetValue(source, !itemUnderline);
            return true;
        }
        catch (Exception ex)
        {
            Log("OpenType 機能の適用で例外: " + ex);
            return false;
        }
    }

    // 設定した範囲の数を返す
    static int Apply(Fields fields, object source, IDWriteFactory factory, IDWriteTextLayout layout, FeatureSpec spec, bool vertical)
    {
        var global = spec.Global
            .Select(f => (Tag: vertical ? ToVertical(f.Tag) : f.Tag, f.Value))
            .ToArray();

        var text = GetLayoutText(fields, source);
        if (text is null)
        {
            Log("レイアウトの文字列を取得できないため、適用範囲と個別指定は使わず、全体に適用します");
            if (global.Length == 0) return 0;
            SetTypography(factory, layout, global, AllText);
            return 1;
        }

        var glyphs = BuildGlyphs(text);
        if (glyphs.Count == 0) return 0;

        var perGlyph = new Dictionary<string, int>?[glyphs.Count];

        // 全体向けの機能。適用範囲が指定されていれば、その種類の文字だけ
        if (global.Length > 0)
        {
            for (var i = 0; i < glyphs.Count; i++)
            {
                if (spec.Scope != CharClasses.None && (CharClassifier.Classify(glyphs[i].Rune) & spec.Scope) == 0)
                    continue;
                var set = perGlyph[i] ??= new Dictionary<string, int>();
                foreach (var (tag, value) in global)
                    set[tag] = value;
            }
        }

        // 個別指定
        if (!string.IsNullOrWhiteSpace(spec.CustomRules))
        {
            var errors = new List<string>();
            var rules = RuleParser.Parse(spec.CustomRules, errors);
            foreach (var error in errors)
            {
                if (logCount++ < 30)
                    Log("個別指定の書き方に問題があります: " + error);
            }

            var codePoints = glyphs.Select(g => g.Rune.Value).ToArray();
            ApplyRules(rules, codePoints, perGlyph);
        }

        // 機能を設定した文字では標準のカーニングが外れてしまうので、全体の kern と同じ値を補う
        var kern = spec.Global.Where(f => f.Tag == "kern").Select(f => (int?)f.Value).FirstOrDefault();
        if (kern is int kernValue)
        {
            foreach (var set in perGlyph)
            {
                if (set is not null && !set.ContainsKey("kern"))
                    set["kern"] = kernValue;
            }
        }

        // 同じ機能の組み合わせが続く範囲ごとに、SetTypography する
        var keys = perGlyph.Select(KeyOf).ToArray();
        var runCount = 0;
        for (var i = 0; i < glyphs.Count;)
        {
            var j = i + 1;
            while (j < glyphs.Count && keys[j] == keys[i]) j++;

            if (keys[i].Length > 0)
            {
                var start = glyphs[i].Start;
                var end = glyphs[j - 1].Start + glyphs[j - 1].Length;
                var features = perGlyph[i]!
                    .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => (Tag: kv.Key, Value: kv.Value));
                SetTypography(factory, layout, features, new TextRange { StartPosition = start, Length = end - start });
                runCount++;
            }
            i = j;
        }
        return runCount;
    }

    // 個別指定を、各文字の機能に反映する
    static void ApplyRules(List<FeatureRule> rules, int[] codePoints, Dictionary<string, int>?[] perGlyph)
    {
        // 文字列指定の一致箇所を、すべて集める
        var matches = new List<(int Rule, int First, int Last)>();
        for (var r = 0; r < rules.Count; r++)
        {
            if (rules[r].Text is not { } text) continue;
            var pattern = text.EnumerateRunes().Select(x => x.Value).ToArray();
            if (pattern.Length == 0) continue;

            for (var i = 0; i + pattern.Length <= codePoints.Length;)
            {
                if (Matches(codePoints, i, pattern))
                {
                    matches.Add((r, i, i + pattern.Length - 1));
                    i += pattern.Length;
                }
                else
                {
                    i++;
                }
            }
        }

        // より長い一致に完全に含まれる一致は、使わない（例: "1000" の中の "100"）
        var used = matches
            .Where(a => !matches.Any(b => b.First <= a.First && b.Last >= a.Last && b.Last - b.First > a.Last - a.First))
            .ToList();

        // 指定の順に適用する（同じ機能が重なったときは、後の指定が優先）
        for (var r = 0; r < rules.Count; r++)
        {
            var rule = rules[r];
            if (rule.Text is null)
            {
                Add(perGlyph, rule.Start - 1, Math.Min(rule.End, codePoints.Length) - 1, rule);
            }
            else
            {
                foreach (var hit in used.Where(h => h.Rule == r))
                    Add(perGlyph, hit.First, hit.Last, rule);
            }
        }
    }

    static bool Matches(int[] codePoints, int index, int[] pattern)
    {
        for (var k = 0; k < pattern.Length; k++)
        {
            if (codePoints[index + k] != pattern[k]) return false;
        }
        return true;
    }

    static void Add(Dictionary<string, int>?[] perGlyph, int first, int last, FeatureRule rule)
    {
        for (var i = Math.Max(0, first); i <= last && i < perGlyph.Length; i++)
        {
            var set = perGlyph[i] ??= new Dictionary<string, int>();
            set[rule.Tag] = rule.Value;
        }
    }

    static string KeyOf(Dictionary<string, int>? set) =>
        set is null || set.Count == 0
            ? ""
            : string.Join(";", set.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));

    // レイアウトの文字列を、表示される文字ごとに分ける。改行と、YMM4 が挿入するゼロ幅スペースは数えない
    static List<Glyph> BuildGlyphs(string text)
    {
        var glyphs = new List<Glyph>();
        var index = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var length = rune.Utf16SequenceLength;
            if (rune.Value is not (0x200B or 0x0D or 0x0A))
                glyphs.Add(new Glyph(index, length, rune));
            index += length;
        }
        return glyphs;
    }

    // TextSource が持つ TextLayoutDescription の FixedText（＝実際にレイアウトへ入っている文字列）を取り出す
    static string? GetLayoutText(Fields fields, object source)
    {
        if (fields.Description?.GetValue(source) is not { } description) return null;
        var property = description.GetType().GetProperty("FixedText", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return property?.GetValue(description) as string;
    }

    static void SetTypography(IDWriteFactory factory, IDWriteTextLayout layout, IEnumerable<(string Tag, int Value)> features, TextRange range)
    {
        using var typography = factory.CreateTypography();
        foreach (var (tag, value) in features)
            typography.AddFontFeature(new FontFeature { NameTag = (FontFeatureTag)ToTag(tag), Parameter = value });
        layout.SetTypography(typography, range);
    }

    // 縦書きでは、横書き用の字幅の機能を、縦書き用に読み替える
    static string ToVertical(string name) => name switch
    {
        "palt" => "vpal",
        "halt" => "vhal",
        _ => name,
    };

    // 4文字のタグ名（例: "palt"）を、OpenType のタグ値にする
    static uint ToTag(string name) =>
        (uint)name[0] | ((uint)name[1] << 8) | ((uint)name[2] << 16) | ((uint)name[3] << 24);

    static Fields? GetFields(Type type)
    {
        lock (cache)
        {
            if (cache.TryGetValue(type, out var cached)) return cached;

            var textLayout = Find(type, "textLayout");
            var factory = Find(type, "factory");
            var textFormat = Find(type, "textFormat");
            var underline = Find(type, "underline");
            var description = Find(type, "textLayoutDescription");

            Fields? result = null;
            if (textLayout is null || factory is null || underline is null || underline.FieldType != typeof(bool))
                Log($"必要なフィールドが見つかりません: type={type.FullName}, textLayout={textLayout is not null}, factory={factory is not null}, underline={underline is not null}");
            else
                result = new Fields(textLayout, factory, textFormat, underline, description);

            cache[type] = result;
            return result;
        }
    }

    // 継承元も含めて探す
    static FieldInfo? Find(Type type, string name)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            var field = t.GetField(name, Flags);
            if (field is not null) return field;
        }
        return null;
    }

    [System.Diagnostics.Conditional("DEBUG")]
    static void Log(string message)
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), "ymm4_opentype.log");
            File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch { }
    }
}