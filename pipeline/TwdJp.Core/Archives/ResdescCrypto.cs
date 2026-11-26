using TelltaleToolKit.Utility.Blowfish;

namespace TwdJp.Core.Archives;

/// <summary>
/// ゲームの resdesc（_resdesc_50_*.lua）の暗号化と復号。
/// </summary>
/// <remarks>
/// 公式の resdesc の大半は "\x1bLEo" + Blowfish（改良版, version 7）で暗号化されている。
/// _resdesc_50_version_Season.lua のように平文のものもあるが、セット定義（RegisterSetDescription）を平文で置いても
/// エンジンには読み込まれなかった（実機で確認）。そのため日本語化セットの resdesc は暗号化して書く。
/// 暗号化・復号とも、公式ファイル（暗号化 182 本・平文 1 本）と ttarchext の結果に一致することを確認済み。
/// </remarks>
public static class ResdescCrypto
{
    /// <summary>暗号化 Lua の先頭マジック "\x1bLEo"。</summary>
    private static ReadOnlySpan<byte> EncryptedMagic => [0x1B, 0x4C, 0x45, 0x6F];

    /// <summary>Blowfish の版（改良版）。</summary>
    private const int BlowfishVersion = 7;

    /// <summary>
    /// 平文の Lua を resdesc の形式（"\x1bLEo" + 暗号文）にする。8 バイトに満たない末尾は平文のまま残る（公式と同じ）。
    /// </summary>
    /// <exception cref="InvalidOperationException">暗号化したものを復号して元に戻らない場合（ライブラリの挙動が変わった等）。</exception>
    public static byte[] Encrypt(ReadOnlySpan<byte> plainLua)
    {
        byte[] body = plainLua.ToArray();
        new Blowfish(T3BlowfishKey.Twdc.GetBlowfishKey(), BlowfishVersion).Encipher(body.AsSpan(), body.Length);

        // TelltaleToolKit 0.2.1 の Encipher は、出力の 32 ビット語ごとのバイト順が公式と逆になる（Decipher は正しい）。
        // 8 バイト単位で暗号化された部分だけを語ごとに反転して補正する（公式の暗号化ファイル 182 本と一致することを確認済み）
        int encrypted = body.Length / 8 * 8;
        for (int i = 0; i < encrypted; i += 4)
        {
            Array.Reverse(body, i, 4);
        }
        byte[] result = [.. EncryptedMagic, .. body];

        // 念のため、復号して元に戻ることを確認する（ライブラリの更新で挙動が変わった場合に壊れたファイルを出さない）
        if (!ToPlainText(result).AsSpan().SequenceEqual(plainLua))
        {
            throw new InvalidOperationException("resdesc の暗号化結果を復号しても元に戻りません。暗号化ライブラリの版を確認してください。");
        }
        return result;
    }

    /// <summary>
    /// resdesc を平文にする。暗号化されていなければそのまま返す。
    /// </summary>
    public static byte[] ToPlainText(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith(EncryptedMagic))
        {
            return data.ToArray();
        }
        byte[] body = data[EncryptedMagic.Length..].ToArray();
        // 8 バイト単位のブロックだけが暗号化されており、端数はそのまま（Decipher も同じ扱い）
        new Blowfish(T3BlowfishKey.Twdc.GetBlowfishKey(), BlowfishVersion).Decipher(body.AsSpan(), body.Length);
        return body;
    }
}
