using System.Text;
using System.Text.Json;
using TwdJp.Core.Fonts;
using TwdJp.Core.Sets;

namespace TwdJp.Core.Install;

/// <summary>
/// 配布データ一式の置き場所。
/// </summary>
/// <remarks>
/// 配布 Zip 内の標準構成（<see cref="FromDirectory"/>）:
/// <code>
/// data\setmap.json        … リソースセット構成表
/// data\fonts.json         … フォント差し替えの設定表
/// data\fonts\*.otf        … 日本語フォント（Noto Sans CJK JP のサブセット, OFL）
/// data\translation\       … 訳文
/// </code>
/// アーカイブの読み書きはツール本体（TelltaleToolKit と独自の書き出し処理）で行うため、外部ツールは同梱しない。
/// </remarks>
public sealed record DataPackage(string SetMapPath, string FontPlanPath, string FontsDir, string TranslationDir)
{
    /// <summary>標準構成の data フォルダから作る。</summary>
    public static DataPackage FromDirectory(string dataDir) => new(
        Path.Combine(dataDir, "setmap.json"),
        Path.Combine(dataDir, "fonts.json"),
        Path.Combine(dataDir, "fonts"),
        Path.Combine(dataDir, "translation"));

    /// <summary>
    /// 必要なファイル・フォルダがそろっているか確認する。
    /// </summary>
    /// <exception cref="FileNotFoundException">不足がある場合（不足したものを列挙する）。</exception>
    public void Validate()
    {
        var missing = new[] { SetMapPath, FontPlanPath }.Where(p => !File.Exists(p))
            .Concat(new[] { FontsDir, TranslationDir }.Where(p => !Directory.Exists(p)))
            .ToList();
        if (missing.Count > 0)
        {
            throw MissingData(missing);
        }
    }

    /// <summary>
    /// フォントの設定表（fonts.json）の書体のファイルが、すべてフォントのフォルダにあるか確かめる（敵対的検証 build-04・決めること A2）。
    /// </summary>
    /// <remarks>
    /// <see cref="Validate"/> は fonts.json を読まない（読むと、中身の壊れた fonts.json の誤りが「不足」の知らせに混ざり、既存の確かめの順も変わる）ので、
    /// 読み込んだ設定表を受け取って別に確かめる。呼ぶのは、ModBuilder.Build の設定表を読んだ直後と、GUI の日本語化の書体の大きさを測る前。
    /// 以前は書体のファイルが 1 つ欠けると（配布 Zip の展開の失敗・一部だけの写し・セキュリティソフトの隔離）、そこで .NET の英語の
    /// FileNotFoundException（Could not find file …）だけになり、「配布 Zip を展開し直してください」の案内が出なかった。
    /// 欠けたファイルは、書体の名前の序数順にすべて挙げる（同じファイルを 2 つの書体で使うときは 1 回だけ）。
    /// </remarks>
    /// <param name="plan">読み込んだフォントの設定表。</param>
    /// <exception cref="FileNotFoundException">欠けた書体のファイルがある場合（<see cref="Validate"/> と同じ文言で、欠けたファイルのパスを挙げる）。</exception>
    public void EnsureFaceFiles(FontPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var missing = plan.Faces
            .OrderBy(face => face.Key, StringComparer.Ordinal)
            .Select(face => Path.Combine(FontsDir, face.Value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(path => !File.Exists(path))
            .ToList();
        if (missing.Count > 0)
        {
            throw MissingData(missing);
        }
    }

    /// <summary>
    /// 訳文フォルダに訳文ファイル（基セットのフォルダの中の *.json）が 1 本以上あるか確かめる（敵対的検証 build-04・決めること A2）。
    /// </summary>
    /// <remarks>
    /// 以前は訳文フォルダが空（配布 Zip の展開の失敗などで中身だけが欠けた）でも、生成がフォントだけのセットを作って「訳文 0 件」のまま成功し、
    /// GUI は配置して「日本語化が完了しました。」を出していた（ゲームは英語のまま）。数え方は TranslationRepository.Load と同じで、
    /// 直下の JSON（話者名の対訳・用語集など）は訳文ファイルに数えない。中身は読まない（壊れた訳文ファイルは Load がパス付きの例外で止める）。
    /// 呼ぶのは ModBuilder.Build（GUI の日本語化と開発用 CLI の build の両方が通る）。
    /// </remarks>
    /// <exception cref="FileNotFoundException">
    /// 訳文ファイルが 1 本も無い場合（<see cref="Validate"/> と同じ文言で、「不足: 訳文ファイル &lt;訳文フォルダ&gt;\*\*.json」）。
    /// </exception>
    public void EnsureTranslationFiles()
    {
        bool any = Directory.Exists(TranslationDir)
            && Directory.EnumerateDirectories(TranslationDir).Any(dir => Directory.EnumerateFiles(dir, "*.json").Any());
        if (!any)
        {
            throw MissingData(["訳文ファイル " + Path.Combine(TranslationDir, "*", "*.json")]);
        }
    }

    /// <summary>
    /// 配布データの不足の例外を作る（<see cref="Validate"/>・<see cref="EnsureFaceFiles"/>・<see cref="EnsureTranslationFiles"/> で同じ文言にする）。
    /// 不足したものは「不足: 」の後に 1 行 1 件で並べる。
    /// </summary>
    private static FileNotFoundException MissingData(IEnumerable<string> missing) => new(
        "日本語化データが不足しています。配布 Zip を展開し直してください。\n不足: " + string.Join("\n      ", missing));

    /// <summary>
    /// 動作確認済みのゲームのビルド（構成表 setmap.json の buildId）を読む。構成表が無ければ null。
    /// </summary>
    /// <remarks>
    /// GUI はこれを状態の確認のたびに読み、ビルドの欄に「動作確認済み」かどうかを出す。以前は構成表の読み込みと日本語化の状態の判定を
    /// 同じ try で行っていたため、構成表が壊れているだけで状態の判定ごと止まり、構成表を使わない「元に戻す」もできなくなっていた（gui-01）。
    /// 呼び出し側が構成表の失敗だけを分けて扱えるよう、中身の壊れた構成表（JSON の誤り・必須の欄が無い）は、ファイルのパスと理由の入った
    /// InvalidDataException にする（System.Text.Json のメッセージは英語で、どのファイルかも分からないため）。
    /// </remarks>
    /// <exception cref="InvalidDataException">構成表の中身が壊れている場合（メッセージにパスと理由と対処を入れる。InnerException は元の JsonException）。</exception>
    /// <exception cref="IOException">構成表を読めない場合（使用中など）。</exception>
    /// <exception cref="UnauthorizedAccessException">構成表を読む権限が無い場合。</exception>
    public string? ReadVerifiedBuildId()
    {
        if (!File.Exists(SetMapPath))
        {
            return null;
        }
        string json = File.ReadAllText(SetMapPath, Encoding.UTF8);
        try
        {
            return SetMap.FromJson(json).BuildId;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                $"日本語化データの構成表（{SetMapPath}）を読めません（{ex.Message}）。配布 Zip を展開し直してください。", ex);
        }
    }
}
