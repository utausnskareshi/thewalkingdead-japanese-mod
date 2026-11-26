using System.Collections.Immutable;
using TwdJp.Core.Fonts;
using TwdJp.Core.Sets;
using TwdJp.Core.Translation;

namespace TwdJp.Core.Install;

/// <summary>
/// 日本語化セット 1 組の計画（基セット 1 つに対応する子セット）。
/// </summary>
/// <param name="BaseSet">重ねる先の基セット名（例: "WalkingDead101"）。</param>
/// <param name="ModSet">日本語化セット名（例: "Mod_Japanese_WalkingDead101"）。</param>
/// <param name="Priority">優先度（基セット・公式パッチより高くする）。</param>
/// <param name="Translations">このセットに入れる訳文（landb 単位）。</param>
/// <param name="Fonts">このセットに入れるフォント枠。</param>
public sealed record ModSetPlan(
    string BaseSet,
    string ModSet,
    int Priority,
    ImmutableArray<TranslationFile> Translations,
    ImmutableArray<FontSlot> Fonts)
{
    /// <summary>resdesc のファイル名。</summary>
    public string ResdescFileName => ResdescLua.ResdescFileName(ModSet);

    /// <summary>ttarch2 のファイル名。</summary>
    public string ArchiveFileName => ResdescLua.ArchiveFileName(ModSet);

    /// <summary>logicalDestination（基セットの論理位置）。</summary>
    public string Destination => $"<{BaseSet}>";
}

/// <summary>
/// 日本語化セットの構成を決める（純粋関数）。
/// </summary>
/// <remarks>
/// 方針（Phase 0 の実機確認で確定）:
/// - 置き換えるファイルは、元のファイルがある基セットの論理位置に重ねる（logicalDestination = "&lt;基セット&gt;"）。
///   同名で中身の違うファイルが複数の基セットにあるため、ルート（"&lt;&gt;"）にまとめて置くことはしない。
/// - 優先度は 2000 + 基セットの優先度。ただし負の優先度（Project の -8888 など）は 0 として扱い、2000 にする
///   （そのまま足すと Project の日本語化セットは -6888 になり、&lt;Project&gt; に重なる公式パッチ PC_P02_Proj（401）より低くなって、
///   同じ名前のファイル（訳文・フォント）が公式パッチの英語側に負けるため。core_install-08）。
///   これで基セットと公式パッチ（400〜402）より高くなり、日本語化セット同士の順序は元のゲームの順序と同じになる
///   （ただし負の優先度の基セットが 2 つ以上あると、その日本語化セットはどれも 2000 で同じ値になり、この一文は成り立たない。
///   今の配布データでは、負の優先度（Tool -9999・Engine Lua -9989・Project -8888）の基セットのうち、日本語化セットがあるのは Project だけ）。
/// </remarks>
public static class ModPlanner
{
    /// <summary>日本語化セット名の接頭辞。Archives 内の自作ファイルの識別にも使う。</summary>
    public const string ModSetPrefix = "Mod_Japanese_";

    /// <summary>優先度の基準値。</summary>
    public const int BasePriority = 2000;

    /// <exception cref="InvalidDataException">訳文やフォントの基セットが構成表に無い場合。</exception>
    public static ImmutableArray<ModSetPlan> Plan(SetMap setMap, FontPlan fonts, TranslationRepository translations)
    {
        var baseSets = setMap.BaseSets.ToDictionary(s => s.Name, StringComparer.Ordinal);
        var unknown = translations.Sets.Concat(fonts.Slots.Select(f => f.Set))
            .Distinct(StringComparer.Ordinal)
            .Where(s => !baseSets.ContainsKey(s))
            .ToList();
        if (unknown.Count > 0)
        {
            throw new InvalidDataException($"構成表にない基セットが指定されています: {string.Join(", ", unknown)}");
        }

        return translations.Sets.Concat(fonts.Slots.Select(f => f.Set))
            .Distinct(StringComparer.Ordinal)
            .Select(name => new ModSetPlan(
                name,
                ModSetPrefix + name,
                // 負の優先度は 0 として扱う（外すと Project の訳文・フォントが公式パッチに負ける。上の remarks を参照）
                BasePriority + Math.Max(0, baseSets[name].Priority),
                [.. translations.Files.Where(t => t.Set == name).OrderBy(t => t.Landb, StringComparer.OrdinalIgnoreCase)],
                [.. fonts.Slots.Where(f => f.Set == name).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)]))
            .Where(p => p.Translations.Length > 0 || p.Fonts.Length > 0)
            .OrderBy(p => baseSets[p.BaseSet].Priority)
            .ThenBy(p => p.BaseSet, StringComparer.Ordinal)
            .ToImmutableArray();
    }
}
