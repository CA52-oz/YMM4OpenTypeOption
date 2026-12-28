// このファイルは bluemistel（あおもや）様の YMM4-FontEffect (MIT License) を元に改変したものです。
// https://github.com/bluemistel/YMM4-FontEffect

using System.Numerics;
using Vortice.Direct2D1;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Player.Video;
using YukkuriMovieMaker.Project;
using YukkuriMovieMaker.Project.Items;

namespace OpenTypeOption;

/// <summary>
/// 親テキストアイテムの「影」を作り、YMM4 標準のテキスト描画で描き直す。
/// 影のレイアウトには OpenTypeApplier で palt を設定し、もう一度描かせる。
/// </summary>
/// <remarks>
/// 映像エフェクトには親アイテムへの参照が渡されないため、
/// 描画中のシーンのタイムラインから「同じレイヤーで現在フレームを含むテキスト／ボイスアイテム」を探して親とみなす。
/// 影アイテムは親から毎フレーム設定を写すので、テキストアイテム側の編集にも追従する。
/// 1つのアイテム（＝描画コンテキスト）につき1つ作られ、文字毎のプロセッサ間で共有される。
/// </remarks>
internal sealed class TextOverrideRenderer : IDisposable
{
    static readonly Lock registryLock = new();
    static readonly List<TextOverrideRenderer> registry = [];

    readonly FontOverrideEffect effect;
    readonly IGraphicsDevicesAndContext devices;
    int refCount;

    BaseItem? owner;
    TextItem? shadow;
    ISource? shadowSource;

    // 文字毎に個別オブジェクトのとき、元の文字位置を知るために palt なしで描いておく比較用
    TextItem? reference;
    ISource? referenceSource;

    // 前回適用した「プロポーショナルメトリクス」の設定。切り替わったら影を作り直す
    string? appliedFeatures;

    readonly OpenTypeApplier applier = new();

    ID2D1CommandList? emptyImage;

    public bool IsReady { get; private set; }

    TextOverrideRenderer(FontOverrideEffect effect, IGraphicsDevicesAndContext devices)
    {
        this.effect = effect;
        this.devices = devices;
    }

    public static TextOverrideRenderer Acquire(FontOverrideEffect effect, IGraphicsDevicesAndContext devices)
    {
        lock (registryLock)
        {
            var renderer = registry.FirstOrDefault(x => ReferenceEquals(x.effect, effect) && ReferenceEquals(x.devices, devices));
            if (renderer is null)
            {
                renderer = new TextOverrideRenderer(effect, devices);
                registry.Add(renderer);
            }
            renderer.refCount++;
            return renderer;
        }
    }

    public void Release()
    {
        lock (registryLock)
        {
            if (--refCount > 0)
                return;
            registry.Remove(this);
        }
        Dispose();
    }

    public void Update(EffectDescription desc)
    {
        var scene = desc.Scenes?.OfType<Scene>().FirstOrDefault(x => x.ID == desc.SceneId);
        var target = scene is null ? null : FindTarget(scene.Timeline, desc);
        if (scene is null || target is null || !CanRender(target))
        {
            ResetShadow();
            return;
        }

        // スイッチが切り替わったら影を作り直して、レイアウトを組み直させる
        var spec = effect.CreateFeatureSpec();
        if (appliedFeatures != spec.Key)
        {
            ResetShadow();
            appliedFeatures = spec.Key;
        }
        if (!ReferenceEquals(owner, target) || shadow is null || !shadow.KeyFrames.Frames.SequenceEqual(target.KeyFrames.Frames))
        {
            ResetShadow();
            owner = target;
            shadow = CreateShadow(target);
            shadowSource = shadow.CreateVideoSource(devices, scene);
        }

        CopySettings(target, shadow);

        // TimelineSource が各アイテムのソースへ渡すのと同じ、アイテム基準の時間情報を作る
        var itemFrame = Math.Max(0, desc.TimelinePosition.Frame - target.Frame);
        var itemDesc = new TimelineItemSourceDescription(desc, itemFrame, Math.Max(1, target.Length), target.Layer);

        shadowSource!.Update(itemDesc);

        // 新しくレイアウトができていたら palt を設定して、もう一度描かせる
        if (spec.HasAny && applier.TryApply(shadowSource, shadow.Underline, spec))
            shadowSource.Update(itemDesc);

        if (shadow.IsDevidedPerCharacter)
        {
            if (reference is null)
            {
                reference = CreateShadow(target);
                referenceSource = reference.CreateVideoSource(devices, scene);
            }
            CopySettings(target, reference);
            referenceSource!.Update(itemDesc);
        }
        else
        {
            DisposeReference();
        }

        IsReady = true;
    }

