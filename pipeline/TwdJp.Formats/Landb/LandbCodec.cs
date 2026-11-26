using System.Collections.Immutable;
using TwdJp.Formats.IO;
using TwdJp.Formats.Meta;

namespace TwdJp.Formats.Landb;

/// <summary>
/// .landb の読み書き。構造は <see cref="LandbFile"/> / <see cref="LandbEntry"/> を参照。
/// </summary>
public static class LandbCodec
{
    /// <summary>マップより前に置かれているブロック数（UID::Owner, UID::Generator）。</summary>
    private const int PrefixBlockCount = 2;

    /// <summary>
    /// マップより前の 2 ブロックそれぞれの中身のバイト数（ブロックサイズ 8 ＝ サイズ欄 4 ＋ 中身 4）。
    /// </summary>
    /// <remarks>
    /// 実データ（work\source 532 本・english_landb 425 本・landb_all_languages 440 本）の先頭 2 ブロックは、すべてサイズ 8。
    /// マップの読み始めの位置はこの 2 ブロックの長さだけで決まるので、サイズ欄が壊れて別の値になると、ずれた位置をマップとして読む。
    /// ずれた先がエントリの中の空の SharedArray（08 00 00 00 00 00 00 00）に当たると「サイズ 8・エントリ 0 件」の正しいマップに見え、
    /// マップのヘッダの検査も終端の検査（0 件なら必ず成り立つ）も通って、例外にならずエントリ 0 件の landb として読めてしまう
    /// （敵対的検証 formats_landb-01）。そのため、サイズは 8 に限り、違えばそのブロックの位置付きの FormatException にする。
    /// </remarks>
    private const int PrefixPayloadSize = 4;

    /// <summary>
    /// エントリ 1 件の最小バイト数。エントリ数の欄が壊れているときに、巨大な配列を確保する前に弾くために使う。
    /// </summary>
    /// <remarks>
    /// 内訳: Key 4・ResNameCrc 8・Id 4・IdAlias 4・中身が空のブロック 3 つ（AnimationHandle・VoiceHandle・SharedArray。
    /// サイズ欄だけで各 4）12・LengthOverride 4・ResolvedLocal 20（サイズ欄 4＋話者名と本文の文字列ブロック 8×2。
    /// 文字列ブロックはサイズ欄と文字列長の欄だけで 8）・LocalizeInfo 4（サイズ欄だけ）・Flags 4 ＝ 64。
    /// 読み取りの終端の検査（マップのエントリの合計がブロックサイズ - 8 に一致すること）があるので、
    /// 正しい landb は必ず「エントリ数 × 64 ≦ ブロックサイズ - 8」を満たす。よってこの下限で弾かれる正しい landb は無い。
    /// </remarks>
    private const int MinEntrySize = 64;

