using System.Collections.Immutable;
using TwdJp.Core.Archives;

namespace TwdJp.Core.Sets;

/// <summary>
/// 基セットごとの「実効」英語 landb（公式パッチ適用後）をゲームのアーカイブから取り出す。
/// </summary>
/// <remarks>
/// 同名の landb が複数のセットにある（例: ui_menu_english.landb は Menu と MenuSeason1/2/3/M）ため、
/// 出力は基セットごとのフォルダに分ける: &lt;出力先&gt;\&lt;基セット名&gt;\*_english.landb。
/// 公式パッチ（例: PC_P01_WalkingDead102 → &lt;WalkingDead102&gt;）は基セットの後に取り出して上書きする
/// （基セットと上書きセットを優先度の低い順に取り出すため。<see cref="SetMap.TextSourcesOf"/>）。
/// </remarks>
public static class EnglishSourceExtractor
{
    /// <summary>
    /// 指定した基セットの英語 landb を取り出す。
    /// </summary>
    /// <param name="setMap">セット構成表。</param>
    /// <param name="archivesDir">ゲームの Archives フォルダ。</param>
    /// <param name="baseSetName">基セット名。</param>
    /// <param name="outputRoot">出力先のルート（基セット名のサブフォルダを作る）。</param>
    /// <returns>取り出したファイル名（基セットのフォルダ内）。英語 landb が無いセットは空。</returns>
    /// <exception cref="FileNotFoundException">構成表にあるアーカイブがゲームフォルダに無い場合。</exception>
    /// <exception cref="InvalidDataException">アーカイブを読めない場合。</exception>
    public static ImmutableArray<string> Extract(SetMap setMap, string archivesDir, string baseSetName, string outputRoot)
    {
        string outDir = Path.Combine(outputRoot, baseSetName);
        foreach (string archive in setMap.TextSourcesOf(baseSetName))
        {
            string path = Path.Combine(archivesDir, archive);
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"アーカイブが見つかりません（ゲームのファイルが不足しているか、バージョンが異なります）: {archive}", path);
            }
            GameArchive.Extract(path, "*" + SetMap.EnglishLandbSuffix, outDir);
        }

        return Directory.Exists(outDir)
            ? Directory.EnumerateFiles(outDir, "*" + SetMap.EnglishLandbSuffix)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToImmutableArray()
            : [];
    }
}
