using System.Collections.Immutable;

namespace TwdJp.Pipeline;

/// <summary>コマンドライン引数の誤り。</summary>
/// <remarks>
/// 引数の誤りと分かった元の例外（例: extract-english の --out の中の読めないフォルダの UnauthorizedAccessException）があれば
/// <paramref name="innerException"/> に残す（cli-r03）。表示は Program の catch がメッセージと使い方だけを出す。
/// </remarks>
/// <param name="message">利用者に見せる日本語の説明。</param>
/// <param name="innerException">原因の例外（無ければ null）。</param>
internal sealed class UsageException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>
/// 解析済みのコマンドライン引数（位置引数と "--名前 値" 形式のオプション）。
/// </summary>
/// <param name="Positional">位置引数。</param>
/// <param name="Options">オプション（名前は先頭の "--" を除いたもの）。</param>
internal sealed record CommandArgs(ImmutableArray<string> Positional, ImmutableDictionary<string, string> Options)
{
    /// <summary>
    /// 引数列を解析する。"--名前" の直後は必ず値として扱う（フラグ単独のオプションは使わない）。
    /// </summary>
    /// <remarks>
    /// オプションの値と位置引数が空・空白だけなら、どのオプション（何番目の位置引数）かを示した使い方の誤りにする（敵対的検証 cli-05）。
    /// 以前はそのまま受け取ったので、空のパスは .NET の英語のメッセージ（The path is empty. (Parameter 'path') など。使い方も出ない）になり、
    /// 空の --set・--player は何もしないまま「0 件」の終了コード 0 になっていた（シェル変数が空のまま渡したなど）。どのコマンドの値にも、
    /// 空・空白だけで意味のあるものは無い（--mark-others の目印・--name の表示名なども、空白だけでは見分けられない）。
    /// 空白を含む値（前後の空白も）・記号だけの値はそのまま受け取る。値の中の二重引用符（cmd.exe で "…\" と打つと後ろのオプションを飲み込む形）は
    /// 確かめない（振り分けのメモどおり。パスでない値に入れる正しい使い方まで止めないため）。
    /// </remarks>
    /// <exception cref="UsageException">値の欠けたオプション・重複したオプション・空や空白だけの値・空や空白だけの位置引数がある場合。</exception>
    public static CommandArgs Parse(IReadOnlyList<string> args)
    {
        var positional = ImmutableArray.CreateBuilder<string>();
        var options = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                string name = args[i][2..];
                if (i + 1 >= args.Count)
                {
                    throw new UsageException($"オプション --{name} に値がありません");
                }
                string value = args[++i];
                if (string.IsNullOrWhiteSpace(value))
                {
                    throw new UsageException($"オプション --{name} の値が{DescribeBlank(value)}です");
                }
                if (!options.TryAdd(name, value))
                {
                    throw new UsageException($"オプション --{name} が重複しています");
                }
            }
            else
            {
                if (string.IsNullOrWhiteSpace(args[i]))
                {
                    throw new UsageException($"{positional.Count + 1} 番目の位置引数が{DescribeBlank(args[i])}です");
                }
                positional.Add(args[i]);
            }
        }
        return new CommandArgs(positional.ToImmutable(), options.ToImmutable());
    }

    /// <summary>空・空白だけの値の言い方（メッセージ用）: 長さ 0 なら「空」、空白（全角の空白・タブを含む）だけなら「空白だけ」。</summary>
    private static string DescribeBlank(string value) => value.Length == 0 ? "空" : "空白だけ";

    /// <summary>位置引数の個数を検証する。</summary>
    public CommandArgs RequirePositional(int min, int max)
    {
        if (Positional.Length < min || Positional.Length > max)
        {
            throw new UsageException($"位置引数の数が不正です（{Positional.Length} 個）");
        }
        return this;
    }

    /// <summary>
    /// コマンドが受け付けない（知らない）オプション名があれば例外にする（名前の比べ方は <see cref="Options"/> と同じく大文字小文字を問わない）。
    /// </summary>
    /// <remarks>
    /// 各コマンドは使う名前だけを <see cref="Required"/> / <see cref="Optional"/> で読むので、以前は知らない名前が黙って捨てられ、
    /// 任意のオプションの綴りを違えると既定の動き（--stauts なら状態は「手直し」、--sets なら全基セット）で最後まで進んでいた（cli-06）。
    /// 受け付ける名前の一覧は <see cref="CommandCatalog"/> の表に、各コマンドが実際に読む名前を並べたもの。
    /// </remarks>
    /// <param name="known">このコマンドが受け付けるオプション名（先頭の "--" を除いたもの）。</param>
    /// <exception cref="UsageException">知らないオプション名がある場合（すべての名前を示す）。</exception>
    public CommandArgs RequireKnownOptions(IEnumerable<string> known)
    {
        var accepted = known.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unknown = Options.Keys.Where(name => !accepted.Contains(name)).Order(StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
        {
            throw new UsageException("知らないオプションです: " + string.Join(" ", unknown.Select(name => "--" + name))
                + (accepted.Count == 0 ? "（このコマンドにオプションはありません）" : ""));
        }
        return this;
    }

    /// <summary>必須オプションを取得する。</summary>
    public string Required(string name) =>
        Options.TryGetValue(name, out var value) ? value : throw new UsageException($"--{name} が必要です");

    /// <summary>任意オプションを取得する。</summary>
    public string? Optional(string name) => Options.GetValueOrDefault(name);
}
