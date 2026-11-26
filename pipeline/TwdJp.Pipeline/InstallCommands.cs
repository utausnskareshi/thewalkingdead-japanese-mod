using System.Security.Principal;
using TwdJp.Core.Install;
using TwdJp.Core.Steam;

namespace TwdJp.Pipeline;

/// <summary>
/// 生成・配置・取り外しの開発用コマンド（GUI と同じ Core の処理を CLI から動かして確認するためのもの）。
/// </summary>
internal static class InstallCommands
{
    /// <summary>コンソールにすぐ書き出す進捗通知（Progress&lt;T&gt; はスレッドプール経由で順序が崩れるため使わない）。</summary>
    private sealed class ConsoleProgress : IProgress<string>
    {
        public void Report(string value) => Console.WriteLine(value);
    }

    /// <summary>build: 日本語化ファイルを生成する（ゲームフォルダには書き込まない）。</summary>
    /// <remarks>
    /// --out は、無ければ作り、前回の出力（日本語化ファイルだけ）なら空にして使う。それ以外のものがあるフォルダは消さずに止める（<see cref="PrepareBuildOutput"/>）。
    /// 生成が途中で失敗したら、--out に残った途中までの日本語化ファイルを消す（install --built で一部の組だけを配置しないように）。
    /// 作業フォルダは一時フォルダに GUI と同じ名前の形で作り、作る前に、強制終了などで残った古い作業フォルダを片付ける（<see cref="PrepareWorkFolder"/>）。
    /// ただし管理者として動いているときは、GUI と同じく片付けを省く（<see cref="TempCleaner.ShouldSweep"/>。敵対的検証 core_game_build-r01）。
    /// </remarks>
    public static int Build(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        var game = LocateGame(a.Optional("game"));
        var data = new DataPackage(a.Required("setmap"), a.Required("fonts-plan"), a.Required("fonts-dir"), a.Required("translation"));
        string output = a.Required("out");
        // 入力の不足（--setmap の綴り違いなど）は、出力先に手を付ける前に止める（以前は --out を消した後で失敗していた。cli-03）
        data.Validate();
        PrepareBuildOutput(output);

        // 一時フォルダの片付けは、入力と --out の確かめを通ってから（使い方の誤りで止まるときは一時フォルダに触れない。敵対的検証 build-03）。
        // 管理者として動いているか（片付けを省くかの判断に使う。敵対的検証 core_game_build-r01）は、今のプロセスで確かめて渡す。
        // 一時フォルダは Path.GetTempPath() をそのまま使わず、使えるかを確かめてから使う（ローカル環境の全テスト L1・tempenv-01。
        // 以前は TMP が空・空白だけだと、未初期化の 1 文字のパスで、現在のフォルダの下に作業フォルダを作っていた）
        string work = PrepareWorkFolder(TempFolderCheck.Check(), DateTime.UtcNow, IsAdministrator(), Console.Error);
        BuildReport report;
        try
        {
            report = ModBuilder.Build(game, data, work, output, new ConsoleProgress());
        }
        catch
        {
            // 途中までのセットの ttarch2・resdesc を残さない（cross_safety_rules-09）。後片付けは例外を投げないので、元の例外がそのまま伝わる
            RemovePartialOutputs(output, Console.Error);
            throw;
        }
        finally
        {
            // 作業フォルダを消せなくても（セキュリティソフトが開いている等）、生成の結果や元の例外を置き換えない（cross_safety_rules-09）
            DeleteWorkFolder(work, Console.Error);
        }

        foreach (string w in report.Warnings)
        {
            Console.WriteLine("注意: " + w);
        }
        Console.WriteLine($"セット {report.SetCount} 組 / 訳文 {report.AppliedTranslations:N0} 件 / フォント {report.FontCount} 本 / " +
                          $"出力 {report.Outputs.Length} ファイル {report.Outputs.Sum(o => o.Size):N0} バイト: {output}");
        return 0;
    }

