using System.Globalization;
using System.Text;

namespace TwdJp.Pipeline;

/// <summary>
/// フォントのサブセット化に使う文字集合。
/// </summary>
internal static class Charsets
{
    /// <summary>
    /// 下の範囲から入るが、配布するフォント（Noto Sans CJK JP 2.004 の Regular・Bold）に字形が無い文字（私用領域を除く 55 字）。
    /// 範囲（先頭・末尾を含む）で並べる。
    /// </summary>
    /// <remarks>
    /// build\fonts のサブセット（Regular・Bold）と元の Noto Sans CJK JP の cmap を fontTools で比べて確かめた一覧（cli-10）:
    /// Š š Ÿ Ž ž（Windows-1252 の記号の範囲から）、ˆ ˜、一般句読点のうち U+2017・U+201B・U+201F・U+2023・U+2024・
    /// U+2028〜U+202F（行・段落の区切り、双方向の書式文字、狭い改行なしの空白）・U+2031・U+2034・U+2036〜U+2038・U+203D〜U+2041・
    /// U+2043〜U+2046・U+204A〜U+2050・U+2052〜U+205E、CP932 の ≒（U+2252）。
    /// 書式文字（UnicodeCategory.Format）をまとめて除く形にはしていない: ソフトハイフン（U+00AD）は書式文字だがフォントに字形があり、
    /// 除くと配布するフォントのサブセット（cmap）が変わるため。
    /// </remarks>
    private static readonly (char First, char Last)[] NotInFont =
    [
        ('\u0160', '\u0161'), ('\u0178', '\u0178'), ('\u017D', '\u017E'), ('\u02C6', '\u02C6'), ('\u02DC', '\u02DC'),
        ('\u2017', '\u2017'), ('\u201B', '\u201B'), ('\u201F', '\u201F'), ('\u2023', '\u2024'), ('\u2028', '\u202F'),
        ('\u2031', '\u2031'), ('\u2034', '\u2034'), ('\u2036', '\u2038'), ('\u203D', '\u2041'), ('\u2043', '\u2046'),
        ('\u204A', '\u2050'), ('\u2052', '\u205E'), ('\u2252', '\u2252'),
    ];

    /// <summary>
    /// 日本語表示に必要な文字集合を作る（重複なし・コードポイント順）。フォントのサブセット化（build-fonts.ps1）と、
    /// 訳文の「フォントで表示できる文字」の検査（translation-check・translation-verify・review-import）の両方に使う。
    /// </summary>
    /// <remarks>
    /// 内訳:
    /// - ASCII 印字可能文字（U+0020–U+007E）
    /// - Latin-1 補助の印字可能文字（U+00A0–U+00FF。英語原文に残る "©" や人名のアクセント付き文字）
    /// - Windows-1252 の 0x80–0x9F にある記号（’ “ ” … – — ™ € 等。英語原文の引用符類）
    /// - 一般句読点（U+2010–U+205E）
    /// - CP932（Shift_JIS の Windows 拡張）で表せる全文字
    ///   = JIS X 0208（第 1・第 2 水準漢字、かな、全角記号）＋ NEC 特殊文字（①, ㈱ 等）＋ IBM 拡張漢字＋半角カナ
    ///   （CP932 の外字領域（先行バイト 0xF0–0xF9）は私用領域 U+E000–U+E757 に対応するが、下のとおり除く）
    /// このうち、配布するフォントに字形が無い文字は除く（cli-10）:
    /// - 私用領域（UnicodeCategory.PrivateUse。CP932 の外字領域から入る 1,880 字。Noto Sans CJK JP には字形が無い）
    /// - <see cref="NotInFont"/> の 55 字
    /// 以前はこれらを含めたまま（9,529 字）「サブセット化の段階で自然に除外される」としていたが、同じ集合を表示できる文字の検査にも使うため、
    /// 「≒」や「Š」を書いた訳文が検査を通り、ゲームでは字形が無く欠けていた。除いた後の集合（7,594 字）でサブセット化しても、
    /// できるフォントは以前と同じ（除いた文字はもともとフォントに無いため。SHA-256 の一致で確かめた）。
    /// </remarks>
    public static string JapaneseDisplaySet()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var cp932 = Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        var cp1252 = Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

        var ascii = Enumerable.Range(0x20, 0x7F - 0x20).Select(c => (char)c);
        var latin1 = Enumerable.Range(0xA0, 0x100 - 0xA0).Select(c => (char)c);
        var cp1252Symbols = Enumerable.Range(0x80, 0x20).SelectMany(b => TryDecode(cp1252, [(byte)b]));
        var punctuation = Enumerable.Range(0x2010, 0x205F - 0x2010).Select(c => (char)c);

        // CP932 の 1 バイト文字（半角カナ 0xA1–0xDF）と 2 バイト文字（先行バイト 0x81–0x9F, 0xE0–0xFC）
        var halfwidthKana = Enumerable.Range(0xA1, 0xDF - 0xA1 + 1).SelectMany(b => TryDecode(cp932, [(byte)b]));
        var leadBytes = Enumerable.Range(0x81, 0x9F - 0x81 + 1).Concat(Enumerable.Range(0xE0, 0xFC - 0xE0 + 1));
        var trailBytes = Enumerable.Range(0x40, 0xFC - 0x40 + 1).Where(t => t != 0x7F);
        var doubleByte = leadBytes.SelectMany(l => trailBytes.SelectMany(t => TryDecode(cp932, [(byte)l, (byte)t])));

        var all = ascii.Concat(latin1).Concat(cp1252Symbols).Concat(punctuation)
            .Concat(halfwidthKana).Concat(doubleByte)
            .Where(c => !char.IsControl(c) && !char.IsSurrogate(c) && c != '�')
            // フォントに字形が無い文字（CP932 の外字＝私用領域と、NotInFont の 55 字）は、表示できる文字の検査を通さないよう除く
            .Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.PrivateUse && !IsNotInFont(c))
            .Distinct()
            .Order();
        return string.Concat(all);
    }

    /// <summary>配布するフォントに字形が無いと分かっている文字（<see cref="NotInFont"/>）か。</summary>
    private static bool IsNotInFont(char c) => NotInFont.Any(range => c >= range.First && c <= range.Last);

    /// <summary>
    /// バイト列を 1 文字に復号できればその文字を返す。未定義コードなら空。
    /// </summary>
    private static IEnumerable<char> TryDecode(Encoding encoding, byte[] bytes)
    {
        string s;
        try
        {
            s = encoding.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // 未定義のコードポイント（CP932 の空き領域など）は対象外
            return [];
        }
        return s.Length == 1 ? [s[0]] : [];
    }
}
