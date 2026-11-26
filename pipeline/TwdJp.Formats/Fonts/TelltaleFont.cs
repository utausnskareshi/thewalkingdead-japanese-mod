using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using TwdJp.Formats.IO;
using TwdJp.Formats.Meta;

namespace TwdJp.Formats.Fonts;

/// <summary>
/// .font の先頭部分（ビットマップ / ベクター共通）。
/// </summary>
/// <param name="Name">mName（例: "Noto Sans CJK SC Regular_50", "CheapSignage_72"）。表示上の名前で、参照には使われない。</param>
/// <param name="Height">mHeight（行の高さ, px）。</param>
/// <param name="Base">mBase（行の上端からベースラインまで, px）。</param>
/// <param name="IsVector">埋め込みフォント（mTtfData）を持つベクター形式なら true。</param>
public sealed record FontSummary(string Name, float Height, float Base, bool IsVector);

/// <summary>
/// ベクター形式の .font（フォントファイルを丸ごと埋め込んだもの）。
/// </summary>
/// <remarks>
/// 既定セクションの並び（公式中国語版 S1 / S4 で確認済み）:
/// <code>
/// mName               文字列ブロック（size, len, bytes）
/// mbUnicode           1 バイト（'1'）
/// mHeight             f32
/// mBase               f32
/// mGlyphInfo          ブロック（ベクターでは空の Map: count=0）
/// mTexturePages       ブロック（ベクターでは空の DCArray: count=0）
/// Flags               3 バイト（mIsDistanceField, mIsRuntime, mIsFiltered。'0','1','1'）
/// mTtfData            ブロック（size, len, フォント本体）  size = len + 8
/// mBasePointSize      f32（ラスタライズの基準ポイント数）
/// mPreferredPointSizes ブロック（DCArray&lt;int&gt;）
/// </code>
/// ビットマップ形式はグリフ表とテクスチャ（非同期セクション）を持ち、本型では扱わない。
/// </remarks>
public sealed record VectorFont(
    MetaStream Container,
    string Name,
    byte UnicodeFlag,
    float Height,
    float Base,
    ImmutableArray<byte> GlyphInfo,
    ImmutableArray<byte> TexturePages,
    ImmutableArray<byte> Flags,
    ImmutableArray<byte> FontData,
    float BasePointSize,
    ImmutableArray<byte> PreferredPointSizes);

