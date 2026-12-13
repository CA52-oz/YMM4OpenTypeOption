// このファイルは bluemistel（あおもや）様の YMM4-FontEffect (MIT License) を元に改変したものです。
// https://github.com/bluemistel/YMM4-FontEffect

using System.Reflection;
using YukkuriMovieMaker.Plugin;

namespace OpenTypeOption;


[PluginDetails(AuthorName = "あおもや")]
public class FontEffectPlugin : IPlugin
{
    public string Name => "OpenType機能";

    /// <summary>
    /// 使用素材一覧の「プラグイン」行は <see cref="IPlugin.Details"/> から作者情報を読むが、
    /// 既定実装は null を返すため、クラスに付けた属性を明示的に返す。
    /// </summary>
    public PluginDetailsAttribute? Details => GetType().GetCustomAttribute<PluginDetailsAttribute>();
}
