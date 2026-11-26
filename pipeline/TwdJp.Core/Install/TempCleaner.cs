using System.Collections.Immutable;
using System.Security;

namespace TwdJp.Core.Install;

/// <summary>古い作業フォルダの掃除の結果。</summary>
/// <param name="Deleted">消したフォルダの名前。</param>
/// <param name="Failures">消せなかったフォルダ（または一覧を取れなかったこと）の説明。ログに出すためのもの。</param>
public sealed record TempSweepResult(ImmutableArray<string> Deleted, ImmutableArray<string> Failures);

/// <summary>
/// GUI が日本語化のたびに一時フォルダ（%TEMP%）に作る作業フォルダ（TWDDS_JP_＋32 桁の 16 進）の名前の決まりと、
/// 前回までに消し損ねた古い作業フォルダの片付け（gui-03・cross_safety_rules-11）。
/// </summary>
/// <remarks>
/// 作業フォルダには英語 landb・ステージ・出力の ttarch2 が入り、合わせて約 420 MB になる。日本語化が終わると消すが、
/// 生成・配置の途中の強制終了（タスクマネージャー・Windows Update の再起動・電源断）では消す処理が走らず、名前に GUID が付くので
/// 次の起動でも見つけられずに残り続けていた。そこで日本語化を始めるときと GUI の起動の直後（敵対的検証 gui_scripts-r04）に、名前の形が作業フォルダと
/// 完全に一致し（<see cref="IsWorkFolderName"/>）、最終更新から <see cref="StaleAge"/> 以上たったものだけを消す。年齢で絞るので、同時に動いている
/// 別の窓の作業フォルダ（新しい）は消さない。
/// 名前の形を厳密に確かめるので、ほかのプログラムのフォルダは消さない。リンク（ジャンクション・シンボリックリンク）は、
/// 先のフォルダの中身を消さないよう、名前が一致しても触れない。消せなかったときも例外にはせず結果に入れる（片付けのために日本語化を止めない）。
/// 開発用 CLI の build も、同じ名前の形で作業フォルダを作り、始めに同じ片付けを流す（どちらで残った作業フォルダも、どちらの片付けでも消える。敵対的検証 build-03）。
/// GUI と開発用 CLI の build は、どちらも管理者として動いているときは片付けを流さない（<see cref="ShouldSweep"/>。消している最中のジャンクションの
/// 入れ替えに弱いため。敵対的検証 gui-01・core_game_build-r01。以前は GUI だけがこの判断をし、CLI の build は管理者のコンソールでも片付けていた）。
/// いつも管理者で動く環境（UAC を無効にした PC など）では、どちらの片付けも流れない（<see cref="ShouldSweep"/> の注。敵対的検証 gui_scripts-r04）。
/// </remarks>
public static class TempCleaner
{
    /// <summary>作業フォルダの名前の接頭辞。</summary>
    public const string FolderPrefix = "TWDDS_JP_";

    /// <summary>この時間以上更新されていない作業フォルダを、消し損ねた古いものとみなす（1 日）。</summary>
    public static readonly TimeSpan StaleAge = TimeSpan.FromDays(1);

    /// <summary>GUID の "N" 書式（ハイフンなし・小文字）の 16 進の桁数。</summary>
    private const int GuidHexLength = 32;

    /// <summary>新しい作業フォルダの名前（TWDDS_JP_＋GUID の "N" 書式）。</summary>
    public static string NewFolderName() => FolderPrefix + Guid.NewGuid().ToString("N");

    /// <summary>
    /// 作業フォルダの名前の形か（<see cref="NewFolderName"/> が作る形: 接頭辞 TWDDS_JP_ の後に、小文字の 16 進がちょうど 32 桁）。
    /// </summary>
    /// <remarks>
    /// 大文字の 16 進・桁の足りない名前・余分な文字の付いた名前は、このツールが作ったものではないので当てはまらない。
    /// </remarks>
    public static bool IsWorkFolderName(string name) =>
        name.Length == FolderPrefix.Length + GuidHexLength
        && name.StartsWith(FolderPrefix, StringComparison.Ordinal)
        && name.Skip(FolderPrefix.Length).All(char.IsAsciiHexDigitLower);