/// <summary>
/// .font の読み書き。
/// </summary>
public static class TelltaleFontCodec
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>空の Map / DCArray の中身（要素数 0 の u32）。</summary>
    private static readonly byte[] EmptyCollection = [0, 0, 0, 0];

    /// <summary>
    /// 任意の .font（ビットマップ / ベクター）の先頭部分を読む。
    /// </summary>
    public static FontSummary ReadSummary(ReadOnlySpan<byte> data)
    {
        var container = MetaStreamCodec.Parse(data);
        var reader = new SpanReader(container.DefaultSection.AsSpan(), container.HeaderSize);
        string name = ReadString(ref reader, "mName");
        reader.ReadByte("mbUnicode");
        float height = reader.ReadSingle("mHeight");
        float baseLine = reader.ReadSingle("mBase");
        bool isVector = TryParseVector(data, out _);
        return new FontSummary(name, height, baseLine, isVector);
    }

    /// <summary>
    /// ベクター形式として解析する。
    /// </summary>
    /// <exception cref="FormatException">ベクター形式でない、または構造が壊れている場合。</exception>
    public static VectorFont ParseVector(ReadOnlySpan<byte> data)
    {
        var container = MetaStreamCodec.Parse(data);
        if (container.AsyncSection.Length != 0)
        {
            throw new FormatException("非同期セクション（テクスチャ）があるためビットマップ形式です。ベクター形式ではありません");
        }

        var reader = new SpanReader(container.DefaultSection.AsSpan(), container.HeaderSize);
        string name = ReadString(ref reader, "mName");
        byte unicode = reader.ReadByte("mbUnicode");
        float height = reader.ReadSingle("mHeight");
        float baseLine = reader.ReadSingle("mBase");
        var glyphInfo = reader.ReadBlockPayload("mGlyphInfo");
        var texturePages = reader.ReadBlockPayload("mTexturePages");
        if (!glyphInfo.SequenceEqual(EmptyCollection) || !texturePages.SequenceEqual(EmptyCollection))
        {
            throw new FormatException("グリフ表またはテクスチャページが空ではありません（ビットマップ形式）");
        }

        var flags = reader.ReadBytes(3, "フラグ 3 バイト");

        int ttfStart = reader.AbsolutePosition;
        var ttfBlock = reader.ReadBlockPayload("mTtfData");
        var ttfReader = new SpanReader(ttfBlock, ttfStart + 4);
        int ttfLength = ttfReader.ReadInt32("mTtfData の長さ");
        if (ttfLength != ttfBlock.Length - 4)
        {
            throw new FormatException(
                $"mTtfData の長さ {ttfLength} がブロックサイズ {ttfBlock.Length + 4} と整合しません (offset 0x{ttfStart:X})");
        }
        var fontData = ttfReader.ReadBytes(ttfLength, "mTtfData");
        if (SfntReader.DetectKind(fontData) is null)
        {
            throw new FormatException("mTtfData が OTF/TTF/TTC ではありません");
        }

        float basePointSize = reader.ReadSingle("mBasePointSize");
        var preferred = reader.ReadBlockPayload("mPreferredPointSizes");
        if (reader.Remaining != 0)
        {
            throw new FormatException($"既定セクションの末尾に未解釈のデータが {reader.Remaining} バイトあります");
        }

        return new VectorFont(
            container, name, unicode, height, baseLine,
            ImmutableArray.Create(glyphInfo),
            ImmutableArray.Create(texturePages),
            ImmutableArray.Create(flags),
            ImmutableArray.Create(fontData),
            basePointSize,
            ImmutableArray.Create(preferred));
    }

    /// <summary>
    /// ベクター形式の .font をバイト列にする。ブロックサイズとセクションサイズは再計算する。
    /// </summary>
    public static byte[] SerializeVector(VectorFont font)
    {
        if (font.Flags.Length != 3)
        {
            throw new ArgumentException($"フラグは 3 バイトでなければなりません（{font.Flags.Length} バイト）", nameof(font));
        }

        byte[] name = StrictUtf8.GetBytes(font.Name);
        var sink = new ByteSink(font.FontData.Length + 1024);
        sink.WriteInt32(checked(8 + name.Length));
        sink.WriteInt32(name.Length);
        sink.WriteBytes(name);
        sink.WriteByte(font.UnicodeFlag);
        sink.WriteSingle(font.Height);
        sink.WriteSingle(font.Base);
        sink.WriteBlock(font.GlyphInfo.AsSpan());
        sink.WriteBlock(font.TexturePages.AsSpan());
        sink.WriteBytes(font.Flags.AsSpan());
        sink.WriteInt32(checked(8 + font.FontData.Length));
        sink.WriteInt32(font.FontData.Length);
        sink.WriteBytes(font.FontData.AsSpan());
        sink.WriteSingle(font.BasePointSize);
        sink.WriteBlock(font.PreferredPointSizes.AsSpan());

        var container = font.Container with
        {
            DefaultSection = ImmutableArray.Create(sink.ToArray()),
            AsyncSection = [],
        };
        return MetaStreamCodec.Serialize(container);
    }

    /// <summary>
    /// 雛形のベクター .font に、別のフォント（OTF/TTF/TTC）を埋め込んだものを作る。
    /// </summary>
    /// <param name="template">雛形（公式中国語版のベクター .font）。空ブロックや推奨サイズ表はそのまま引き継ぐ。</param>
    /// <param name="fontData">埋め込むフォント本体。</param>
    /// <param name="basePointSize">mBasePointSize。mHeight / mBase はこれとフォントのメトリクスから計算する。</param>
    /// <param name="displayName">mName の接頭辞（末尾に "_ポイント数" を付ける）。</param>
    /// <exception cref="FormatException">
    /// fontData が SFNT として読めない（構造が壊れている場合を含む。<see cref="SfntReader.Validate"/>）、
    /// または行の高さかベースラインが 0 以下のフォントの場合（<see cref="RequirePositiveLineMetrics"/>）。
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// basePointSize が正の有限値でない、または大きすぎ・小さすぎて行送りかベースラインが正の有限値にならない場合（引数名は basePointSize）。
    /// </exception>
    public static VectorFont Embed(VectorFont template, ReadOnlySpan<byte> fontData, float basePointSize, string displayName)
    {
        if (basePointSize <= 0 || !float.IsFinite(basePointSize))
        {
            throw new ArgumentOutOfRangeException(nameof(basePointSize), basePointSize, "ポイント数は正の有限値でなければなりません");
        }

        // 構造の壊れたフォント（末尾だけが欠けたものは head・hhea が読めるので、下の ReadMetrics は通してしまう）を埋め込まない
        // （敵対的検証 formats_other-01・決めること A3。Create と同じ検査）
        SfntReader.Validate(fontData);
        var metrics = SfntReader.ReadMetrics(fontData);
        // 行の高さ・ベースラインが 0 以下のフォントからは、mHeight・mBase が 0 や負の .font しか作れないので、フォントの値だと分かる
        // FormatException で止める（敵対的検証 formats_other-02。以前は例外なしで作っていた。雛形なしの Create は同じ値を拒む）。
        RequirePositiveLineMetrics(metrics);
        float height = (float)(metrics.HeightPerPoint * basePointSize);
        float baseLine = (float)(metrics.BasePerPoint * basePointSize);
        // フォントの値が正でも、ポイント数が大きすぎると float の範囲を超えて ∞ に、小さすぎると 0 に丸まる
        // （敵対的検証 cli-09。以前は mHeight が ∞・mBase が 0 の .font を作っていた）。原因はポイント数なので、その引数名で止める。
        // 値は環境の書式（小数点の記号など）に左右されないよう、InvariantCulture で出す。
        if (!(float.IsFinite(height) && height > 0 && float.IsFinite(baseLine) && baseLine > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(basePointSize), basePointSize, string.Create(CultureInfo.InvariantCulture,
                $"ポイント数が大きすぎるか小さすぎて、行送り（{height}）かベースライン（{baseLine}）が正の有限値になりません"));
        }

        return template with
        {
            Name = $"{displayName}_{basePointSize.ToString("0.##", CultureInfo.InvariantCulture)}",
            Height = height,
            Base = baseLine,
            FontData = ImmutableArray.Create(fontData),
            BasePointSize = basePointSize,
        };
    }

    /// <summary>
    /// ベクター形式 .font のクラス情報テーブル（Font クラスの型 CRC64 + バージョン CRC32）。
    /// 本作（ビルド 5952618）の公式中国語版ベクターフォント（S1 / S2 / S4）すべてで同一の値。
    /// </summary>
    private static readonly byte[] VectorFontClassTable =
        [0x81, 0x53, 0x37, 0x63, 0x9E, 0x4A, 0x3A, 0x9A, 0x12, 0x3A, 0xBA, 0x1B];

    /// <summary>
    /// 雛形を使わずにベクター形式の .font を組み立てる。
    /// </summary>
    /// <remarks>
    /// 固定値（公式中国語版と同じ）: mbUnicode='1'、グリフ表とテクスチャページは空、
    /// フラグは mIsDistanceField='0' / mIsRuntime='1' / mIsFiltered='1'。
    /// 公式の値を与えると公式ファイルとバイト単位で一致することをテストで確認している。
    /// </remarks>
    /// <param name="name">mName（表示用の名前）。</param>
    /// <param name="fontData">埋め込むフォント（OTF/TTF/TTC）。</param>
    /// <param name="basePointSize">mBasePointSize（ラスタライズの基準ポイント数）。</param>
    /// <param name="height">mHeight（行送り, px）。エンジンはこの値をそのまま行送りに使う。</param>
    /// <param name="baseLine">mBase（行の上端からベースラインまで, px）。</param>
    /// <param name="preferredPointSizes">mPreferredPointSizes。</param>
    /// <exception cref="ArgumentException">
    /// fontData が OTF/TTF/TTC でない場合、または構造が壊れている場合（途中で切れている・テーブルがデータの外を指すなど。
    /// <see cref="SfntReader.Validate"/>。InnerException はその FormatException）。引数名は fontData。
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// basePointSize・height・baseLine のどれかが正の有限値でない場合（引数名はその値のもの）。
    /// </exception>
    public static VectorFont Create(
        string name, ReadOnlySpan<byte> fontData, float basePointSize, float height, float baseLine,
        IReadOnlyList<int> preferredPointSizes)
    {
        if (SfntReader.DetectKind(fontData) is null)
        {
            throw new ArgumentException("埋め込むデータが OTF/TTF/TTC ではありません", nameof(fontData));
        }
        // 先頭 4 バイトだけが正しい壊れたフォント（途中で切れた OTF など）を埋め込まない（敵対的検証 formats_other-01・決めること A3）。
        // 以前は形式の判定だけで、利用者の PC の生成がテーブルの読めないフォントを .font に入れていた
        try
        {
            SfntReader.Validate(fontData);
        }
        catch (FormatException ex)
        {
            throw new ArgumentException($"埋め込むフォントの構造が壊れています: {ex.Message}", nameof(fontData), ex);
        }
        // 3 つの値はそれぞれ正の有限値に限る（NaN・0 以下に加え、+∞ も拒む。Embed の basePointSize と同じ扱い）。
        // 以前は「> 0」だけの検査で +∞ が通り、例外の引数名も常に basePointSize だった。
        RequirePositiveFinite(basePointSize, nameof(basePointSize), "ポイント数");
        RequirePositiveFinite(height, nameof(height), "行送り");
        RequirePositiveFinite(baseLine, nameof(baseLine), "ベースライン");

        // mPreferredPointSizes は DCArray<int>: 要素数 + 各要素
        byte[] preferred = new byte[4 + 4 * preferredPointSizes.Count];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(preferred, preferredPointSizes.Count);
        for (int i = 0; i < preferredPointSizes.Count; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(preferred.AsSpan(4 + 4 * i), preferredPointSizes[i]);
        }

        var container = new MetaStream(ImmutableArray.Create(VectorFontClassTable), [], [], []);
        return new VectorFont(
            container, name, (byte)'1', height, baseLine,
            ImmutableArray.Create(EmptyCollection),
            ImmutableArray.Create(EmptyCollection),
            ImmutableArray.Create("011"u8.ToArray()),
            ImmutableArray.Create(fontData),
            basePointSize,
            ImmutableArray.Create(preferred));
    }

    /// <summary>mPreferredPointSizes の中身（DCArray&lt;int&gt;）を整数の並びとして読む。</summary>
    /// <exception cref="FormatException">中身が短すぎる、または要素数と長さが整合しない場合。</exception>
    public static IReadOnlyList<int> ReadPreferredPointSizes(VectorFont font)
    {
        var bytes = font.PreferredPointSizes;
        // 要素数の欄（4 バイト）も無いほど短い中身は、読む前に FormatException にする
        // （以前はそのまま読んで、どこが壊れているか分からない ArgumentOutOfRangeException になっていた）。
        if (bytes.Length < 4)
        {
            throw new FormatException($"mPreferredPointSizes が短すぎます（{bytes.Length} バイト。要素数の欄の 4 バイトが要ります）");
        }
        int count = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan());
        // 期待する長さは long で計算する。int の 4 * count は count が 0x40000000 以上であふれ（例: 0x40000000 なら 0）、
        // 壊れた要素数が検査を通って、要素数ぶんの巨大な配列を確保しようとしていた。
        if (count < 0 || bytes.Length != 4L + 4L * count)
        {
            throw new FormatException($"mPreferredPointSizes の長さが不正です（要素数 {count}, {bytes.Length} バイト）");
        }
        // ラムダ内では Span を使えないため、ImmutableArray から都度スライスする
        return Enumerable.Range(0, count)
            .Select(i => System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4 + 4 * i, 4)))
            .ToArray();
    }

    /// <summary>
    /// 指定した行の高さ（mHeight）になるポイント数を、整数に丸めて求める。
    /// ビットマップ枠をベクターで置き換えるときに、元の行送りを保つために使う。
    /// </summary>
    /// <exception cref="FormatException">
    /// fontData が SFNT として読めない、または行の高さかベースラインが 0 以下のフォントの場合（<see cref="RequirePositiveLineMetrics"/>）。
    /// </exception>
    public static float PointSizeForHeight(ReadOnlySpan<byte> fontData, float targetHeight)
    {
        var metrics = SfntReader.ReadMetrics(fontData);
        // 行の高さが 0 以下のフォントでは、下の割り算が +∞（0 で割る）や負（Math.Max で最小値の 1 に丸めて通る）になるので、先に止める。
        // ベースラインが 0 以下のフォントも埋め込めない（Embed が同じ FormatException で止める）ので、同じ確かめを使う
        // （敵対的検証 formats_other-02。以前は +∞ を返し、font-embed では指定していないポイント数のせいに見えるエラーになっていた）。
        RequirePositiveLineMetrics(metrics);
        return (float)Math.Max(1, Math.Round(targetHeight / metrics.HeightPerPoint));
    }

    /// <summary>
    /// フォントの 1 ポイントあたりの行の高さとベースラインが正であることを確かめる（Embed・PointSizeForHeight の入口。敵対的検証 formats_other-02）。
    /// </summary>
    /// <remarks>
    /// hhea の ascender・descender・lineGap は符号付きの値なので、壊れた・特殊なフォントでは、行の高さ（ascender - descender + lineGap）や
    /// ベースライン（ascender）が 0 以下になりうる。そのまま使うと mHeight・mBase が 0 や負の .font になり、行の高さに合わせる
    /// ポイント数の計算は 0 で割って +∞ になる。Windows のフォント 369 本と同梱のフォントは、どちらも正の値。
    /// unitsPerEm は ReadMetrics が正であることを確かめているので、ここでは符号だけを見ればよい（値は有限）。
    /// </remarks>
    /// <exception cref="FormatException">行の高さかベースラインが 0 以下の場合（hhea の値を示す）。</exception>
    private static void RequirePositiveLineMetrics(SfntMetrics metrics)
    {
        if (!(metrics.HeightPerPoint > 0))
        {
            throw new FormatException(
                $"フォントの行の高さ（hhea の ascender - descender + lineGap = {metrics.Ascender} - ({metrics.Descender}) + {metrics.LineGap}）が 0 以下です");
        }
        if (!(metrics.BasePerPoint > 0))
        {
            throw new FormatException($"フォントのベースライン（hhea の ascender = {metrics.Ascender}）が 0 以下です");
        }
    }

    /// <summary>
    /// value が正の有限値でなければ、その引数名と値を付けた ArgumentOutOfRangeException を投げる。
    /// </summary>
    /// <param name="value">確かめる値。</param>
    /// <param name="paramName">引数名（例外の ParamName になる）。</param>
    /// <param name="label">メッセージに出す値の呼び名（例: "行送り"）。</param>
    private static void RequirePositiveFinite(float value, string paramName, string label)
    {
        if (!(float.IsFinite(value) && value > 0))
        {
            throw new ArgumentOutOfRangeException(paramName, value, $"{label}は正の有限値でなければなりません");
        }
    }

    private static bool TryParseVector(ReadOnlySpan<byte> data, out VectorFont? font)
    {
        try
        {
            font = ParseVector(data);
            return true;
        }
        catch (FormatException)
        {
            // ビットマップ形式などベクターでないもの。呼び出し側は IsVector=false として扱う
            font = null;
            return false;
        }
    }

    private static string ReadString(ref SpanReader reader, string what)
    {
        int start = reader.AbsolutePosition;
        var payload = reader.ReadBlockPayload(what);
        var inner = new SpanReader(payload, start + 4);
        int length = inner.ReadInt32($"{what} の長さ");
        if (length != payload.Length - 4)
        {
            throw new FormatException($"{what}: 文字列長 {length} がブロックサイズと整合しません (offset 0x{start:X})");
        }
        try
        {
            return StrictUtf8.GetString(inner.ReadBytes(length, what));
        }
        catch (DecoderFallbackException ex)
        {
            throw new FormatException($"{what}: UTF-8 として不正です (offset 0x{start:X})", ex);
        }
    }
}
