using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace TwdJp.App;

/// <summary>
/// 管理者権限の確認と、管理者としての再起動。
/// </summary>
internal static class Elevation
{
    /// <summary>UAC の確認画面で「いいえ」を選んだときのエラーコード。</summary>
    private const int ErrorCancelled = 1223;

    /// <summary>
    /// 管理者として起動し直した新しい窓に渡す引数。これが付いた起動は、二重起動の確認で古い窓の終了を少し待つ（gui-04・D3）。
    /// </summary>
    /// <remarks>
    /// 古い窓は起動の直前に二重起動の Mutex を手放すので、ふつうは待たずに取れる。念のため、古い窓がまだ Mutex を持っていても、
    /// 終わるまで数秒は待ってから「すでに起動しています」と判断する（ふつうの二重起動では待たずにすぐ知らせる）。
    /// </remarks>
    public const string RestartedArgument = "--restarted-as-admin";

    /// <summary>現在のプロセスが管理者権限で動いているか。</summary>
    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>
    /// 自分自身を管理者として起動し直す。起動できたら true（呼び出し側で終了する）、
    /// ユーザーが UAC で拒否した場合は false。
    /// </summary>
    /// <remarks>新しい窓には <see cref="RestartedArgument"/> を渡す（二重起動の確認で古い窓の終了を待たせるため）。</remarks>
    /// <exception cref="Win32Exception">拒否以外の理由で起動できなかった場合。</exception>
    /// <exception cref="InvalidOperationException">実行ファイルのパスを取得できない場合。</exception>
    public static bool RestartAsAdministrator()
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("実行ファイルのパスを取得できません");
        try
        {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas", Arguments = RestartedArgument });
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return false;
        }
    }
}
