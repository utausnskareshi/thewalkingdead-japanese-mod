using System.Collections.Immutable;
using TwdJp.Core.Install;

namespace TwdJp.App;

/// <summary>
/// GUI（Program・MainForm）の判断のうち、画面（WinForms）に依らない部分（ローカル環境の全テスト L1・L2・L3）。
/// </summary>
/// <remarks>
/// GUI は WinForms で、テスト（TwdJp.Tests。net8.0）からは参照できないので、判断をここに分けて、TwdJp.Tests がこのファイルをソースのまま取り込んで確かめる
/// （AppLog.cs と同じやり方。テストは GuiRulesTests.cs）。このファイルでは WinForms を使わないこと。
/// </remarks>
internal static class GuiRules
{
    /// <summary>
    /// 起動の最初の一時フォルダの確かめで、使えないときの知らせの「何ができないか」の部分（持ち主の決定 L1 の文言の一部）。
    /// </summary>
    public const string StartupTempConsequence = "日本語化ツールを起動できません";

    /// <summary>
    /// 起動の最初に一時フォルダを使えないときの知らせ（持ち主の決定 L1 の文言）: 「一時フォルダ（場所）を使えないため、日本語化ツールを起動できません。
    /// 環境変数 TEMP と TMP が、書き込みのできるフォルダを指しているか確かめてください。」（ローカル環境の全テスト L1・F1・tempenv-01）。
    /// </summary>
    /// <remarks>
    /// 場所は <see cref="TempFolderStatus.Location"/>（環境変数が空・空白だけなら「環境変数 TMP が空」のようにどの変数かが分かる形、そのほかは一時フォルダの
    /// パス）。文の組み立ては開発用 CLI と同じ <see cref="TempFolderStatus.UnusableMessage"/> に任せる。Program.Main は、画面の初期化
    /// （ApplicationConfiguration.Initialize）より前にこれを出して終える。
    /// </remarks>
    /// <param name="temp">一時フォルダの確かめの結果（使えないもの）。</param>
    /// <exception cref="InvalidOperationException">一時フォルダを使える場合（知らせることが無い）。</exception>
    public static string StartupTempMessage(TempFolderStatus temp)
    {
        ArgumentNullException.ThrowIfNull(temp);
        return temp.UnusableMessage(StartupTempConsequence);
    }

    /// <summary>
    /// 主ボタンを押した時点で状態が画面の表示と違っていたときの知らせ（持ち主の決定 L2 の文言。題は AppInfo.Title、アイコンは情報）。
    /// </summary>
    public const string StatusChangedMessage = "ゲームのファイルの状態が変わっていたため、表示を更新しました。内容を確かめてから、もう一度お試しください。";

    /// <summary>
    /// 主ボタンを押した時点で判定し直した状態（<paramref name="current"/>）が、画面に出している状態（<paramref name="shown"/>）と違うか
    /// （ローカル環境の全テスト L2・F2・space-03・space-04）。違えば、MainForm は操作をせずに表示を更新して <see cref="StatusChangedMessage"/> を出す。
    /// </summary>
    /// <remarks>
    /// 状態（未適用・日本語化済み・破損・記録なしの残り）が違えば違う。どちらも記録なしの残りなら、残りの一覧が違えば違う（増えた・減った・名前が変わった。
    /// 並びの順は問わず、名前は大文字小文字も区別して比べる）。確認に見せる一覧と、「はい」の後に消す一覧をそろえるため（以前は、窓を開いたままほかの
    /// 手段で残りが入れ替わると、確認に見せた古い 6 本と違う今の 31 本を消した）。
    /// 日本語化済み・破損どうしでは、記録や問題の行の違いは見ない（主ボタンの操作は同じ「元に戻す」で、元に戻すは押した時点の記録で動く）。
    /// </remarks>
    /// <param name="shown">画面に出している状態（起動のとき・前の操作の後の判定）。</param>
    /// <param name="current">主ボタンを押した時点で判定し直した状態。</param>
    public static bool StatusChanged(ModStatus shown, ModStatus current)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(current);
        if (shown.State != current.State)
        {
            return true;
        }
        if (shown.State != ModState.Leftover)
        {
            return false;
        }
        return !shown.LeftoverFiles.Order(StringComparer.Ordinal)
            .SequenceEqual(current.LeftoverFiles.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    /// <summary>
    /// 日本語化データ（data フォルダ）の不足を確かめ（<see cref="DataPackage.Validate"/>）、不足していれば、その知らせ（今の文言「日本語化データが不足しています。
    /// 配布 Zip を展開し直してください。」と「不足: 」の後の一覧）をログに 1 行ずつ出せる形の行に分けて返す。不足が無ければ空（ローカル環境の全テスト L3・F3）。
    /// </summary>
    /// <remarks>
    /// GUI は状態の判定のとき（起動の直後など）にこれを呼び、不足していればログに出して、ビルドの欄を「（動作確認済みのビルドを確かめられません）」にする
    /// （構成表が壊れたときと同じ形。新しい文言は無い）。以前は exe だけで起動すると（Zip の中から直接起動したときと同じ）、主ボタンを押すまで不足が分からなかった。
    /// 知らせの文は改行（\n）で行が分かれているが、画面のログの欄（複数行の TextBox）は \n だけでは改行しないので、行に分けて 1 行ずつ出す。
    /// 2 行目以降の字下げ（不足の一覧の 2 件目からの空白）はそのまま残す（等幅の字でそろう）。主ボタンの日本語化は、今までどおり Validate の例外で止まる。
    /// </remarks>
    /// <param name="data">配布データの置き場所。</param>
    public static ImmutableArray<string> MissingDataLines(DataPackage data)
    {
        ArgumentNullException.ThrowIfNull(data);
        try
        {
            data.Validate();
            return [];
        }
        catch (FileNotFoundException ex)
        {
            return [.. ex.Message.Split('\n')];
        }
    }

    /// <summary>
    /// 画面のログの欄（複数行の TextBox）に足す文字列: 改行（LF・CR・CRLF）を CRLF にそろえ、最後に CRLF を 1 つ付けたもの
    /// （ローカル環境の全テスト・GUI のログの欄の改行）。
    /// </summary>
    /// <remarks>
    /// Win32 の複数行の EDIT（WinForms の TextBox）は CRLF でだけ改行し、LF だけ（\n）の改行は改行にならずに前後の行がつながる。例外のメッセージには \n で
    /// 行を分けたものがある（日本語化データの不足の「…展開し直してください。\n不足: …」など）ので、以前は失敗の行（「エラー（日本語化）: …」）が 1 つの段落に
    /// つながり、不足の一覧が横に流れて読みにくかった（同じ文のダイアログは \n で改行するので正しく出ていた。実機の exe だけの起動の場面で確かめた）。
    /// ログのファイル（AppLog）には今までどおり元の文のまま書く。
    /// </remarks>
    /// <param name="line">ログに出す文（改行を含んでよい）。</param>
    public static string ToLogBoxText(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.ReplaceLineEndings("\r\n") + "\r\n";
    }
}
