using System.Collections.Immutable;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace TwdJp.Core.Steam;

/// <summary>
/// 見つかったゲームのインストール情報。
/// </summary>
/// <param name="GameDir">ゲームのフォルダ（steamapps\common\&lt;installdir&gt;）。</param>
/// <param name="ManifestPath">appmanifest_1449690.acf のパス。</param>
/// <param name="BuildId">Steam の buildid。</param>
/// <param name="StateFlags">Steam の StateFlags（4 = インストール完了）。</param>
public sealed record GameInstallation(string GameDir, string ManifestPath, string BuildId, int StateFlags)
{
    /// <summary>Archives フォルダ（リソース定義とアーカイブの置き場所）。</summary>
    public string ArchivesDir => Path.Combine(GameDir, "Archives");

    /// <summary>実行ファイル。</summary>
    public string ExePath => Path.Combine(GameDir, "WDC.exe");

    /// <summary>インストールが完了している（StateFlags のビット 2 が立っている）か。</summary>
    public bool IsFullyInstalled => (StateFlags & 4) != 0;
}

/// <summary>ゲームの検出結果。</summary>
public abstract record LocateResult
{
    private LocateResult() { }

    /// <summary>見つかった。</summary>
    public sealed record Found(GameInstallation Installation) : LocateResult;

    /// <summary>見つからなかった（理由と、調べた場所）。</summary>
    public sealed record NotFound(string Reason, ImmutableArray<string> SearchedLibraries) : LocateResult;
}

/// <summary>
/// Steam のライブラリから The Walking Dead: The Telltale Definitive Series を探す。
/// </summary>
/// <remarks>
/// 手順: レジストリ HKCU\Software\Valve\Steam\SteamPath → steamapps\libraryfolders.vdf の各 "path"
/// → &lt;ライブラリ&gt;\steamapps\appmanifest_1449690.acf → installdir と buildid → Archives と WDC.exe の存在確認。
/// </remarks>
public static class GameLocator
{
    /// <summary>Steam の AppID。</summary>
    public const string AppId = "1449690";

