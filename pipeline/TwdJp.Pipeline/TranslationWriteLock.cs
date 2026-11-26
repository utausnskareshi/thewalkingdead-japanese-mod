using System.Security.Cryptography;
using System.Text;

namespace TwdJp.Pipeline;

/// <summary>
/// 訳文フォルダへの書き込みの排他（敵対的検証 translation_tools-06・cli-08・決めること A10）。
/// 訳文を書くコマンド（translation-import・translation-fill・translation-align・review-import）が、訳文の読み込みから書き込みまで持つ。
/// </summary>
/// <remarks>
/// 以前は読み込みから書き込みまでに排他が無く、同じ訳文ファイルへの取り込みを 2 つ同時に流すと、両方が「取り込みました」（終了コード 0）で
/// 終わり、後に書いた方が先の取り込みを消していた（fill・align・review-import も同じ読み → 書きの形）。
/// 持ち主の決定（A10）により、訳文フォルダの絶対パスから作った名前の名前付き Mutex（Local\TwdJp.Pipeline.Translation.＋SHA-256 の先頭 16 桁）を
/// 待たずに取り、取れなければ何も書かずに止める（CLI の終了コード 1。使い方の誤りではないので UsageException にはしない）。
/// ファイル（ロックファイル）は作らない: Git の管理下の訳文フォルダに残って git status に出たり、取り違えてコミットされたりしないように。
/// 名前付き Mutex はプロセスが落ちると OS が手放すので、強制終了の後に古いロックが残って止まり続けることも無い
/// （手放さずに終わった前の持ち主の Mutex は AbandonedMutexException で取れる）。
/// Mutex の持ち主はスレッドなので、取る・手放す（<see cref="Dispose"/>）は同じスレッドで行う（CLI のコマンドは 1 つのスレッドで動く）。
/// 同じスレッドからは何度でも取れてしまう（Mutex は再入できる）ので、重なりの確かめは別のプロセス（テストでは別のスレッド）で行う。
/// </remarks>
internal sealed class TranslationWriteLock : IDisposable
{
    /// <summary>ほかの書き込みと重なったときの文言（決めること A10）。</summary>
    internal const string BusyMessage = "ほかの書き込み（translation-import など）が同じ訳文フォルダで動いています。終わってから流し直してください。";

    private readonly Mutex _mutex;

    private TranslationWriteLock(Mutex mutex) => _mutex = mutex;