    /// <summary>
    /// .landb のバイト列を解析する。
    /// </summary>
    /// <exception cref="FormatException">構造が想定と異なる場合（オフセット付きのメッセージ）。</exception>
    public static LandbFile Parse(ReadOnlySpan<byte> data)
    {
        var container = MetaStreamCodec.Parse(data);
        var section = container.DefaultSection.AsSpan();
        var reader = new SpanReader(section, container.HeaderSize);

        // マップより前の 2 ブロックはサイズ欄ごと生で保持する。
        // サイズは 8（中身 4 バイト）に限る。違えば、マップの位置がずれて黙って誤った結果（エントリ 0 件など）になりうるので、
        // そのブロックの番号と位置（ファイル先頭からの 16 進）を付けて止める（PrefixPayloadSize の注。敵対的検証 formats_landb-01）。
        // 範囲に収まらないサイズ（4 未満・残りより大きい）は、今までどおり ReadBlockPayload が同じ位置付きで止める。
        for (int i = 0; i < PrefixBlockCount; i++)
        {
            int blockStart = reader.AbsolutePosition;
            var payload = reader.ReadBlockPayload($"先頭ブロック {i}");
            if (payload.Length != PrefixPayloadSize)
            {
                throw new FormatException(
                    $"先頭ブロック {i}: ブロックサイズ {payload.Length + 4} が想定（{PrefixPayloadSize + 4}）と違います (offset 0x{blockStart:X})");
            }
        }
        var prefix = section[..reader.Position];

        // mLanguageResources マップ。
        int mapStart = reader.Position;
        int mapSize = reader.ReadInt32("リソースマップのブロックサイズ");
        int count = reader.ReadInt32("エントリ数");
        // 壊れた欄を、配列の確保や加算のあふれより前に弾く（壊れた landb で OutOfMemoryException や
        // 負の期待値のメッセージにならず、どこが壊れているかが分かる FormatException にするため）。
        // - ブロックの終端は mapStart + mapSize と足すと int があふれうるので、引き算の形（あふれない）で比べる。
        //   mapStart は読み取り済みの位置なので section.Length - mapStart は 0 以上。
        // - エントリ数は、ブロックの中身（mapSize - 8）に入りうる最大数（1 件 MinEntrySize バイト）を上限にする。
        //   ImmutableArray.CreateBuilder(count) は count 個ぶんを先に確保するので、上限なしだと数 GB を確保しうる。
        if (count < 0 || mapSize < 8 || mapSize > section.Length - mapStart || count > (mapSize - 8) / MinEntrySize)
        {
            throw new FormatException(
                $"リソースマップのヘッダが不正です (size={mapSize}, count={count}, offset 0x{container.HeaderSize + mapStart:X})");
        }

        var entries = ImmutableArray.CreateBuilder<LandbEntry>(count);
        for (int i = 0; i < count; i++)
        {
            entries.Add(ReadEntry(ref reader, i));
        }

        // 上の検査で mapSize ≦ section.Length - mapStart を確かめたので、mapStart + mapSize はあふれない。
        // 位置はほかのメッセージと同じく、ファイル先頭からの 16 進で出す（既定セクションの先頭はファイルの HeaderSize の位置）。
        if (reader.Position != mapStart + mapSize)
        {
            throw new FormatException(
                $"リソースマップの終端がブロックサイズと一致しません (読み取り終端 offset 0x{container.HeaderSize + reader.Position:X}, "
                + $"期待値 offset 0x{container.HeaderSize + mapStart + mapSize:X})");
        }

        var suffix = reader.ReadToEnd();
        return new LandbFile(
            container,
            ImmutableArray.Create(prefix),
            entries.MoveToImmutable(),
            ImmutableArray.Create(suffix));
    }

    /// <summary>
    /// <see cref="LandbFile"/> をバイト列に戻す。各ブロックサイズとセクションサイズはすべて再計算する。
    /// </summary>
    public static byte[] Serialize(LandbFile file)
    {
        var entriesBytes = file.Entries.Select(WriteEntry).ToArray();
        int mapSize = checked(8 + entriesBytes.Sum(e => e.Length));

        var sink = new ByteSink(file.Prefix.Length + mapSize + file.Suffix.Length);
        sink.WriteBytes(file.Prefix.AsSpan());
        sink.WriteInt32(mapSize);
        sink.WriteInt32(file.Entries.Length);
        foreach (var bytes in entriesBytes)
        {
            sink.WriteBytes(bytes);
        }
        sink.WriteBytes(file.Suffix.AsSpan());

        var container = file.Container with { DefaultSection = ImmutableArray.Create(sink.ToArray()) };
        return MetaStreamCodec.Serialize(container);
    }

