using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using TwdJp.Core.Archives;
using TwdJp.Core.Install;
using TwdJp.Core.Sets;
using TwdJp.Core.Steam;
using TwdJp.Formats.Landb;

namespace TwdJp.Pipeline;

/// <summary>
/// 開発時に使うコマンド（構成表の生成・英語原文の抽出・集計）。
/// 出力のうちゲーム由来のもの（英語 landb）は work\ 以下にだけ置く。
/// </summary>
internal static class DevCommands
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// setmap: Archives の resdesc を復号・解析し、英語 landb を含むアーカイブを調べて data/setmap.json を作る。
    /// </summary>
    public static int GenerateSetMap(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        var game = RequireGame(a.Required("game"));
        string output = a.Required("out");

        // 日本語化を置いたままの Archives から作ると、日本語化セット（Mod_Japanese_*）が公式の上書きセットとして構成表に入り、
        // extract-english・build が日本語化の landb を「英語原文」として取り出す構成表になる（配ると、日本語化していない PC では
        // 「アーカイブが見つかりません」で誰も日本語化できない。cli-04・cross_safety_rules-10・core_game-x01）。
        // 日本語化のファイルは構成表から除き、置いてあることを警告する（止めはしない）
        var modFiles = Directory.EnumerateFiles(game.ArchivesDir).Select(Path.GetFileName).OfType<string>().Where(ModInstaller.IsModFile).ToList();
        if (modFiles.Count > 0)
        {
            Console.Error.WriteLine($"警告: Archives に日本語化のファイルが {modFiles.Count} 本あります（構成表からは除きました。"
                + "日本語化を外した素のゲームで作り直すなら、uninstall してから流してください）");
        }

        // 1. 全 resdesc を（暗号化されていれば復号して）解析する。補助スクリプト・言語パック・日本語化セットは除外（CollectSets）
        var resdescs = Directory.EnumerateFiles(game.ArchivesDir, "_resdesc_50_*.lua")
            .Order(StringComparer.OrdinalIgnoreCase)
            .Where(lua => !ModInstaller.IsModFile(Path.GetFileName(lua)))
            .Select(lua => (FileName: Path.GetFileName(lua), PlainText: Encoding.UTF8.GetString(ResdescCrypto.ToPlainText(File.ReadAllBytes(lua)))));
        var sets = CollectSets(resdescs);

        // 2. セットが参照するアーカイブを一覧し、英語 landb を含むものを記録
        var textArchives = new List<string>();
        foreach (string archive in sets.SelectMany(s => s.Archives).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            string path = Path.Combine(game.ArchivesDir, archive);
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"resdesc が参照するアーカイブがありません: {archive}", path);
            }
            if (GameArchive.ListNames(path).Any(n => n.EndsWith(Core.Sets.SetMap.EnglishLandbSuffix, StringComparison.OrdinalIgnoreCase)))
            {
                textArchives.Add(archive);
            }
        }

        var map = new Core.Sets.SetMap(game.BuildId, [.. sets.OrderBy(s => s.Priority).ThenBy(s => s.Name, StringComparer.Ordinal)], [.. textArchives]);
        WriteText(output, map.ToJson());
        Console.WriteLine($"セット {map.Sets.Length} 件（基セット {map.BaseSets.Count()} 件）、英語 landb を含むアーカイブ {map.TextArchives.Length} 件: {output}");
        return 0;
    }

    /// <summary>
    /// resdesc（ファイル名と平文の組。Archives の列挙の順）から、構成表に入れるセットを集める（純粋関数。テストのために分けている）。
    /// </summary>
    /// <remarks>
    /// 除くもの: RegisterSetDescription を含まない補助スクリプト（<see cref="ResdescLua.Parse"/> が null）、言語パック、
    /// 日本語化セット（ファイル名が <see cref="ModInstaller.IsModFile"/> に当たるもの、念のため set.name が
    /// <see cref="ModPlanner.ModSetPrefix"/> で始まるものも）。日本語化の resdesc は公式と同じ形式（constant の上書きセット）なので、
    /// 名前で除かないと公式のパッチと区別できない（cli-04）。
    /// </remarks>
    internal static ImmutableArray<ResourceSet> CollectSets(IEnumerable<(string FileName, string PlainText)> resdescs) =>
    [
        .. resdescs
            .Where(r => !ModInstaller.IsModFile(r.FileName))
            .Select(r => ResdescLua.Parse(r.PlainText, r.FileName))
            .OfType<ResourceSet>()
            .Where(s => !s.IsLocalization && !s.Name.StartsWith(ModPlanner.ModSetPrefix, StringComparison.OrdinalIgnoreCase)),
    ];

    /// <summary>
    /// extract-english: 全基セットの実効英語 landb を work 以下に展開する。
    /// </summary>
    public static int ExtractEnglish(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        var game = RequireGame(a.Required("game"));
        var map = Core.Sets.SetMap.FromJson(File.ReadAllText(a.Required("setmap"), Encoding.UTF8));
        string output = a.Required("out");

        if (map.BuildId != game.BuildId)
        {
            Console.Error.WriteLine($"警告: 構成表のビルド {map.BuildId} とゲームのビルド {game.BuildId} が異なります");
        }
        // 前回の出力（基セット名のフォルダと *_english.landb）だけのフォルダなら消して作り直す。それ以外は消さずに止める（cli-03）
        RequireExtractOutput(output);
        if (Directory.Exists(output))
        {
            Directory.Delete(output, recursive: true);
        }

        int total = 0;
        foreach (var set in map.BaseSets.Where(s => map.TextSourcesOf(s.Name).Any()))
        {
            var files = EnglishSourceExtractor.Extract(map, game.ArchivesDir, set.Name, output);
            total += files.Length;
            Console.WriteLine($"  {set.Name,-24} {files.Length,4} ファイル");
        }
        Console.WriteLine($"合計 {total} ファイル: {output}");
        return 0;
    }

    /// <summary>
    /// extract-english の --out を消して作り直してよいかを確かめる。無いフォルダ、または前回の出力の形
    /// （直下にファイルが無く、各サブフォルダに *_english.landb だけがある）のフォルダなら何もしない。
    /// </summary>
    /// <remarks>
    /// 以前は中身を確かめずに丸ごと消していたので、--out work\source のつもりで --out work と打つと、work\ 全体
    /// （ゲーム由来の抽出物・品質の記録・テスト用のセーブの退避。Git の管理外で戻せない）が消えた（cli-03）。
    /// 形で判定するので、work\・build\・リポジトリ・ドライブのルート・ゲームの Archives などは、パスの種類ごとに調べなくても止まる。
    /// 直下の各フォルダの中まで列挙するので、ドライブのルートやユーザーのフォルダでは、一覧を拒むフォルダ（C:\System Volume Information、
    /// ジャンクションの Application Data など）に当たる。前回の出力に読めないフォルダは無いので、これも前回の出力以外のものとして止める
    /// （以前は .NET の英語の UnauthorizedAccessException がそのまま出ていた。cli-r03）。
    /// </remarks>
    /// <exception cref="UsageException">
    /// --out がファイル、前回の出力以外のもの（ファイル・下のフォルダ）を含む場合（例を示す）、または中に読めないフォルダがある場合（元の例外は InnerException）。
    /// </exception>
    internal static void RequireExtractOutput(string output) =>
        RequireExtractOutput(output, Directory.EnumerateFiles, Directory.EnumerateDirectories);

    /// <summary>
    /// <see cref="RequireExtractOutput(string)"/> の本体。フォルダの中の列挙を差し替えられる（一覧を拒むフォルダを、権限を変えずにテストで模すため。cli-r03）。
    /// </summary>
    /// <param name="output">extract-english の --out。</param>
    /// <param name="enumerateFiles">フォルダの直下のファイルのパスを列挙する（本番は <see cref="Directory.EnumerateFiles(string)"/>）。</param>
    /// <param name="enumerateDirectories">フォルダの直下のフォルダのパスを列挙する（本番は <see cref="Directory.EnumerateDirectories(string)"/>）。</param>
    /// <exception cref="UsageException"><see cref="RequireExtractOutput(string)"/> と同じ。</exception>
    internal static void RequireExtractOutput(
        string output, Func<string, IEnumerable<string>> enumerateFiles, Func<string, IEnumerable<string>> enumerateDirectories)
    {
        if (File.Exists(output))
        {
            throw new UsageException($"--out にファイルが指定されています。出力フォルダを指定してください: {output}");
        }
        if (!Directory.Exists(output))
        {
            return;
        }
        List<string> foreign;
        try
        {
            // ToList で最後まで列挙するので、遅延の列挙で出る例外もこの try の中で起きる
            foreign = enumerateFiles(output).Select(Path.GetFileName)
                .Concat(enumerateDirectories(output).SelectMany(set =>
                    enumerateDirectories(set).Select(d => Path.GetRelativePath(output, d) + Path.DirectorySeparatorChar)
                        .Concat(enumerateFiles(set)
                            .Where(f => !f.EndsWith(SetMap.EnglishLandbSuffix, StringComparison.OrdinalIgnoreCase))
                            .Select(f => Path.GetRelativePath(output, f)))))
                .OfType<string>()
                .ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // 一覧を拒む・読めないフォルダがあるなら、extract-english の前回の出力ではない（何も消さずに止める。通す・止めるの判定は変わらない）。
            // 英語の権限の失敗に見えると管理者で流し直す方へ誘うので、日本語で理由を示し、元のメッセージ（どのフォルダか）を添える
            throw new UsageException(
                "--out の中に読めないフォルダがあります（extract-english の前回の出力ではありません）。"
                + $"消してよい前回の出力フォルダか、新しいフォルダを指定してください: {output}（{ex.Message}）", ex);
        }
        if (foreign.Count > 0)
        {
            throw new UsageException(
                $"--out に extract-english の出力（基セット名のフォルダと *{SetMap.EnglishLandbSuffix}）以外のものがあります。"
                + $"消してよい前回の出力フォルダか、新しいフォルダを指定してください: {output}（例: {string.Join("、", foreign.Take(5))}）");
        }
    }

    /// <summary>
    /// stats: 抽出した英語 landb の規模を集計する（翻訳量の見積もり用）。
    /// </summary>
    public static int Stats(CommandArgs a)
    {
        a.RequirePositional(1, 1);
        string root = a.Positional[0];
        var rows = Directory.EnumerateDirectories(root)
            .SelectMany(dir => Directory.EnumerateFiles(dir, "*" + SetMap.EnglishLandbSuffix)
                .Select(f => (Set: Path.GetFileName(dir), File: Path.GetFileName(f), Landb: LandbCodec.Parse(File.ReadAllBytes(f)))))
            .ToList();

        var entries = rows.SelectMany(r => r.Landb.Entries.Select(e => (r.Set, e))).ToList();
        var visible = entries.Where(x => LandbMarkup.HasVisibleText(x.e.Text.Value)).ToList();
        var uniqueTexts = visible.Select(x => x.e.Text.Value).Distinct(StringComparer.Ordinal).ToList();
        int words = uniqueTexts.Sum(t => t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length);

        Console.WriteLine($"基セット {rows.Select(r => r.Set).Distinct().Count()} / ファイル {rows.Count} / エントリ {entries.Count:N0}");
        Console.WriteLine($"表示文字を含むエントリ {visible.Count:N0}（重複除去後 {uniqueTexts.Count:N0}）");
        Console.WriteLine($"重複除去後の文字数 {uniqueTexts.Sum(t => t.Length):N0} / 語数 約 {words:N0}");
        Console.WriteLine($"話者 {visible.Select(x => x.e.Speaker.Value).Where(s => s.Length > 0).Distinct().Count()} 名");
        Console.WriteLine($"Windows-1252 の文字列 {entries.Count(x => x.e.Text.Encoding == LandbTextEncoding.Windows1252):N0} 件");
        Console.WriteLine();
        Console.WriteLine("基セット別（表示文字を含むエントリ / 文字数）:");
        foreach (var g in visible.GroupBy(x => x.Set).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            Console.WriteLine($"  {g.Key,-24} {g.Count(),7:N0} {g.Sum(x => x.e.Text.Value.Length),11:N0}");
        }
        return 0;
    }

    /// <summary>
    /// tags: 英語原文に現れるタグの種類と件数、および括弧の対応が取れていない文字列を表示する（タグ規則の確認用）。
    /// </summary>
    public static int Tags(CommandArgs a)
    {
        a.RequirePositional(1, 1);
        var texts = Directory.EnumerateFiles(a.Positional[0], "*" + SetMap.EnglishLandbSuffix, SearchOption.AllDirectories)
            .SelectMany(f => LandbCodec.Parse(File.ReadAllBytes(f)).Entries.Select(e => e.Text.Value))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        // タグの種類（^name:…^ は name 単位、<…> と {…} は先頭の記号と中身の傾向で集計）
        static string Kind(string tag) => tag[0] switch
        {
            '^' => tag.Length == 2 ? "^^" : "^" + tag[1..].Split(':', '^')[0] + "^",
            '<' => tag.Contains(".d3dtx", StringComparison.OrdinalIgnoreCase) ? "<画像.d3dtx>" : "<その他>",
            _ => "{" + (tag.Any(char.IsWhiteSpace) || tag.ToUpperInvariant() == tag ? "変数" : "表情") + "}",
        };
        var kinds = texts.SelectMany(LandbMarkup.ExtractTags).GroupBy(Kind).OrderByDescending(g => g.Count());
        foreach (var g in kinds)
        {
            Console.WriteLine($"{g.Key,-20} {g.Count(),7:N0}  例: {string.Join("  ", g.Distinct().Take(4))}");
        }

        // タグを取り除いた後に ^ < > { } が残る文字列（タグ規則で拾えていない書式の可能性）
        var leftovers = texts
            .Where(t => LandbMarkup.StripTags(t).IndexOfAny(['^', '<', '>', '{', '}']) >= 0)
            .ToList();
        Console.WriteLine();
        Console.WriteLine($"タグ以外に ^ < > {{ }} を含む文字列: {leftovers.Count} 件");
        foreach (string t in leftovers.Take(15))
        {
            Console.WriteLine("  " + t.Replace("\n", "\\n", StringComparison.Ordinal));
        }
        return 0;
    }

    /// <summary>
    /// fonts-init: 公式中国語版の 32 枠から data/fonts.json の初期値を作る。
    /// </summary>
    /// <remarks>
    /// 規則:
    /// - 中国語版がベクター（S1 / S2 CheapSignage / S4）: ポイント数・行送り・ベースライン・推奨サイズ表をそのまま使う。
    /// - 中国語版がビットマップ（S2 Univers / S3 / M）: 行送り・ベースラインはそのまま、
    ///   ポイント数は行送り ÷ 1.32（Microsoft YaHei の行の高さ / em）、推奨サイズ表は S4 のものを使う。
    /// - 書体: 元の英語フォントが CheapSignage または Bold 系なら bold、それ以外は regular。
    /// - 推奨サイズ表のプリセット: 同じ表は 1 つのプリセットを使い回し、新しい表は「シーズン_ポイント数（整数に丸めた値）」の名前で登録する。
    ///   その名前が別の表で登録済みなら InvalidDataException で止め、何も書かない（敵対的検証 cli-04）。
    /// </remarks>
    /// <exception cref="InvalidDataException">プリセットの名前が、推奨サイズ表の違うフォントどうしで重なった場合（両方の表とフォントのパスを示す）。</exception>
    public static int FontsInit(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        string chineseRoot = a.Required("chinese");
        string englishRoot = a.Required("english");
        string output = a.Required("out");

        var seasons = new (string Dir, string Set)[]
        {
            ("Season1", "ProjectSeason1"), ("Season2", "ProjectSeason2"), ("Season3", "ProjectSeason3"),
            ("Season4", "ProjectSeason4"), ("SeasonM", "ProjectSeasonM"),
        };

        var presets = new Dictionary<string, ImmutableArray<int>>();
        // source は推奨サイズ表を読んだ中国語版の .font のパス（名前が重なったときのメッセージに使う）
        string PresetFor(string season, float pt, IReadOnlyList<int> sizes, string source)
        {
            var existing = presets.FirstOrDefault(p => p.Value.SequenceEqual(sizes));
            if (existing.Key is not null)
            {
                return existing.Key;
            }
            string key = $"{season}_{pt:0}";
            // 同じ名前のプリセットが別の表で登録済みなら止める（敵対的検証 cli-04）。以前は確かめずに上書きしたので、同じシーズンに
            // ポイント数（整数に丸めた値）が同じで推奨サイズ表の違うベクターの .font があると、先に登録した枠も後の表を指し、先の表が
            // 出力から黙って消えた fonts.json を終了コード 0 で書いていた。連番を付けて分けずに止めるのは、fonts.json の初期値を作って
            // 手で調整する道具なので、名前の付け方を勝手に決めずに、開発者に重なりを知らせるため（振り分けのメモどおり）
            if (presets.TryGetValue(key, out var registered))
            {
                throw new InvalidDataException(
                    $"プリセットの名前 {key} が重なりました（同じシーズン・同じポイント数で推奨サイズ表が違うフォントがあります。"
                    + $"登録済みの表 [{string.Join(", ", registered)}]・この表 [{string.Join(", ", sizes)}]）: {source}");
            }
            presets[key] = [.. sizes];
            return key;
        }

        // 先に S4 のベクターから推奨サイズ表を登録しておく（ビットマップ枠の既定値に使う）
        string s4Path = Path.Combine(chineseRoot, "Season4", "MenuBody.font");
        var s4Sizes = Formats.Fonts.TelltaleFontCodec.ReadPreferredPointSizes(
            Formats.Fonts.TelltaleFontCodec.ParseVector(File.ReadAllBytes(s4Path)));
        string s4Preset = PresetFor("Season4", 30, s4Sizes, s4Path);

        var slots = new List<Core.Fonts.FontSlot>();
        foreach (var (dir, set) in seasons)
        {
            foreach (string path in Directory.EnumerateFiles(Path.Combine(chineseRoot, dir), "*.font").Order(StringComparer.OrdinalIgnoreCase))
            {
                // 元の英語フォント（ファイル名の大文字小文字は英語版に合わせる）
                string? englishPath = Directory.EnumerateFiles(Path.Combine(englishRoot, set), "*.font")
                    .FirstOrDefault(f => string.Equals(Path.GetFileName(f), Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
                    ?? throw new FileNotFoundException($"英語版のフォントが見つかりません: {set}/{Path.GetFileName(path)}");
                var english = Formats.Fonts.TelltaleFontCodec.ReadSummary(File.ReadAllBytes(englishPath));
                string face = english.Name.Contains("CheapSignage", StringComparison.OrdinalIgnoreCase)
                              || english.Name.Contains("Bold", StringComparison.OrdinalIgnoreCase) ? "bold" : "regular";

                byte[] data = File.ReadAllBytes(path);
                var summary = Formats.Fonts.TelltaleFontCodec.ReadSummary(data);
                Core.Fonts.FontSlot slot;
                if (summary.IsVector)
                {
                    var v = Formats.Fonts.TelltaleFontCodec.ParseVector(data);
                    slot = new(set, Path.GetFileName(englishPath), face, v.BasePointSize, v.Height, v.Base,
                        PresetFor(dir, v.BasePointSize, Formats.Fonts.TelltaleFontCodec.ReadPreferredPointSizes(v), path), english.Name);
                }
                else
                {
                    float pt = MathF.Round(summary.Height / 1.32f);
                    slot = new(set, Path.GetFileName(englishPath), face, pt, summary.Height, summary.Base, s4Preset, english.Name);
                }
                slots.Add(slot);
            }
        }

        var plan = new Core.Fonts.FontPlan(
            Core.Fonts.FontPlan.CurrentSchema,
            "Noto Sans CJK JP",
            ImmutableDictionary<string, string>.Empty
                .Add("regular", "NotoSansCJKjp-Regular-JIS.otf")
                .Add("bold", "NotoSansCJKjp-Bold-JIS.otf"),
            presets.ToImmutableDictionary(),
            [.. slots]);
        WriteText(output, plan.ToJson() + "\n");
        Console.WriteLine($"{slots.Count} 枠（regular {slots.Count(s => s.Face == "regular")} / bold {slots.Count(s => s.Face == "bold")}）、プリセット {presets.Count} 件: {output}");
        return 0;
    }

    /// <summary>
    /// symbol-find: フォルダ内のファイル名のシンボル（CRC64）を計算し、指定した値に一致するものを表示する。
    /// prop 等に保存されたリソース参照（Handle）が、どのファイルを指しているかを調べるのに使う。
    /// </summary>
    public static int SymbolFind(CommandArgs a)
    {
        if (a.Positional.Length == 0)
        {
            throw new UsageException("探すシンボル値（16 進）を 1 つ以上指定してください");
        }
        var targets = a.Positional.Select(ParseSymbol).ToHashSet();
        // ASCII でない名前（日本語の名前のメモなど）は、シンボル値を計算できないので飛ばす（敵対的検証 cli-03）
        var (names, nonAscii) = SymbolNames(Directory.EnumerateFiles(a.Required("dir"), "*", SearchOption.AllDirectories));
        int found = 0;
        foreach (string name in names.Where(n => targets.Contains(Formats.Meta.Symbol.Of(n))))
        {
            Console.WriteLine($"{Formats.Meta.Symbol.Of(name):X16}  {name}");
            found++;
        }
        Console.WriteLine($"{found} 件一致");
        ReportNonAsciiNames(nonAscii);
        return 0;
    }

    /// <summary>
    /// ファイルのパスの並びから、シンボル値（<see cref="Formats.Meta.Symbol.Of"/>）を計算できるファイル名（ASCII だけの名前）を選ぶ
    /// （symbol-find・font-refs。敵対的検証 cli-03）。名前は大文字小文字を区別せずに重複を除き（最初に現れた順）、ASCII でない名前は分けて返す。
    /// </summary>
    /// <remarks>
    /// 以前は走査したすべての名前を Symbol.Of に通したので、ASCII でない名前のファイル（work\ の下の日本語の名前のメモなど）が 1 本でもあると、
    /// Symbol.Of の ASCII の検査（アーカイブの名前表を守るためのもので、変えない）の ArgumentException で全体が止まり、symbol-find は
    /// 「n 件一致」を出さず（どこまで表示するかが列挙の順に依った）、font-refs は何も数えずに終わっていた。
    /// ゲームのリソース名は ASCII だけなので、ASCII でない名前を除いても一致を取りこぼさない。
    /// </remarks>
    /// <param name="paths">走査したファイルのパス。</param>
    /// <returns>シンボル値を計算する名前と、対象外にした ASCII でない名前（どちらも大文字小文字を区別せずに重複を除いたもの）。</returns>
    internal static (ImmutableArray<string> Names, ImmutableArray<string> NonAscii) SymbolNames(IEnumerable<string> paths)
    {
        var names = paths.Select(Path.GetFileName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // Symbol.Of が拒むのは 0x7F を超える文字だけなので、同じ条件（char.IsAscii）で分ける
        static bool IsAsciiName(string name) => name.All(char.IsAscii);
        return (names.Where(IsAsciiName).ToImmutableArray(), names.Where(n => !IsAsciiName(n)).ToImmutableArray());
    }

    /// <summary>
    /// symbol-find・font-refs で対象外にした ASCII でない名前があれば、その本数と例を 1 行表示する（黙って減らさない。敵対的検証 cli-03）。
    /// 無ければ何も表示しない（ASCII の名前だけのフォルダでは、表示は以前と同じ）。
    /// </summary>
    private static void ReportNonAsciiNames(ImmutableArray<string> nonAscii)
    {
        if (nonAscii.Length > 0)
        {
            Console.WriteLine($"ASCII でない名前のファイル {nonAscii.Length:N0} 本は、ゲームのリソース名ではないので対象外にしました"
                + $"（例: {string.Join("、", nonAscii.Take(3))}）");
        }
    }

    /// <summary>
    /// symbol-find の 16 進のシンボル値（先頭の 0x は付けても付けなくてもよい）を読む。読めない値は使い方の誤りにする。
    /// </summary>
    /// <remarks>
    /// 以前の Convert.ToUInt64(h, 16) は、17 桁以上で OverflowException（Program の catch の対象外でスタックトレースを出して落ちる）、
    /// 空文字列で意味の分からない英語のメッセージになっていた（cli-08）。
    /// </remarks>
    /// <exception cref="UsageException">16 進の 64 ビットの値として読めない場合（値を示す）。</exception>
    internal static ulong ParseSymbol(string text)
    {
        string digits = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
        return ulong.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong value)
            ? value
            : throw new UsageException($"16 進のシンボル値として読めません: \"{text}\"（0-9・A-F の 16 桁まで。先頭の 0x は付けても付けなくてもよい）");
    }

    /// <summary>
    /// font-refs: prop / scene 等のファイルに埋め込まれたフォントへの参照（ファイル名のシンボル）を数える。
    /// どのフォントが実際に UI の文字表示に使われているかを調べるためのもの。
    /// </summary>
    /// <remarks>
    /// --fonts 以下の全 .font のファイル名からシンボル値を作り、--files 以下の全ファイルを 1 バイトずつずらして
    /// 8 バイトの値と照合する（参照の位置は型ごとに異なるため、構造を解釈せずに総当たりで探す）。
    /// </remarks>
    public static int FontRefs(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        // ASCII でない名前の .font は、シンボル値を計算できない（ゲームのリソースではない）ので飛ばす（敵対的検証 cli-03）
        var (fontFileNames, nonAscii) = SymbolNames(Directory.EnumerateFiles(a.Required("fonts"), "*.font", SearchOption.AllDirectories));
        var fontNames = fontFileNames.ToDictionary(n => Formats.Meta.Symbol.Of(n), n => n);

        var refs = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        string root = a.Required("files");
        foreach (string path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            byte[] data = File.ReadAllBytes(path);
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 8 <= data.Length; i++)
            {
                if (fontNames.TryGetValue(BitConverter.ToUInt64(data, i), out string? name))
                {
                    found.Add(name);
                }
            }
            foreach (string name in found)
            {
                (refs.TryGetValue(name, out var list) ? list : refs[name] = []).Add(Path.GetRelativePath(root, path));
            }
        }

        foreach (var (name, files) in refs.OrderByDescending(r => r.Value.Count))
        {
            Console.WriteLine($"{name,-40} {files.Count,5}  例: {string.Join(", ", files.Take(3))}");
        }
        ReportNonAsciiNames(nonAscii);
        return 0;
    }

    private static GameInstallation RequireGame(string gameDir)
    {
        // 開発用: ゲームフォルダから appmanifest を辿る（<lib>\steamapps\common\<installdir>）
        string steamapps = Path.GetFullPath(Path.Combine(gameDir, "..", ".."));
        string manifest = Path.Combine(steamapps, $"appmanifest_{GameLocator.AppId}.acf");
        if (!File.Exists(manifest))
        {
            throw new UsageException($"appmanifest が見つかりません: {manifest}");
        }
        var appState = Vdf.Parse(File.ReadAllText(manifest)).GetObject("AppState")
            ?? throw new FormatException($"appmanifest の形式が不正です: {manifest}");
        return new GameInstallation(Path.GetFullPath(gameDir), manifest, appState.GetString("buildid") ?? "",
            int.TryParse(appState.GetString("StateFlags"), out int flags) ? flags : 0);
    }

    private static void WriteText(string path, string text)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (dir is not null)
        {
            Directory.CreateDirectory(dir);
        }
        File.WriteAllText(path, text, Utf8NoBom);
    }
}
