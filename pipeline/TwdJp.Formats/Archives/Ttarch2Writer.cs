using System.Buffers.Binary;
using System.Text;
using TwdJp.Formats.Meta;

namespace TwdJp.Formats.Archives;

/// <summary>
/// 非圧縮・非暗号化の ttarch2 アーカイブ（コンテナ "TTCN" + 索引 "TTA4"）を書き出す。
/// </summary>
/// <remarks>
/// レイアウトは ttarchext 0.3.2 の -b 出力をバイト単位で解析したもの。名前表が 1 ページに収まる場合に、
/// ttarchext とバイト単位で一致することをテストで確認している（複数ページの場合は下の名前表の注のとおり置き方が違う）:
/// <code>
/// "NCTT"                     4 バイト（TTCN）
/// u64  ファイル長 - 8
/// "4ATT"                     4 バイト（TTA4）
/// u32  名前表のサイズ（64 KiB 単位）
/// u32  ファイル数
/// ファイル数 × 28 バイト（名前のシンボル値の昇順）:
///   u64 名前のシンボル値（CRC64、小文字化）  u64 データ先頭からのオフセット  u32 サイズ
///   u32 0（プリロードサイズ）  u16 名前表のページ番号  u16 ページ内オフセット
/// 名前表（NUL 終端の名前を 64 KiB のページに詰める。名前はページをまたがない）
/// データ（索引と同じ順に詰めて連結）
/// </code>
/// 名前表の注: ttarchext 0.3.2 は名前を切れ目なく詰め、名前がページの境界をまたぐ。名前表が複数ページになると、
/// 本実装（収まらない名前は次のページの先頭に置く）は、索引の名前の位置と名前表が ttarchext と異なる。
/// この置き方は、TelltaleToolKit で全ファイルを名前どおりに読めることだけを確かめている（今の日本語化の出力は 1 ページに収まる）。
/// このプロジェクトのコードとして独自に実装したもの（ttarchext のコードは使っていない）。
/// </remarks>
public static class Ttarch2Writer
{
    /// <summary>名前表の 1 ページの大きさ。</summary>
    public const int NamePageSize = 0x10000;

    /// <summary>索引 1 件の大きさ。</summary>
    private const int EntrySize = 28;

    /// <summary>
    /// 指定したファイル群からアーカイブを作る。アーカイブ内の名前は各ファイルのファイル名。
    /// </summary>
    /// <exception cref="ArgumentException">名前が重複している、ASCII 以外の文字を含む、または長すぎる場合。</exception>
    public static void Write(string outputPath, IReadOnlyList<string> inputFiles)
    {
        var entries = inputFiles
            .Select(path => (Path: path, Name: Path.GetFileName(path), Size: new FileInfo(path).Length))
            .Select(f => (f.Path, f.Name, f.Size, Crc: Symbol.Of(f.Name)))
            .OrderBy(f => f.Crc)
            .ToList();

        var duplicated = entries.GroupBy(e => e.Crc).Where(g => g.Count() > 1).Select(g => string.Join(" / ", g.Select(e => e.Name))).ToList();
        if (duplicated.Count > 0)
        {
            throw new ArgumentException("同じ名前（大文字小文字を区別しない）のファイルがあります: " + string.Join(", ", duplicated));
        }

        // 名前表: NUL 終端の名前をページに詰め、収まらなければ次のページへ
        var names = new List<(int Page, int Offset)>();
        var pages = new List<byte[]> { new byte[NamePageSize] };
        int cursor = 0;
        foreach (var e in entries)
        {
            byte[] name = Encoding.ASCII.GetBytes(e.Name + "\0");
            if (name.Length > NamePageSize)
            {
                throw new ArgumentException($"名前が長すぎます: {e.Name}");
            }
            if (cursor + name.Length > NamePageSize)
            {
                pages.Add(new byte[NamePageSize]);
                cursor = 0;
            }
            name.CopyTo(pages[^1], cursor);
            names.Add((pages.Count - 1, cursor));
            cursor += name.Length;
        }

        long headerSize = 4 + 8 + 4 + 4 + 4 + (long)EntrySize * entries.Count + (long)NamePageSize * pages.Count;
        long totalSize = headerSize + entries.Sum(e => e.Size);

        using var output = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        Span<byte> buffer = stackalloc byte[EntrySize];

        output.Write("NCTT"u8);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, checked((ulong)(totalSize - 8)));
        output.Write(buffer[..8]);
        output.Write("4ATT"u8);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, checked((uint)(NamePageSize * pages.Count)));
        output.Write(buffer[..4]);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, checked((uint)entries.Count));
        output.Write(buffer[..4]);

        ulong offset = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(buffer, entries[i].Crc);
            BinaryPrimitives.WriteUInt64LittleEndian(buffer[8..], offset);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer[16..], checked((uint)entries[i].Size));
            BinaryPrimitives.WriteUInt32LittleEndian(buffer[20..], 0);
            BinaryPrimitives.WriteUInt16LittleEndian(buffer[24..], checked((ushort)names[i].Page));
            BinaryPrimitives.WriteUInt16LittleEndian(buffer[26..], checked((ushort)names[i].Offset));
            output.Write(buffer);
            offset += (ulong)entries[i].Size;
        }

        foreach (byte[] page in pages)
        {
            output.Write(page);
        }

        foreach (var e in entries)
        {
            using var input = File.OpenRead(e.Path);
            if (input.Length != e.Size)
            {
                throw new IOException($"書き込み中にファイルの大きさが変わりました: {e.Path}");
            }
            input.CopyTo(output);
        }

        if (output.Length != totalSize)
        {
            throw new IOException($"アーカイブの大きさが想定と一致しません（{output.Length} / 想定 {totalSize}）");
        }
    }
}
