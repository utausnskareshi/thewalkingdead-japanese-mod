namespace TwdJp.Formats.Meta;

/// <summary>
/// Telltale のシンボル（名前の CRC64）。リソースへの参照（Handle）やプロパティ名はこの値で保存される。
/// </summary>
/// <remarks>
/// CRC-64/ECMA-182 の多項式 0x42F0E1EBA9EA3693、初期値 0、ビット反転なし、最終 XOR なし。
/// 名前は小文字にしてから計算する（大文字小文字を区別しない）。小文字にするのは ASCII の 'A'〜'Z' だけ（C の tolower と同じ）。
/// </remarks>
public static class Symbol
{
    private const ulong Polynomial = 0x42F0E1EBA9EA3693UL;

    private static readonly ulong[] Table = BuildTable();

    /// <summary>名前（ASCII）のシンボル値。</summary>
    /// <exception cref="ArgumentException">名前に ASCII 以外の文字が含まれる場合。</exception>
    public static ulong Of(string name)
    {
        ulong crc = 0;
        // ASCII かどうかは、小文字にする前の元の文字で確かめる。以前は ToLowerInvariant の後で確かめていたため、
        // 小文字にすると ASCII の 'k' になるケルビン記号（U+212A）が通り、"k" と同じ値を返していた
        // （アーカイブの名前表には ASCII に変換できず "?" が書かれ、索引の値と名前が食い違う）。
        // 小文字にするのも 'A'〜'Z' だけを自分で変える（ICU の大文字小文字表に依存せず、ttarchext の tolower と同じ動きにする。
        // ASCII の範囲で ToLowerInvariant が変えるのも 'A'〜'Z' だけなので、ASCII の名前の値は以前と同じ）。
        foreach (char original in name)
        {
            if (original > 0x7F)
            {
                throw new ArgumentException($"シンボル名は ASCII でなければなりません: {name}", nameof(name));
            }
            char c = original is >= 'A' and <= 'Z' ? (char)(original + ('a' - 'A')) : original;
            crc = Table[(int)(((crc >> 56) ^ c) & 0xFF)] ^ (crc << 8);
        }
        return crc;
    }

    private static ulong[] BuildTable()
    {
        var table = new ulong[256];
        for (int i = 0; i < 256; i++)
        {
            ulong value = (ulong)i << 56;
            for (int bit = 0; bit < 8; bit++)
            {
                value = (value & 0x8000000000000000UL) != 0 ? (value << 1) ^ Polynomial : value << 1;
            }
            table[i] = value;
        }
        return table;
    }
}
