using System.Diagnostics;
using System.Text;

namespace TwdJp.App;

/// <summary>
/// 処理ログ（%LOCALAPPDATA%\TWDDS_JP\log.txt）。不具合報告のために、操作と結果を時刻付きで追記する。
/// </summary>
/// <remarks>
/// ログの書き込みに失敗しても本来の処理は止めない（ログはあくまで補助）。ただし失敗したこと自体は
/// <see cref="LastError"/> に残し、画面にも表示できるようにする（黙って捨てない）。
/// このツールのほかの窓（二重起動の知らせで終わる 2 つ目の窓など）が同じログに 1 行を書いている瞬間に開くと共有違反になるので、
/// 共有違反のときだけ少し待ってやり直す（敵対的検証 gui-04。<see cref="Write(string)"/> を参照）。
/// TwdJp.Tests がこのファイルをソースのまま取り込んで確かめる（敵対的検証 gui-04・gui-M10）ので、このファイルでは WinForms を使わないこと。
/// </remarks>
internal sealed class AppLog
{
    /// <summary>ERROR_SHARING_VIOLATION（32）を HRESULT にした値。ほかのハンドルが、書き込みの共有を許さずにファイルを開いている。</summary>
    private const int SharingViolation = unchecked((int)0x80070020);

    /// <summary>共有違反のとき、やり直すまでに待つ時間（Windows の既定のタイマーの刻みでは、実際には 15 ms ほどになる）。</summary>
    private static readonly TimeSpan SharingRetryInterval = TimeSpan.FromMilliseconds(5);

    /// <summary>
    /// 共有違反をやり直す時間の合計の既定値。書き込みは画面のスレッドで呼ばれるので、待つのは数十 ms までにする
    /// （ほかの窓の 1 行の書き込みは 1 ms 未満なので、重なっただけなら 1〜2 回のやり直しで書ける）。
    /// </summary>
    private static readonly TimeSpan DefaultSharingRetryWait = TimeSpan.FromMilliseconds(50);

    private readonly object _gate = new();
    private readonly string _path;

    /// <summary>共有違反をやり直す時間の合計。</summary>
    private readonly TimeSpan _sharingRetryWait;

    /// <summary>
    /// 直前の書き込みが、待ってやり直しても共有違反のまま失敗したか。ほかのプログラム（表計算ソフトなど）がログを、書き込みを許さずに
    /// 開いたままにしているときに、行ごとに待って画面を止めないよう、書けるようになるまでは待たずに 1 回だけ試す（書けたら戻す）。
    /// </summary>
    private bool _heldByOther;

    /// <summary>ログのファイルを指定して作る（共有違反のやり直しは既定の時間）。</summary>
    public AppLog(string path) : this(path, DefaultSharingRetryWait)
    {
    }

    /// <summary>ログのファイルと、共有違反をやり直す時間の合計を指定して作る。</summary>
    /// <param name="path">ログのファイル。</param>
    /// <param name="sharingRetryWait">
    /// 共有違反をやり直す時間の合計（GUI は既定の 50 ms を使う。テストで、時間の揺れで落ちないよう長くするため、または待ちを確かめるために指定する）。
    /// </param>
    public AppLog(string path, TimeSpan sharingRetryWait)
    {
        _path = path;
        _sharingRetryWait = sharingRetryWait;
    }

    /// <summary>最後に発生した書き込みエラー（なければ null）。</summary>
    public string? LastError { get; private set; }

    /// <summary>1 行追記する。</summary>
    /// <remarks>
    /// File.AppendAllText は、ほかには読み取りだけを許して開く（FileShare.Read）ので、ほかの窓が同じログに 1 行を書いている瞬間に開くと
    /// 共有違反（IOException。HResult 0x80070020）になる。以前はやり直さずにその行を捨てて <see cref="LastError"/> を立てたので、日本語化の途中で
    /// ツールをもう一度起動したときなどに、まれにログの行が欠け、画面のログ欄に英語の共有違反のメッセージが出た（敵対的検証 gui-04）。
    /// そこで共有違反のときだけ、少し待ってやり直す（待つのは合計で、コンストラクターで指定した時間（既定 50 ms）まで。それでも書けなければ
    /// 今までどおり LastError にする）。開き方は変えない（ほかにも書き込みを許して開くと、同時に開いた 2 つが同じ位置に書いて行を黙って上書きするため）。
    /// 共有違反でない失敗（権限・フォルダを作れないなど）は、待っても直らないのでやり直さない。
    /// </remarks>
    public void Write(string message)
    {
        // 和暦の環境でも西暦で記録する（不具合報告の時刻を読み違えないように）
        string line = $"{DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)} {message}";
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                // ほかのプログラムがログを開いたままにしている間は待たない（_heldByOther を参照）
                AppendWithRetry(line + Environment.NewLine, _heldByOther ? TimeSpan.Zero : _sharingRetryWait);
                _heldByOther = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // やり直しても共有違反のままなら、ほかのプログラムが開いたままにしているとみなす（書けたら AppendWithRetry の後で戻す）
                _heldByOther = ex.HResult == SharingViolation;
                LastError = $"ログを書き込めませんでした: {ex.Message}";
            }
        }
    }

    /// <summary>例外を種類・メッセージ・スタックトレース付きで記録する。</summary>
    public void Write(string context, Exception ex) => Write($"{context}: {ex.GetType().Name}: {ex}");

    /// <summary>
    /// ログに追記する。共有違反のときは、<paramref name="maxWait"/> を過ぎるまで <see cref="SharingRetryInterval"/> ずつ待ってやり直し、
    /// 過ぎたら最後の共有違反の例外をそのまま投げる。ほかの例外はやり直さずにそのまま投げる。
    /// </summary>
    private void AppendWithRetry(string text, TimeSpan maxWait)
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                File.AppendAllText(_path, text, Encoding.UTF8);
                return;
            }
            catch (IOException ex) when (ex.HResult == SharingViolation && waited.Elapsed < maxWait)
            {
                Thread.Sleep(SharingRetryInterval);
            }
        }
    }
}
