namespace TwdJp.Core.Install;

/// <summary>
/// 日本語化の状態（<see cref="ModState"/>）を、利用者向けの文に入れる日本語の名前にする（ローカル環境の全テスト L2）。画面に依らない。
/// </summary>
/// <remarks>
/// 以前は配置を拒む文（「日本語化の状態が「未適用」ではないため配置できません（現在: …）。」）に列挙の名前（Installed など）をそのまま入れていたので、
/// GUI のダイアログと開発用 CLI のエラーの行に英語の名前が出ていた（実機の試験で「（現在: Installed）」を見た）。
/// 名前は GUI の状態の欄（MainForm の ApplyStatusToView）と合う言い方にする（持ち主の決定 L2）。文の中に入るので、Leftover は「…状態」で終える。
/// 開発用 CLI の status の「状態: NotInstalled」などの行は、試験のスクリプトと CLI の試しの基準がその形を読むので、この名前を使わない。
/// </remarks>
public static class ModStateText
{
    /// <summary>状態の日本語の名前（例: Installed →「日本語化済み」）。</summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// 列挙に無い値の場合（状態を足したのにここで名前を決めていない、という作りの誤り。英語の名前で黙って出さずに知らせる）。
    /// </exception>
    public static string Name(ModState state) => state switch
    {
        ModState.NotInstalled => "未適用",
        ModState.Installed => "日本語化済み",
        ModState.Damaged => "日本語化済み（一部のファイルが欠けているか変更されています）",
        ModState.Leftover => "日本語化のファイルが記録なしで残っている状態",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, $"日本語の名前を決めていない状態です: {state}"),
    };
}
