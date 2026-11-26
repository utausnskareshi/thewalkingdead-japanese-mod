using System.Buffers;
using System.Buffers.Binary;

namespace TwdJp.Formats.IO;

/// <summary>
/// リトルエンディアンでバイト列を組み立てる書き込み器。
/// </summary>
/// <remarks>
/// シリアライズ関数の内部だけで生成・破棄する局所的な可変バッファとして使う。
/// 外部に公開するのは最終結果の byte[] のみで、書き込み途中の状態は呼び出し元へ漏らさない。
/// </remarks>
internal sealed class ByteSink
{
    private readonly ArrayBufferWriter<byte> _buffer;

    public ByteSink(int initialCapacity = 4096)
    {
        _buffer = new ArrayBufferWriter<byte>(Math.Max(16, initialCapacity));
    }

    /// <summary>これまでに書き込んだバイト数。</summary>
    public int Length => _buffer.WrittenCount;

    public void WriteInt32(int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(_buffer.GetSpan(4), value);
        _buffer.Advance(4);
    }

    public void WriteUInt32(uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(_buffer.GetSpan(4), value);
        _buffer.Advance(4);
    }

    public void WriteUInt64(ulong value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(_buffer.GetSpan(8), value);
        _buffer.Advance(8);
    }

    public void WriteSingle(float value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(_buffer.GetSpan(4), value);
        _buffer.Advance(4);
    }

    public void WriteByte(byte value)
    {
        _buffer.GetSpan(1)[0] = value;
        _buffer.Advance(1);
    }

    public void WriteBytes(ReadOnlySpan<byte> bytes) => _buffer.Write(bytes);

    /// <summary>
    /// Telltale の「ブロック」を書く。サイズ欄（4 バイト）＋中身。サイズ欄の値はサイズ欄自身を含む。
    /// </summary>
    public void WriteBlock(ReadOnlySpan<byte> payload)
    {
        WriteInt32(checked(payload.Length + 4));
        WriteBytes(payload);
    }

    /// <summary>組み立て結果をコピーして返す。</summary>
    public byte[] ToArray() => _buffer.WrittenSpan.ToArray();
}
