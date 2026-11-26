using System.Buffers.Binary;
using System.Text;

namespace TwdJp.Formats.Fonts;

/// <summary>
/// OpenType / TrueType（および TTC の先頭フォント）から、行の高さ計算に必要な値だけを読む。
/// </summary>
/// <param name="UnitsPerEm">head.unitsPerEm。</param>
/// <param name="Ascender">hhea.ascender（正の値）。</param>
/// <param name="Descender">hhea.descender（通常は負の値）。</param>
/// <param name="LineGap">hhea.lineGap。</param>
public sealed record SfntMetrics(int UnitsPerEm, int Ascender, int Descender, int LineGap)
{
    /// <summary>
    /// 1 ポイントあたりの行の高さ（em 単位）。Telltale の mHeight = これ × mBasePointSize。
    /// </summary>
    /// <remarks>
    /// 公式中国語版の .font で検証済み:
    /// Noto Sans CJK SC (upm 1000, asc 1160, desc -320) × 50pt → mHeight 74, mBase 58。
    /// Microsoft YaHei (upm 2048, asc 2167, desc -536) × 30pt → mHeight 39.5947, mBase 31.7432。
    /// </remarks>
    public double HeightPerPoint => (double)(Ascender - Descender + LineGap) / UnitsPerEm;

    /// <summary>1 ポイントあたりのベースライン位置（行の上端から）。Telltale の mBase = これ × mBasePointSize。</summary>
    public double BasePerPoint => (double)Ascender / UnitsPerEm;
}

