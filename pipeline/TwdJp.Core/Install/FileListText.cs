namespace TwdJp.Core.Install;

/// <summary>
/// 確認・知らせのダイアログに出すファイル名の一覧の文（多いときは先頭だけを出して残りの本数を添える。decisions.md の W7。gui-x01）。
/// </summary>
/// <remarks>
/// GUI の「残ったファイルを削除する」の確認と、元に戻すの「削除しなかったファイル」の知らせは、名前を改行でつないでメッセージボックスに出す。
/// 日本語化の配置の途中で落ちた後や記録だけが消えた後は、残りが最大 73 本（ttarch2 36・resdesc 36・一時ファイル）になり、
/// ダイアログが画面の作業領域より高くなって「はい」「いいえ」が画面の外に出ていた。そこで先頭の <see cref="DefaultMax"/> 本だけを出し、
/// 残りは「…ほか n 本（すべての名前はログにあります）」とまとめる。呼び出し側は、すべての名前をログに出しておくこと。
/// 画面（WinForms）に依らずに確かめられるよう、Core に置く。
/// </remarks>
public static class FileListText
{
    /// <summary>ダイアログに名前を出す最大の本数。</summary>
    public const int DefaultMax = 10;

    /// <summary>
    /// 名前を 1 行に 1 つずつ並べた文を返す。<paramref name="max"/> 本を超えるときは、先頭の <paramref name="max"/> 本の後に
    /// 「…ほか n 本（すべての名前はログにあります）」の行を足す（n は出さなかった本数）。名前が無ければ空文字列。
    /// </summary>
    /// <param name="names">ファイル名（並びの順のまま出す）。</param>
    /// <param name="max">名前を出す最大の本数（1 以上）。</param>
    /// <exception cref="ArgumentNullException"><paramref name="names"/> が null の場合。</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="max"/> が 1 未満の場合。</exception>
    public static string Format(IReadOnlyList<string> names, int max = DefaultMax)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
        if (names.Count <= max)
        {
            return string.Join("\n", names);
        }
        return string.Join("\n", names.Take(max)) + $"\n…ほか {names.Count - max} 本（すべての名前はログにあります）";
    }
}