    /// <summary>
    /// build の --out を用意する: 無ければ作り、前回の build の出力（直下に日本語化ファイルだけがあり、サブフォルダが無い）なら空にする。
    /// それ以外のものがあるフォルダは、何も消さずに止める。
    /// </summary>
    /// <remarks>
    /// 以前は中身も入力との重なりも確かめずに丸ごと消していたので、--out work（/built の打ち漏れ）で work\ 全体（Git の管理外で戻せない）、
    /// --out build で build\fonts（--fonts-dir に渡すフォント）、--out にゲームの Archives で公式のアーカイブが消えた（cli-03・cross_safety_rules-04）。
    /// 中身の形で判定するので、ドライブのルート・ゲームのフォルダ・.git を含むフォルダ・入力を含むフォルダも、パスの種類ごとに調べなくても止まる。
    /// 日本語化ファイルの判定は <see cref="ModInstaller.IsModFile"/>（_resdesc_50_Mod_Japanese_*・WDC_pc_Mod_Japanese_*・記録・一時ファイル）。
    /// </remarks>
    /// <exception cref="UsageException">--out がファイル、または日本語化ファイル以外のもの（ファイル・サブフォルダ）を含む場合（例を示す）。</exception>
    internal static void PrepareBuildOutput(string output)
    {
        if (File.Exists(output))
        {
            throw new UsageException($"--out にファイルが指定されています。出力フォルダを指定してください: {output}");
        }
        if (!Directory.Exists(output))
        {
            Directory.CreateDirectory(output);
            return;
        }
        var foreign = Directory.EnumerateDirectories(output).Select(d => Path.GetFileName(d) + Path.DirectorySeparatorChar)
            .Concat(Directory.EnumerateFiles(output).Select(Path.GetFileName).OfType<string>().Where(name => !ModInstaller.IsModFile(name)))
            .ToList();
        if (foreign.Count > 0)
        {
            throw new UsageException(
                "--out に build の出力（日本語化ファイル）以外のものがあります。空のフォルダか、前回の build の出力フォルダを指定してください: "
                + $"{output}（例: {string.Join("、", foreign.Take(5))}）");
        }
        foreach (string file in Directory.EnumerateFiles(output).ToList())
        {
            File.Delete(file);
        }
    }

    /// <summary>
    /// build の作業フォルダを、確かめた一時フォルダ（<see cref="TempFolderCheck.Check()"/> の結果）の中に用意する（ローカル環境の全テスト L1・tempenv-01）。
    /// 一時フォルダを使えないときは、片付けも作業フォルダの作成もせずに、日本語の IOException で止める（CLI は「エラー (build): …」・終了コード 1 にする）。
    /// 使えるときは <see cref="PrepareWorkFolder(string, DateTime, bool, TextWriter)"/> と同じ（片付けてから作業フォルダを作る）。
    /// </summary>
    /// <remarks>
    /// 以前は build が Path.GetTempPath() の結果をそのまま渡していたので、環境変数 TMP が空・空白だけだと、Windows と .NET の振る舞いで未初期化の 1 文字の
    /// パス（「現在のフォルダ\&lt;1 文字&gt;」）になり、ありもしない一時フォルダの片付けの警告を出した後、現在のフォルダの下の 1 文字の名前のフォルダに作業フォルダを作って
    /// 生成へ進んでいた（終わった後も 1 文字の名前の空のフォルダが残った。1 文字が NUL のときは NUL のパスの英語の知らせで止まった）。
    /// 知らせの文は GUI の起動の確かめと同じ形（<see cref="TempFolderStatus.UnusableMessage"/>）で、開発用なので末尾に理由（<see cref="TempFolderStatus.Problem"/>）も添える。
    /// </remarks>
    /// <param name="temp">一時フォルダの確かめの結果（build は <see cref="TempFolderCheck.Check()"/> を渡す）。</param>
    /// <param name="nowUtc">今の時刻（UTC。古さの判定に使う）。</param>
    /// <param name="isAdministrator">今のプロセスが管理者の権限で動いているか。true なら片付けを省く。</param>
    /// <param name="log">片付けの結果の書き出し先（build は標準エラー）。</param>
    /// <exception cref="IOException">
    /// 一時フォルダを使えない場合（「一時フォルダ（場所）を使えないため、作業フォルダを作れません。環境変数 TEMP と TMP が、書き込みのできるフォルダを指しているか
    /// 確かめてください。（理由）」）。
    /// </exception>
    internal static string PrepareWorkFolder(TempFolderStatus temp, DateTime nowUtc, bool isAdministrator, TextWriter log)
    {
        ArgumentNullException.ThrowIfNull(temp);
        if (!temp.IsUsable)
        {
            throw new IOException($"{temp.UnusableMessage("作業フォルダを作れません")}（{temp.Problem}）");
        }
        return PrepareWorkFolder(temp.Root, nowUtc, isAdministrator, log);
    }

