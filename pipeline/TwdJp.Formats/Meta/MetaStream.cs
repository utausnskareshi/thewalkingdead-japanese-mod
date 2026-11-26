using System.Collections.Immutable;
using TwdJp.Formats.IO;

namespace TwdJp.Formats.Meta;

/// <summary>
/// Telltale メタストリーム（バージョン 6, 先頭マジック "6VSM"）のコンテナ部分。
/// </summary>
/// <remarks>
/// レイアウト:
/// <code>
/// "6VSM"                       4 バイト
/// defaultSectionSize (u32)     既定セクションのバイト数
/// debugSectionSize   (u32)     デバッグセクションのバイト数（シンボル名の文字列などが入る）
/// asyncSectionSize   (u32)     非同期セクションのバイト数（テクスチャ本体など）
/// classCount         (u32)     クラス情報の数
/// [typeCrc64 (u64) + versionCrc32 (u32)] × classCount
/// 既定セクション / デバッグセクション / 非同期セクション
/// </code>
/// 中身の解釈は型ごとのコーデック（landb, font 等）が担い、本型は 3 つのセクションを不透明なバイト列として保持する。
/// </remarks>
/// <param name="ClassTable">クラス情報テーブル（12 バイト × クラス数）。</param>
/// <param name="DefaultSection">既定セクション。</param>
/// <param name="DebugSection">デバッグセクション。</param>
/// <param name="AsyncSection">非同期セクション。</param>
public sealed record MetaStream(
    ImmutableArray<byte> ClassTable,
    ImmutableArray<byte> DefaultSection,
    ImmutableArray<byte> DebugSection,
    ImmutableArray<byte> AsyncSection)
{
    /// <summary>マジック "6VSM"（リトルエンディアンの u32 として読んだ値ではなくバイト列で比較する）。</summary>
    public static ReadOnlySpan<byte> Magic => "6VSM"u8;

    /// <summary>クラス情報 1 件のバイト数（型 CRC64 + バージョン CRC32）。</summary>
    public const int ClassEntrySize = 12;

    /// <summary>固定ヘッダ（マジック＋3 セクションサイズ＋クラス数）のバイト数。</summary>
    public const int FixedHeaderSize = 20;

    /// <summary>クラス数。</summary>
    public int ClassCount => ClassTable.Length / ClassEntrySize;

    /// <summary>ヘッダ全体（固定部＋クラス表）のバイト数。既定セクションのファイル内開始位置に等しい。</summary>
    public int HeaderSize => FixedHeaderSize + ClassTable.Length;
}

/// <summary>
/// <see cref="MetaStream"/> の読み書き。
/// </summary>
public static class MetaStreamCodec
{
    /// <summary>
    /// バイト列をメタストリームとして解釈する。サイズ欄とファイル長が一致しない場合は例外。
    /// </summary>
    /// <exception cref="FormatException">形式が不正な場合。</exception>
    public static MetaStream Parse(ReadOnlySpan<byte> data)
    {
        var reader = new SpanReader(data);
        var magic = reader.ReadBytes(4, "マジック");
        if (!magic.SequenceEqual(MetaStream.Magic))
        {
            throw new FormatException(
                $"6VSM メタストリームではありません (先頭 4 バイト: {Convert.ToHexString(magic)})");
        }

        uint defaultSize = reader.ReadUInt32("既定セクションサイズ");
        uint debugSize = reader.ReadUInt32("デバッグセクションサイズ");
        uint asyncSize = reader.ReadUInt32("非同期セクションサイズ");
        int classCount = reader.ReadInt32("クラス数");
        if (classCount < 0 || classCount > 4096)
        {
            throw new FormatException($"クラス数 {classCount} が不正です");
        }

        var classTable = reader.ReadBytes(classCount * MetaStream.ClassEntrySize, "クラス情報テーブル");

        // 3 セクションの合計がヘッダ以降の長さと完全に一致することを確認する（末尾のゴミや欠損を許さない）。
        long expected = (long)defaultSize + debugSize + asyncSize;
        if (expected != reader.Remaining)
        {
            throw new FormatException(
                $"セクションサイズの合計 {expected} がヘッダ以降の長さ {reader.Remaining} と一致しません");
        }

        var defaultSection = reader.ReadBytes((int)defaultSize, "既定セクション");
        var debugSection = reader.ReadBytes((int)debugSize, "デバッグセクション");
        var asyncSection = reader.ReadBytes((int)asyncSize, "非同期セクション");

        return new MetaStream(
            ImmutableArray.Create(classTable),
            ImmutableArray.Create(defaultSection),
            ImmutableArray.Create(debugSection),
            ImmutableArray.Create(asyncSection));
    }

    /// <summary>
    /// メタストリームをバイト列にする。セクションサイズ欄は各セクションの実際の長さから計算する。
    /// </summary>
    public static byte[] Serialize(MetaStream stream)
    {
        if (stream.ClassTable.Length % MetaStream.ClassEntrySize != 0)
        {
            throw new ArgumentException(
                $"クラス情報テーブルの長さ {stream.ClassTable.Length} が {MetaStream.ClassEntrySize} の倍数ではありません",
                nameof(stream));
        }

        var sink = new ByteSink(stream.HeaderSize
            + stream.DefaultSection.Length + stream.DebugSection.Length + stream.AsyncSection.Length);
        sink.WriteBytes(MetaStream.Magic);
        sink.WriteUInt32((uint)stream.DefaultSection.Length);
        sink.WriteUInt32((uint)stream.DebugSection.Length);
        sink.WriteUInt32((uint)stream.AsyncSection.Length);
        sink.WriteInt32(stream.ClassCount);
        sink.WriteBytes(stream.ClassTable.AsSpan());
        sink.WriteBytes(stream.DefaultSection.AsSpan());
        sink.WriteBytes(stream.DebugSection.AsSpan());
        sink.WriteBytes(stream.AsyncSection.AsSpan());
        return sink.ToArray();
    }
}
