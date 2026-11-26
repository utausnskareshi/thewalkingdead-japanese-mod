using System.Text;

namespace TwdJp.Formats.Landb;

/// <summary>
/// landb 内の文字列の格納エンコーディング。
/// </summary>
public enum LandbTextEncoding
{
    /// <summary>UTF-8（大半の文字列と、中国語版など多言語の文字列）。</summary>
    Utf8,

    /// <summary>
    /// Windows-1252。旧来の英語テキストの一部（"©" を含むクレジット等）が UTF-8 ではなくこの形式で入っている。
    /// </summary>
    Windows1252,
}

/// <summary>
/// landb の文字列（話者名・本文）。元のバイト列へ正確に戻せるよう、値と格納エンコーディングを組で持つ。
/// </summary>
/// <param name="Value">文字列の値。</param>
/// <param name="Encoding">格納時のエンコーディング。翻訳文は常に <see cref="LandbTextEncoding.Utf8"/>。</param>
public readonly record struct LandbString(string Value, LandbTextEncoding Encoding)
{
    /// <summary>UTF-8 で格納する文字列を作る（翻訳文はこれを使う）。</summary>
    public static LandbString Utf8(string value) => new(value, LandbTextEncoding.Utf8);

    public override string ToString() => Value;
}

/// <summary>
/// <see cref="LandbString"/> とバイト列の相互変換。
/// </summary>
internal static class LandbStringCodec
{
    /// <summary>不正な UTF-8 を例外にするエンコーディング（置換文字で黙って化けさせない）。</summary>
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Windows-1252（コードページ 1252）。.NET ではプロバイダ登録が必要。</summary>
    private static readonly Encoding Windows1252 = CreateWindows1252();

    /// <summary>
    /// バイト列を文字列に変換する。UTF-8 として正しければ UTF-8、そうでなければ Windows-1252 として解釈する。
    /// </summary>
    /// <remarks>
    /// .NET（CodePagesEncodingProvider）の Windows-1252 は 0x00〜0xFF のすべてを 1 文字に対応させ、元のバイトに戻せる
    /// （1252 で未定義の 0x81・0x8D・0x8F・0x90・0x9D も U+0081 などの C1 制御文字になる）。
    /// そのため UTF-8 として不正な列は、壊れたデータでも他の文字コード（Shift_JIS など）の列でも、すべて Windows-1252 として読まれ、
    /// ここでは弾かれない（書き戻すと元のバイト列に戻るので、出力は壊れない）。
    /// 再エンコードして元のバイト列に戻るかの確認と下の例外は、変換表が変わって 1 対 1 でなくなったときのための保険で、
    /// 今の .NET では通らない。
    /// </remarks>
    /// <exception cref="FormatException">
    /// Windows-1252 として解釈できない、または元のバイト列に戻らない場合（変換表が変わったときのための保険。今の .NET では起きない）。
    /// </exception>
    public static LandbString Decode(ReadOnlySpan<byte> bytes, string what)
    {
        try
        {
            return new LandbString(StrictUtf8.GetString(bytes), LandbTextEncoding.Utf8);
        }
        catch (DecoderFallbackException)
        {
            // UTF-8 として不正 → Windows-1252 を試す（下で可逆性を検証する）
        }

        try
        {
            string value = Windows1252.GetString(bytes);
            if (Windows1252.GetBytes(value).AsSpan().SequenceEqual(bytes))
            {
                return new LandbString(value, LandbTextEncoding.Windows1252);
            }
        }
        catch (Exception ex) when (ex is DecoderFallbackException or EncoderFallbackException)
        {
            throw new FormatException($"{what}: UTF-8 でも Windows-1252 でも解釈できないバイト列です", ex);
        }
        throw new FormatException($"{what}: Windows-1252 として解釈すると元のバイト列に戻りません");
    }

    /// <summary>
    /// 文字列を格納エンコーディングでバイト列にする。
    /// </summary>
    /// <exception cref="ArgumentException">Windows-1252 で表現できない文字を含む場合。</exception>
    public static byte[] Encode(LandbString text)
    {
        if (text.Encoding == LandbTextEncoding.Utf8)
        {
            return StrictUtf8.GetBytes(text.Value);
        }

        try
        {
            return Windows1252.GetBytes(text.Value);
        }
        catch (EncoderFallbackException ex)
        {
            throw new ArgumentException(
                $"Windows-1252 で表現できない文字を含みます。翻訳文は LandbString.Utf8 で作成してください: \"{text.Value}\"", ex);
        }
    }

    private static Encoding CreateWindows1252()
    {
        // コードページ系エンコーディングの登録（プロセス全体で 1 回。複数回呼んでも無害）
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }
}
