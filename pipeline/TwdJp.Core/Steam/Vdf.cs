using System.Collections.Immutable;
using System.Text;

namespace TwdJp.Core.Steam;

/// <summary>Valve KeyValues（.vdf / .acf）のノード。</summary>
public abstract record VdfNode;

/// <summary>文字列値。</summary>
public sealed record VdfValue(string Value) : VdfNode;

/// <summary>キーと子ノードの並び（キーの重複を許し、出現順を保つ）。</summary>
public sealed record VdfObject(ImmutableArray<KeyValuePair<string, VdfNode>> Children) : VdfNode
{
    /// <summary>キー（大文字小文字を区別しない）に一致する最初の子。</summary>
    public VdfNode? this[string key] =>
        Children.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>キーに一致する文字列値。無い・文字列でない場合は null。</summary>
    public string? GetString(string key) => (this[key] as VdfValue)?.Value;

    /// <summary>キーに一致するオブジェクト。無い・オブジェクトでない場合は null。</summary>
    public VdfObject? GetObject(string key) => this[key] as VdfObject;
}

/// <summary>
/// Valve KeyValues テキスト形式の最小限のパーサー（libraryfolders.vdf / appmanifest_*.acf 用）。
/// </summary>
/// <remarks>
/// 対応: ダブルクォート文字列（\\ \" \n \t のエスケープ）、クォートなしトークン、{ }、// コメント。
/// 戻り値はファイル全体を表す無名のオブジェクト（最上位キーが子になる）。
/// </remarks>
public static class Vdf
{
    /// <exception cref="FormatException">括弧の対応が取れない・入れ子が深すぎる（64 段を超える）等、構文が不正な場合。</exception>
    public static VdfObject Parse(string text)
    {
        var tokens = Tokenize(text).ToList();
        int pos = 0;
        var root = ParseObjectBody(tokens, ref pos, topLevel: true, depth: 0);
        return root;
    }

    /// <summary>
    /// 入れ子のオブジェクトの深さの上限（敵対的検証 game_detect-02）。
    /// </summary>
    /// <remarks>
    /// <see cref="ParseObjectBody"/> は { ごとに自分を再帰で呼ぶので、深さを数えないと、キーと { を数千回繰り返しただけのファイル
    /// （6 KB ほど）でスタックが尽き、StackOverflow でプロセスごと落ちる。StackOverflow は catch できないので、壊れた管理ファイルを
    /// NotFound にする GameLocator の守り（core_game-01）も GUI の catch も効かず、GUI は起動のたびに知らせなしに落ちていた。
    /// Steam が書く libraryfolders.vdf・appmanifest の入れ子は 3〜4 段なので、64 段で十分に余裕がある。超えたら FormatException にして、
    /// ほかの構文の誤りと同じ道（GameLocator の NotFound・開発用 CLI のエラー）で知らせる。
    /// </remarks>
    private const int MaxNestingDepth = 64;

    private enum TokenKind { String, Open, Close }

    private readonly record struct Token(TokenKind Kind, string Text, int Offset);

    /// <param name="depth">このオブジェクトの入れ子の深さ（ファイル全体を表す最上位が 0）。</param>
    private static VdfObject ParseObjectBody(List<Token> tokens, ref int pos, bool topLevel, int depth)
    {
        var children = ImmutableArray.CreateBuilder<KeyValuePair<string, VdfNode>>();
        while (pos < tokens.Count)
        {
            var token = tokens[pos];
            if (token.Kind == TokenKind.Close)
            {
                if (topLevel)
                {
                    throw new FormatException($"対応する {{ の無い }} があります (offset {token.Offset})");
                }
                pos++;
                return new VdfObject(children.ToImmutable());
            }
            if (token.Kind != TokenKind.String)
            {
                throw new FormatException($"キーが必要な位置に {{ があります (offset {token.Offset})");
            }
            pos++;
            if (pos >= tokens.Count)
            {
                throw new FormatException($"キー \"{token.Text}\" の値がありません");
            }

            var next = tokens[pos];
            if (next.Kind == TokenKind.Open)
            {
                // 再帰する前に深さを確かめる（上の MaxNestingDepth の remarks。子は depth + 1 段目になる）
                if (depth >= MaxNestingDepth)
                {
                    throw new FormatException($"入れ子が深すぎます (offset {next.Offset})");
                }
                pos++;
                children.Add(new(token.Text, ParseObjectBody(tokens, ref pos, topLevel: false, depth + 1)));
            }
            else if (next.Kind == TokenKind.String)
            {
                pos++;
                children.Add(new(token.Text, new VdfValue(next.Text)));
            }
            else
            {
                throw new FormatException($"キー \"{token.Text}\" の値が不正です (offset {next.Offset})");
            }
        }

        if (!topLevel)
        {
            throw new FormatException("閉じ括弧 } が足りません");
        }
        return new VdfObject(children.ToImmutable());
    }

    private static IEnumerable<Token> Tokenize(string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                // 行末までコメント
                while (i < text.Length && text[i] != '\n')
                {
                    i++;
                }
            }
            else if (c == '{')
            {
                yield return new Token(TokenKind.Open, "{", i++);
            }
            else if (c == '}')
            {
                yield return new Token(TokenKind.Close, "}", i++);
            }
            else if (c == '"')
            {
                int start = i++;
                var sb = new StringBuilder();
                while (true)
                {
                    if (i >= text.Length)
                    {
                        throw new FormatException($"文字列が閉じられていません (offset {start})");
                    }
                    char d = text[i++];
                    if (d == '"')
                    {
                        break;
                    }
                    if (d == '\\' && i < text.Length)
                    {
                        char e = text[i++];
                        sb.Append(e switch { 'n' => '\n', 't' => '\t', _ => e });
                    }
                    else
                    {
                        sb.Append(d);
                    }
                }
                yield return new Token(TokenKind.String, sb.ToString(), start);
            }
            else
            {
                int start = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not '{' and not '}' and not '"')
                {
                    i++;
                }
                yield return new Token(TokenKind.String, text[start..i], start);
            }
        }
    }
}