    /// <summary>
    /// フォルダの一覧（名前と最終更新の時刻）から、消す古い作業フォルダの名前を選ぶ（ファイルシステムに触れない）。
    /// </summary>
    /// <param name="folders">フォルダの名前と最終更新の時刻（UTC）。</param>
    /// <param name="nowUtc">今の時刻（UTC）。</param>
    /// <returns>作業フォルダの名前の形で、最終更新から <see cref="StaleAge"/> 以上たったものの名前（並びの順のまま）。</returns>
    /// <remarks>最終更新が今より後（時計を戻した場合など）のものは、古いとはみなさない。</remarks>
    public static ImmutableArray<string> SelectStale(IEnumerable<(string Name, DateTime LastWriteUtc)> folders, DateTime nowUtc) =>
        folders.Where(f => IsWorkFolderName(f.Name) && nowUtc - f.LastWriteUtc >= StaleAge)
            .Select(f => f.Name)
            .ToImmutableArray();

    /// <summary>
    /// GUI の起動の直後と日本語化の前、開発用 CLI の build の前に、古い作業フォルダの片付け（<see cref="Sweep"/>）を流すか
    /// （敵対的検証 gui-01・core_game_build-r01・gui_scripts-r04）。管理者として動いているときは流さない。
    /// </summary>
    /// <param name="isAdministrator">
    /// 今のプロセスが管理者の権限で動いているか（GUI は Elevation.IsAdministrator()、CLI の build は InstallCommands の同じ判定を渡す）。
    /// </param>
    /// <remarks>
    /// <see cref="Sweep"/> がリンクを外すのは一時フォルダの一覧を取った時点だけで、中身の削除は Directory.Delete（中身ごと）に任せる。
    /// .NET の削除は、一覧で読んだ時点でリンクでなかった下のフォルダに、あらためてパスで入って中身を列挙・削除するので、その間に同じ利用者の
    /// 別のプログラムがその名前を別の場所を指すジャンクションに入れ替えると、ジャンクションの先の中身まで消す（写しの攻撃で、2 段目のフォルダを
    /// 入れ替え続けると 100 回中 51〜60 回で作業フォルダの外のファイルが消えた）。%TEMP% は管理者として起動し直した窓でも利用者が書ける
    /// フォルダのままなので、管理者の窓で片付けると、利用者には消せないファイルを消させられる。そこで管理者の窓では片付けを省く
    /// （敵対的検証の振り分けで選んだ小さい直し。削除をハンドルでたどる根本の直しは、実装が大きく退行の危険に比べて得るものが少ないので採らない）。
    /// ふつうの権限の窓では、消せるのは利用者がもともと消せるものだけなので、今までどおり片付ける。
    /// 判定（GUI の Elevation.IsAdministrator・CLI の InstallCommands.IsAdministrator）は「Administrators が有効なトークンで動いているか」なので、
    /// Archives に書けずに管理者として起動し直した窓のほか、UAC を無効にした PC の管理者・組み込みの Administrator・エクスプローラーの
    /// 「管理者として実行」で起動した窓のように、いつも管理者で動く環境でも true になる（敵対的検証 gui_scripts-r04。以前の注は、管理者になるのは
    /// Archives に書けないときだけとしていたが、それは誤り）。そうした環境では GUI の片付けは流れないので、強制終了などで残った作業フォルダ
    /// （約 420 MB）は自動では消えない（ふつうの権限の GUI・build を流すか、手で消す・Windows のディスクの片付けで消す。gui-01 で決めた、
    /// 管理者の窓では片付けないことは変えない）。
    /// Archives に書けずに管理者として起動し直す利用者（ゲームが Program Files にある場合など）では、GUI は起動し直す前のふつうの権限の窓で、
    /// 起動の直後（状態の確認の流れの中）にも片付けを流すので、そこで古い作業フォルダが片付く（敵対的検証 gui_scripts-r04。以前は日本語化の前に
    /// だけ流したので、日本語化を管理者の窓でしかしないこの利用者では、片付けが一度も流れなかった）。
    /// 開発用 CLI の build も同じ判断をする（管理者のコンソールで流すと同じ攻撃が通ったため。core_game_build-r01）。省いた古い作業フォルダは、
    /// ふつうの権限の build か GUI の起動の直後・日本語化の前の片付けで消える。
    /// </remarks>
    public static bool ShouldSweep(bool isAdministrator) => !isAdministrator;

    /// <summary>
    /// 片付け（<see cref="Sweep"/>）の結果を、GUI のログ欄に出す行にする（消したフォルダの行が先、消せなかったものの行が後。ファイルシステムに
    /// 触れない。敵対的検証 gui_scripts-r04）。
    /// </summary>
    /// <remarks>
    /// GUI は日本語化の前と起動の直後（どちらもふつうの権限の窓だけ）の 2 か所で片付けを流すので、どちらも同じ書き方でログに出すよう、行をここで作る。
    /// 書き方は、以前から日本語化の前の片付けで出していた行と同じ（画面の文言は増やさない）。開発用 CLI の build は「作業フォルダ」の書き方で自分で出す。
    /// </remarks>
    /// <param name="tempRoot">片付けた一時フォルダ（消したフォルダのパスを示すのに使う）。</param>
    /// <param name="result">片付けの結果。</param>
    public static ImmutableArray<string> DescribeSweep(string tempRoot, TempSweepResult result) =>
    [
        .. result.Deleted.Select(name => $"前回までの一時フォルダを削除しました: {Path.Combine(tempRoot, name)}"),
        .. result.Failures.Select(failure => $"前回までの一時フォルダを削除できませんでした（後で手動で削除できます）: {failure}"),
    ];

