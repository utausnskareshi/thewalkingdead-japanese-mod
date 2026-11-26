using System.Reflection;

namespace TwdJp.App;

/// <summary>
/// アプリケーションの定数と既定の場所。
/// </summary>
internal static class AppInfo
{
    /// <summary>ウィンドウやメッセージに出す名前。</summary>
    public const string Title = "The Walking Dead: The Telltale Definitive Series 日本語化ツール";

    /// <summary>
    /// 更新確認に使う GitHub リポジトリ（"所有者/名前"）。空なら更新確認ボタンを表示しない。
    /// 「更新を確認」を押したときだけ、このリポジトリの最新のリリースを GitHub に問い合わせる。
    /// </summary>
    public const string UpdateRepository = "utausnskareshi/thewalkingdead-japanese-mod";

    /// <summary>バージョン（csproj の Version）。</summary>
    public static string Version =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    /// <summary>配布データのフォルダ（exe と同じ場所の data）。</summary>
    public static string DataDir => Path.Combine(AppContext.BaseDirectory, "data");

    /// <summary>ログなどを置くフォルダ（%LOCALAPPDATA%\TWDDS_JP）。</summary>
    public static string LocalDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TWDDS_JP");

    /// <summary>ログファイル。</summary>
    public static string LogPath => Path.Combine(LocalDir, "log.txt");
}