    /// <summary>
    /// 訳文フォルダのロックの名前: Local\TwdJp.Pipeline.Translation.＋（絶対パスの SHA-256 の先頭 16 桁。大文字の 16 進）。
    /// </summary>
    /// <remarks>
    /// 同じフォルダの別の書き方（相対パス・「.」「..」の回り道・/ の区切り・末尾の区切り・大文字小文字の違い・短い名前（8.3 形式。.NET の
    /// Path.GetFullPath が長い名前に戻す）・\\?\ や \\.\ や \??\ の接頭辞）が同じ名前になるよう、Path.GetFullPath で絶対パスにし、
    /// 接頭辞を除いて（<see cref="StripDevicePrefix"/>）からもう一度 Path.GetFullPath を通し、末尾の区切りを除き、大文字にそろえてから
    /// （Windows のファイルシステムは大文字小文字を区別しない）UTF-8 のバイト列のハッシュを取る。Local\ は同じログオンセッションの中だけで
    /// 有効な名前（GUI の二重起動の防止と同じ）。
    /// 文字列から名前を作るので、ジャンクション・シンボリックリンク・subst のドライブ・ネットワークの別名（同じ共有の別の名前・割り当てたドライブ）・
    /// ボリュームの GUID の書き方（\\?\Volume{…}\）で指した同じフォルダは見分けない（敵対的検証 translation-r04 の振り分けにより、
    /// フォルダを開いて正規の名前を得る GetFinalPathNameByHandle などは使わない。今の作業の手順は決まったパスを渡すので起きない）。
    /// </remarks>
    /// <param name="translationRoot">訳文フォルダ（--translation の値）。</param>
    internal static string MutexName(string translationRoot)
    {
        // \\?\ の付いたパスは Path.GetFullPath が正規化しない（「..」・/・短い名前もそのまま返す）ので、接頭辞を除いた後にもう一度通す
        // （敵対的検証 translation-r04。以前は接頭辞の付いた文字列のままハッシュしたので、\\?\ や \\.\ を付けた --translation は
        // 同じ訳文フォルダでも別のロックになり、ほかの書き込みがロックを持っている間も終了コード 0 で書き込めた）
        string full = StripDevicePrefix(Path.GetFullPath(translationRoot));
        string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(full)).ToUpperInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return @"Local\TwdJp.Pipeline.Translation." + Convert.ToHexString(hash)[..16];
    }

    /// <summary>
    /// ロックの名前を作るときに除く接頭辞（敵対的検証 translation-r04）: \\?\（長いパス・正規化しない書き方）、\\.\（デバイスの名前空間の書き方）、
    /// \??\（NT の名前空間の書き方。.NET も Windows の API もそのまま通すので、CLI はこの書き方でも訳文フォルダを読み書きできる）。
    /// </summary>
    private static readonly string[] DevicePrefixes = [@"\\?\", @"\\.\", @"\??\"];

    /// <summary>
    /// 絶対パスの先頭の \\?\・\\.\・\??\ の接頭辞を除く（ロックの名前用。敵対的検証 translation-r04）:
    /// \\?\D:\x → D:\x、\\?\D: → D:\、\\?\UNC\server\share\x → \\server\share\x（\\.\・\??\ も同じ）。
    /// </summary>
    /// <remarks>
    /// Path.GetFullPath は / で書いた //?/・//./ を \\?\・\\.\ に直すので、ここでは \ の形だけを見る。
    /// 接頭辞の後にドライブ名（X:）も UNC\ も続かない形（\\?\Volume{…}\・\\.\pipe\ など）は、接頭辞を除くと相対パスとして読まれて
    /// 別のフォルダの名前と取り違えうるので、そのまま返す（同じフォルダとは見分けない）。
    /// </remarks>
    /// <param name="fullPath">Path.GetFullPath の結果。</param>
    private static string StripDevicePrefix(string fullPath)
    {
        foreach (string prefix in DevicePrefixes)
        {
            if (!fullPath.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }
            string rest = fullPath[prefix.Length..];
            if (rest.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase))
            {
                return @"\\" + rest[4..];
            }
            // ドライブ名だけ（\\?\D:）はそのドライブの最上位のフォルダ（訳文ファイルのパスは \\?\D:\<基セット>\… になる）
            if (rest.Length >= 2 && char.IsAsciiLetter(rest[0]) && rest[1] == ':' && (rest.Length == 2 || rest[2] == '\\'))
            {
                return rest.Length == 2 ? rest + @"\" : rest;
            }
            return fullPath;
        }
        return fullPath;
    }

    /// <summary>
    /// 訳文フォルダのロックを待たずに取る。返したオブジェクトを Dispose すると手放す（書き込みが終わるまで持つ）。
    /// </summary>
    /// <param name="translationRoot">訳文フォルダ（--translation の値）。</param>
    /// <exception cref="IOException">
    /// 同じ訳文フォルダにほかの書き込みが動いている（ロックを持たれている、またはほかの権限で動くプロセスの Mutex を開けない）場合
    /// （<see cref="BusyMessage"/>。何も読み書きしていない）。
    /// </exception>
    public static TranslationWriteLock Acquire(string translationRoot)
    {
        Mutex mutex;
        try
        {
            mutex = new Mutex(initiallyOwned: false, MutexName(translationRoot));
        }
        catch (UnauthorizedAccessException ex)
        {
            // 管理者として動くほかの CLI が作った Mutex は、ふつうの権限からは開けない（アクセスが拒まれる）。開けないのは、そのプロセスが
            // ハンドルを開いている（動いている）からなので、ほかの書き込みが動いているときと同じ知らせにする
            throw new IOException(BusyMessage, ex);
        }

        bool acquired;
        try
        {
            acquired = mutex.WaitOne(TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            // 前の持ち主が手放さずに終了した（強制終了など）。この例外が出たときは、呼んだスレッドが Mutex を取れている
            acquired = true;
        }
        catch
        {
            mutex.Dispose();
            throw;
        }

        if (!acquired)
        {
            mutex.Dispose();
            throw new IOException(BusyMessage);
        }
        return new TranslationWriteLock(mutex);
    }

    /// <summary>ロックを手放し、Mutex を閉じる。</summary>
    public void Dispose()
    {
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