/// <summary>
/// SFNT（OTF/TTF/TTC）のテーブルディレクトリを読む最小限のリーダー。
/// </summary>
public static class SfntReader
{
    /// <summary>
    /// 先頭 4 バイトからフォント形式を判定する。対応外なら null。
    /// </summary>
    public static string? DetectKind(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            return null;
        }
        uint tag = BinaryPrimitives.ReadUInt32BigEndian(data);
        return tag switch
        {
            0x4F54544F => "OTF/CFF",   // 'OTTO'
            0x00010000 => "TTF",
            0x74727565 => "TTF",       // 'true'（旧 Mac 形式）
            0x74746366 => "TTC",       // 'ttcf'
            _ => null,
        };
    }

    /// <summary>
    /// SFNT（OTF/TTF/TTC）の構造を確かめる（敵対的検証 formats_other-01・決めること A3）。壊れていれば FormatException。
    /// </summary>
    /// <remarks>
    /// 以前は形式の判定（<see cref="DetectKind"/>。先頭 4 バイト）しか無く、途中で切れたフォント・中身の欠けたフォントを見分けられなかったので、
    /// 日本語化の生成（ModBuilder → TelltaleFontCodec.Create）が、テーブルがデータの外を指す読めないフォントを警告なしで .font に埋め込んでいた。
    /// <see cref="ReadMetrics"/> も head・hhea の位置しか見ないので、末尾だけが欠けたフォントや TTC のフォント数 0 を通す。確かめること:
    /// <list type="bullet">
    /// <item>形式が分かる（先頭 4 バイト）。</item>
    /// <item>TTC は、フォント数（numFonts）が 1 以上で、オフセット表がデータの中にあり、フォント数が上限（<see cref="MaxTtcFonts"/>。256）以下であること。
    /// オフセット表のすべてのフォント（Create は TTC を丸ごと埋め込む）を、次のとおり確かめる（同じオフセットのフォントは 1 回だけ。敵対的検証 formats-r02）。</item>
    /// <item>各フォントは、オフセット表（12 バイト）がデータの中にあり、テーブル数（numTables）が 1 以上で、テーブル記録表がデータの中にあり、
    /// すべてのテーブル記録の offset + length（u32 どうしの和があふれないよう long で計算する）がデータの長さ以下で、head と hhea のテーブルがあること。</item>
    /// </list>
    /// テーブルの中身（チェックサム・各テーブルの形）は見ない。同梱のフォント・ゲームのベクターの .font が埋め込むフォント・Windows のフォントを
    /// 誤って拒まないことを確かめている。
    /// </remarks>
    /// <exception cref="FormatException">構造が壊れている場合（どのフォントの・どの欄か・値とファイルの長さ）。</exception>
    public static void Validate(ReadOnlySpan<byte> data)
    {
        string kind = DetectKind(data) ?? throw new FormatException("OTF/TTF/TTC ではありません（先頭 4 バイトが不明）");
        if (kind != "TTC")
        {
            ValidateFont(data, 0, "フォント");
            return;
        }

        // TTC のヘッダ: 'ttcf'（4）・版（4）・フォント数 numFonts（u32）・オフセット表（u32 × numFonts）
        uint numFonts = ReadU32(data, 8, "TTC のフォント数");
        if (numFonts == 0)
        {
            throw new FormatException("TTC のフォント数が 0 です");
        }
        // 表の終わりは long で計算する（numFonts が大きいと int の 4 × numFonts があふれるため）。表がデータの中にあれば、下の int の計算はあふれない
        if (12L + 4L * numFonts > data.Length)
        {
            throw new FormatException($"TTC のオフセット表がデータの外まで続きます（フォント数 {numFonts}、ファイルの長さ {data.Length} バイト）");
        }
        // フォント数の上限（敵対的検証 formats-r02）。表の範囲の検査の後に置く（表がデータの外まで続く TTC は、今までどおり上の知らせにする）
        if (numFonts > MaxTtcFonts)
        {
            throw new FormatException($"TTC のフォント数 {numFonts} が多すぎます（上限 {MaxTtcFonts}）");
        }
        // 同じオフセットを指すフォントは 1 回だけ確かめる（敵対的検証 formats-r02。同じテーブル記録表を何度も読み直さない）
        var validatedOffsets = new HashSet<int>();
        for (int i = 0; i < numFonts; i++)
        {
            int offset = ReadOffset(data, 12 + 4 * i, $"TTC の {i} 番目のフォントのオフセット");
            if (validatedOffsets.Add(offset))
            {
                ValidateFont(data, offset, $"TTC の {i} 番目のフォント");
            }
        }
    }

    /// <summary>
    /// <see cref="Validate"/> が受け付ける TTC のフォント数（numFonts）の上限（敵対的検証 formats-r02）。
    /// </summary>
    /// <remarks>
    /// 以前は上限が無く、オフセット表のすべてのフォントについてテーブル記録表（最大 65,535 件）を読み直していたので、同じフォントを何万回も指す
    /// 細工した TTC（約 1 MB）では、検査の時間がフォント数 × テーブル数に比例して 1 回に十数秒かかった。日本語化の生成（ModBuilder）は、
    /// 書体ごとの検査（ReadFaces）の後に、枠ごとの <see cref="TelltaleFontCodec.Create"/> で同じバイト列を確かめ直すので、生成が数分〜数時間止まり、
    /// その間 GUI は処理中のまま閉じられなかった（配布データのフォントの差し替えで細工したフォントを置かれた場合）。
    /// 本物の TTC のフォント数は数個（Windows のフォントで最大 6）なので、256 は十分に大きい。上限と、同じオフセットを 1 回だけ確かめることで、
    /// 1 回の検査で読む記録は最悪でも 256 × 65,535 件（およそ 1,700 万件・0.2 秒ほど）に収まり、枠ごとの確かめ直しも数秒で終わる。
    /// </remarks>
    private const int MaxTtcFonts = 256;

    /// <summary>
    /// <paramref name="offset"/> から始まる 1 つのフォント（オフセット表とテーブル記録表）の構造を確かめる（<see cref="Validate"/> の 3 つ目の項目）。
    /// </summary>
    /// <param name="what">メッセージに出すフォントの名前（「フォント」「TTC の 0 番目のフォント」）。</param>
    private static void ValidateFont(ReadOnlySpan<byte> data, int offset, string what)
    {
        // オフセット表: sfntVersion（4）・numTables（2）・searchRange・entrySelector・rangeShift（各 2）
        Slice(data, offset, 12, $"{what}のオフセット表");
        int numTables = ReadU16(data, offset + 4, $"{what}のテーブル数");
        if (numTables == 0)
        {
            throw new FormatException($"{what}のテーブル数が 0 です");
        }
        // テーブル記録（各 16 バイト: タグ・チェックサム・オフセット・長さ）の表の終わり。offset は 0 以上 int.MaxValue 以下なので long で足す
        if ((long)offset + 12 + 16L * numTables > data.Length)
        {
            throw new FormatException(
                $"{what}のテーブル記録表がデータの外まで続きます（テーブル数 {numTables}、ファイルの長さ {data.Length} バイト）");
        }

        bool hasHead = false, hasHhea = false;
        for (int i = 0; i < numTables; i++)
        {
            // 表の終わりがデータの中なので、記録の位置（int）はあふれない
            int record = offset + 12 + 16 * i;
            string tag = PrintableTag(data.Slice(record, 4));
            uint tableOffset = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(record + 8, 4));
            uint tableLength = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(record + 12, 4));
            // u32 どうしの和は uint ではあふれて小さくなりうる（0xFFFFFFF0 + 0x20 = 0x10）ので、long で比べる
            if ((long)tableOffset + tableLength > data.Length)
            {
                throw new FormatException(
                    $"{what}の {tag} テーブルがデータの外を指しています（offset {tableOffset}、長さ {tableLength}、ファイルの長さ {data.Length} バイト）");
            }
            hasHead |= tag == "head";
            hasHhea |= tag == "hhea";
        }
        if (!hasHead || !hasHhea)
        {
            throw new FormatException($"{what}に head または hhea テーブルがありません");
        }
    }

    /// <summary>テーブルのタグ（4 バイト）を、メッセージに出せる文字列にする（ASCII の表示できる文字でないバイトは ? にする）。</summary>
    private static string PrintableTag(ReadOnlySpan<byte> tag)
    {
        Span<char> chars = stackalloc char[tag.Length];
        for (int i = 0; i < tag.Length; i++)
        {
            chars[i] = tag[i] is >= 0x20 and <= 0x7E ? (char)tag[i] : '?';
        }
        return new string(chars);
    }

    /// <summary>
    /// head / hhea から <see cref="SfntMetrics"/> を読む。TTC の場合は先頭のフォントを使う。
    /// </summary>
    /// <exception cref="FormatException">SFNT として解釈できない場合。</exception>
    public static SfntMetrics ReadMetrics(ReadOnlySpan<byte> data)
    {
        string kind = DetectKind(data) ?? throw new FormatException("OTF/TTF/TTC ではありません（先頭 4 バイトが不明）");

        // TTC はヘッダの後ろにある最初のオフセットテーブルを使う
        int offsetTable = kind == "TTC" ? ReadOffset(data, 12, "TTC の先頭フォントオフセット") : 0;

        // 以下の offsetTable + 4、rec + 8、head + 18 などの加算は、オフセットが int.MaxValue に近いと int があふれるが、
        // 0 以上の int（オフセットは ReadOffset で 0〜int.MaxValue）に小さな 0 以上の値（最大でも 12 + 65535 × 16）を足して
        // あふれた結果は必ず負になり、負の位置は Slice の offset >= 0 の検査で FormatException になる。
        int numTables = ReadU16(data, offsetTable + 4, "テーブル数");
        int? headOffset = null;
        int? hheaOffset = null;
        for (int i = 0; i < numTables; i++)
        {
            int rec = offsetTable + 12 + i * 16;
            string tag = Encoding.ASCII.GetString(Slice(data, rec, 4, "テーブルタグ"));
            int offset = ReadOffset(data, rec + 8, $"{tag} のオフセット");
            if (tag == "head")
            {
                headOffset = offset;
            }
            else if (tag == "hhea")
            {
                hheaOffset = offset;
            }
        }

        if (headOffset is not int head || hheaOffset is not int hhea)
        {
            throw new FormatException("head または hhea テーブルがありません");
        }

        int unitsPerEm = ReadU16(data, head + 18, "head.unitsPerEm");
        if (unitsPerEm <= 0)
        {
            throw new FormatException($"head.unitsPerEm が不正です: {unitsPerEm}");
        }
        return new SfntMetrics(
            unitsPerEm,
            ReadS16(data, hhea + 4, "hhea.ascender"),
            ReadS16(data, hhea + 6, "hhea.descender"),
            ReadS16(data, hhea + 8, "hhea.lineGap"));
    }

    /// <summary>
    /// ファイル内の位置を表す u32 を読み、int にする。int に収まらない値（0x80000000 以上）は FormatException。
    /// </summary>
    /// <remarks>
    /// 以前は checked((int)…) で、壊れたフォントでは OverflowException になっていた（XML コメントの FormatException と食い違い、
    /// 開発用 CLI の font-embed では想定内の例外に入らず、未処理例外で落ちていた）。
    /// what は「head のオフセット」のように日本語で終わる名前なので、続く「が」との間に空白を入れない（「head のオフセットが大きすぎます」）。
    /// </remarks>
    private static int ReadOffset(ReadOnlySpan<byte> data, int offset, string what)
    {
        uint value = ReadU32(data, offset, what);
        return value <= int.MaxValue
            ? (int)value
            : throw new FormatException($"{what}が大きすぎます: 0x{value:X8}（ファイルの長さ {data.Length} バイト）");
    }

    /// <summary>
    /// data の offset から length バイトを取り出す。範囲外なら FormatException。
    /// </summary>
    /// <remarks>
    /// 範囲の検査は、あふれない形（offset ≦ data.Length - length）で行う。以前の offset + length ≦ data.Length は、
    /// offset が int.MaxValue に近いと和があふれて負になり検査を通ってしまい、data.Slice が
    /// どこが壊れているか分からない ArgumentOutOfRangeException を投げていた。
    /// </remarks>
    private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> data, int offset, int length, string what) =>
        offset >= 0 && length >= 0 && offset <= data.Length - length
            ? data.Slice(offset, length)
            : throw new FormatException($"{what}: 範囲外の参照です (offset {offset}, 長さ {data.Length})");

    private static uint ReadU32(ReadOnlySpan<byte> data, int offset, string what) =>
        BinaryPrimitives.ReadUInt32BigEndian(Slice(data, offset, 4, what));

    private static ushort ReadU16(ReadOnlySpan<byte> data, int offset, string what) =>
        BinaryPrimitives.ReadUInt16BigEndian(Slice(data, offset, 2, what));

    private static short ReadS16(ReadOnlySpan<byte> data, int offset, string what) =>
        BinaryPrimitives.ReadInt16BigEndian(Slice(data, offset, 2, what));
}