    /// <summary>
    /// build の作業フォルダを用意する: 一時フォルダの中の、前回までに消し損ねた古い作業フォルダを片付けてから、新しい作業フォルダを作り、そのパスを返す。
    /// 片付けで消したものと消せなかったものは <paramref name="log"/> に 1 行ずつ書く（消せなくても build は止めない）。
    /// </summary>
    /// <remarks>
    /// 作業フォルダ（英語 landb の写しとステージ。1 回で最大約 420 MB）は build の終わりに finally で消すが、Ctrl+C・コンソールを閉じる・
    /// タスクマネージャーでの終了では finally が走らずに残る。以前は名前を twdjp_build_＋GUID にしていたので、後の build も、
    /// GUI の片付け（<see cref="TempCleaner"/>。TWDDS_JP_＋小文字 16 進 32 桁の名前だけを見分ける）も見つけられず、%TEMP% に残り続けた（敵対的検証 build-03）。
    /// そこで名前を GUI と同じ形（<see cref="TempCleaner.NewFolderName"/>）にし、作る前に GUI の日本語化の始めと同じ片付け（<see cref="TempCleaner.Sweep"/>）を流す。
    /// 片付けは最終更新から 1 日以上たったものだけを消すので、同時に動いている build・GUI の作業フォルダは消さない
    /// （強制終了の直後の build では、残ったばかりの作業フォルダは消えず、1 日たってからの build か GUI の日本語化で消える）。
    /// 名前の形が違うフォルダ（以前の twdjp_build_＋GUID を含む）には触れない。
    /// 呼び出し側（<see cref="Build"/>）は、入力の確かめと --out の用意の後に呼ぶ（使い方の誤りで止まるときは一時フォルダに触れない）。
    /// 管理者として動いているときは、片付けを流さずに、省いたことだけを <paramref name="log"/> に 1 行書く（新しい作業フォルダは今までどおり作る。
    /// 敵対的検証 core_game_build-r01）。片付けの中身ごとの削除は、消している最中に同じ利用者の別のプログラムが下のフォルダを
    /// ジャンクションに入れ替えるとその先までたどって消すので、%TEMP%（管理者のコンソールでも利用者が書けるフォルダのまま）を管理者の権限で
    /// 片付けると、利用者には消せないファイルを消させられる。GUI は gui-01 の直しで管理者のときに片付けを省いているが、build-03 の直しで
    /// 片付けを流すようになった CLI の build にはこの判断が無く、開発者が管理者のコンソール（Program Files のゲームへの install などに使うもの）で
    /// build を流すと同じ攻撃が通った（写しの攻撃で 40 回中 19〜29 回、作業フォルダの外のダミーのファイルが消えた）。判断は GUI と同じ
    /// <see cref="TempCleaner.ShouldSweep"/> に任せる。省いた古い作業フォルダは、ふつうの権限の build か GUI の日本語化の片付けで消える。
    /// </remarks>
    /// <param name="tempRoot">一時フォルダ（build は <see cref="TempFolderCheck.Check()"/> で使えると確かめたもの。上の多重定義を通して渡す）。</param>
    /// <param name="nowUtc">今の時刻（UTC。古さの判定に使う）。</param>
    /// <param name="isAdministrator">今のプロセスが管理者の権限で動いているか（build は <see cref="IsAdministrator"/> を渡す）。true なら片付けを省く。</param>
    /// <param name="log">片付けの結果の書き出し先（build は標準エラー。標準出力の進捗と混ぜない）。</param>
    internal static string PrepareWorkFolder(string tempRoot, DateTime nowUtc, bool isAdministrator, TextWriter log)
    {
        if (TempCleaner.ShouldSweep(isAdministrator))
        {
            var sweep = TempCleaner.Sweep(tempRoot, nowUtc);
            foreach (string name in sweep.Deleted)
            {
                log.WriteLine($"前回までの作業フォルダを削除しました: {Path.Combine(tempRoot, name)}");
            }
            foreach (string failure in sweep.Failures)
            {
                // 使用中・権限などで消せなかったもの（と一時フォルダの一覧を取れなかったこと）は、次の build・GUI の日本語化のときにもう一度試される
                log.WriteLine($"警告: 前回までの作業フォルダを削除できませんでした（後で手動で削除できます）: {failure}");
            }
        }
        else
        {
            // 管理者のときは片付けない（GUI の日本語化と同じ判断。敵対的検証 gui-01・core_game_build-r01）。黙って省くと、古い作業フォルダが
            // 残る理由が分からないので、省いたことを片付けの結果と同じ書き出し先に 1 行書く
            log.WriteLine("管理者として動いているため、前回までの作業フォルダの片付けを省きました");
        }

        string work = Path.Combine(tempRoot, TempCleaner.NewFolderName());
        Directory.CreateDirectory(work);
        return work;
    }

