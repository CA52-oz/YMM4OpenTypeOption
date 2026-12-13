// このファイルは bluemistel（あおもや）様の YMM4-FontEffect (MIT License) を元に改変したものです。
// https://github.com/bluemistel/YMM4-FontEffect

using YukkuriMovieMaker.ItemEditor.CustomVisibilityAttributes;
using System.ComponentModel.DataAnnotations;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Controls;
using YukkuriMovieMaker.Exo;
using YukkuriMovieMaker.Player.Video;
using YukkuriMovieMaker.Plugin;
using YukkuriMovieMaker.Plugin.Effects;

namespace OpenTypeOption;

/// <remarks>
/// 親テキストアイテムの複製を YMM4 標準のテキスト描画で描き直し、その画像に差し替える。
/// 前段のエフェクトの効果は失われるので、エフェクト一覧の一番上に置くこと。
/// </remarks>
[VideoEffect("OpenType機能", ["テキスト"], ["OpenType", "テキスト", "プロポーショナル", "字詰め", "字幅", "カーニング", "合字"], IsEffectItemSupported = false, IsAviUtlSupported = false)]
[PluginDetails(AuthorName = "OZ")]
public class FontOverrideEffect : VideoEffectBase
{
    public override string Label => "OpenType機能";

    #region カーニング・字間変更

    [Display(GroupName = "カーニング・字間変更", Name = "プロポーショナル", Description = "文字の字幅を詰めます（プロポーショナルメトリクス）", Order = 10)]
    [ToggleSlider]
    public bool UseProportionalMetrics { get => useProportionalMetrics; set => Set(ref useProportionalMetrics, value); }
    bool useProportionalMetrics = true;

    [Display(GroupName = "カーニング・字間変更", Name = "カーニング", Description = "文字の組み合わせごとに字間調整をします。OFFにすると、標準で適用されているカーニングも無効になります", Order = 20)]
    [ToggleSlider]
    public bool UseKern { get => useKern; set => Set(ref useKern, value); }
    bool useKern = true;

    [Display(GroupName = "カーニング・字間変更", Name = "半角メトリクス", Description = "括弧や句読点などを、半角分のスペースにします", Order = 30)]
    [ToggleSlider]
    public bool UseHalt { get => useHalt; set => Set(ref useHalt, value); }
    bool useHalt;

    [Display(GroupName = "カーニング・字間変更", Name = "半角字形", Description = "対応している仮名などの文字を半角字形にします。半角ｶﾀｶﾅとは違い、濁点も半角の範囲に収まるのが特徴です", Order = 40)]
    [ToggleSlider]
    public bool UseHwid { get => useHwid; set => Set(ref useHwid, value); }
    bool useHwid;

    #endregion

    #region 字形変更

    [Display(GroupName = "字形変更", Name = "旧字体", Description = "漢字を旧字体（繁体字形）にします。", Order = 100)]
    [ToggleSlider]
    public bool UseTrad { get => useTrad; set => Set(ref useTrad, value); }
    bool useTrad;

    [Display(GroupName = "字形変更", Name = "イタリック", Description = "英数字をイタリック字形にします。", Order = 110)]
    [ToggleSlider]
    public bool UseItal { get => useItal; set => Set(ref useItal, value); }
    bool useItal;

    [Display(GroupName = "字形変更", Name = "分数", Description = "1/2 のように入力した文字を、分数として表示します。", Order = 120)]
    [ToggleSlider]
    public bool UseFraction { get => useFraction; set => Set(ref useFraction, value); }
    bool useFraction;

    [Display(GroupName = "字形変更", Name = "分数の種類",  Order = 130)]
    [EnumComboBox]
    [ShowPropertyEditorWhen(nameof(UseFraction), true)]
    public FractionStyle FractionKind { get => fractionKind; set => Set(ref fractionKind, value); }
    FractionStyle fractionKind = FractionStyle.Slash;

    [Display(GroupName = "字形変更", Name = "修飾字形", Description = "丸囲み数字などの修飾字形にします。種類を下に出る「修飾字形の番号」で選ぶことができます", Order = 140)]
    [ToggleSlider]
    public bool UseNalt { get => useNalt; set => Set(ref useNalt, value); }
    bool useNalt;

    [Display(GroupName = "字形変更", Name = "修飾字形の番号", Order = 150)]
    [TextBoxSlider("F0", "", 1, 20)]
    [Range(1, 20)]
    [ShowPropertyEditorWhen(nameof(UseNalt), true)]
    public int NaltValue { get => naltValue; set => Set(ref naltValue, value); }
    int naltValue = 1;

    #endregion