    /// <summary>エントリ 1 件を読む。</summary>
    private static LandbEntry ReadEntry(ref SpanReader reader, int index)
    {
        string ctx = $"エントリ {index}";
        int key = reader.ReadInt32($"{ctx} Key");
        ulong resNameCrc = reader.ReadUInt64($"{ctx} ResNameCrc");
        int id = reader.ReadInt32($"{ctx} Id");
        int idAlias = reader.ReadInt32($"{ctx} IdAlias");
        var animation = reader.ReadBlockPayload($"{ctx} AnimationHandle");
        var voice = reader.ReadBlockPayload($"{ctx} VoiceHandle");
        var shared = reader.ReadBlockPayload($"{ctx} SharedArray");
        var lengthOverride = reader.ReadBytes(4, $"{ctx} LengthOverride");

        // ResolvedLocal ブロックの中を、さらに話者名・本文・残りに分解する。
        int localStart = reader.AbsolutePosition;
        var local = reader.ReadBlockPayload($"{ctx} ResolvedLocal");
        var localReader = new SpanReader(local, localStart + 4);
        var speaker = ReadStringBlock(ref localReader, $"{ctx} Speaker");
        var text = ReadStringBlock(ref localReader, $"{ctx} Text");
        var localTail = localReader.ReadToEnd();

        var localizeInfo = reader.ReadBlockPayload($"{ctx} LocalizeInfo");
        uint flags = reader.ReadUInt32($"{ctx} Flags");

        return new LandbEntry(
            key, resNameCrc, id, idAlias,
            ImmutableArray.Create(animation),
            ImmutableArray.Create(voice),
            ImmutableArray.Create(shared),
            ImmutableArray.Create(lengthOverride),
            speaker, text,
            ImmutableArray.Create(localTail),
            ImmutableArray.Create(localizeInfo),
            flags);
    }

    /// <summary>
    /// 文字列ブロック（ブロックサイズ + 文字列長 + 本体）を読む。
    /// ブロックサイズと文字列長の整合（size == 8 + len）も検証する。
    /// </summary>
    private static LandbString ReadStringBlock(ref SpanReader reader, string what)
    {
        int start = reader.AbsolutePosition;
        var payload = reader.ReadBlockPayload(what);
        var inner = new SpanReader(payload, start + 4);
        int length = inner.ReadInt32($"{what} の文字列長");
        if (length != payload.Length - 4)
        {
            throw new FormatException(
                $"{what}: 文字列長 {length} がブロックサイズ {payload.Length + 4} と整合しません (offset 0x{start:X})");
        }
        return LandbStringCodec.Decode(inner.ReadBytes(length, what), $"{what} (offset 0x{start:X})");
    }

    /// <summary>エントリ 1 件をバイト列にする（ブロックサイズは中身から計算）。</summary>
    private static byte[] WriteEntry(LandbEntry entry)
    {
        if (entry.LengthOverride.Length != 4)
        {
            throw new ArgumentException($"エントリ {entry.Id}: LengthOverride は 4 バイトでなければなりません");
        }

        byte[] speaker = LandbStringCodec.Encode(entry.Speaker);
        byte[] text = LandbStringCodec.Encode(entry.Text);

        var sink = new ByteSink(128 + speaker.Length + text.Length);
        sink.WriteInt32(entry.Key);
        sink.WriteUInt64(entry.ResNameCrc);
        sink.WriteInt32(entry.Id);
        sink.WriteInt32(entry.IdAlias);
        sink.WriteBlock(entry.AnimationHandle.AsSpan());
        sink.WriteBlock(entry.VoiceHandle.AsSpan());
        sink.WriteBlock(entry.SharedArray.AsSpan());
        sink.WriteBytes(entry.LengthOverride.AsSpan());

        // ResolvedLocal = サイズ欄(4) + 話者名ブロック + 本文ブロック + 残り
        int speakerBlock = checked(8 + speaker.Length);
        int textBlock = checked(8 + text.Length);
        sink.WriteInt32(checked(4 + speakerBlock + textBlock + entry.LocalTail.Length));
        WriteStringBlock(sink, speaker);
        WriteStringBlock(sink, text);
        sink.WriteBytes(entry.LocalTail.AsSpan());

        sink.WriteBlock(entry.LocalizeInfo.AsSpan());
        sink.WriteUInt32(entry.Flags);
        return sink.ToArray();
    }

    /// <summary>文字列ブロック（ブロックサイズ = 8 + 文字列長）を書く。</summary>
    private static void WriteStringBlock(ByteSink sink, byte[] encoded)
    {
        sink.WriteInt32(checked(8 + encoded.Length));
        sink.WriteInt32(encoded.Length);
        sink.WriteBytes(encoded);
    }
}
