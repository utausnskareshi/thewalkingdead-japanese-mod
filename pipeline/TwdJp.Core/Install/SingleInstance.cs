using System.Diagnostics;

namespace TwdJp.Core.Install;

/// <summary>
/// 管理者としての起動し直しを試した後に、古い窓をどうするか（<see cref="SingleInstance.AfterRestartAttempt"/> の結果。敵対的検証 gui-03・決めること A5）。
/// </summary>
public enum RestartOutcome
{
    /// <summary>管理者として起動し直した。古い窓は新しい窓に任せて閉じる（Mutex は手放したまま）。</summary>
    Restarted,

    /// <summary>取り消された・起動に失敗したが、二重起動の確認（Mutex）を取り直せた。古い窓で操作を続ける。</summary>
    Continue,

    /// <summary>
    /// 取り消された・起動に失敗し、二重起動の確認を取り直せなかった（手放していた間に別の窓が起動して取った）。
    /// 古い窓は「日本語化ツールはすでに起動しています。」（W5）を出して閉じる（窓が 2 つ動かないように）。
    /// </summary>
    AnotherInstanceRunning,
}

/// <summary>
/// 名前付き Mutex による二重起動の防止（decisions.md の D3。gui-04）。
/// </summary>
/// <remarks>
/// 以前は GUI を 2 つ起動でき、両方で操作すると生成が二重に走り、遅い方が分かりにくいエラーで失敗した
/// （まれに、片方の「残ったファイルを削除する」が他方の配置中のファイルを消した）。起動の最初に <see cref="TryAcquire"/> で
/// Mutex を取り、取れなければ「すでに起動しています」を出して終わる。
/// <list type="bullet">
/// <item>名前は呼び出し側が Local\ の名前（Windows のセッション、つまりログオンしている画面ごとに別の名前。ユーザーの切り替えやリモート デスクトップで
/// 同じ PC に別の利用者がログオンしていれば、それぞれで 1 つずつ動ける）で渡す。別のアカウントの資格情報で管理者として起動し直した窓も、
/// 同じ画面（セッション）に出るので、同じ名前の Mutex を見る。</item>
/// <item>名前付きの Mutex は、持ち主がいなくても（手放した後も）どこかの窓がハンドルを開いている間は残り、作った窓の既定の DACL で守られる。
/// 管理者として動く窓が作った Mutex を一般の権限の窓が開く場合や、一般の権限の窓が作った Mutex（DACL は SYSTEM・ログオン SID・その利用者だけ）を
/// 別のアカウントの資格情報で管理者として起動し直した窓が開く場合（その窓が DACL のどの項目にも当たらないとき）は、アクセスが拒まれて
/// UnauthorizedAccessException になる。開けないのは、ほかの窓がハンドルを開いている（動いている）からなので「起動中」（null）とみなす。
/// ただし待つ時間を指定したとき（管理者として起動し直した窓）は、すぐには諦めず、古い窓がハンドルを閉じて名前が消える（新しく作れるようになる）のを、
/// 期限まで間をおいて開き直しながら待つ（gui_scripts-r01。以前は待つ時間を指定してもすぐ null を返したため、標準ユーザーが UAC で別の管理者アカウントの
/// 資格情報を入れて起動し直したときに、古い窓の終了が少しでも遅れると新しい窓も「すでに起動しています」で終わり、古い窓も閉じているので、
/// 窓が 1 つも残らないことがあった）。</item>
/// <item>前の持ち主が手放さずに終了した（強制終了など）ときは AbandonedMutexException になるが、そのときは Mutex を取れているので、取れたとみなす。</item>
/// <item>管理者として起動し直すときは、古い窓が起動の直前に <see cref="Release"/> で手放し（新しい窓が取れるように）、
/// 取り消し・失敗のときは <see cref="TryReacquire"/> で取り直す（<see cref="AfterRestartAttempt"/>。取り直せなければ、古い窓は
/// 「すでに起動しています」を出して閉じる。敵対的検証 gui-03）。</item>
/// </list>
/// Mutex の持ち主はスレッドなので、取る・手放す・取り直す・<see cref="Dispose"/> は同じスレッド（GUI では画面のスレッド）で呼ぶこと。
/// 同じスレッドからは何度でも取れてしまう（Mutex は再入できる）ので、二重起動の確かめは別のプロセス（テストでは別のスレッド）で行う。
/// </remarks>
public sealed class SingleInstance : IDisposable
{
    /// <summary>
    /// 開けない（アクセスが拒まれる）Mutex を開き直す間隔（gui_scripts-r01）。古い窓がハンドルを閉じてから、新しい窓が気づくまでの遅れの最大。
    /// 開き直すのは待つ時間を指定したとき（管理者として起動し直した窓の、画面を開く前）だけ。
    /// </summary>
    private static readonly TimeSpan ReopenInterval = TimeSpan.FromMilliseconds(100);

    private readonly Mutex _mutex;

    /// <summary>今このオブジェクトが Mutex を持っているか。</summary>
    public bool IsHeld { get; private set; }

    private SingleInstance(Mutex mutex)
    {
        _mutex = mutex;
        IsHeld = true;
    }