    /// <summary>
    /// 今のプロセスが管理者の権限で動いているか（GUI の Elevation.IsAdministrator と同じ判定）。Windows 以外では false。
    /// build が古い作業フォルダの片付けを省くかの判断（<see cref="PrepareWorkFolder"/>）に使う（敵対的検証 core_game_build-r01）。
    /// </summary>
    /// <remarks>
    /// TwdJp.Pipeline は OS を限らない net8.0 で、警告をエラーにしている。WindowsIdentity・WindowsPrincipal は Windows だけの API なので、
    /// OperatingSystem.IsWindows() で囲まないと、プラットフォームの互換性の警告（CA1416）がビルドを止める。Windows 以外には UAC の昇格が無く
    /// （このツールはゲームと同じく Windows で使う）、片付けの判断は今までどおり流す側（false）にする。
    /// GUI の Elevation（src\TwdJp.App。net8.0-windows）は CLI から参照できないので、同じ判定をここにも書く。
    /// </remarks>
    private static bool IsAdministrator()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>
    /// 生成が途中で失敗したとき、--out に残った途中までの日本語化ファイルを消す（ベストエフォート）。
    /// 消せなかったものは <paramref name="warnings"/> に書き、例外にはしない（呼び出し側が元の例外を伝えるため）。
    /// </summary>
    internal static void RemovePartialOutputs(string output, TextWriter warnings)
    {
        List<string> files;
        try
        {
            files = Directory.Exists(output)
                ? Directory.EnumerateFiles(output).Where(path => ModInstaller.IsModFile(Path.GetFileName(path))).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.WriteLine($"警告: 途中まで作った出力を確かめられませんでした（install --built に使わず、手動で削除してください）: {output}（{ex.Message}）");
            return;
        }
        foreach (string path in files)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.WriteLine($"警告: 途中まで作った出力を削除できませんでした（install --built に使わず、手動で削除してください）: {path}（{ex.Message}）");
            }
        }
    }

    /// <summary>
    /// 作業フォルダを消す。消せなくても例外にせず、<paramref name="warnings"/> に書く（後で手動で消せる。GUI の一時フォルダの扱いと同じ）。
    /// </summary>
    /// <remarks>
    /// 以前は finally の Directory.Delete がそのまま例外を投げたので、生成が成功していても終了コード 1 になり、
    /// 生成が失敗していたときは元の例外（本当の原因）がこの例外に置き換わって分からなくなっていた（cross_safety_rules-09）。
    /// </remarks>
    internal static void DeleteWorkFolder(string work, TextWriter warnings)
    {
        try
        {
            Directory.Delete(work, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.WriteLine($"警告: 作業フォルダを削除できませんでした（後で手動で削除できます）: {work}（{ex.Message}）");
        }
    }

    /// <summary>install: 生成済みのファイルを Archives に配置する。</summary>
    public static int Install(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        var game = LocateGame(a.Optional("game"));
        var manifest = ModInstaller.Install(game.ArchivesDir, a.Required("built"), "dev", game.BuildId, new ConsoleProgress());
        Console.WriteLine($"{manifest.Files.Length} ファイルを配置しました。");
        return 0;
    }

    /// <summary>uninstall: 日本語化ファイルを取り外す。</summary>
    /// <remarks>
    /// 適用記録が無い・読めないのに日本語化のファイルが残っている（<see cref="ModState.Leftover"/>）ときは、GUI の「残ったファイルを削除する」と同じく
    /// <see cref="ModInstaller.RemoveLeftovers"/> で片付ける（名前で日本語化ツールのものと分かるファイルだけを消す。decisions.md の D1。cli-x-status）。
    /// 以前は「適用記録がないため元に戻せません」で止まり、CLI には残りを消す手段が無かった。
    /// </remarks>
    public static int Uninstall(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        var game = LocateGame(a.Optional("game"));
        var status = ModInstaller.GetStatus(game.ArchivesDir);
        if (status.State == ModState.Leftover)
        {
            // 記録が読めない理由（W1 の行）があれば先に出す
            foreach (string problem in status.Problems)
            {
                Console.WriteLine(problem);
            }
            var removed = ModInstaller.RemoveLeftovers(game.ArchivesDir);
            foreach (string name in removed)
            {
                Console.WriteLine("削除: " + name);
            }
            Console.WriteLine($"記録のない日本語化のファイル {removed.Length} 本を削除しました。");
            return 0;
        }

        var report = ModInstaller.Restore(game.ArchivesDir, new ConsoleProgress());
        Console.WriteLine($"削除 {report.Removed.Length} ファイル / 残置 {report.Kept.Length} ファイル");
        foreach (string d in report.Differences)
        {
            Console.WriteLine("差分: " + d);
        }
        Console.WriteLine(report.Differences.IsEmpty ? "適用前の Archives と一致しました。" : "適用前の Archives と差分があります。");
        return report.Kept.IsEmpty ? 0 : 1;
    }

    /// <summary>status: 日本語化の状態を表示する。</summary>
    public static int Status(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        var game = LocateGame(a.Optional("game"));
        var status = ModInstaller.GetStatus(game.ArchivesDir);
        foreach (string line in StatusLines(game, status))
        {
            Console.WriteLine(line);
        }
        return 0;
    }

    /// <summary>
    /// status の表示の行（ゲーム・状態・問題や残りのファイル・更新の案内）。表示を確かめられるように分けている。
    /// </summary>
    /// <remarks>
    /// 日本語化した後にゲームが更新されたときは、Core の案内（<see cref="ModManifest.UpdateNotices"/>。decisions.md の D2・W4）を「注意: 」の行で出す
    /// （cli-x-status）。CLI は版を持たず、install は記録の版に "dev" を書くので、版は比べずにゲームのビルドだけを比べる（今の版に null を渡す）。
    /// </remarks>
    internal static IEnumerable<string> StatusLines(GameInstallation game, ModStatus status)
    {
        yield return $"ゲーム: {game.GameDir}（ビルド {game.BuildId}）";
        yield return $"状態: {status.State}";
        foreach (string p in status.Problems.Concat(status.LeftoverFiles))
        {
            yield return "  " + p;
        }
        foreach (string notice in status.Manifest?.UpdateNotices(currentToolVersion: null, game.BuildId) ?? [])
        {
            yield return "注意: " + notice;
        }
    }

    /// <summary>--game の指定がなければ Steam から自動検出する（GUI と同じ手順）。</summary>
    /// <remarks>
    /// --game の末尾の区切り（シェルの補完で付く / や \）は無視して比べる（以前は文字列の比較で一致せず、正しいフォルダでも拒んでいた。
    /// cli-15・cross_safety_rules-08）。見つからないときは、検出の理由（インストールの未完了・Archives が無い・管理ファイルが読めない 等）か、
    /// 見つかったゲームのフォルダを添える（以前は「確認できません」の一文に置き換えて捨てていた）。
    /// </remarks>
    internal static GameInstallation LocateGame(string? gameDir)
    {
        if (gameDir is not null)
        {
            string steam = Path.GetFullPath(Path.Combine(gameDir, "..", "..", ".."));
            string wanted = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDir));
            return GameLocator.Locate(steam) switch
            {
                LocateResult.Found f when string.Equals(
                    Path.TrimEndingDirectorySeparator(f.Installation.GameDir), wanted, StringComparison.OrdinalIgnoreCase) => f.Installation,
                LocateResult.Found f => throw new UsageException(
                    $"指定のフォルダでゲームを確認できません: {gameDir}（この Steam のライブラリで見つかったゲームのフォルダ: {f.Installation.GameDir}）"),
                LocateResult.NotFound n => throw new UsageException($"指定のフォルダでゲームを確認できません: {gameDir}（{n.Reason}）"),
                var other => throw new InvalidOperationException($"想定外の検出結果です: {other}"),
            };
        }
        string steamPath = (OperatingSystem.IsWindows() ? GameLocator.FindSteamPath() : null)
            ?? throw new UsageException("Steam が見つかりません。--game でゲームフォルダを指定してください。");
        return GameLocator.Locate(steamPath) switch
        {
            LocateResult.Found f => f.Installation,
            LocateResult.NotFound n => throw new UsageException(n.Reason),
            _ => throw new InvalidOperationException(),
        };
    }
}
