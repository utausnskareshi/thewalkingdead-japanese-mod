using System.Buffers.Binary;

namespace TwdJp.Formats.IO;

/// <summary>
/// リトルエンディアンのバイト列を先頭から順に読み取る軽量リーダー。
/// </summary>
/// <remarks>
/// - Telltale のメタストリームはすべてリトルエンディアン。
/// - 範囲外読み取りは例外を投げる（黙って 0 を返したりしない）。
///   例外メッセージにはファイル先頭からの絶対オフセットを含め、どこで壊れたかを追えるようにする。
/// - ref struct なので呼び出し側のスタック上にだけ存在し、状態（読み取り位置）が外へ漏れない。
/// </remarks>
internal ref struct SpanReader
{
    private readonly ReadOnlySpan<byte> _data;

    /// <summary>このスパンの先頭がファイル全体のどこに当たるか（エラーメッセージ用）。</summary>
    private readonly int _baseOffset;

    public SpanReader(ReadOnlySpan<byte> data, int baseOffset = 0)
    {
        _data = data;
        _baseOffset = baseOffset;
        Position = 0;
    }

    /// <summary>スパン先頭からの現在位置。</summary>
    public int Position { get; private set; }

    /// <summary>未読のバイト数。</summary>
    public readonly int Remaining => _data.Length - Position;

    /// <summary>ファイル先頭からの絶対位置（エラーメッセージ用）。</summary>
    public readonly int AbsolutePosition => _baseOffset + Position;

    public int ReadInt32(string what) => BinaryPrimitives.ReadInt32LittleEndian(Take(4, what));

    public uint ReadUInt32(string what) => BinaryPrimitives.ReadUInt32LittleEndian(Take(4, what));

    public ulong ReadUInt64(string what) => BinaryPrimitives.ReadUInt64LittleEndian(Take(8, what));

    public float ReadSingle(string what) => BinaryPrimitives.ReadSingleLittleEndian(Take(4, what));

    public byte ReadByte(string what) => Take(1, what)[0];

    /// <summary>指定バイト数をそのまま取り出す。</summary>
    public ReadOnlySpan<byte> ReadBytes(int count, string what)
    {
        if (count < 0)
        {
            throw new FormatException($"{what}: 負のサイズ {count} を読もうとしました (offset 0x{AbsolutePosition:X})");
        }
        return Take(count, what);
    }

    /// <summary>残りすべてを取り出す。</summary>
    public ReadOnlySpan<byte> ReadToEnd() => Take(Remaining, "残りデータ");

    /// <summary>
    /// Telltale の「ブロック」を読む。先頭 4 バイトはブロック全体のサイズ（サイズ欄自身の 4 バイトを含む）。
    /// 戻り値はサイズ欄を除いた中身。
    /// </summary>
    public ReadOnlySpan<byte> ReadBlockPayload(string what)
    {
        int start = AbsolutePosition;
        int size = ReadInt32(what + " のブロックサイズ");
        if (size < 4 || size - 4 > Remaining)
        {
            throw new FormatException(
                $"{what}: ブロックサイズ {size} が不正です (offset 0x{start:X}, 残り {Remaining} バイト)");
        }
        return Take(size - 4, what);
    }

    private ReadOnlySpan<byte> Take(int count, string what)
    {
        if (count > Remaining)
        {
            throw new FormatException(
                $"{what}: {count} バイト必要ですが残りは {Remaining} バイトです (offset 0x{AbsolutePosition:X})");
        }
        var slice = _data.Slice(Position, count);
        Position += count;
        return slice;
    }
}
