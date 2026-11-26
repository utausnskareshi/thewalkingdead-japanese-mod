using System.Security;
using TwdJp.Core.Install;
using TwdJp.Core.Steam;

namespace TwdJp.App;

/// <summary>
/// エントリーポイント。一時フォルダ（ローカル環境の全テスト L1）と二重起動を確かめてからゲームを検出し、見つからなければメッセージを出して終了する。
/// </summary>
internal static class Program
{
    /// <summary>
    /// 二重起動を防ぐ名前付き Mutex の名前（gui-04・D3）。Local\ は同じログオンセッションの中だけで有効な名前
    /// （同じ PC に別のユーザーがログオンしていれば、それぞれのセッションで 1 つずつ動ける）。
    /// </summary>
    private const string InstanceMutexName = @"Local\TWDDS_JP";

    /// <summary>管理者として起動し直した新しい窓が、古い窓が二重起動の Mutex を手放すのを待つ最長の時間。</summary>
    private static readonly TimeSpan RestartWait = TimeSpan.FromSeconds(5);

    [STAThread]
    private static int Main(string[] args)
    {
        var log = new AppLog(AppInfo.LogPath);
        log.Write($"起動 v{AppInfo.Version}（管理者権限: {(Elevation.IsAdministrator() ? "あり" : "なし")}）");

        // 一時フォルダ（作業フォルダの置き場所）を、画面の初期化（ApplicationConfiguration.Initialize）より前に確かめる（ローカル環境の全テスト L1・F1・
        // tempenv-01）。画面の初期化の EnableVisualStyles は一時フォルダに一時のマニフェストを書くので、環境変数 TEMP・TMP が無いフォルダ・ファイル・
        // 書けないフォルダを指す、または空の PC では、そこで未処理の例外になり、例外の受け口（下で登録する）より前なので、ログもダイアログも出さずに
        // 終わっていた（以前はこの Main の最初の文が画面の初期化で、ログの作成もその後だった）。
        // 使えなければ、ログ（%LOCALAPPDATA% にあり、一時フォルダに依らない）に理由を書き、持ち主の決めた文言の知らせを出して終える（終了コード 1）。
        // 知らせは画面の初期化の前に出すので、視覚スタイルの無い古い見た目になる（視覚スタイルを有効にすること自体が一時フォルダを使うため）。
        // 確かめた場所（Root）は、MainForm の作業フォルダの置き場所と古い作業フォルダの片付けにも使う（GUI は Path.GetTempPath() を直接使わない）
        TempFolderStatus temp = TempFolderCheck.Check();
        if (!temp.IsUsable)
        {
            string tempMessage = GuiRules.StartupTempMessage(temp);
            log.Write($"一時フォルダを使えないため終了します: {temp.Problem}（{temp.Location}）");
            MessageBox.Show(tempMessage, AppInfo.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }

        ApplicationConfiguration.Initialize();

        // 想定外の例外は握りつぶさず、ログに残して内容を表示する。画面のスレッドの例外（ボタンの処理など。CatchException により
        // ThreadException に届く）は、表示した後も画面を動かし続ける（利用者は操作をやり直せる）。それ以外のスレッドの例外と、
        // 画面を開く前（この Main の中）の例外は、UnhandledException で表示した後に .NET がプロセスを終了する
        // （gui-05: 以前のこのコメントは「表示してから終了する」で、画面のスレッドの例外の実際の動きと食い違っていた）
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ReportFatal(log, e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            ReportFatal(log, e.ExceptionObject as Exception ?? new InvalidOperationException(e.ExceptionObject?.ToString()));

        // 二重起動を防ぐ（gui-04・D3）。以前は 2 つ起動でき、両方で操作すると生成が二重に走って片方が分かりにくいエラーで失敗し、
        // まれに片方の「残ったファイルを削除する」が他方の配置中のファイルを消した。2 つ目は知らせて終わる（W5）。
        // 管理者として起動し直した窓（Elevation.RestartedArgument 付き）は、古い窓が Mutex を手放すのを少し待つ
        using var instance = SingleInstance.TryAcquire(InstanceMutexName,
            args.Contains(Elevation.RestartedArgument, StringComparer.Ordinal) ? RestartWait : TimeSpan.Zero);
        if (instance is null)
        {
            log.Write("すでに起動しているため終了します");
            MessageBox.Show("日本語化ツールはすでに起動しています。", AppInfo.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 1;
        }

        // ゲームの検出（Steam のレジストリ → ライブラリ一覧 → appmanifest）
        LocateResult result;
        try
        {
            string? steamPath = GameLocator.FindSteamPath();
            result = steamPath is null
                ? new LocateResult.NotFound("Steam のインストール先が見つかりませんでした。", [])
                : GameLocator.Locate(steamPath);
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException or ArgumentException or SecurityException)
        {
            // Steam の設定を読めない（gui-06）。壊れた・読めない管理ファイル（libraryfolders.vdf・appmanifest）は、Locate が
            // ファイルと理由の入った NotFound（W8）にして返す（core_game-01）。ここで受けるのは主に Locate の外の失敗
            // （レジストリの読み取りの SecurityException・IOException、レジストリの値をパスとして解釈できない ArgumentException など）。
            // 以前はこの検出が Application.Run の前で try の外にあったため、「想定外のエラー」の後にプロセスが異常終了していた。
            // 見つからなかったときと同じ知らせに理由を出して終える（詳細はログに残す）
            log.Write("ゲームの検出", ex);
            result = new LocateResult.NotFound($"Steam の設定を読めませんでした: {ex.Message}", []);
        }

        if (result is LocateResult.NotFound notFound)
        {
            log.Write($"ゲーム未検出: {notFound.Reason}（調べた場所: {string.Join(", ", notFound.SearchedLibraries)}）");
            MessageBox.Show(
                "The Walking Dead: The Telltale Definitive Series（Steam 版）が見つかりませんでした。\n\n"
                + notFound.Reason + "\n\nゲームをインストールしてから、もう一度起動してください。",
                AppInfo.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }

        var game = ((LocateResult.Found)result).Installation;
        log.Write($"ゲーム検出: {game.GameDir}（ビルド {game.BuildId}）");
        Application.Run(new MainForm(game, log, instance, temp.Root));
        return 0;
    }

    private static void ReportFatal(AppLog log, Exception ex)
    {
        log.Write("想定外のエラー", ex);
        MessageBox.Show(
            $"想定外のエラーが発生しました。\n\n{ex.Message}\n\n詳細はログに記録しました:\n{AppInfo.LogPath}",
            AppInfo.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