    /// <summary>
    /// レジストリから Steam のインストール先を取得する。見つからなければ null。
    /// </summary>
    /// <remarks>
    /// ここではレジストリの値を読むだけにして、読んだ値から使う場所を決めるのは <see cref="SelectSteamPath"/> に任せる
    /// （ローカル環境の全テスト N2・detect-02。レジストリを使わずに決め方をテストできるように分けた）。
    /// マシン全体の設定（HKLM）は、現在のユーザーの設定（HKCU）の値が使えないときにだけ読む（以前と同じ。ふつうの PC では HKLM を読まない）。
    /// </remarks>
    [SupportedOSPlatform("windows")]
    public static string? FindSteamPath() => SelectSteamPath(
        // 現在のユーザーの設定（パスは "c:/program files (x86)/steam" のようにスラッシュ区切り）
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null),
        // 予備: マシン全体の設定
        () => Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null));

    /// <summary>
    /// レジストリから読んだ値から、使う Steam のフォルダを決める（<see cref="FindSteamPath"/> の決める部分。レジストリには触れない）。
    /// </summary>
    /// <remarks>
    /// 現在のユーザーの SteamPath が空でも空白だけでもない文字列ならそれを使い、そうでなければ（値が無い・文字列でない（REG_DWORD・REG_MULTI_SZ など）・
    /// 空・空白だけ）マシン全体の InstallPath を読んで、同じ決まりで使う。どちらも使えなければ null。使う値は / を \ にして完全なパスにする。
    /// 以前は SteamPath が空・空白でも文字列で「ある」だけで採用したので、HKLM の InstallPath を試さずに null を返し、HKLM が正しい Steam を指していても
    /// GUI は「Steam のインストール先が見つかりませんでした。」、開発用 CLI は「Steam が見つかりません。」で止まっていた（ローカル環境の全テスト N2・detect-02 の (1)）。
    /// 空・空白は値が無いのと同じに扱う。SteamPath が存在しない場所を指すときは今までどおりそれを使う（HKLM に回さない。持ち主の決定 L9 で直さないと決めた。
    /// Steam は起動のたびに SteamPath を書き直すので、古い値が残るのはまれ）。
    /// 値に NUL などパスに使えない文字があるときは、以前と同じく Path.GetFullPath の ArgumentException がそのまま伝わる（GUI は「Steam の設定を読めませんでした」にする）。
    /// </remarks>
    /// <param name="currentUserValue">HKCU\Software\Valve\Steam の SteamPath の値（無ければ null）。</param>
    /// <param name="readMachineValue">
    /// HKLM\SOFTWARE\WOW6432Node\Valve\Steam の InstallPath の値を読む関数。SteamPath が使えないときだけ呼ぶ（ふつうの PC で HKLM を読まない今までの動きを保つ）。
    /// </param>
    /// <returns>使う Steam のフォルダ（完全なパス）。どちらの値も使えなければ null。</returns>
    public static string? SelectSteamPath(object? currentUserValue, Func<object?> readMachineValue)
    {
        ArgumentNullException.ThrowIfNull(readMachineValue);
        string? path = UsableRegistryPath(currentUserValue) ?? UsableRegistryPath(readMachineValue());
        return path is null ? null : Path.GetFullPath(path.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>レジストリの値が、Steam のフォルダとして使える文字列（空でも空白だけでもない）ならその文字列、そうでなければ null。</summary>
    private static string? UsableRegistryPath(object? value) =>
        value is string text && !string.IsNullOrWhiteSpace(text) ? text : null;

    /// <summary>
    /// Steam のフォルダを起点にゲームを探す（ファイル読み取りのみ。書き込みはしない）。
    /// </summary>
    /// <remarks>
    /// Steam の管理ファイルが壊れている（電源断の後に途中で切れた・NUL で埋まった など）か、Steam が書き込み中で開けない場合も、
    /// 例外にはせず次のように扱う。例外のまま外へ出すと、GUI は起動時に「想定外のエラー」の後に異常終了し、
    /// どのファイルが原因かも分からないため（core_game-01）:
    /// <list type="bullet">
    /// <item>libraryfolders.vdf を読めない: Steam 本体のライブラリだけで探し続ける（そこにあれば見つかる）。
    /// 最後まで見つからなければ「Steam のライブラリ一覧（パス）を読めませんでした: 理由」を NotFound の理由にする。</item>
    /// <item>appmanifest を読めない: 「ゲームの情報ファイル（パス）を読めませんでした: 理由」の NotFound を返す。</item>
    /// </list>
    /// </remarks>
    public static LocateResult Locate(string steamPath)
    {
        var (libraries, libraryListProblem) = ReadLibraries(steamPath);
        foreach (string library in libraries)
        {
            string manifest = Path.Combine(library, "steamapps", $"appmanifest_{AppId}.acf");
            if (!File.Exists(manifest))
            {
                continue;
            }

            // 構文の誤り（FormatException）・読み取りの失敗（使用中などの IOException・権限の UnauthorizedAccessException）は、
            // どのファイルかが分かる NotFound にする（Vdf の FormatException のメッセージにはファイル名が入らないため、パスを添える）
            VdfObject? appState;
            try
            {
                appState = Vdf.Parse(File.ReadAllText(manifest)).GetObject("AppState");
            }
            catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
            {
                return new LocateResult.NotFound($"ゲームの情報ファイル（{manifest}）を読めませんでした: {DescribeError(ex)}", libraries);
            }
            string? installDir = appState?.GetString("installdir");
            if (appState is null || string.IsNullOrWhiteSpace(installDir))
            {
                return new LocateResult.NotFound($"appmanifest の形式が不正です: {manifest}", libraries);
            }

            var installation = new GameInstallation(
                Path.Combine(library, "steamapps", "common", installDir),
                manifest,
                appState.GetString("buildid") ?? "",
                int.TryParse(appState.GetString("StateFlags"), out int flags) ? flags : 0);

            if (!installation.IsFullyInstalled)
            {
                return new LocateResult.NotFound(
                    $"インストールが完了していません（StateFlags={installation.StateFlags}）。Steam でダウンロードを完了してください。", libraries);
            }
            if (!Directory.Exists(installation.ArchivesDir) || !File.Exists(installation.ExePath))
            {
                // ゲームのフォルダは appmanifest の installdir から作るので、壊れた appmanifest では NUL などの制御文字が入りうる。
                // ほかの理由と同じく Printable に通す（MessageBox は NUL で文字列が切れ、ログの 1 行も崩れるため。敵対的検証 game_detect-05）。
                // ふつうのパスは 300 文字未満で制御文字も無いので、文言は変わらない
                return new LocateResult.NotFound(
                    $"ゲームのフォルダに Archives または WDC.exe がありません: {Printable(installation.GameDir)}", libraries);
            }
            return new LocateResult.Found(installation);
        }

        // ライブラリ一覧を読めなかったときは、Steam 本体以外のライブラリを調べられていない。
        // 「インストールされていません」と言い切ると誤りになりうるので、読めなかったこと（ファイルと理由）を理由にする
        return new LocateResult.NotFound(libraryListProblem ?? "Steam のライブラリにゲームがインストールされていません。", libraries);
    }

    /// <summary>
    /// appmanifest（<see cref="GameInstallation.ManifestPath"/>）から、ゲームのビルド（buildid）だけを読み直す（ローカル環境の全テスト L2・space-04）。
    /// </summary>
    /// <remarks>
    /// GUI は起動のときに 1 回だけゲームを検出する（<see cref="Locate"/>）ので、窓を開いたままの間に Steam がゲームを更新すると、日本語化で
    /// 起動のときのビルドのまま動作確認済みのビルドと比べ（「動作確認済みのビルドと異なります」の確認が出ない）、適用記録にも古いビルドを書いて、
    /// 次の起動で事実と違う更新の案内が出ていた。そこで GUI は日本語化の前にビルドだけを読み直す。<see cref="Locate"/> を流し直さないのは、
    /// 直さないと決めた core_game-05（検出の時点の StateFlags だけを見る）の扱いを変えないため（ここでは更新中かどうか・フォルダの場所は見ない）。
    /// 読み方は <see cref="Locate"/> と同じ（Vdf の AppState の buildid）。読み取り専用で、ファイルには書かない。
    /// </remarks>
    /// <param name="manifestPath">appmanifest_1449690.acf のパス。</param>
    /// <returns>buildid。AppState か buildid が無い・空・空白だけなら null（呼び出し側は今のビルドのまま続ける）。</returns>
    /// <exception cref="ArgumentException"><paramref name="manifestPath"/> が null か空の場合。</exception>
    /// <exception cref="FormatException">appmanifest の構文が壊れている場合（Steam の書き込みの途中・電源断の後など）。</exception>
    /// <exception cref="IOException">appmanifest を読めない場合（無い・ほかのプロセスが使用中など）。</exception>
    /// <exception cref="UnauthorizedAccessException">appmanifest を読む権限が無い場合。</exception>
    public static string? ReadBuildId(string manifestPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(manifestPath);
        string? buildId = Vdf.Parse(File.ReadAllText(manifestPath)).GetObject("AppState")?.GetString("buildid");
        return string.IsNullOrWhiteSpace(buildId) ? null : buildId;
    }

    /// <summary>
    /// libraryfolders.vdf からライブラリのパスを読む。Steam 本体のフォルダも必ず含める。
    /// </summary>
    /// <remarks>
    /// libraryfolders.vdf を読めない（構文の誤り・使用中・権限）ときは Steam 本体のフォルダだけを返し、
    /// "path" が空や不正な文字を含むライブラリはその 1 件だけを飛ばす（例外にはしない。理由は <see cref="Locate"/> の NotFound に出る）。
    /// </remarks>
    public static ImmutableArray<string> ReadLibraryPaths(string steamPath) => ReadLibraries(steamPath).Paths;

    /// <summary>
    /// ライブラリの一覧と、libraryfolders.vdf を（一部でも）読めなかったときの理由（読めたときは null）。
    /// </summary>
    private static (ImmutableArray<string> Paths, string? Problem) ReadLibraries(string steamPath)
    {
        var paths = new List<string> { steamPath };
        string? problem = null;
        string vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdfPath))
        {
            // 壊れた・開けない libraryfolders.vdf でも、Steam 本体のライブラリにあるゲームは見つけられるので、検出全体は止めない
            try
            {
                var folders = Vdf.Parse(File.ReadAllText(vdfPath)).GetObject("libraryfolders");
                paths.AddRange(folders?.Children
                    .Select(c => (c.Value as VdfObject)?.GetString("path"))
                    .OfType<string>() ?? []);
            }
            catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
            {
                problem = LibraryListProblem(vdfPath, DescribeError(ex));
            }
        }

        var fullPaths = new List<string>();
        foreach (string path in paths)
        {
            // "path" が空・不正な文字（NUL など）を含むと Path.GetFullPath が ArgumentException を投げる。
            // そのライブラリだけを飛ばしてほかは調べ、飛ばしたことは理由に残す（最初の問題だけ。ゲームが見つかれば出ない）
            try
            {
                fullPaths.Add(Path.GetFullPath(path));
            }
            catch (ArgumentException ex)
            {
                problem ??= LibraryListProblem(vdfPath, $"ライブラリのパス \"{Printable(path)}\" が不正です（{DescribeError(ex)}）");
            }
        }
        return (fullPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToImmutableArray(), problem);
    }

    /// <summary>libraryfolders.vdf を読めなかったときの理由の文言（GUI の「ゲームが見つかりませんでした」に出る）。</summary>
    private static string LibraryListProblem(string vdfPath, string reason) =>
        $"Steam のライブラリ一覧（{vdfPath}）を読めませんでした: {reason}";

    /// <summary>例外のメッセージを、見つからない理由として画面とログに出せる形にする。</summary>
    private static string DescribeError(Exception ex) => Printable(ex.Message);

    /// <summary>理由に入れる文字列の最大の長さ（これを超えた分は「…」にする）。</summary>
    private const int MaxReasonTextLength = 300;

    /// <summary>
    /// 制御文字の並びを 1 文字の U+FFFD（�）に置き換え、長すぎる文字列は切り詰める。
    /// </summary>
    /// <remarks>
    /// NUL で埋まった vdf では、Vdf の FormatException のメッセージにキーとして NUL の並びがそのまま入る（「キー "\0\0…" の値がありません」）。
    /// Win32 の MessageBox は NUL で文字列が切れ、ログの 1 行も崩れるため、制御文字は見える 1 文字にまとめる。
    /// でたらめな中身のファイルではキーがファイル全体の長さになりうるので、長さにも上限を設ける。
    /// </remarks>
    private static string Printable(string text)
    {
        var sb = new System.Text.StringBuilder(Math.Min(text.Length, MaxReasonTextLength + 1));
        foreach (char c in text)
        {
            if (sb.Length >= MaxReasonTextLength)
            {
                sb.Append('…');
                break;
            }
            if (!char.IsControl(c))
            {
                sb.Append(c);
            }
            else if (sb.Length == 0 || sb[^1] != '\uFFFD')
            {
                sb.Append('\uFFFD');
            }
        }
        return sb.ToString();
    }
}