    /// <summary>
    /// 名前付き Mutex を取る。取れたら持ち主のオブジェクト、ほかが持っている（または開けない）なら null。
    /// </summary>
    /// <param name="name">Mutex の名前（例: Local\TWDDS_JP）。</param>
    /// <param name="wait">
    /// ほかが持っている・開けないときに、手放される・開けるようになるのを待つ最長の時間（開き直す時間と、開けた後に手放されるのを待つ時間の合計。
    /// TimeSpan.Zero なら待たない）。開けないときに開き直すのは、正の時間のときだけ（Timeout.InfiniteTimeSpan では、手放されるのは無期限に待つが、
    /// 開けないときは期限が無いので開き直さず、すぐ null を返す。起動が終わらなくならないように）。
    /// </param>
    /// <exception cref="WaitHandleCannotBeOpenedException">同じ名前の、Mutex でない同期オブジェクトがある場合。</exception>
    public static SingleInstance? TryAcquire(string name, TimeSpan wait)
    {
        // 待ち始めからの時間。開けない Mutex を開き直す時間と、開けた後に手放されるのを待つ時間の合計を wait までにする（gui_scripts-r01）
        var elapsed = Stopwatch.StartNew();
        Mutex mutex;
        while (true)
        {
            try
            {
                mutex = new Mutex(initiallyOwned: false, name);
                break;
            }
            catch (UnauthorizedAccessException)
            {
                // ほかの窓がハンドルを開いている Mutex を、その DACL で許されていないので開けない（remarks を参照）。
                // 待たない（wait が 0。ふつうの二重起動）か期限を過ぎたら、その窓が動いているとみなして今までどおり「起動中」（null）にする。
                // 待つとき（管理者として起動し直した窓）は、古い窓が手放した後もハンドルを閉じるまで名前付きの Mutex が残るので、
                // 閉じて名前が消える（新しく作れるようになる）のを、間をおいて開き直しながら期限まで待つ
                TimeSpan left = Remaining(wait, elapsed.Elapsed);
                if (left <= TimeSpan.Zero)
                {
                    return null;
                }
                Thread.Sleep(left < ReopenInterval ? left : ReopenInterval);
            }
        }

        bool acquired;
        try
        {
            // 開くまでに使った時間を引いた残りだけ、ほかの持ち主が手放すのを待つ（開き直さなかったときは、ほぼ wait のまま）
            acquired = mutex.WaitOne(Remaining(wait, elapsed.Elapsed));
        }
        catch (AbandonedMutexException)
        {
            // 前の持ち主が手放さずに終了した。この例外が出たときは、呼んだスレッドが Mutex を取れている
            acquired = true;
        }
        catch
        {
            mutex.Dispose();
            throw;
        }

        if (acquired)
        {
            return new SingleInstance(mutex);
        }
        mutex.Dispose();
        return null;
    }

    /// <summary>
    /// 期限（wait）までの残りの時間（過ぎていれば 0）。wait が 0 以下（待たない 0 と、無期限の Timeout.InfiniteTimeSpan）のときは wait をそのまま返す
    /// （WaitOne にそのまま渡せる。開けないときの開き直しは、0 以下なので行わない）。
    /// </summary>
    private static TimeSpan Remaining(TimeSpan wait, TimeSpan elapsed) =>
        wait <= TimeSpan.Zero ? wait
        : elapsed < wait ? wait - elapsed
        : TimeSpan.Zero;

    /// <summary>
    /// Mutex を手放す（持っていなければ何もしない）。管理者として起動し直す直前に、新しい窓が取れるように呼ぶ。
    /// </summary>
    /// <remarks>
    /// 手放してもハンドルは閉じないので、名前付きの Mutex は <see cref="Dispose"/>（窓を閉じたとき）まで残る。同じアカウントで昇格した新しい窓は
    /// それを開いて取れるが、別のアカウントの資格情報で起動し直した新しい窓は開けないので、<see cref="TryAcquire"/> が古い窓の終了を待つ（gui_scripts-r01）。
    /// </remarks>
    public void Release()
    {
        if (IsHeld)
        {
            _mutex.ReleaseMutex();
            IsHeld = false;
        }
    }

    /// <summary>
    /// 手放した Mutex を取り直す（待たない）。取れた（または持っていた）なら true、その間に別の窓が取っていたら false。
    /// 管理者としての起動し直しを取り消した・失敗したときに呼ぶ。
    /// </summary>
    public bool TryReacquire()
    {
        if (IsHeld)
        {
            return true;
        }
        try
        {
            IsHeld = _mutex.WaitOne(TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            // 手放した後に取った別の窓が、手放さずに終了した。取れている
            IsHeld = true;
        }
        return IsHeld;
    }

    /// <summary>
    /// 管理者としての起動し直しを試した後（起動の直前に <see cref="Release"/> で手放した後）に、古い窓をどうするかを決める。
    /// 起動し直せなかった（取り消し・失敗）ときは、ここで Mutex を取り直す（待たない）。
    /// </summary>
    /// <remarks>
    /// 以前の GUI（MainForm.TryElevate）は、取り直せないとき（UAC の確認の間に別の窓が起動して取ったとき）にログに 1 行出すだけで、
    /// 古い窓が二重起動の確認を持たないまま動き続け、窓が 2 つ動いていた（敵対的検証 gui-03）。持ち主の決定（A5）により、取り直せなければ
    /// 古い窓は W5 を出して閉じる。判断を画面に依らないここに置き、GUI はこの結果に従う（テストで確かめられるように）。
    /// </remarks>
    /// <param name="restarted">管理者として起動し直せたか（Elevation.RestartAsAdministrator の結果。起動が例外で失敗したときは false）。</param>
    /// <returns>
    /// 起動し直せたなら <see cref="RestartOutcome.Restarted"/>（取り直さない）、取り直せたなら <see cref="RestartOutcome.Continue"/>、
    /// 取り直せなかったなら <see cref="RestartOutcome.AnotherInstanceRunning"/>。
    /// </returns>
    public RestartOutcome AfterRestartAttempt(bool restarted) =>
        restarted ? RestartOutcome.Restarted
        : TryReacquire() ? RestartOutcome.Continue
        : RestartOutcome.AnotherInstanceRunning;

    /// <summary>持っていれば手放し、Mutex を閉じる。</summary>
    public void Dispose()
    {
        Release();
        _mutex.Dispose();
    }
}