    /// <summary>
    /// 描き直した画像のうち index 番目の出力と、元の文字位置からのずれを返す。
    /// 上書きできない状態なら false（呼び出し側は入力を素通しする）。
    /// </summary>
    public bool TryGetOutput(int index, out ID2D1Image image, out Vector2 offsetDelta)
    {
        if (!IsReady || shadowSource is null)
        {
            image = null!;
            offsetDelta = default;
            return false;
        }

        var outputs = shadowSource.Outputs;
        if (index < 0 || outputs.Count <= index)
        {
            // フォントの違いで出力数が減った（合字など）文字は何も描かない
            image = GetEmptyImage();
            offsetDelta = default;
            return true;
        }

        var shadowOutput = outputs[index];
        image = shadowOutput.Output;

        // 入力の描画位置には元の文字位置（DrawingOffset）が含まれているので、差分だけずらす。
        // 一括描画のときは DrawingOffset は常に 0。
        var originalOffset = referenceSource is { } refSource && index < refSource.Outputs.Count
            ? refSource.Outputs[index].DrawingOffset
            : Vector2.Zero;
        offsetDelta = shadowOutput.DrawingOffset - originalOffset;
        return true;
    }

    BaseItem? FindTarget(Timeline timeline, EffectDescription desc)
    {
        var frame = desc.TimelinePosition.Frame;
        // 場面切り替えアイテム（TransitionItem）の前場面描画では、PickFrame は切り替え直前だが
        // TimelinePosition.Frame は現在の再生フレームのまま渡されるため、
        // アイテム開始フレーム＋長さでも照合する。
        var expectedStart = frame - desc.ItemPosition.Frame;
        var expectedLength = desc.ItemDuration.Frame;

        BaseItem? exactSameLayer = null;
        BaseItem? inRangeEffectMatch = null;
        BaseItem? inRangeSameLayer = null;

        foreach (var item in timeline.Items)
        {
            if (item is not (TextItem or VoiceItem) || item.Layer != desc.Layer)
                continue;

            var isExactSpan = item.Frame == expectedStart && Math.Max(1, item.Length) == expectedLength;
            var isInRange = frame >= item.Frame && frame < item.Frame + item.Length;
            if (!isExactSpan && !isInRange)
                continue;

            // ボイスアイテムの VideoEffects は字幕のエフェクト（個別設定 or キャラクター設定）を返す
            var hasEffect = ((IVideoItem)item).VideoEffects.Any(x => ReferenceEquals(x, effect));
            if (hasEffect && isExactSpan)
                return (BaseItem)item;

            if (isExactSpan)
                exactSameLayer ??= (BaseItem)item;
            else if (hasEffect)
                inRangeEffectMatch ??= (BaseItem)item;
            else
                inRangeSameLayer ??= (BaseItem)item;
        }

        return exactSameLayer ?? inRangeEffectMatch ?? inRangeSameLayer;
    }

    /// <summary>
    /// 字幕を表示しないボイスアイテムは元々何も描かないので、上書きもしない。
    /// </summary>
    static bool CanRender(BaseItem item) => item switch
    {
        TextItem => true,
        VoiceItem voice => voice.Character is { } character && voice.JimakuVisibility switch
        {
            JimakuVisibility.Hidden => false,
            JimakuVisibility.UseCharacterSetting => character.IsJimakuVisible,
            _ => true,
        },
        _ => false,
    };

    static TextItem CreateShadow(BaseItem item) => item switch
    {
        TextItem text => (TextItem)text.GetClone(),
        // 位置・キーフレーム等も引き継ぐ YMM4 の「テキストアイテムに変換」相当のコンストラクタ
        VoiceItem voice => new TextItem(voice),
        _ => throw new NotSupportedException(item.GetType().Name),
    };

    /// <summary>
    /// テキスト描画が参照する設定を親から影へ写す。値が同じなら何もしない。
    /// </summary>
    static void CopySettings(BaseItem from, TextItem to)
    {
        to.Length = from.Length;
        switch (from)
        {
            case TextItem text:
                to.Text = text.Text;
                to.Decorations = text.Decorations;
                TextSettings.From(text).ApplyTo(to);
                break;
            case VoiceItem voice:
                to.Text = voice.Serif ?? string.Empty;
                to.Decorations = voice.Decorations;
                (voice.JimakuVisibility == JimakuVisibility.Custom ? TextSettings.From(voice) : TextSettings.From(voice.Character)).ApplyTo(to);
                break;
        }
    }

    ID2D1Image GetEmptyImage()
    {
        if (emptyImage is null)
        {
            var dc = devices.DeviceContext;
            emptyImage = dc.CreateCommandList();
            dc.Target = emptyImage;
            dc.BeginDraw();
            dc.EndDraw();
            dc.Target = null;
            emptyImage.Close();
        }
        return emptyImage;
    }

    void DisposeReference()
    {
        referenceSource?.Dispose();
        referenceSource = null;
        reference = null;
    }

    void ResetShadow()
    {
        IsReady = false;
        shadowSource?.Dispose();
        shadowSource = null;
        shadow = null;
        owner = null;
        applier.Reset();
        DisposeReference();
    }

    public void Dispose()
    {
        ResetShadow();
        emptyImage?.Dispose();
        emptyImage = null;
    }
}