    #region 適用範囲

    [Display(GroupName = "適用範囲", Name = "個別指定", Description = "コマンド入力で指定します（区切りは , か、改行）\n・\"文字列\"=タグ … その文字列を指定\n・X=タグ … X文字目を指定\n・1-3=タグ … 1〜3文字目を指定\n・X-=タグ … X文字目から最後まで\n・タグを+でつなぐと複数指定（例: XXX=ital+dlig）\n・値が必要な機能は「機能名 数字」（例: X=nalt 2）\n・機能名は、OpenTypeの4文字のタグなら何でも指定できます（twid、qwid、dlig、jp90 など）", Order = 200)]
    [TextEditor(AcceptsReturn = true)]
    public string CustomRules { get => customRules; set => Set(ref customRules, value); }
    string customRules = "";

    [Display(GroupName = "適用範囲", Name = "ひらがな", Description = "上の機能を、ひらがなのみに適用します", Order = 210)]
    [ToggleSlider]
    public bool ScopeHiragana { get => scopeHiragana; set => Set(ref scopeHiragana, value); }
    bool scopeHiragana;

    [Display(GroupName = "適用範囲", Name = "カタカナ", Description = "上の機能を、カタカナのみに適用します（「ー」はカタカナ扱い）", Order = 220)]
    [ToggleSlider]
    public bool ScopeKatakana { get => scopeKatakana; set => Set(ref scopeKatakana, value); }
    bool scopeKatakana;

    [Display(GroupName = "適用範囲", Name = "漢字", Description = "上の機能を、漢字のみに適用します（「々」「〆」「〇」も含む）", Order = 230)]
    [ToggleSlider]
    public bool ScopeKanji { get => scopeKanji; set => Set(ref scopeKanji, value); }
    bool scopeKanji;

    [Display(GroupName = "適用範囲", Name = "記号", Description = "上の機能を、記号のみに適用します（句読点、かっこ、「・」など）", Order = 240)]
    [ToggleSlider]
    public bool ScopeSymbol { get => scopeSymbol; set => Set(ref scopeSymbol, value); }
    bool scopeSymbol;

    [Display(GroupName = "適用範囲", Name = "数字", Description = "上の機能を、数字のみに適用します（全角の数字も含む）", Order = 250)]
    [ToggleSlider]
    public bool ScopeDigit { get => scopeDigit; set => Set(ref scopeDigit, value); }
    bool scopeDigit;

    [Display(GroupName = "適用範囲", Name = "アルファベット", Description = "上の機能を、アルファベットのみに適用します（全角の英字も含む）", Order = 260)]
    [ToggleSlider]
    public bool ScopeAlphabet { get => scopeAlphabet; set => Set(ref scopeAlphabet, value); }
    bool scopeAlphabet;

    #endregion

    internal (string Tag, int Value)[] GetEnabledFeatures()
    {
        List<(string Tag, int Value)> features = [];
        if (UseProportionalMetrics) features.Add(("palt", 1));
        features.Add(("kern", UseKern ? 1 : 0));
        if (UseHalt) features.Add(("halt", 1));
        if (UseHwid) features.Add(("hwid", 1));
        if (UseTrad) features.Add(("trad", 1));
        if (UseItal) features.Add(("ital", 1));
        if (UseFraction) features.Add((FractionKind == FractionStyle.Horizontal ? "afrc" : "frac", 1));
        if (UseNalt) features.Add(("nalt", NaltValue));
        return [.. features];
    }

    internal FeatureSpec CreateFeatureSpec()
    {
        var scope = CharClasses.None;
        if (ScopeHiragana) scope |= CharClasses.Hiragana;
        if (ScopeKatakana) scope |= CharClasses.Katakana;
        if (ScopeKanji) scope |= CharClasses.Kanji;
        if (ScopeSymbol) scope |= CharClasses.Symbol;
        if (ScopeDigit) scope |= CharClasses.Digit;
        if (ScopeAlphabet) scope |= CharClasses.Alphabet;
        return new FeatureSpec(GetEnabledFeatures(), scope, CustomRules ?? "");
    }
    public override IEnumerable<string> CreateExoVideoFilters(int keyFrameIndex, ExoOutputDescription exoOutputDescription) => [];

    public override IVideoEffectProcessor CreateVideoEffect(IGraphicsDevicesAndContext devices) => new FontOverrideProcessor(this, devices);

    protected override IEnumerable<IAnimatable> GetAnimatables() => [];
}
public enum FractionStyle
{
    [Display(Name = "斜線")]
    Slash,

    [Display(Name = "横線")]
    Horizontal,
}