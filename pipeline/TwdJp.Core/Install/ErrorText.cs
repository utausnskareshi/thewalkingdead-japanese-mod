namespace TwdJp.Core.Install;

/// <summary>
/// 操作の失敗を利用者に知らせるときに、.NET の例外メッセージ（入出力の例外は日本語の Windows でも英語）の前に置く日本語の説明
/// （decisions.md の D4・W6。gui-09）。
/// </summary>
/// <remarks>
/// GUI の ReportError は「{操作}に失敗しました。」の後に例外のメッセージをそのまま出すが、.NET の入出力の例外のメッセージは英語
/// （例: "The process cannot access the file … because it is being used by another process."）で、利用者は何をすればよいか
/// （ほかのプログラムを閉じる・空きを作る・権限）を読み取りにくい。持ち主の決定（D4）により、説明を足すのは次の 3 種だけにする。
/// <list type="bullet">
/// <item>ファイルの使用中: IOException の HResult が 0x80070020（ERROR_SHARING_VIOLATION）・0x80070021（ERROR_LOCK_VIOLATION）。</item>
/// <item>空き不足: IOException の HResult が 0x80070070（ERROR_DISK_FULL）・0x80070027（ERROR_HANDLE_DISK_FULL）。</item>
/// <item>権限: UnauthorizedAccessException（読み取り専用の属性・アクセス権・セキュリティソフトの保護など）。</item>
/// </list>
/// それ以外（フォルダが無い・ツール自身の日本語のメッセージの例外など）は説明を足さない（null を返す）。
/// 英語の詳細は消さずに説明の後に残す（不具合報告で原因を調べるため）。画面（WinForms）に依らずに確かめられるよう、Core に置く。
/// </remarks>
public static class ErrorText
{
    /// <summary>ERROR_SHARING_VIOLATION（32）を HRESULT にした値。ほかのプロセスが共有を許さずにファイルを開いている。</summary>
    private const int SharingViolation = unchecked((int)0x80070020);

    /// <summary>ERROR_LOCK_VIOLATION（33）を HRESULT にした値。ほかのプロセスがファイルの一部をロックしている。</summary>
    private const int LockViolation = unchecked((int)0x80070021);

    /// <summary>ERROR_DISK_FULL（112）を HRESULT にした値。ディスクの空きが足りない。</summary>
    private const int DiskFull = unchecked((int)0x80070070);

    /// <summary>ERROR_HANDLE_DISK_FULL（39）を HRESULT にした値。ディスクがいっぱい。</summary>
    private const int HandleDiskFull = unchecked((int)0x80070027);

    /// <summary>ファイルの使用中の説明（W6）。</summary>
    public const string FileInUse = "ほかのプログラム（セキュリティソフトなど）がファイルを使っています。そのプログラムを閉じてから、もう一度お試しください。";

    /// <summary>空き不足の説明（W6）。</summary>
    public const string NotEnoughSpace = "ドライブの空き容量が足りません。空きを増やしてから、もう一度お試しください。";

    /// <summary>権限の説明（W6）。</summary>
    public const string NoPermission = "ファイルを書き換える権限がありません（読み取り専用のファイルや、セキュリティソフトの保護が考えられます）。";

    /// <summary>
    /// 例外に合う日本語の説明を返す。上の 3 種に当たらなければ null（説明を足さない）。
    /// </summary>
    /// <remarks>
    /// AggregateException（ModInstaller が、配置の巻き戻しや適用記録の書き直しの後片付けも失敗したときに、元の失敗と後片付けの失敗を
    /// まとめて投げる二重の失敗）は、中身（入れ子は Flatten で平らにする）を順に見て、最初に説明のあるものの説明を返す（敵対的検証 install-02・
    /// 決めること A6）。中身の先頭は元の失敗なので、元の失敗に説明があればそれが優先される。以前は外側の型だけを見て null を返したので、
    /// 後片付けの失敗の原因（ほとんどがファイルの使用中か権限）の説明が、利用者の対処がいちばん要る場面で抜けていた。文言は W6 のまま。
    /// </remarks>
    /// <param name="exception">操作の失敗の例外。</param>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> が null の場合。</exception>
    public static string? Describe(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception is AggregateException aggregate)
        {
            return aggregate.Flatten().InnerExceptions.Select(Describe).FirstOrDefault(text => text is not null);
        }
        // 種類で決まる権限を先に見る。入出力の 2 種は HResult で見分ける（DirectoryNotFoundException など、同じ IOException の仲間でも
        // HResult が違うものは説明を足さない）
        return exception switch
        {
            UnauthorizedAccessException => NoPermission,
            IOException { HResult: SharingViolation or LockViolation } => FileInUse,
            IOException { HResult: DiskFull or HandleDiskFull } => NotEnoughSpace,
            _ => null,
        };
    }
}
