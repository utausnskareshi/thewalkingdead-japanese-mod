using System.Text;

namespace TwdJp.Core.Translation;

/// <summary>
/// 人や開発用の道具が書く UTF-8 のテキストファイル（訳文ファイル・speakers.json・用語集・人物設定・開発用 CLI の入力など）を、
/// 厳密な UTF-8 として読む。不正なバイト列を置換文字（U+FFFD）に化けさせず、パスの入った例外にする。
/// </summary>
/// <remarks>
/// <para>
/// Encoding.UTF8 は不正なバイト列を置換文字（U+FFFD）に黙って置き換える。訳文ファイルが Shift_JIS などで保存し直されると、
/// 日本語は化けても原文のハッシュとタグ（ASCII）は壊れないので、化けた字幕が警告なしでゲームに入ってしまう。
/// 用語集・人物設定も同じで、化けた訳語のまま読まれると translation-check が正しく訳した行にも「訳語が無い」を出し、
/// 作業票にも化けた訳語が載る（敵対的検証 translation_data-03）。
/// landb の文字列（LandbStringCodec）と同じく「置換文字で黙って化けさせない」方針にそろえる。
/// </para>
/// <para>
/// 以前は訳文フォルダの読み込み（<see cref="TranslationRepository"/>）の中の private の関数だったが、用語集・人物設定の読み込みと
/// 開発用 CLI（translation-import の入力など）からも同じ読み方で読めるよう、ここに置いた（敵対的検証 translation_data-03）。
/// </para>
/// </remarks>
public static class StrictUtf8File
{
    /// <summary>
    /// 厳密な UTF-8（不正なバイト列で例外にする。BOM の有無にかかわらず厳密に読む）。読み込み専用。
    /// </summary>
    /// <remarks>
    /// <para>
    /// preamble（BOM の EF BB BF）を持たせる（encoderShouldEmitUTF8Identifier: true）のは、BOM 付きのファイルでも厳密なまま読むため。
    /// File.ReadAllText は BOM の検出付きの StreamReader で読む。StreamReader は、先頭が渡した encoding の preamble と一致すれば
    /// それを読み飛ばし、BOM の検出をやめてこの encoding のまま解読する。preamble が空（false）だとこの照合が働かず、
    /// BOM の検出で Encoding.UTF8（置換）の decoder に替わるため、BOM 付きのファイルの中の不正なバイト列が例外にならず
    /// U+FFFD に化けて読まれていた（regress translation-r01）。
    /// UTF-16・UTF-32 の BOM で始まるファイルは、今までどおり BOM の検出でその文字コードとして読む（中身が正しければ読める）。
    /// </para>
    /// <para>
    /// 書き出しに使うと BOM が付くので、書き出しには使わない（使うのは <see cref="ReadAllText"/> だけ。訳文ファイルは開発用 CLI が BOM 無しで書く）。
    /// </para>
    /// </remarks>
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);

    /// <summary>
    /// ファイルを厳密な UTF-8 として読む。先頭の UTF-8 の BOM は読み飛ばし、BOM 付きでも中の不正なバイト列は例外にする（<see cref="StrictUtf8"/> の注）。
    /// </summary>
    /// <param name="path">読むファイルのパス。</param>
    /// <returns>ファイルの中身（BOM を除く）。</returns>
    /// <exception cref="InvalidDataException">
    /// UTF-8 として不正なバイト列がある（Shift_JIS などで保存し直された。BOM 付きのファイルを含む）。メッセージにパスが入る。
    /// </exception>
    /// <exception cref="IOException">ファイルが無い・読めないなど（File.ReadAllText と同じ）。</exception>
    public static string ReadAllText(string path)
    {
        try
        {
            return File.ReadAllText(path, StrictUtf8);
        }
        catch (DecoderFallbackException ex)
        {
            // DecoderFallbackException（ArgumentException の派生）のままだと「Unable to translate bytes …」だけでファイルも原因も分からない
            throw new InvalidDataException(
                $"UTF-8 で保存されていません（Shift_JIS など別の文字コードで保存し直された可能性があります）: {path}", ex);
        }
    }
}
