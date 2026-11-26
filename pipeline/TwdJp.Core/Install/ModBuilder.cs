using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using TwdJp.Core.Archives;
using TwdJp.Core.Fonts;
using TwdJp.Core.Sets;
using TwdJp.Core.Steam;
using TwdJp.Core.Translation;
using TwdJp.Formats.Archives;
using TwdJp.Formats.Fonts;
using TwdJp.Formats.Landb;

namespace TwdJp.Core.Install;

/// <summary>生成結果。</summary>
/// <param name="Outputs">生成したファイル（resdesc と ttarch2）。</param>
/// <param name="SetCount">日本語化セットの数。</param>
/// <param name="AppliedTranslations">適用した訳文の件数。</param>
/// <param name="FontCount">生成したフォントの数。</param>
/// <param name="Warnings">適用できなかった訳文などの注意事項。</param>
public sealed record BuildReport(
    ImmutableArray<FileRecord> Outputs,
    int SetCount,
    int AppliedTranslations,
    int FontCount,
    ImmutableArray<string> Warnings);

/// <summary>
/// 利用者の PC 上で日本語化ファイル（日本語化セットの resdesc と ttarch2）を生成する。
/// </summary>
/// <remarks>
/// 処理（セットごと）:
/// 1. ゲームのアーカイブから英語 landb を取り出し（公式パッチ適用後の実効ファイル）、訳文を適用する。
/// 2. 設定表に従って日本語フォントの .font を組み立てる。
/// 3. 非圧縮の ttarch2 にまとめ、resdesc（Lua）を公式と同じ形式で暗号化して書く。
/// ゲームのファイルは読むだけで、書き込みは作業フォルダと出力フォルダにだけ行う。
/// </remarks>
public static class ModBuilder
{
    /// <param name="game">対象のゲーム。</param>
    /// <param name="data">配布データ。</param>
    /// <param name="workDir">作業フォルダ（空のフォルダを渡す。呼び出し側で削除する）。</param>
    /// <param name="outputDir">出力フォルダ（空のフォルダを渡す）。</param>
    /// <param name="log">進捗の通知先。</param>
    public static BuildReport Build(
        GameInstallation game, DataPackage data, string workDir, string outputDir, IProgress<string>? log, CancellationToken ct = default)
    {
        data.Validate();
        var setMap = SetMap.FromJson(File.ReadAllText(data.SetMapPath, Encoding.UTF8));
        var fontPlan = FontPlan.FromJson(File.ReadAllText(data.FontPlanPath, Encoding.UTF8));
        // 書体のファイルの欠けと、訳文ファイルが 1 本も無い訳文フォルダは、何も書かないうちに Validate と同じ「日本語化データが不足しています。
        // 配布 Zip を展開し直してください。」で止める（敵対的検証 build-04・決めること A2）。以前は書体の欠けが枠を組み立てる所で英語の
        // FileNotFoundException になり、訳文ファイルが無いときはフォントだけのセットを作って「訳文 0 件」のまま成功していた
        data.EnsureFaceFiles(fontPlan);
        data.EnsureTranslationFiles();
        var translations = TranslationRepository.Load(data.TranslationDir);
        var plans = ModPlanner.Plan(setMap, fontPlan, translations);

        var warnings = ImmutableArray.CreateBuilder<string>();
        if (setMap.BuildId != game.BuildId)
        {
            warnings.Add($"ゲームのビルド（{game.BuildId}）が検証済みのビルド（{setMap.BuildId}）と異なります。");
        }

        // 書体ごとのフォントデータ（同じ書体を複数の枠で使うので一度だけ読む）。以前は枠を組み立てるときに初めて読んでいたが、
        // 壊れた書体のファイルをどのセットも書かないうちに見つけるため、設定表のすべての書体を最初に読んで構造を確かめる（敵対的検証 formats_other-01）
        var faces = ReadFaces(data, fontPlan);
        byte[] Face(string face) => faces[face];

        int applied = 0, fontCount = 0, setIndex = 0;
        string sourceRoot = Path.Combine(workDir, "source");
        foreach (var plan in plans)
        {
            ct.ThrowIfCancellationRequested();
            setIndex++;
            log?.Report($"[{setIndex}/{plans.Length}] {plan.BaseSet} を生成しています…");
            string stage = Path.Combine(workDir, "stage", plan.ModSet);
            Directory.CreateDirectory(stage);

            // 1. 訳文の適用
            if (plan.Translations.Length > 0)
            {
                EnglishSourceExtractor.Extract(setMap, game.ArchivesDir, plan.BaseSet, sourceRoot);
                foreach (var translation in plan.Translations)
                {
                    string englishPath = Path.Combine(sourceRoot, plan.BaseSet, translation.Landb);
                    if (!File.Exists(englishPath))
                    {
                        warnings.Add($"{plan.BaseSet}/{translation.Landb}: ゲームに原文がないため適用しませんでした。");
                        continue;
                    }
                    var english = LandbCodec.Parse(File.ReadAllBytes(englishPath));
                    var result = TranslationApplier.Apply(english, translation, translations.Speakers);
                    warnings.AddRange(result.Issues.Select(i => $"{plan.BaseSet}/{translation.Landb} id={i.Id}: {DescribeIssue(i.Kind)}"));
                    if (result.Applied > 0)
                    {
                        File.WriteAllBytes(Path.Combine(stage, translation.Landb), LandbCodec.Serialize(result.File));
                        applied += result.Applied;
                    }
                }
            }

            // 2. フォントの組み立て
            foreach (var slot in plan.Fonts)
            {
                string label = string.Create(CultureInfo.InvariantCulture,
                    $"{fontPlan.DisplayName} {CultureInfo.InvariantCulture.TextInfo.ToTitleCase(slot.Face)}_{slot.PointSize:0.##}");
                var font = TelltaleFontCodec.Create(label, Face(slot.Face), slot.PointSize, slot.Height, slot.Base,
                    fontPlan.PreferredSizes[slot.Preferred]);
                File.WriteAllBytes(Path.Combine(stage, slot.Name), TelltaleFontCodec.SerializeVector(font));
                fontCount++;
            }

            var staged = Directory.GetFiles(stage).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            if (staged.Length == 0)
            {
                warnings.Add($"{plan.BaseSet}: 入れるファイルがないため、このセットは作りませんでした。");
                continue;
            }

            // 3. アーカイブ化（書いたものを読み直して名前を確認する）と resdesc（暗号化）の書き出し
            string archivePath = Path.Combine(outputDir, plan.ArchiveFileName);
            Ttarch2Writer.Write(archivePath, staged);
            var listed = GameArchive.ListNames(archivePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var lost = staged.Select(Path.GetFileName).Where(n => !listed.Contains(n!)).ToList();
            if (lost.Count > 0)
            {
                throw new InvalidDataException($"{plan.ArchiveFileName} に入っていないファイルがあります: {string.Join(", ", lost)}");
            }

            string lua = ResdescLua.Create(plan.ModSet, plan.Destination, plan.Priority, plan.ArchiveFileName);
            File.WriteAllBytes(Path.Combine(outputDir, plan.ResdescFileName), ResdescCrypto.Encrypt(ResdescLua.ToBytes(lua)));
        }

        var outputs = Directory.GetFiles(outputDir).Order(StringComparer.OrdinalIgnoreCase).Select(FileRecord.Of).ToImmutableArray();
        return new BuildReport(outputs, outputs.Length / 2, applied, fontCount, warnings.ToImmutable());
    }

    /// <summary>
    /// フォントの設定表のすべての書体のファイルを読み、SFNT の構造を確かめる（敵対的検証 formats_other-01・決めること A3）。書体の名前 → フォントのバイト列。
    /// </summary>
    /// <remarks>
    /// 以前は形式の判定（先頭 4 バイト）しか無く、配布 Zip の展開の失敗やディスクの故障などで途中で切れた同梱フォントを、生成が警告なしで
    /// .font に埋め込み、そのまま Archives に置かれる道筋になっていた。壊れていれば、どのセットも書かないうちに新しい文言 V1 で止める
    /// （GUI は「日本語化に失敗しました。」の後にこの文言を出す。構造のどこが壊れているかは InnerException に入れ、GUI のログのファイルに残る）。
    /// 同梱フォントの SHA-256 の照合は、フォントの差し替えができなくなるので採らない（持ち主の決定）。
    /// 書体のファイルの有無は、呼ぶ前に DataPackage.EnsureFaceFiles が確かめている。
    /// </remarks>
    /// <exception cref="InvalidDataException">
    /// 壊れた書体のファイルがある場合（「日本語化データのフォント（&lt;ファイル名&gt;）が壊れています。配布 Zip を展開し直してください。」。
    /// InnerException は <see cref="SfntReader.Validate"/> の FormatException）。
    /// </exception>
    private static Dictionary<string, byte[]> ReadFaces(DataPackage data, FontPlan fontPlan)
    {
        var faces = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (face, fileName) in fontPlan.Faces.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            byte[] bytes = File.ReadAllBytes(Path.Combine(data.FontsDir, fileName));
            try
            {
                SfntReader.Validate(bytes);
            }
            catch (FormatException ex)
            {
                throw new InvalidDataException($"日本語化データのフォント（{fileName}）が壊れています。配布 Zip を展開し直してください。", ex);
            }
            faces[face] = bytes;
        }
        return faces;
    }

    private static string DescribeIssue(ApplyIssueKind kind) => kind switch
    {
        ApplyIssueKind.SourceChanged => "原文が想定と異なるため英語のままにしました",
        ApplyIssueKind.TagMismatch => "訳文の制御タグが原文と一致しないため英語のままにしました",
        ApplyIssueKind.UnknownId => "原文に該当する行がありません",
        ApplyIssueKind.AmbiguousId => "原文に同じ ID の行が複数あります",
        _ => kind.ToString(),
    };
}
