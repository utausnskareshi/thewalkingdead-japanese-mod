using System.Collections.Immutable;
using System.Text;
using TwdJp.Core.Sets;
using TwdJp.Core.Translation;
using TwdJp.Formats.Landb;

namespace TwdJp.Pipeline;

/// <summary>
/// 訳文データ（translation\）を扱う開発用コマンド。英語原文は work\source（extract-english の出力）から読む。
/// </summary>
/// <remarks>
/// translation-import・translation-verify の入力 JSON は <see cref="Commands.ReadPatchFile"/> で読む（landb-patch と同じ形。
/// 名前は camelCase、コメントと末尾のカンマを許す。以前はここに同じ設定の読み込みを別に持っていた）。
/// </remarks>
internal static class TranslationCommands
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// translation-import: { "entries": [ { "id", "text" } ] } 形式の訳文を、原文ハッシュ付きで訳文ファイルに取り込む。
    /// 既存の訳文ファイルがあれば同じ ID を置き換えて統合する。問題が 1 件でもあれば何も書かずに失敗する。
    /// </summary>
    /// <remarks>
    /// --set は英語原文のフォルダの実際の名前にそろえ、--landb は英語原文のファイル名と大文字小文字まで一致しなければ止める
    /// （訳文ファイルの中身に書く名前なので。違う名前で取り込むと、後の translation-fill がそのファイルを読めずに上書きしていた。cli-01）。
    /// 入力の同じ ID・表示部分が空の訳文（cli-05）も問題にする。
    /// 取り込む行の状態は --status（省略時は手直し）だが、既存の行と訳文が同じ行は今の状態より下げない（<see cref="KeepStatusOfUnchangedText"/>。
    /// 敵対的検証 translation_tools-09）。読み込みから書き込みまで、同じ訳文フォルダに書くほかのコマンドと重ならないようにする
    /// （<see cref="TranslationWriteLock"/>。敵対的検証 translation_tools-06・cli-08）。
    /// </remarks>
    public static int Import(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        string sourceRoot = a.Required("source");
        string translationRoot = a.Required("translation");
        string set = ResolveSet(sourceRoot, a.Required("set"));
        string landb = RequireExactLandbName(sourceRoot, set, a.Required("landb"));
        var status = ParseStatusOption(a.Optional("status"));
        // 訳文フォルダが無ければ（--translation の打ち間違い）、新しく作って書かずに止める（敵対的検証 cli-07 の反証の補足）。
        // 以前は打ち間違いのフォルダを黙って作り、その下に訳文ファイルを書いて「1 件を取り込みました」終了コード 0 になっていた
        // （取り込んだつもりの訳が訳文フォルダに入らない）。ほかの書き込むコマンド（fill・align・review-import）は Load で同じ文言で止まる
        RequireTranslationFolder(translationRoot);
        // 1 段深い基セットのフォルダ（translation\WalkingDead101）を渡した形も、書かずに使い方の誤りで止める（敵対的検証 translation-r05。
        // 以前は translation\WalkingDead101\WalkingDead101\<名前>.json を新しく作って終了コード 0 になり、その取り込みはどこからも読まれなかった）
        RequireNotSetFolder(translationRoot);
        // 既存の訳文ファイルの読み込みから書き込みまで、同じ訳文フォルダに書くほかのコマンドと重ならないようにする（敵対的検証 translation_tools-06・
        // cli-08・決めること A10。以前は 2 つの取り込みを同時に流すと、両方が「取り込みました」で終わり、後に書いた方が先の取り込みを消していた）
        using var writeLock = TranslationWriteLock.Acquire(translationRoot);

        var english = LandbCodec.Parse(File.ReadAllBytes(Path.Combine(sourceRoot, set, landb)));
        var input = Commands.ReadPatchFile(a.Required("input"));

        var byId = english.Entries.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.ToList());
        var problems = new List<string>();
        // 入力の中の同じ ID は、どちらを取り込むかを決められない（以前は統合の ToDictionary の英語の例外で止まっていた。cli-08）。
        // 文言は translation-verify と同じ
        foreach (var dup in input.Entries.GroupBy(e => e.Id).Where(g => g.Count() > 1))
        {
            problems.Add($"{dup.Key}: 同じ ID が {dup.Count()} 回あります");
        }
        var imported = new List<TranslationEntry>();
        foreach (var e in input.Entries)
        {
            if (e.Text is null)
            {
                problems.Add($"{e.Id}: text がありません");
                continue;
            }
            if (!byId.TryGetValue(e.Id, out var matches) || matches.Count != 1)
            {
                problems.Add($"{e.Id}: 原文に{(matches is null ? "ありません" : "複数あります")}");
                continue;
            }
            string source = matches[0].Text.Value;
            var tags = LandbMarkup.CompareTags(source, e.Text);
            if (tags.Count > 0)
            {
                problems.Add($"{e.Id}: タグ不一致（{string.Join(", ", tags)}）");
                continue;
            }
            // 英文には画面に出る文字があるのに、訳文の画面に出る部分が空（空文字・空白だけ・タグだけ）。当たると台詞が画面から消える（cli-05）
            if (TranslationLint.IsDisplayEmpty(matches[0].Speaker.Value, source, e.Text))
            {
                problems.Add($"{e.Id}: 訳文の表示部分が空です（英文には表示する文字があります）");
                continue;
            }
            imported.Add(new TranslationEntry(e.Id, SourceHash.Of(source), e.Text, status));
        }
        if (problems.Count > 0)
        {
            throw new FormatException("取り込めない訳文があります:\n  " + string.Join("\n  ", problems));
        }

        // 既存の訳文と統合（同じ ID は新しい方で置き換え）し、landb 内の出現順に並べる。
        // 既存の訳文ファイルは、訳文フォルダのほかの読み込み（TranslationRepository.Load）と同じ決まりで読む: 厳密な UTF-8 で読み、
        // 中身の set・landb が置き場所と一致することを確かめる（敵対的検証 translation_tools-01・cli-x02）。以前はここだけ置換付きの UTF-8 で読んだので、
        // CP932 などで保存し直された訳文ファイルに 1 行取り込むと、ほかの全行の日本語を U+FFFD に化けさせて書き直し、終了コード 0 になっていた
        string path = TranslationFile.PathFor(translationRoot, set, landb);
        var existing = File.Exists(path)
            ? TranslationRepository.LoadFile(translationRoot, path).Entries
            : [];
        // 既存の行と訳文（ja）が同じ入力の行は、状態を「今の状態」と「--status」の高い方にする（敵対的検証 translation_tools-09・決めること A11）。
        // 以前はいつも --status（省略時は手直し）で置き換えたので、同じ landb の訳文をまとめて入れ直すと、訳文が同じ校正済み・手直しの行が黙って下がり、
        // --status machine なら次の translation-align（機械翻訳の選択肢だけをそろえる）で人が決めた選択肢の訳が台詞の訳に書き換わった。
        // 訳文の変わる行は今までどおり --status にする（作業用のスクリプト apply.py の手順の結果は変わらない）
        var (toMerge, keptStatus) = KeepStatusOfUnchangedText(imported, existing);
        var merged = existing.Where(x => toMerge.All(i => i.Id != x.Id)).Concat(toMerge).ToDictionary(x => x.Id);
        var ordered = english.Entries.Select(x => x.Id).Distinct().Where(merged.ContainsKey).Select(id => merged[id]).ToImmutableArray();

        var file = new TranslationFile(TranslationFile.CurrentSchema, set, landb, ordered);
        WarnDroppedTranslations(path, english, existing);
        // 一時ファイルに書いてから置き換える（書き込みの途中の失敗で、前半だけの壊れた訳文ファイルを残さない。敵対的検証 translation_tools-05）
        WriteTranslationFiles([(path, file)]);
        Console.WriteLine($"{imported.Count} 件を取り込みました（合計 {ordered.Length} 件）: {path}");
        // 状態をそのままにした行は、あるときだけ件数を出す（無いときの表示は今までと同じ）
        if (keptStatus > 0)
        {
            Console.WriteLine($"訳文の変わらない {keptStatus} 行は、今の状態のままにしました");
        }
        return 0;
    }

    /// <summary>
    /// translation-import の取り込む行のうち、既存の行と訳文（ja）が同じものの状態を、今の状態と取り込みの状態（--status）の高い方にする
    /// （敵対的検証 translation_tools-09・決めること A11）。
    /// </summary>
    /// <remarks>
    /// 訳文が同じで、今の状態が取り込みの状態以上の行は、状態も今のまま（訳文も状態も変わらない）なので、その数を返して「今の状態のままにしました」と
    /// 知らせる。取り込みの状態の方が高い行（機械翻訳の行を手直しとして入れ直すなど）は、今までどおり取り込みの状態に上げる。
    /// 訳文の変わる行と、既存の訳文の無い行は、今までどおり取り込みの状態のまま。同じ ID の既存の行が重なっている（translation-check の NG）ときは、
    /// 訳文が同じ行のうち最も高い状態を今の状態とみなす。
    /// 今の状態は、定義された状態（機械翻訳・手直し・校正済み）だけから取る（敵対的検証 translation-r02）。定義に無い状態（"status": 7、ビットの和の
    /// "Edited, Reviewed"＝3 など。JSON を手で書き換えたときや古い CLI が書いたときだけ入り、translation-check が NG にする）の行は、今の状態が無い行と
    /// 同じく取り込みの状態で置き換え、状態を今のままにした行にも数えない。
    /// </remarks>
    /// <param name="imported">取り込む行（状態は --status）。</param>
    /// <param name="existing">既存の訳文ファイルの行（無ければ空）。</param>
    /// <returns>状態をそろえた取り込む行と、状態を今のままにした行の数。</returns>
    internal static (List<TranslationEntry> Entries, int KeptStatus) KeepStatusOfUnchangedText(
        IReadOnlyList<TranslationEntry> imported, IEnumerable<TranslationEntry> existing)
    {
        // 定義に無い状態の行は除いてから、(ID, 訳文) ごとに最も高い状態を取る（敵対的検証 translation-r02）。以前は enum の数値のまま比べたので、
        // Reviewed（2）より大きい定義に無い値はどの --status でも「今の状態の方が高い」として残り、同じ訳文を正しい --status で入れ直しても
        // 「今の状態のままにしました」と出して translation-check の「定義に無い状態」の NG を直せなかった（A11 の前は入れ直しで直せた）。
        // 重なった行のうち定義された状態が 1 つも無ければ、辞書に載らないので取り込みの状態で置き換わる
        var current = existing
            .Where(x => Enum.IsDefined(x.Status))
            .GroupBy(x => (x.Id, x.Ja))
            .ToDictionary(g => g.Key, g => g.Max(x => x.Status));
        var settled = imported
            .Select(i => current.TryGetValue((i.Id, i.Ja), out var status) && status >= i.Status
                ? (Entry: i with { Status = status }, Kept: true)
                : (Entry: i, Kept: false))
            .ToList();
        return (settled.Select(x => x.Entry).ToList(), settled.Count(x => x.Kept));
    }

    /// <summary>
    /// translation-check: 全訳文ファイルを英語原文に当てて、適用できない訳文（ID 不明・原文変更・タグ不一致）、
    /// 訳文ファイルの中身の問題（同じ ID の重複・定義に無い状態。<see cref="TranslationFile.FindProblems"/>）、
    /// 表記の問題（<see cref="TranslationLint"/>）、翻訳メモリ上の訳の食い違い、訳了率を表示する。
    /// 適用できない訳文・訳文ファイルの中身の問題・フォントに無い文字・表示部分が空の訳文は「問題」（終了コード 1）、
    /// それ以外の表記は「注意」とする。訳文ファイルが 1 本も読めない --translation（空のフォルダ・基セットのフォルダ）は、
    /// 何も検査せずに「問題なし」としないよう、使い方の誤りにする（<see cref="RequireTranslationFiles"/>。敵対的検証 cli-07）。
    /// </summary>
    public static int Check(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        string sourceRoot = a.Required("source");
        string translationRoot = a.Required("translation");
        var repo = TranslationRepository.Load(translationRoot);
        RequireTranslationFiles(translationRoot, repo);
        // 訳文ファイルが読めても、直下に訳文ファイルらしい *.json があれば、基セットのフォルダを渡した形（中にできた入れ子のフォルダ
        // translation\WalkingDead101\WalkingDead101 を基セットとして読んだ）なので止める（敵対的検証 translation-r05。以前は入れ子のフォルダが
        // できた後は cli-07 の確かめを通り抜け、「問題なし・注意 0 件」終了コード 0 になっていた）
        RequireNotSetFolder(translationRoot);
        var glossary = LoadGlossary(translationRoot);
        var displayable = Charsets.JapaneseDisplaySet().ToHashSet();

        int issues = 0, warnings = 0;
        var sources = new List<(TranslationFile Translation, LandbFile English)>();
        foreach (var file in repo.Files)
        {
            // 訳文ファイルの中身の問題（同じ ID の重複・定義に無い状態）。利用者の PC の適用は 1 件の問題で全体を止めない方針で
            // これらを拒まない（重複は後の方を黙って採る）ので、配布の前にここで問題として止める
            foreach (string problem in file.FindProblems())
            {
                Console.WriteLine($"[NG] {file.Set}/{file.Landb} {problem}");
                issues++;
            }

            string englishPath = Path.Combine(sourceRoot, file.Set, file.Landb);
            if (!File.Exists(englishPath))
            {
                Console.WriteLine($"[NG] {file.Set}/{file.Landb}: 英語原文がありません");
                issues++;
                continue;
            }
            var english = LandbCodec.Parse(File.ReadAllBytes(englishPath));
            sources.Add((file, english));
            var result = TranslationApplier.Apply(english, file, repo.Speakers);
            foreach (var issue in result.Issues)
            {
                Console.WriteLine($"[NG] {file.Set}/{file.Landb} id={issue.Id}: {issue.Kind} {issue.Detail}");
            }
            issues += result.Issues.Length;

            // 適用できる訳文だけ表記を検査する
            var rejected = result.Issues.Select(i => i.Id).ToHashSet();
            var byId = english.Entries.GroupBy(e => e.Id).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());
            var matcher = glossary.MatcherFor(TranslationScope.Of(file.Set));
            foreach (var t in file.Entries.Where(t => !rejected.Contains(t.Id) && byId.ContainsKey(t.Id)))
            {
                var e = byId[t.Id];
                foreach (var lint in TranslationLint.Check(e.Speaker.Value, e.Text.Value, t.Ja, displayable, matcher))
                {
                    // フォントに無い文字と、表示部分が空の訳文（台詞が画面から消える）は問題として数える
                    bool severe = TranslationLint.IsSevere(lint.Kind);
                    Console.WriteLine($"[{(severe ? "NG" : "注意")}] {file.Set}/{file.Landb} id={t.Id}: {lint.Kind} {lint.Detail}");
                    if (severe) { issues++; } else { warnings++; }
                }
            }
        }

        // 同じ「話者＋英文」に異なる訳が付いている箇所（統一するかを人が判断する）
        foreach (var conflict in TranslationMemory.Build(sources).Conflicts)
        {
            string where = string.Join(" / ", conflict.Variants.Select(v => $"{v.Set}/{v.Landb} id={v.Id}「{v.Ja}」"));
            Console.WriteLine($"[注意] 訳の食い違い（話者 {DisplaySpeaker(conflict.Key.Speaker)}）: {where}");
            warnings++;
        }

        // 基セットごとの訳了率（翻訳が必要なエントリのうち訳文があるもの）
        Console.WriteLine();
        Console.WriteLine("基セット別の訳了率:");
        var translated = repo.Files.ToDictionary(f => (f.Set, f.Landb), f => f.Entries.Select(e => e.Id).ToHashSet());
        foreach (string dir in Directory.EnumerateDirectories(sourceRoot).Order(StringComparer.Ordinal))
        {
            string set = Path.GetFileName(dir);
            int total = 0, done = 0;
            foreach (string landbPath in Directory.EnumerateFiles(dir, "*" + SetMap.EnglishLandbSuffix))
            {
                var ids = translated.GetValueOrDefault((set, Path.GetFileName(landbPath))) ?? [];
                var visible = LandbCodec.Parse(File.ReadAllBytes(landbPath)).Entries
                    .Where(e => LandbMarkup.HasTranslatableText(e.Speaker.Value, e.Text.Value)).ToList();
                total += visible.Count;
                done += visible.Count(e => ids.Contains(e.Id));
            }
            if (done > 0)
            {
                Console.WriteLine($"  {set,-24} {done,6:N0} / {total,6:N0} ({100.0 * done / Math.Max(1, total):0.0}%)");
            }
        }
        Console.WriteLine();
        Console.WriteLine((issues == 0 ? "問題なし" : $"問題 {issues} 件") + $"・注意 {warnings} 件");
        return issues == 0 ? 0 : 1;
    }

    /// <summary>
    /// translation-workbook: 指定した基セットの landb ごとに、翻訳の作業票（話者・台本順の英文・既訳・用語）を書き出す。
    /// 英語を含むため、出力先は work\ の下にする（リポジトリに入れない）。
    /// --skip には訳さない landb 名の先頭部分を指定する（例: クレジットは英語のまま残すので "ui_credits"）。
    /// </summary>
    public static int ExportWorkbook(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        string sourceRoot = a.Required("source");
        string translationRoot = a.Required("translation");
        string outRoot = a.Required("out");
        // 基セット名は英語原文のフォルダの実際の名前にそろえる（大文字小文字違いで既訳を引けなくならないように。cli-01）。
        // そろえた後の重複は除く（同じ基セットを 2 回処理すると、1 回目の［訳す］を［重複・訳さない］に書き換えた作業票で上書きし、
        // _index.tsv にも同じ landb が 2 行載っていた。cli-r01）
        var sets = ResolveSets(sourceRoot, a.Required("set"));
        var skip = a.Optional("skip") is { } k ? SplitSets(k) : [];

        var repo = TranslationRepository.Load(translationRoot);
        var glossary = LoadGlossary(translationRoot);
        var characters = LoadCharacters(translationRoot);
        var memory = BuildMemory(repo, sourceRoot);
        var existing = repo.Files.ToDictionary(f => (f.Set, f.Landb));

        var pending = ImmutableHashSet<MemoryKey>.Empty;
        var index = new StringBuilder();
        int totalTodo = 0;
        foreach (string set in sets)
        {
            var matcher = glossary.MatcherFor(TranslationScope.Of(set));
            foreach (string landbPath in Directory.EnumerateFiles(Path.Combine(sourceRoot, set), "*" + SetMap.EnglishLandbSuffix).Order(StringComparer.Ordinal))
            {
                string landb = Path.GetFileName(landbPath);
                if (skip.Any(prefix => landb.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                var page = Workbook.Build(
                    set, landb, LandbCodec.Parse(File.ReadAllBytes(landbPath)), existing.GetValueOrDefault((set, landb)), memory, pending);
                pending = pending.Union(page.TodoKeys);
                if (page.TodoCount == 0)
                {
                    continue;
                }
                string path = Path.ChangeExtension(TranslationFile.PathFor(outRoot, set, landb), ".txt");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, Workbook.Render(page, matcher, characters), Utf8NoBom);
                index.AppendLine($"{set}\t{landb}\t{page.TodoCount}\t{page.Lines.Length}\t{path}");
                totalTodo += page.TodoCount;
            }
        }
        Directory.CreateDirectory(outRoot);
        File.WriteAllText(Path.Combine(outRoot, "_index.tsv"), "set\tlandb\ttodo\tlines\tpath\n" + index, Utf8NoBom);
        Console.WriteLine($"作業票 {index.ToString().Count(c => c == '\n')} 本 / 訳す行 {totalTodo:N0}: {outRoot}");
        return 0;
    }

    /// <summary>
    /// translation-fill: 訳文の無い行のうち、翻訳メモリに同じ「話者＋英文」の訳があるものを埋める（状態は Machine）。
    /// --set を省略すると英語原文フォルダの全基セットが対象。
    /// </summary>
    /// <remarks>
    /// 既存の訳文は (基セット, landb) を大文字小文字まで一致させて引く。以前は --set を大文字小文字違いで渡すと既存の訳文を引けず、
    /// その landb を未訳とみなして、同じファイル（Windows では大文字小文字を区別しない）をメモリ由来の機械翻訳だけで上書きしていた
    /// （手直し・校正済みの訳が戻り、メモリに無い行は消えた。cli-01）。--set は英語原文のフォルダの実際の名前にそろえ、
    /// それでも読めていない訳文ファイルがあれば上書きせずに止める。
    /// --set の重複（大文字小文字違いを含む）は除く（<see cref="ResolveSets"/>）。既存の訳文は最初に 1 回だけ読むので、同じ基セットを
    /// 2 回処理すると、1 回目に新しく書いた訳文ファイルを 2 回目に「読めていない訳文ファイル」とみなして、原因と違うメッセージで止まっていた（cli-r01）。
    /// </remarks>
    public static int Fill(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        string sourceRoot = a.Required("source");
        string translationRoot = a.Required("translation");
        var sets = a.Optional("set") is { } s
            ? ResolveSets(sourceRoot, s)
            : Directory.EnumerateDirectories(sourceRoot).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToList();

        // 訳文の読み込みから書き込みまで、同じ訳文フォルダに書くほかのコマンドと重ならないようにする（敵対的検証 translation_tools-06・cli-08）
        using var writeLock = TranslationWriteLock.Acquire(translationRoot);
        var repo = TranslationRepository.Load(translationRoot);
        var memory = BuildMemory(repo, sourceRoot);
        var existing = repo.Files.ToDictionary(f => (f.Set, f.Landb));
        int filled = 0;
        // 書き込みは最後にまとめて行う（一時ファイルに全部書いてから置き換える。途中の失敗で一部のファイルだけ書き換わったり、
        // 前半だけの壊れたファイルが残ったりしないように。敵対的検証 translation_tools-03・05）。件数の行は書き込みの後に出す
        var writes = new List<(string Path, TranslationFile File)>();
        var reports = new List<string>();
        foreach (string set in sets)
        {
            foreach (string landbPath in Directory.EnumerateFiles(Path.Combine(sourceRoot, set), "*" + SetMap.EnglishLandbSuffix).Order(StringComparer.Ordinal))
            {
                string landb = Path.GetFileName(landbPath);
                var english = LandbCodec.Parse(File.ReadAllBytes(landbPath));
                var current = existing.GetValueOrDefault((set, landb));
                var added = TranslationFiller.Fill(english, current, memory);
                if (added.IsEmpty)
                {
                    continue;
                }
                string path = TranslationFile.PathFor(translationRoot, set, landb);
                // 念のため: 訳文ファイルがあるのに、この (基セット, landb) の訳文として読めていなければ、メモリ由来の訳だけで上書きせずに止める（cli-01）
                if (current is null && File.Exists(path))
                {
                    throw new InvalidDataException(
                        $"{path}: 訳文ファイルがあるのに、{set}/{landb} の訳文として読めていません（中身の set・landb の大文字小文字が、"
                        + "英語原文のフォルダ・ファイル名と違う可能性があります）。上書きせずに止めます");
                }
                WarnDroppedTranslations(path, english, current?.Entries ?? []);
                writes.Add((path, TranslationFile.Merge(set, landb, english, current, added)));
                reports.Add($"{added.Length,5} 件: {path}");
                filled += added.Length;
            }
        }
        WriteTranslationFiles(writes);
        reports.ForEach(Console.WriteLine);
        Console.WriteLine($"翻訳メモリから {filled:N0} 件を埋めました");
        return 0;
    }

    /// <summary>
    /// translation-align: 選択肢（話者なし）の訳を、同じ英文の主人公の台詞の訳にそろえる（<see cref="ChoiceAligner"/>）。
    /// 翻訳メモリで別の場面の訳が入った短い選択肢（"Sure." 等）を直すため、translation-fill の後に実行する。
    /// 主人公はシーズンで変わる（S1 は LEE）ので --player で指定する。自動でそろえない組は「要確認」として表示するだけで書き換えない。
    /// </summary>
    public static int Align(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        string sourceRoot = a.Required("source");
        string translationRoot = a.Required("translation");
        // 基セット名は英語原文のフォルダの実際の名前にそろえる（大文字小文字違いで訳文を引けず、黙って何もしないことが無いように。cli-01）。
        // そろえた後の重複は除く（同じ基セットを 2 回処理して、同じ内容を書き直し、件数を 2 倍に数えないように。cli-r01）
        var sets = ResolveSets(sourceRoot, a.Required("set"));
        // --player の名前は、分けた結果が空なら使い方の誤りにし、対象の基セットの英語原文の話者に無い名前（大文字小文字の違い・綴りの誤り）も止める
        // （敵対的検証 translation_tools-08。以前は話者に当たらないまま「選択肢 0 件」の終了コード 0 になり、そろえたつもりで次の段に進めた）
        var playerNames = SplitNames("player", "話者名", a.Required("player"));
        RequirePlayersAmongSpeakers(playerNames, SpeakersOf(sourceRoot, sets));
        var players = playerNames.ToHashSet(StringComparer.Ordinal);

        // 訳文の読み込みから書き込みまで、同じ訳文フォルダに書くほかのコマンドと重ならないようにする（敵対的検証 translation_tools-06・cli-08）
        using var writeLock = TranslationWriteLock.Acquire(translationRoot);
        var existing = TranslationRepository.Load(translationRoot).Files.ToDictionary(f => (f.Set, f.Landb));
        int aligned = 0, reviews = 0, untranslated = 0, humanEdited = 0, files = 0;
        // 書き込みは最後にまとめて行う（一時ファイルに全部書いてから置き換える。敵対的検証 translation_tools-03・05）
        var writes = new List<(string Path, TranslationFile File)>();
        foreach (string set in sets)
        {
            foreach (string landbPath in Directory.EnumerateFiles(Path.Combine(sourceRoot, set), "*" + SetMap.EnglishLandbSuffix).Order(StringComparer.Ordinal))
            {
                string landb = Path.GetFileName(landbPath);
                if (!existing.TryGetValue((set, landb), out var current))
                {
                    continue;
                }
                var english = LandbCodec.Parse(File.ReadAllBytes(landbPath));
                var result = ChoiceAligner.Align(english, current, players);
                foreach (var x in result.Aligned)
                {
                    Console.WriteLine($"[そろえた] {set}/{landb} id={x.Pair.ChoiceId}「{Workbook.EscapeLineBreaks(x.Pair.ChoiceJa)}」"
                        + $"→「{Workbook.EscapeLineBreaks(x.Updated.Ja)}」（台詞 id={x.Pair.LineId}、{x.Pair.Offset:+0;-0} 行）");
                }
                foreach (var r in result.Reviews)
                {
                    Console.WriteLine($"[要確認] {set}/{landb} id={r.Pair.ChoiceId}: {ReviewLabel(r.Reason)}。"
                        + $"選択肢「{Workbook.EscapeLineBreaks(r.Pair.ChoiceJa)}」/ 台詞 id={r.Pair.LineId}（{r.Pair.Offset:+0;-0} 行）「{Workbook.EscapeLineBreaks(r.Pair.LineJa)}」"
                        + $" 英文: {Workbook.EscapeLineBreaks(r.Pair.ChoiceEnglish)}");
                }
                if (!result.Aligned.IsEmpty)
                {
                    string path = TranslationFile.PathFor(translationRoot, set, landb);
                    WarnDroppedTranslations(path, english, current.Entries);
                    writes.Add((path, TranslationFile.Merge(set, landb, english, current, result.Aligned.Select(x => x.Updated))));
                    files++;
                }
                aligned += result.Aligned.Length;
                reviews += result.Reviews.Length;
                untranslated += result.Untranslated;
                humanEdited += result.HumanEdited;
            }
        }
        WriteTranslationFiles(writes);
        Console.WriteLine($"選択肢 {aligned:N0} 件を台詞の訳にそろえました（{files} ファイル）・要確認 {reviews:N0} 件"
            + (untranslated > 0 ? $"・未訳のため対象外 {untranslated:N0} 組" : "")
            + (humanEdited > 0 ? $"・人が直した選択肢 {humanEdited:N0} 件はそのまま" : ""));
        if (reviews > 0)
        {
            Console.WriteLine("要確認は人が判断する。直すときは translation-import で取り込む。このままでよいものは --status edited で取り込むと、以後は表示されない。");
        }
        return 0;
    }

    /// <summary>
    /// translation-verify: 翻訳担当が出力した訳文 JSON（{ "entries": [ { "id", "text" } ] }）を、取り込む前に検証する（何も書き込まない）。
    /// ID の不明・重複、タグの不一致、フォントに無い文字、表示部分が空の訳文は「NG」（終了コード 1）、翻訳不要の行やその他の表記は「注意」。
    /// </summary>
    public static int Verify(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        string sourceRoot = a.Required("source");
        // 基セット名は英語原文のフォルダの実際の名前にそろえる（大文字小文字違いで用語集の範囲を決められずに止まらないように。cli-01）
        string set = ResolveSet(sourceRoot, a.Required("set"));
        string landb = a.Required("landb");
        var english = LandbCodec.Parse(File.ReadAllBytes(Path.Combine(sourceRoot, set, landb)));
        var input = Commands.ReadPatchFile(a.Required("input"));
        // --translation は用語集の読み込みにだけ使う。用語集が無いときは空の用語集で検証する（LoadGlossary）が、それはフォルダがあって
        // glossary.json が無いときの話で、フォルダそのものが無いのは打ち間違い。以前は黙って空の用語集にし、用語集の注意を出さないまま
        // 終了コード 0 になっていた（敵対的検証 cli-07）。Load と同じ文言で止める
        string translationRoot = a.Required("translation");
        RequireTranslationFolder(translationRoot);
        // 1 段深い基セットのフォルダを渡した形も止める（敵対的検証 translation-r05。以前はその直下に無い用語集を黙って空にし、
        // 用語集の注意を出さないまま終了コード 0 になっていた）
        RequireNotSetFolder(translationRoot);
        var matcher = LoadGlossary(translationRoot).MatcherFor(TranslationScope.Of(set));
        var displayable = Charsets.JapaneseDisplaySet().ToHashSet();
        var byId = english.Entries.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.ToList());

        int ng = 0, warnings = 0;
        void Report(bool severe, int id, string message)
        {
            Console.WriteLine($"[{(severe ? "NG" : "注意")}] id={id}: {message}");
            if (severe) { ng++; } else { warnings++; }
        }

        foreach (var dup in input.Entries.GroupBy(e => e.Id).Where(g => g.Count() > 1))
        {
            Report(true, dup.Key, $"同じ ID が {dup.Count()} 回あります");
        }
        foreach (var e in input.Entries)
        {
            if (e.Text is null)
            {
                Report(true, e.Id, "text がありません");
                continue;
            }
            if (!byId.TryGetValue(e.Id, out var matches) || matches.Count != 1)
            {
                Report(true, e.Id, matches is null ? "原文にこの ID がありません" : "原文に同じ ID が複数あります");
                continue;
            }
            var source = matches[0];
            if (!LandbMarkup.HasTranslatableText(source.Speaker.Value, source.Text.Value))
            {
                Report(false, e.Id, "翻訳不要の行です（取り込みは可能）");
            }
            var tags = LandbMarkup.CompareTags(source.Text.Value, e.Text);
            if (tags.Count > 0)
            {
                Report(true, e.Id, $"タグ不一致（{string.Join(", ", tags)}）");
            }
            foreach (var lint in TranslationLint.Check(source.Speaker.Value, source.Text.Value, e.Text, displayable, matcher))
            {
                // フォントに無い文字と、表示部分が空の訳文（空文字・空白だけ・タグだけ）は NG
                Report(TranslationLint.IsSevere(lint.Kind), e.Id, $"{lint.Kind} {lint.Detail}");
            }
        }
        Console.WriteLine($"{input.Entries.Length} 件: NG {ng} 件・注意 {warnings} 件");
        return ng == 0 ? 0 : 1;
    }

    /// <summary>
    /// review-export: 校正用の対訳表（CSV、Excel で開ける UTF-8 BOM 付き）を書き出す。英語を含むため work\ の下に出力する。
    /// --set を省略すると訳文のある全基セットが対象。
    /// </summary>
    /// <remarks>
    /// --out に校正の記入のある対訳表があれば上書きしない（<see cref="RequireNoReviewEntries"/>。cli-12）。取り込み済みの記入は数えないので、
    /// 取り込んだ表と同じ名前で次の巡の表を書き出し直せる（cli-r02）。
    /// --set は英語原文のフォルダの実際の名前にそろえる（大文字小文字違いで 0 行の表にならないように。cli-01）。
    /// そろえた後の重複は除く（同じ基セットを 2 回並べると全行が 2 回ずつの表になり、手を付けなくても review-import が
    /// 「同じ行が 2 回あります」で取り込めなかった。cli-r01）。
    /// </remarks>
    public static int ReviewExport(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        string sourceRoot = a.Required("source");
        string translationRoot = a.Required("translation");
        string output = a.Required("out");
        var repo = TranslationRepository.Load(translationRoot);
        RequireNoReviewEntries(output, repo);
        var sets = a.Optional("set") is { } s ? ResolveSets(sourceRoot, s) : repo.Sets.ToList();
        var glossary = LoadGlossary(translationRoot);
        var displayable = Charsets.JapaneseDisplaySet().ToHashSet();

        var rows = sets.SelectMany(set => repo.Files.Where(f => f.Set == set)).SelectMany(file =>
        {
            var english = LandbCodec.Parse(File.ReadAllBytes(Path.Combine(sourceRoot, file.Set, file.Landb)));
            var byId = english.Entries.GroupBy(e => e.Id).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());
            var matcher = glossary.MatcherFor(TranslationScope.Of(file.Set));
            return file.Entries
                .Where(t => byId.TryGetValue(t.Id, out var e) && SourceHash.Of(e.Text.Value) == t.Src)
                .Select(t =>
                {
                    var e = byId[t.Id];
                    string notes = string.Join(" / ", TranslationLint.Check(e.Speaker.Value, e.Text.Value, t.Ja, displayable, matcher).Select(i => i.Detail));
                    return new ReviewRow(file.Set, file.Landb, t.Id, e.Speaker.Value, e.Text.Value, t.Ja, "", ReviewSheet.StatusLabel(t.Status), notes);
                });
        }).ToList();

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output, ReviewSheet.Write(rows), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Console.WriteLine($"対訳表 {rows.Count:N0} 行: {output}");
        return 0;
    }

    /// <summary>
    /// review-import: 校正済みの対訳表を取り込む。「修正」列に記入された行は訳文を差し替え（状態は手直し、または校正済み）、
    /// 「状態」列だけ変えた行は状態だけを更新する。取り込めない行が 1 件でもあれば何も書かずに失敗する。
    /// </summary>
    /// <remarks>
    /// 取り込めない行: タグ不一致・フォントに無い文字・表示部分が空の修正（cli-05）、同じ行（基セット・ファイル・ID）が 2 回以上ある表、
    /// 書き出しの後に訳文が変わった行への記入（「日本語」列が今の訳文と違う）、状態を今より低くする変更（cli-02）、
    /// CP932 で保存し直した表の、半角の ? のある修正（CP932 に無い文字が置き換わった跡。敵対的検証 translation_tools-04）と、
    /// 今の訳文に CP932 に無い文字がある行の記入（「日本語」列の無い表の「状態」だけの変更を除く。敵対的検証 translation-r03）。
    /// 対訳表は校正者が数日持つ前提なので、その間に別の取り込み・直しで変わった行に古い表の記入（または書き出し時のままの「状態」）を当てると、
    /// 後からの直しを黙って戻してしまう。以前はこれを区別せず、手を付けていない古い表でも状態を書き出し時に戻していた。
    /// 「日本語」列との比較は記入を取り込む行だけで行う（Excel で開いて保存すると、「00:11:47」や「1」のような訳文が時刻・数値として
    /// 書き換わりうるので、手を付けていない行で表全体を拒まないため）。「日本語」列を消した表では、この比較はしない。
    /// 今の訳文と同じ文の「修正」は、状態を今より下げない（敵対的検証 translation_tools-02）。書き込みはすべての訳文ファイルを一時ファイルに
    /// 書いてから置き換える（<see cref="WriteTranslationFiles"/>。途中の 1 本が書けなければ、どの訳文ファイルも書き換えない。translation_tools-03・05）。
    /// </remarks>
    public static int ReviewImport(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        string sourceRoot = a.Required("source");
        string translationRoot = a.Required("translation");
        // CP932 の表（Excel の「CSV（コンマ区切り）」で保存し直した表）かどうかも受け取る。CP932 に無い文字は保存のときに ? に置き換わって
        // いるので、下で「修正」の半角の ? を止める（敵対的検証 translation_tools-04・決めること A9）
        string csv = ReviewSheet.Decode(File.ReadAllBytes(a.Required("input")), out bool fromCp932);
        var rows = ReviewSheet.Parse(csv);
        // 「日本語」列（書き出し時の訳文）のある表か（Parse は無い列を空文字列として読むので、列が無いのか値が空なのかを見分ける）
        bool hasExportedJa = ReviewSheet.HasColumn(csv, "日本語");
        // 訳文の読み込みから書き込みまで、同じ訳文フォルダに書くほかのコマンドと重ならないようにする（敵対的検証 translation_tools-06・cli-08）
        using var writeLock = TranslationWriteLock.Acquire(translationRoot);
        var repo = TranslationRepository.Load(translationRoot);
        var files = repo.Files.ToDictionary(f => (f.Set, f.Landb));
        var displayable = Charsets.JapaneseDisplaySet().ToHashSet();

        var problems = new List<string>();
        // 同じ行が 2 回以上あると、どちらの記入を採るかを決められない（以前は両方を数え、後の方が黙って勝っていた。cli-02）
        foreach (var dup in rows.GroupBy(r => (r.Set, r.Landb, r.Id)).Where(g => g.Count() > 1))
        {
            problems.Add($"{dup.Key.Set}/{dup.Key.Landb} id={dup.Key.Id}: 同じ行が {dup.Count()} 回あります（1 行にしてください）");
        }
        var updates = new List<(TranslationFile File, LandbFile English, List<TranslationEntry> Entries)>();
        // unchangedSameText: 今の訳文と同じ文の修正で、状態も上がらないので何もしなかった行（敵対的検証 translation_tools-02）
        int corrected = 0, restated = 0, unchangedSameText = 0;
        foreach (var group in rows.GroupBy(r => (r.Set, r.Landb)))
        {
            if (!files.TryGetValue(group.Key, out var file))
            {
                problems.Add($"{group.Key.Set}/{group.Key.Landb}: 訳文ファイルがありません");
                continue;
            }
            var english = LandbCodec.Parse(File.ReadAllBytes(Path.Combine(sourceRoot, file.Set, file.Landb)));
            // 表示部分が空かの判定（字幕と選択肢で違う）に話者も要るので、エントリごと引く
            var source = english.Entries.GroupBy(e => e.Id).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());
            var current = file.Entries.ToDictionary(e => e.Id);
            var changed = new List<TranslationEntry>();
            foreach (var row in group)
            {
                string where = $"{row.Set}/{row.Landb} id={row.Id}";
                if (!current.TryGetValue(row.Id, out var entry) || !source.TryGetValue(row.Id, out var englishEntry))
                {
                    problems.Add($"{where}: 訳文または原文がありません");
                    continue;
                }
                string text = englishEntry.Text.Value;
                TranslationStatus status;
                try
                {
                    status = ReviewSheet.ParseStatus(row.Status);
                }
                catch (FormatException ex)
                {
                    problems.Add($"{where}: {ex.Message}");
                    continue;
                }

                // Excel のセル内改行は LF。CRLF が混ざっていても LF にそろえる
                string correction = row.Correction.Replace("\r\n", "\n");
                if (correction.Length == 0 && status == entry.Status)
                {
                    continue; // 記入の無い行
                }

                // CP932 の表の「修正」の半角の ? は、Excel が保存のときに CP932 に無い文字（— é ™ など。フォントでは表示できる）を
                // 置き換えた跡とみなして止める（訳文の決まりでは疑問符は全角）。以前は ? に変わった修正がほかの確かめを通り、黙って訳文に入っていた
                // （敵対的検証 translation_tools-04・決めること A9）。書き出しの後の訳文の変化の確かめより先に見る（™ などを含む行は「日本語」列も
                // ? に変わって「書き出し直してください」になるが、書き出し直しても直らず、UTF-8 で保存し直すのが正しい対処のため）
                if (fromCp932 && correction.Contains('?'))
                {
                    problems.Add($"{where}: 修正に半角の ? があります。CP932 の CSV では CP932 に無い文字が ? に置き換わります。"
                        + "Excel の「CSV UTF-8（コンマ区切り）」で保存し直してください");
                    continue;
                }

                // CP932 の表で、今の訳文に CP932 で表せない文字（® é ™ — など）がある行の記入も、同じ案内で止める（敵対的検証 translation-r03）。
                // 保存のときにその文字は「日本語」列でも「修正」列でも置き換わっており、最適マッピングでは ? でなく似た文字（® → R、é → e）にもなるので、
                // 上の ? の確かめを通り抜け、下の「日本語」列の比べで「書き出し直してください」の誤った案内になっていた（書き出し直しても、同じ記入・
                // 同じ保存で同じ誤りになる）。「日本語」列を消した表では、置き換わった修正が黙って入っていた。
                // 止めるのは「修正」のある行と、「日本語」列のある表の行（「状態」だけの変更でも、上の誤った案内になる）。「日本語」列の無い表の
                // 「状態」だけの変更は訳文に触れないので止めない（止めると、今は通る記入が新しく止まる）。手を付けていない行は上で飛ばしている。
                // 修正で新しく書いた CP932 に無い文字の置き換え（今の訳文に無い ® を書いて R になったなど）は、読む側では見分けられない
                if (fromCp932 && (correction.Length > 0 || hasExportedJa) && CharsOutsideCp932(entry.Ja) is { Count: > 0 } outside)
                {
                    problems.Add($"{where}: 今の訳文に CP932 に無い文字（{string.Join("、", outside)}）があります。"
                        + "CP932 の CSV では CP932 に無い文字が置き換わります。Excel の「CSV UTF-8（コンマ区切り）」で保存し直してください");
                    continue;
                }

                // 書き出しの後に訳文が変わった行（ほかの取り込み・直し）に古い表の記入を当てると、後からの直しを黙って戻すので止める（cli-02）
                if (hasExportedJa && row.Ja.Replace("\r\n", "\n") != entry.Ja)
                {
                    problems.Add($"{where}: 対訳表の書き出しの後に訳文が変わっています（書き出し直してください）");
                    continue;
                }

                if (correction.Length > 0)
                {
                    var tags = LandbMarkup.CompareTags(text, correction);
                    // 表示できない文字の判定は translation-check と同じ（LF 以外の制御文字も表示できない文字。単独の CR・タブなど）。
                    // 制御文字は生のまま出すと端末の行が崩れるので、説明はコードだけにする（TranslationLint.DescribeChar）
                    var missing = LandbMarkup.StripTags(correction).Where(c => !TranslationLint.IsDisplayable(c, displayable)).Distinct().ToList();
                    if (tags.Count > 0 || missing.Count > 0)
                    {
                        problems.Add($"{where}: " + string.Join("、",
                            tags.Select(t => $"タグ {t}").Concat(missing.Select(c => $"表示できない文字 {TranslationLint.DescribeChar(c)}"))));
                        continue;
                    }
                    // 空白・改行だけの修正（セルを消すつもりで空白を入れた等）は、当たると画面の文字列が消える（cli-05）
                    if (TranslationLint.IsDisplayEmpty(englishEntry.Speaker.Value, text, correction))
                    {
                        problems.Add($"{where}: 修正の表示部分が空です（英文には表示する文字があります。修正しないなら「修正」のセルを空にしてください）");
                        continue;
                    }
                    // 修正を取り込んだ行の状態: 表が校正済みなら校正済み、ほかは手直し
                    var written = status == TranslationStatus.Reviewed ? status : TranslationStatus.Edited;
                    if (correction == entry.Ja)
                    {
                        // 今の訳文と同じ文の修正（「日本語」列を「修正」列に写してから直す行だけ直した表・取り込み済みの表）は訳文を変えないので、
                        // 状態を今より下げない: 上の値と今の状態の高い方にする（機械翻訳 → 手直しの格上げ、表が校正済みのときの格上げは今までどおり）。
                        // 以前は今の状態を見ずに上の値で書いたので、書き出しの後に別の表で校正済みにした行が、古い表の同じ文の修正で
                        // 黙って手直しに下がっていた（「状態」だけの行の「今より低くする変更」は止めていたのに。敵対的検証 translation_tools-02）。
                        // 変わるものが無ければ書かず、修正の件数にも数えない（取り込み済みの記入の考え方は IsImportedEntry と同じ）
                        if (written <= entry.Status)
                        {
                            unchangedSameText++;
                            continue;
                        }
                    }
                    changed.Add(entry with { Ja = correction, Status = written });
                    corrected++;
                }
                else if (status < entry.Status)
                {
                    // 校正者が行うのは「校正済み」にすることだけ（ReviewSheet の運用）。今より低くする変更は、書き出しの後に状態が上がった行に
                    // 書き出し時のままの「状態」を当てている可能性が高いので止める（cli-02）
                    problems.Add($"{where}: 状態を今の「{StatusName(entry.Status)}」より低い「{StatusName(status)}」にする変更です"
                        + "（書き出しの後に状態が変わった可能性があります。書き出し直してください）");
                }
                else
                {
                    changed.Add(entry with { Status = status });
                    restated++;
                }
            }
            if (changed.Count > 0)
            {
                updates.Add((file, english, changed));
            }
        }
        if (problems.Count > 0)
        {
            throw new FormatException("取り込めない行があります（何も書き込んでいません）:\n  " + string.Join("\n  ", problems));
        }

        // 検査を通った後の書き込みも「すべてか無しか」にする: 全部の訳文ファイルを一時ファイルに書いてから置き換える（WriteTranslationFiles）。
        // 以前は 1 本ずつ File.WriteAllText で書いたので、途中の 1 本が書けない（読み取り専用・使用中・空き不足）と前のファイルだけ書き換わったまま
        // 止まり、同じ表を取り込み直すと書き換え済みの行が「書き出しの後に訳文が変わっています」で表全体を止め、残りの修正を取り込めなかった
        // （敵対的検証 translation_tools-03）。書き込みの途中の失敗で前半だけの壊れたファイルも残さない（translation_tools-05）
        var writes = new List<(string Path, TranslationFile File)>();
        foreach (var (file, english, entries) in updates)
        {
            string path = TranslationFile.PathFor(translationRoot, file.Set, file.Landb);
            WarnDroppedTranslations(path, english, file.Entries);
            writes.Add((path, TranslationFile.Merge(file.Set, file.Landb, english, file, entries)));
        }
        WriteTranslationFiles(writes);
        Console.WriteLine($"修正 {corrected:N0} 件・状態の変更 {restated:N0} 件を取り込みました（{updates.Count} ファイル）"
            // 何もしなかった同じ文の修正は、あるときだけ件数を添える（敵対的検証 translation_tools-02。無いときの表示は今までと同じ）
            + (unchangedSameText > 0 ? $"。今の訳文と同じ文の修正 {unchangedSameText:N0} 件は、訳文が変わらず状態も下げないので、そのままにしました" : ""));
        return 0;
    }

    /// <summary>"A,B,C" 形式の基セット指定を分割する。</summary>
    private static List<string> SplitSets(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>
    /// "A,B,C" 形式の名前の一覧（--set・--player）を分割し、名前が 1 つも無ければ使い方の誤りにする（敵対的検証 translation_tools-08）。
    /// </summary>
    /// <remarks>
    /// 以前は ""・","・" , " を空の一覧にしてそのまま進み、translation-fill・translation-align・translation-workbook・review-export が
    /// 何もしないまま「0 件」「0 本」「対訳表 0 行」の終了コード 0 になっていた（review-export は見出しだけの表を書いた）。--set を省くと
    /// 全基セットが対象になる（translation-fill・review-export）ので、空の値（シェル変数が空のまま --set "$SETS" を渡したなど）は
    /// 第 3 の動きにせず止める。--player の空の値も、主人公がいないので何もそろえられない。
    /// </remarks>
    /// <param name="option">オプション名（先頭の "--" を除いたもの。メッセージに使う）。</param>
    /// <param name="what">名前の種類（「基セットの名前」など。メッセージに使う）。</param>
    /// <param name="value">オプションの値。</param>
    /// <exception cref="UsageException">分割した結果が空の場合。</exception>
    private static List<string> SplitNames(string option, string what, string value)
    {
        var names = SplitSets(value);
        return names.Count > 0 ? names : throw new UsageException($"--{option} に{what}がありません（指定: \"{value}\"）");
    }

    /// <summary>
    /// --set の基セット名を、英語原文フォルダにある実際のフォルダ名（大文字小文字）にそろえる。
    /// </summary>
    /// <remarks>
    /// 訳文の引き当て（(基セット, landb) の辞書）と訳文ファイルの中身の set は大文字小文字を区別するが、ファイルの読み書きは
    /// 大文字小文字を区別しない Windows のファイルシステムで行う。そのため --set walkingdead101 のように打つと、既存の訳文を引けないまま
    /// 同じファイルに書き込み、訳文を上書きしたり中身の set を壊したりしていた（cli-01）。実際のフォルダ名にそろえれば、正しく打ったときと同じ動きになる。
    /// </remarks>
    /// <exception cref="DirectoryNotFoundException">英語原文フォルダが無い場合。</exception>
    /// <exception cref="UsageException">英語原文フォルダにその基セットのフォルダが無い場合。</exception>
    internal static string ResolveSet(string sourceRoot, string set)
    {
        if (!Directory.Exists(sourceRoot))
        {
            throw new DirectoryNotFoundException($"英語原文フォルダが見つかりません: {sourceRoot}");
        }
        var names = Directory.EnumerateDirectories(sourceRoot).Select(Path.GetFileName).OfType<string>().ToList();
        if (names.Contains(set, StringComparer.Ordinal))
        {
            return set;
        }
        var hits = names.Where(n => string.Equals(n, set, StringComparison.OrdinalIgnoreCase)).ToList();
        return hits.Count switch
        {
            1 => hits[0],
            0 => throw new UsageException($"英語原文フォルダに基セット「{set}」がありません: {sourceRoot}"),
            // 大文字小文字を区別するファイルシステムで、大文字小文字だけ違うフォルダが並んでいる場合
            _ => throw new UsageException($"基セット「{set}」に当たるフォルダが複数あります（大文字小文字だけ違う）: {string.Join(", ", hits)}"),
        };
    }

    /// <summary>
    /// "A,B,C" 形式の --set を分割し、各名前を英語原文フォルダの実際のフォルダ名にそろえて（<see cref="ResolveSet"/>）、重複を除く（最初に現れた順）。
    /// translation-fill・translation-align・translation-workbook・review-export の --set に使う。
    /// </summary>
    /// <remarks>
    /// ResolveSet は大文字小文字違いの名前も同じ実際のフォルダ名にするので、そろえた後に序数で重複を除けば、--set boot,Boot のような指定も 1 つになる。
    /// 以前は重複を除かず、同じ基セットを 1 回の実行で 2 回処理していた（cli-r01）: translation-fill は既存の訳文を最初に 1 回だけ読むため、
    /// 1 回目に新しく書いた訳文ファイルを 2 回目に「読めていない訳文ファイル」とみなし、原因と違うメッセージ（大文字小文字の違い）で止まった。
    /// review-export は全行が 2 回ずつの表を書き、手を付けなくても review-import が「同じ行が 2 回あります」で取り込めなかった。
    /// translation-workbook は 2 回目の作業票で 1 回目の［訳す］を［重複・訳さない］にして上書きし、translation-align は件数を 2 倍に数えた。
    /// 重複が無ければ、同じ (基セット, landb) を 1 回の実行で 2 回処理する道は無いので、translation-fill の「読めていない訳文ファイル」の守りは今のままでよい。
    /// 分けた結果が空（""・","）なら使い方の誤りにする（<see cref="SplitNames"/>。敵対的検証 translation_tools-08）。
    /// </remarks>
    /// <exception cref="DirectoryNotFoundException">英語原文フォルダが無い場合。</exception>
    /// <exception cref="UsageException">基セットの名前が 1 つも無い場合と、英語原文フォルダに無い基セットがある場合。</exception>
    internal static List<string> ResolveSets(string sourceRoot, string value) =>
        SplitNames("set", "基セットの名前", value).Select(s => ResolveSet(sourceRoot, s)).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// --landb が英語原文のファイル名と大文字小文字まで一致することを確かめる（translation-import 用）。
    /// </summary>
    /// <remarks>
    /// --landb は訳文ファイルの中身（landb）にそのまま書くので、大文字小文字違いの名前で取り込むと、後の translation-fill が
    /// そのファイルを既存の訳文として引けずに、メモリ由来の訳だけで上書きしていた（cli-01）。黙って直さずに、実際の名前を示して止める。
    /// </remarks>
    /// <exception cref="UsageException">一致するファイルが無い場合（大文字小文字だけ違うファイルがあれば、その名前を示す）。</exception>
    internal static string RequireExactLandbName(string sourceRoot, string set, string landb)
    {
        string dir = Path.Combine(sourceRoot, set);
        var names = Directory.EnumerateFiles(dir).Select(Path.GetFileName).OfType<string>().ToList();
        if (names.Contains(landb, StringComparer.Ordinal))
        {
            return landb;
        }
        string? actual = names.FirstOrDefault(n => string.Equals(n, landb, StringComparison.OrdinalIgnoreCase));
        throw new UsageException(actual is not null
            ? $"--landb の大文字小文字が英語原文のファイル名と違います: {landb}（英語原文: {actual}）"
            : $"英語原文に {set}/{landb} がありません: {dir}");
    }

    /// <summary>
    /// 基セットの英語 landb（訳文の有無にかかわらず全部）に出てくる話者名の集合（translation-align の --player の確かめ用）。
    /// </summary>
    /// <remarks>
    /// 主人公が訳文の無い landb にだけ出てくる場合も正しい名前として扱うよう、訳文のある landb に限らず全部を見る。
    /// translation-align の本体のループ（訳文のある landb だけを読む）の前に 1 回読む（敵対的検証 translation_tools-08）。
    /// </remarks>
    private static HashSet<string> SpeakersOf(string sourceRoot, IEnumerable<string> sets) =>
        sets.SelectMany(set => Directory.EnumerateFiles(Path.Combine(sourceRoot, set), "*" + SetMap.EnglishLandbSuffix))
            .SelectMany(path => LandbCodec.Parse(File.ReadAllBytes(path)).Entries.Select(e => e.Speaker.Value))
            .Where(speaker => speaker.Length > 0)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// translation-align の --player の各名前が、対象の基セットの英語原文の話者名（大文字小文字まで一致）にあることを確かめる。
    /// </summary>
    /// <remarks>
    /// 主人公の判定（<see cref="ChoiceAligner"/>）は話者名を大文字小文字まで比べるので、--player lee（正しくは LEE）や綴りの誤りでは
    /// どの台詞も主人公に当たらず、以前は「選択肢 0 件を台詞の訳にそろえました（0 ファイル）・要確認 0 件」の終了コード 0 になっていた
    /// （敵対的検証 translation_tools-08）。--set の大文字小文字は実際のフォルダ名にそろえる（cli-01）が、話者名は訳文の判定に使う名前そのものなので、
    /// 黙ってそろえずに、大文字小文字だけ違う話者があればその名前を示して止める（<see cref="RequireExactLandbName"/> と同じ考え方）。
    /// 記録にあるこれまでの --player（LEE・CLEMENTINE・JAVIER・MICHONNE・400 Days の主人公など）は、どれも対象の基セットの話者に
    /// 大文字小文字まで一致して存在する（反証担当の確かめ）ので、これまでの使い方は止まらない。
    /// </remarks>
    /// <param name="players">--player の名前（分けた後。入力の順）。</param>
    /// <param name="speakers">対象の基セットの英語原文の話者名（<see cref="SpeakersOf"/>）。</param>
    /// <exception cref="UsageException">話者に無い名前がある場合（すべての名前と、大文字小文字だけ違う話者を示す）。</exception>
    private static void RequirePlayersAmongSpeakers(IReadOnlyList<string> players, IReadOnlySet<string> speakers)
    {
        var unknown = players.Where(p => !speakers.Contains(p)).Distinct(StringComparer.Ordinal).ToList();
        if (unknown.Count == 0)
        {
            return;
        }
        string Describe(string player)
        {
            var near = speakers.Where(s => string.Equals(s, player, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).ToList();
            return near.Count > 0 ? $"{player}（大文字小文字が話者名と違います。話者: {string.Join(", ", near)}）" : player;
        }
        throw new UsageException($"--player の話者名が、--set の基セットの英語原文の話者にありません: {string.Join("、", unknown.Select(Describe))}");
    }

    /// <summary>
    /// translation-import の --status を読む（machine / edited / reviewed。大文字小文字と前後の空白は問わない。省略時は edited）。
    /// </summary>
    /// <remarks>
    /// 以前の Enum.Parse は "3" のような数値やカンマ区切り（"machine,reviewed" はビットの和）も受け付け、定義に無い状態を訳文ファイルに書いていた
    /// （"status": 3 は対訳表の書き出しを止め、翻訳メモリでは最も高い状態として優先される）。綴り違いは英語のランタイムのメッセージだった（cli-07）。
    /// 名前との完全一致だけを受け付ける <see cref="ReviewSheet.ParseStatus"/> で読む（対訳表の表示名「機械翻訳」なども通るが、害は無い）。
    /// </remarks>
    /// <exception cref="UsageException">状態の名前として読めない場合。</exception>
    internal static TranslationStatus ParseStatusOption(string? value)
    {
        if (value is null)
        {
            return TranslationStatus.Edited;
        }
        try
        {
            return ReviewSheet.ParseStatus(value);
        }
        catch (FormatException)
        {
            throw new UsageException($"--status は machine / edited / reviewed のどれかです（指定: \"{value}\"）");
        }
    }

    /// <summary>
    /// review-export の --out に、校正の記入（「修正」が空でない行、「状態」が今の訳文の状態と違う行）のある対訳表があれば止める。
    /// 読めない（対訳表でない・壊れた）ファイルも上書きしない。記入の無い表と、記入をすべて取り込み済みの表は上書きしてよい。
    /// </summary>
    /// <remarks>
    /// 校正者は書き出された CSV にそのまま記入する運用なので、取り込む前に同じ名前で書き出し直すと記入が黙って消えていた
    /// （work\ は Git の管理外で戻せない。cli-12）。今の訳文に無い行の「状態」は比べない（取り込めない行なので、消えても失うものが無い）。
    /// 取り込み済みの記入（<see cref="IsImportedEntry"/>）は数えない。対訳表の 1 巡（書き出し → 記入 → review-import → 次の巡のために
    /// 同じ名前で書き出し直す）では、取り込んだ後も表の「修正」列が残るので、以前は必ずここで止まり、案内の「取り込んでから」も
    /// 当たっていなかった（cli-r02）。
    /// </remarks>
    /// <exception cref="UsageException">記入のある対訳表、または対訳表として読めないファイルの場合。</exception>
    internal static void RequireNoReviewEntries(string output, TranslationRepository repo)
    {
        if (!File.Exists(output))
        {
            return;
        }
        ImmutableArray<ReviewRow> rows;
        try
        {
            rows = ReviewSheet.Parse(ReviewSheet.Decode(File.ReadAllBytes(output)));
        }
        catch (FormatException ex)
        {
            throw new UsageException(
                $"--out に対訳表として読めないファイルがあります（上書きしません。別の名前にするか、確かめてから消してください）: {output}（{ex.Message}）");
        }
        // 今の訳文（状態に加えて、取り込み済みかの判定に訳文も要るのでエントリごと引く。同じ ID が複数あれば先の方）
        var current = repo.Files
            .SelectMany(f => f.Entries.Select(e => (Key: (f.Set, f.Landb, e.Id), Entry: e)))
            .GroupBy(x => x.Key)
            .ToDictionary(g => g.Key, g => g.First().Entry);
        // 記入: 「修正」が空でない行と、「状態」が今の訳文の状態と違う行。ただし取り込み済みの記入は、「修正」・「状態」のどちらの判定よりも前に除く
        int entered = rows.Count(r => current.TryGetValue((r.Set, r.Landb, r.Id), out var entry)
            ? !IsImportedEntry(r, entry) && (r.Correction.Length > 0 || !IsSameStatus(r.Status, entry.Status))
            : r.Correction.Length > 0);
        if (entered > 0)
        {
            throw new UsageException(
                $"--out の対訳表に、校正の記入（「修正」の記入、または今の訳文と違う「状態」）が {entered:N0} 行あります。"
                + $"取り込んでから書き出すか、別の名前にしてください（記入の無い古い表や、取り込み済みの表なら、消してから書き出してください）: {output}");
        }
    }

    /// <summary>
    /// 対訳表の行が、取り込み済みの記入か: 「修正」が空でなく、CRLF→LF にした値が今の訳文と序数で同じで、かつ「状態」が今の状態以下。
    /// </summary>
    /// <remarks>
    /// review-import は「修正」を取り込むと訳文を差し替え、状態を手直し（表の「状態」が校正済みなら校正済み）に上げるが、表の「修正」と
    /// 「状態」の列は記入したまま残る。そのため取り込んだ後の行は、「修正」が今の訳文と同じで、「状態」が今の状態以下になる（cli-r02）。
    /// まだ取り込んでいない表で、今の訳文と同じ文を「修正」に書いただけの行も同じ扱いになるが、訳文は同じなので、上書きで失うのは
    /// 機械翻訳から手直しへの状態の格上げだけ。今より高い「状態」（未取り込みの校正済み）と、読めない「状態」の値は今までどおり記入とみなす。
    /// 「修正」が空の行には当てない（訳文が空の行で、空の「修正」を取り込み済みと誤らないため）。
    /// </remarks>
    private static bool IsImportedEntry(ReviewRow row, TranslationEntry current)
    {
        // Excel のセル内改行は LF。CRLF が混ざっていても、review-import が取り込むときと同じく LF にそろえて比べる
        if (row.Correction.Length == 0 || row.Correction.Replace("\r\n", "\n") != current.Ja)
        {
            return false;
        }
        try
        {
            return ReviewSheet.ParseStatus(row.Status) <= current.Status;
        }
        catch (FormatException)
        {
            return false; // 読めない「状態」は今までどおり記入とみなす（取り込みでは止まる値なので、取り込み済みではない）
        }
    }

    /// <summary>対訳表の「状態」の値が、その状態を表すか（読めない値は「違う」＝記入とみなす）。</summary>
    private static bool IsSameStatus(string label, TranslationStatus status)
    {
        try
        {
            return ReviewSheet.ParseStatus(label) == status;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// 文字列のうち CP932（Shift_JIS）で表せない文字を、重複を除いて現れた順に "U+00AE" の形で返す（review-import の CP932 の表の確かめ用。
    /// 敵対的検証 translation-r03）。
    /// </summary>
    /// <remarks>
    /// CP932 の表にちょうど載っている文字だけを表せる文字とする: Encoding.GetEncoding(932) の既定の置き換えは最適マッピング（® → R など）なので、
    /// 置き換えずに例外を投げる設定で 1 文字ずつ符号化を試す（例外は「表せない」という判定に使い、外には出さない）。サロゲートペアの文字（絵文字など）は
    /// 1 文字として扱う。メッセージは CP932 のコンソールに出るので、表せない文字そのものでなく符号位置で示す。
    /// </remarks>
    private static List<string> CharsOutsideCp932(string text)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var cp932 = Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        var outside = new List<string>();
        foreach (var rune in text.EnumerateRunes())
        {
            string code = $"U+{rune.Value:X4}";
            if (outside.Contains(code))
            {
                continue;
            }
            try
            {
                cp932.GetByteCount(rune.ToString());
            }
            catch (EncoderFallbackException)
            {
                outside.Add(code);
            }
        }
        return outside;
    }

    /// <summary>状態の表示名（定義に無い値は数値のまま）。</summary>
    private static string StatusName(TranslationStatus status) =>
        Enum.IsDefined(status) ? ReviewSheet.StatusLabel(status) : ((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// 既存の訳文のうち、英語 landb に無い ID のもの（landb の出現順に並べ直す書き込みで消えるもの）。重複は除き、元の順。
    /// </summary>
    internal static ImmutableArray<int> IdsMissingFromEnglish(LandbFile english, IEnumerable<TranslationEntry> existing)
    {
        var ids = english.Entries.Select(e => e.Id).ToHashSet();
        return [.. existing.Select(e => e.Id).Where(id => !ids.Contains(id)).Distinct()];
    }

    /// <summary>
    /// 書き込みの前に、英語 landb に無い ID の既存の訳文（この書き込みで消えるもの）の件数と ID を標準エラーに警告する（消す動きは変えない）。
    /// </summary>
    /// <remarks>
    /// <see cref="TranslationFile.Merge"/>（translation-fill・translation-align・review-import）と translation-import の統合は、
    /// 英語 landb の ID の順に並べ直すときに landb に無い ID の訳文を落とす。ゲームの更新で ID が振り直された後に書き込むと、
    /// translation-check の UnknownId の NG（新しい ID に移し替える手がかり）が黙って消えていた（core_translation_data-05）。
    /// </remarks>
    private static void WarnDroppedTranslations(string path, LandbFile english, IEnumerable<TranslationEntry> existing)
    {
        var dropped = IdsMissingFromEnglish(english, existing);
        if (dropped.Length > 0)
        {
            const int listed = 20;
            Console.Error.WriteLine(
                $"警告: {path}: 英語原文に無い ID の訳文 {dropped.Length} 件は、この書き込みで消えます"
                + $"（id={string.Join(", ", dropped.Take(listed))}{(dropped.Length > listed ? $"、ほか {dropped.Length - listed} 件" : "")}）。"
                + "新しい ID に移すときは git の履歴から戻してください");
        }
    }

    /// <summary>
    /// 訳文ファイルの一時ファイルの名前の末尾（&lt;名前&gt;.json → &lt;名前&gt;.json.tmp）。
    /// </summary>
    /// <remarks>
    /// <see cref="TranslationRepository.Load"/> は基セットのフォルダの "*.json" だけを読むので、書き込みの途中で止まって（強制終了・停電）
    /// 一時ファイルが残っても、訳文として読まれない（"&lt;名前&gt;.tmp.json" の形は "*.json" に当たるので使わない。敵対的検証 translation_tools-03・05）。
    /// </remarks>
    internal const string TempSuffix = ".tmp";

    /// <summary>
    /// 訳文ファイルをまとめて書く（translation-import・translation-fill・translation-align・review-import の書き込みはすべてここを通る）:
    /// 1 段目で、すべての訳文ファイルを同じフォルダの一時ファイル（&lt;名前&gt;.json.tmp）に書いて閉じ、2 段目で 1 本ずつ置き換える。
    /// 中身（ToJson の後に改行 1 つ、UTF-8・BOM なし）は以前の File.WriteAllText と同じ。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 以前は 4 か所とも File.WriteAllText（0 バイトに切り詰めてから先頭から書く）で 1 本ずつ書いたので、
    /// (1) 書き込みの途中の失敗（空き不足・強制終了・停電）で元の内容が消え、前半だけの壊れた JSON が残った（その後は訳文フォルダを読むすべての
    /// コマンドが JSON の誤りで止まり、git に入れていない変更はそのファイルの分だけ失われた。敵対的検証 translation_tools-05）。
    /// (2) review-import の途中の 1 本が書けない（読み取り専用・使用中）と、前のファイルだけ書き換わったまま止まり、同じ表を取り込み直せなかった
    /// （translation_tools-03）。
    /// </para>
    /// <para>
    /// 1 段目では、既存の訳文ファイルに書き込めること（読み取り専用でない・ほかのプログラムが書き込みを止めていない）も確かめる。
    /// 1 段目のどこで失敗しても、作った一時ファイルを消し、どの訳文ファイルも書き換えずに止まる（「すべてか無しか」）。
    /// 2 段目の置き換え（File.Move の上書き。同じフォルダの中の名前の付け替え）は、ほかのプログラムが訳文ファイルを開いている間はできない
    /// （Windows の決まり）ので、短く待って数回やり直す（<see cref="ReplaceWithRetry"/>）。それでも置き換えられなければ、残りの一時ファイルを消し、
    /// どの訳文ファイルをすでに書き換えたかをメッセージに出す（git の差分で確かめて戻せるように）。
    /// </para>
    /// </remarks>
    /// <param name="files">書く訳文ファイル（パスと中身）。同じパスを 2 回含めない。</param>
    /// <exception cref="UnauthorizedAccessException">訳文ファイルに書き込めない場合（読み取り専用・権限。メッセージにパスと、書き換えたかどうか）。</exception>
    /// <exception cref="IOException">そのほかの書き込みの失敗（使用中・空き不足など。メッセージにパスと、書き換えたかどうか）。</exception>
    internal static void WriteTranslationFiles(IReadOnlyList<(string Path, TranslationFile File)> files)
    {
        // 同じ訳文ファイルを 2 回書く組み合わせは、呼び出し側（基セットの重複を除く ResolveSets など）で起きないはずだが、起きると一時ファイルが
        // ぶつかって原因の分からない失敗になるので、書く前に確かめる（Windows のファイル名は大文字小文字を区別しないので、区別せずに比べる）
        var duplicate = files.GroupBy(f => Path.GetFullPath(f.Path), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"同じ訳文ファイルを 1 回の実行で 2 回書こうとしました（内部の誤り。何も書き換えていません）: {duplicate.Key}");
        }

        // 1 段目: 書き込めることを確かめ、一時ファイルに書いて閉じる
        var temps = new List<string>(files.Count);
        string? current = null;
        bool prepared = false;
        try
        {
            foreach (var (path, file) in files)
            {
                current = path;
                if (File.Exists(path))
                {
                    RequireWritable(path);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temp = path + TempSuffix;
                temps.Add(temp); // 書きかけで失敗した一時ファイルも消せるよう、書く前に覚える
                WriteTempFile(temp, file.ToJson() + "\n");
            }
            prepared = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw WriteFailure(ex, $"訳文ファイルを書き込めませんでした（どの訳文ファイルも書き換えていません）: {current}（{ex.Message}）");
        }
        finally
        {
            if (!prepared)
            {
                DeleteTempFiles(temps);
            }
        }

        // 2 段目: 一時ファイルで訳文ファイルを置き換える
        var replaced = new List<string>(files.Count);
        try
        {
            for (int i = 0; i < files.Count; i++)
            {
                current = files[i].Path;
                ReplaceWithRetry(temps[i], files[i].Path);
                replaced.Add(files[i].Path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            const int listed = 20;
            string done = replaced.Count == 0
                ? "どの訳文ファイルも書き換えていません"
                : $"次の {replaced.Count} 本はすでに書き換えています（git の差分で確かめ、必要なら戻してから流し直してください）: "
                    + string.Join(", ", replaced.Take(listed)) + (replaced.Count > listed ? $"、ほか {replaced.Count - listed} 本" : "");
            throw WriteFailure(ex, $"訳文ファイルを置き換えられませんでした: {current}（{ex.Message}）。{done}");
        }
        finally
        {
            // 置き換えられなかった分の一時ファイルを消す（置き換えた分は、もう一時ファイルの名前では残っていない）
            DeleteTempFiles(temps.Skip(replaced.Count));
        }
    }

    /// <summary>
    /// 既存の訳文ファイルに書き込めることを確かめる（中身は変えない）: 読み取り専用の属性が無く、書き込み用に開ける（権限があり、
    /// ほかのプログラムが書き込みの共有を止めていない）こと（<see cref="WriteTranslationFiles"/> の 1 段目。敵対的検証 translation_tools-03）。
    /// </summary>
    /// <remarks>
    /// 2 段目の置き換え（File.Move の上書き）は読み取り専用の訳文ファイルで失敗するので、置き換えを始める前に見つけ、ほかの訳文ファイルを
    /// 書き換えないうちに止める。開くときは FileMode.Open（切り詰めない）で開いてすぐ閉じるので、中身も更新日時も変わらない。
    /// ほかのハンドルの読み書きは妨げないよう、共有は読み書き・削除とも許す。
    /// </remarks>
    /// <exception cref="UnauthorizedAccessException">読み取り専用、または書き込みの権限が無い場合。</exception>
    /// <exception cref="IOException">ほかのプログラムが書き込みの共有を許さずに開いている場合など。</exception>
    private static void RequireWritable(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
        {
            throw new UnauthorizedAccessException("読み取り専用の属性が付いています");
        }
        using (new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
        }
    }

    /// <summary>置き換え（<see cref="ReplaceWithRetry"/>）を試す回数（最初の 1 回を含む）。</summary>
    private const int ReplaceAttempts = 10;

    /// <summary>置き換えをやり直すまでに待つ時間（全部で 0.5 秒ほど）。</summary>
    private static readonly TimeSpan ReplaceRetryDelay = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// 一時ファイルで訳文ファイルを置き換える（File.Move の上書き）。ほかのプログラムが訳文ファイルを開いているために置き換えられないときは、
    /// 短く待って数回やり直す（<see cref="WriteTranslationFiles"/> の 2 段目。敵対的検証 translation_tools-03・05）。
    /// </summary>
    /// <remarks>
    /// Windows では、ほかのプログラムが開いているファイルは、名前の付け替えで上書きできない（削除の共有を許すハンドルでも、
    /// 「Access to the path is denied.」になる。読み書きを共有する読み取りだけなら、以前の File.WriteAllText は書けていた）。
    /// ウイルス対策・検索の索引などが一時的に開いているだけなら、少し待てば置き換えられるので、権限の誤り（UnauthorizedAccessException）と
    /// 共有・ロックの違反（ERROR_SHARING_VIOLATION・ERROR_LOCK_VIOLATION）のときだけ、50 ミリ秒おきに 10 回まで試す。
    /// 読み取り専用の訳文ファイルは 1 段目（<see cref="RequireWritable"/>）で止まるので、ここには来ない。
    /// やり直しても置き換えられなければ、最後の例外をそのまま上げる（呼び出し側が、書き換え済みのファイルを添えて知らせる）。
    /// </remarks>
    private static void ReplaceWithRetry(string temp, string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < ReplaceAttempts && IsTransientReplaceFailure(ex))
            {
                Thread.Sleep(ReplaceRetryDelay);
            }
        }
    }

    /// <summary>
    /// 置き換えの失敗が、ほかのプログラムが一時的に開いているためのものか（やり直す値打ちがあるか）: 権限の誤り（開いているファイルの上書きは
    /// これになる）か、Win32 のエラーコードが ERROR_SHARING_VIOLATION（32）・ERROR_LOCK_VIOLATION（33）の I/O の誤り。
    /// </summary>
    private static bool IsTransientReplaceFailure(Exception ex) =>
        ex is UnauthorizedAccessException || (ex is IOException io && (io.HResult & 0xFFFF) is 32 or 33);

    /// <summary>
    /// 一時ファイルに訳文ファイルの中身を書いて閉じる（UTF-8・BOM なし）。置き換えの前に中身をディスクまで書き出す
    /// （置き換えた後に電源が落ちても、中身の欠けた訳文ファイルにならないように。敵対的検証 translation_tools-05）。
    /// </summary>
    private static void WriteTempFile(string temp, string text)
    {
        using var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write(Utf8NoBom.GetBytes(text));
        stream.Flush(flushToDisk: true);
    }

    /// <summary>
    /// 一時ファイルを消す（後片付け。無いファイルは何もしない）。消せなかったものは、元の失敗を隠さないよう例外にせず、標準エラーに残す。
    /// </summary>
    private static void DeleteTempFiles(IEnumerable<string> temps)
    {
        foreach (string temp in temps)
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"警告: 一時ファイルを消せませんでした（訳文としては読まれません。手で消してください）: {temp}（{ex.Message}）");
            }
        }
    }

    /// <summary>書き込みの失敗を、元の例外の種類（権限の誤りか、そのほかの I/O の誤りか）を保ったまま、日本語の説明付きの例外にする（元の例外は InnerException）。</summary>
    private static Exception WriteFailure(Exception ex, string message) =>
        ex is UnauthorizedAccessException ? new UnauthorizedAccessException(message, ex) : new IOException(message, ex);

    /// <summary>
    /// --translation の訳文フォルダがあることを確かめる（translation-import・translation-verify 用。ほかのコマンドは
    /// <see cref="TranslationRepository.Load"/> が同じ文言で確かめる）。
    /// </summary>
    /// <remarks>
    /// translation-import は訳文フォルダを読まずに取り込む先の 1 本だけを扱い、translation-verify は用語集だけを読むので、
    /// --translation の打ち間違いに気づく所が無かった（敵対的検証 cli-07）。
    /// </remarks>
    /// <exception cref="DirectoryNotFoundException">フォルダが無い場合（Load と同じ「訳文フォルダが見つかりません: パス」）。</exception>
    private static void RequireTranslationFolder(string translationRoot)
    {
        if (!Directory.Exists(translationRoot))
        {
            throw new DirectoryNotFoundException($"訳文フォルダが見つかりません: {translationRoot}");
        }
    }

    /// <summary>
    /// translation-check で、訳文フォルダから訳文ファイルが 1 本でも読めたことを確かめる（0 本なら何も検査していないので止める）。
    /// </summary>
    /// <remarks>
    /// <see cref="TranslationRepository.Load"/> は基セットのフォルダ（直下のフォルダ）の *.json だけを読むので、空のフォルダや、
    /// 1 段深い基セットのフォルダ（translation\WalkingDead101）を渡すと訳文が 0 本になる。以前はそのまま進み、何も検査せずに
    /// 「問題なし・注意 0 件」終了コード 0（訳了率の欄も空）を出していた（敵対的検証 cli-07）。配布の前の dotnet test の関門は
    /// フォントに無い文字の一部しか調べないので、translation-check の「問題なし」を信じると確かめを素通りする。
    /// 0 本の訳文フォルダで translation-check を流す正しい使い方は無い（--set は無く、全訳文を調べるコマンド）。
    /// 直下に訳文ファイルらしい *.json（用語集・人物設定・話者名の対訳を除く）がある（基セットのフォルダを渡した形）なら、その旨を添える。
    /// </remarks>
    /// <exception cref="UsageException">訳文ファイルが 1 本も無い場合。</exception>
    private static void RequireTranslationFiles(string translationRoot, TranslationRepository repo)
    {
        if (!repo.Files.IsEmpty)
        {
            return;
        }
        throw new UsageException(
            $"訳文ファイルが 1 本もありません: {translationRoot}（"
            + (LooksLikeSetFolder(translationRoot)
                ? "直下に訳文ファイルがあり、基セットのフォルダのようです。--translation には、その親の訳文フォルダ（translation）を指定してください。"
                : "--translation には訳文フォルダ（translation）を指定してください。")
            + "基セットのフォルダは指定できません）");
    }

    /// <summary>
    /// --translation のフォルダの直下に、訳文ファイルらしい *.json（用語集・人物設定・話者名の対訳の 3 つ以外）があるか
    /// （1 段深い基セットのフォルダ translation\WalkingDead101 を渡した形か）。
    /// </summary>
    /// <remarks>
    /// 訳文フォルダの直下に置く JSON は glossary.json・characters.json・speakers.json だけで、訳文ファイル（&lt;名前&gt;.json）は
    /// 基セットのフォルダの中に置く（<see cref="TranslationRepository"/>）。書きかけの一時ファイル（&lt;名前&gt;.json.tmp）は "*.json" に当たらない。
    /// translation-check の <see cref="RequireTranslationFiles"/> の判定を、translation-import・translation-verify の <see cref="RequireNotSetFolder"/> と
    /// 共有するために関数にした（敵対的検証 translation-r05）。
    /// </remarks>
    private static bool LooksLikeSetFolder(string translationRoot) =>
        Directory.EnumerateFiles(translationRoot, "*.json")
            .Select(Path.GetFileName)
            .Any(name => name is not (Glossary.FileName or CharacterSheet.FileName or TranslationRepository.SpeakersFileName));

    /// <summary>
    /// --translation が 1 段深い基セットのフォルダ（直下に訳文ファイルらしい *.json がある）なら、使い方の誤りで止める
    /// （translation-import・translation-verify・translation-check 用。敵対的検証 translation-r05）。
    /// </summary>
    /// <remarks>
    /// 訳文フォルダを読む決まり（<see cref="TranslationRepository.Load"/>）は基セットのフォルダの直下の *.json だけを読むので、基セットのフォルダを
    /// 渡すと次のように黙って誤った結果になっていた（cli-07 の直しは「無いフォルダ」と「訳文ファイルが 1 本も読めない」だけを止めた残り）:
    /// translation-import は translation\WalkingDead101\WalkingDead101\&lt;名前&gt;.json を新しく作って「取り込みました」終了コード 0（その訳は
    /// translation-check・配布前の関門・GUI のどれにも読まれない）、translation-verify は用語集を読まずに用語集の注意を出さないまま終了コード 0、
    /// translation-check はその入れ子のフォルダを基セットとして読んで「問題なし」終了コード 0。
    /// 正しい訳文フォルダの直下には glossary.json・characters.json（と任意の speakers.json）しか無いので、今までの使い方は止まらない。
    /// フォルダがあることは呼び出し側で先に確かめる（<see cref="RequireTranslationFolder"/>・Load）。
    /// </remarks>
    /// <exception cref="UsageException">基セットのフォルダのようなとき。</exception>
    private static void RequireNotSetFolder(string translationRoot)
    {
        if (LooksLikeSetFolder(translationRoot))
        {
            throw new UsageException(
                $"--translation の直下に訳文ファイルがあり、基セットのフォルダのようです: {translationRoot}（"
                + "--translation には、その親の訳文フォルダ（translation）を指定してください。基セットのフォルダは指定できません）");
        }
    }

    /// <summary>用語集を読む（無ければ空）。</summary>
    private static Glossary LoadGlossary(string translationRoot)
    {
        string path = Path.Combine(translationRoot, Glossary.FileName);
        return File.Exists(path) ? Glossary.Load(path) : Glossary.Empty;
    }

    /// <summary>キャラクター設定を読む（無ければ空）。</summary>
    private static CharacterSheet LoadCharacters(string translationRoot)
    {
        string path = Path.Combine(translationRoot, CharacterSheet.FileName);
        return File.Exists(path) ? CharacterSheet.Load(path) : CharacterSheet.Empty;
    }

    /// <summary>訳文フォルダの全訳文と、対応する英語原文から翻訳メモリを作る。</summary>
    private static TranslationMemory BuildMemory(TranslationRepository repo, string sourceRoot) =>
        TranslationMemory.Build(repo.Files.Select(f => (f, LandbCodec.Parse(File.ReadAllBytes(Path.Combine(sourceRoot, f.Set, f.Landb))))));

    private static string DisplaySpeaker(string speaker) => speaker.Length > 0 ? speaker : "なし";

    /// <summary>translation-align の要確認の理由の表示名。</summary>
    private static string ReviewLabel(ChoiceReviewReason reason) => reason switch
    {
        ChoiceReviewReason.FarLine => "台詞が離れている",
        ChoiceReviewReason.ChoiceMarkup => "選択肢に角括弧・タグがある",
        ChoiceReviewReason.LabelLike => "選択肢に句読点が無い（調べる物の名前かもしれない）",
        ChoiceReviewReason.Ambiguous => "候補の台詞の訳が食い違っている",
        // 足し忘れると既定の腕の例外になり、landb ごとに書き込むので途中まで書いて止まる（コンパイルでは気づかない）
        ChoiceReviewReason.EllipsisDiffers => "英文の文末の ... の有無が違う",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "未知の要確認の理由です"),
    };
}