    /// <summary>
    /// 一時フォルダの中の古い作業フォルダを中身ごと消す。消せなかったときも例外にはせず、結果の Failures に入れる。
    /// </summary>
    /// <remarks>
    /// 最終更新の時刻を .NET が読めない作業フォルダ（西暦 9999 年末以降。.NET は FILETIME を地方時に直してから UTC に戻すので、DateTime の上限から
    /// 地方時の差（日本は 9 時間）以内の時刻で ArgumentException、上限を超える FILETIME で ArgumentOutOfRangeException になる）は、消さずに
    /// Failures に「パス（最終更新の時刻を読めません: 理由）」を入れ、ほかの古い作業フォルダの片付けは続ける（ローカル環境の全テスト N3・tempenv-02）。
    /// 以前は名前の形を確かめる前に全件の時刻を 1 つの式で読んだので、この例外が外に出て片付け全体が止まり、GUI の起動の直後の状態の判定と
    /// 「日本語化する」、開発用 CLI の build が、そのフォルダを手で消すまで英語の知らせで止まり続けた（名前が作業フォルダの形でない TWDDS_JP_old でも同じ）。
    /// 今は名前の形が作業フォルダのもの（<see cref="IsWorkFolderName"/>）だけ時刻を読む（ほかの TWDDS_JP_* は消す対象でないので時刻も読まず、結果にも出さない）。
    /// </remarks>
    /// <param name="tempRoot">
    /// 一時フォルダ（GUI は起動の最初に、開発用 CLI の build は作業フォルダを作る前に、<see cref="TempFolderCheck.Check()"/> で使えると確かめた場所。
    /// ローカル環境の全テスト L1）。
    /// </param>
    /// <param name="nowUtc">今の時刻（UTC）。</param>
    public static TempSweepResult Sweep(string tempRoot, DateTime nowUtc)
    {
        var deleted = ImmutableArray.CreateBuilder<string>();
        var failures = ImmutableArray.CreateBuilder<string>();

        var candidates = new List<(string Name, DateTime LastWriteUtc)>();
        try
        {
            foreach (var d in new DirectoryInfo(tempRoot).EnumerateDirectories(FolderPrefix + "*"))
            {
                // リンク（ReparsePoint）は、名前が一致しても先のフォルダに触れないよう候補から外す。
                // 名前の形が作業フォルダでないものは消す対象ではないので、時刻を読む前に外す（ローカル環境の全テスト N3・tempenv-02。
                // 以前は時刻を先に読んだので、TWDDS_JP_old の時刻が読めないだけで片付け全体が止まった）
                if ((d.Attributes & FileAttributes.ReparsePoint) != 0 || !IsWorkFolderName(d.Name))
                {
                    continue;
                }
                // 時刻は 1 件ずつ読み、読めない（DateTime の範囲を超える）ものは消さずに Failures に入れて、ほかの片付けを続ける
                // （ローカル環境の全テスト N3・tempenv-02。ArgumentOutOfRangeException も ArgumentException の派生なのでここで受ける）
                try
                {
                    candidates.Add((d.Name, d.LastWriteTimeUtc));
                }
                catch (ArgumentException ex)
                {
                    failures.Add($"{Path.Combine(tempRoot, d.Name)}（最終更新の時刻を読めません: {ex.Message}）");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            failures.Add($"一時フォルダ（{tempRoot}）の一覧を取れませんでした: {ex.Message}");
            return new TempSweepResult(deleted.ToImmutable(), failures.ToImmutable());
        }

        foreach (string name in SelectStale(candidates, nowUtc))
        {
            try
            {
                Directory.Delete(Path.Combine(tempRoot, name), recursive: true);
                deleted.Add(name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 使用中・権限などで消せなかったものは、次の日本語化のときにもう一度試す（ここでは理由を返してログに出させるだけ）
                failures.Add($"{Path.Combine(tempRoot, name)}（{ex.Message}）");
            }
        }
        return new TempSweepResult(deleted.ToImmutable(), failures.ToImmutable());
    }
}
