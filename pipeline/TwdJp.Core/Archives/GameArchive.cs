using System.Collections.Immutable;
using System.Text.RegularExpressions;
using TelltaleToolKit.TelltaleArchives;
using TelltaleToolKit.TelltaleArchives.Formats;
using TelltaleToolKit.Utility.Blowfish;

namespace TwdJp.Core.Archives;

/// <summary>
/// ゲームの ttarch2 アーカイブ（暗号化・Deflate 圧縮）の読み取り。
/// </summary>
/// <remarks>
/// 読み取りには TelltaleToolKit（MIT License, https://github.com/iMrShadow/TelltaleToolKit）を使う。
/// 本作の _data アーカイブはすべて「Blowfish 暗号化 + Raw Deflate 圧縮」で、Oodle は使われていない（全 35 本で確認）。
/// 英語 landb 533 本の取り出し結果が ttarchext と一致することを確認済み。
/// 読み取り専用で、ゲームのファイルには書き込まない。
/// </remarks>
public static class GameArchive
{
    /// <summary>本作の暗号鍵（TelltaleToolKit の鍵表の The Walking Dead: The Telltale Definitive Series）。</summary>
    private const T3BlowfishKey GameKey = T3BlowfishKey.Twdc;

    /// <summary>アーカイブ内のファイル名の一覧。</summary>
    /// <exception cref="InvalidDataException">アーカイブを読めない場合。</exception>
    public static ImmutableArray<string> ListNames(string archivePath)
    {
        using var archive = Open(archivePath);
        return [.. archive.Entries.Values.Select(e => e.Name).Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// 名前が条件に合うファイルを出力フォルダへ取り出す（同名ファイルは上書き）。
    /// </summary>
    /// <param name="archivePath">アーカイブのパス。</param>
    /// <param name="wildcard">名前の条件（* と ? が使える。大文字小文字を区別しない）。</param>
    /// <param name="outputDir">出力フォルダ。</param>
    /// <returns>取り出したファイル名。</returns>
    /// <exception cref="InvalidDataException">アーカイブを読めない場合、または名前表の名前が出力フォルダの直下のファイル名にならない場合。</exception>
    public static ImmutableArray<string> Extract(string archivePath, string wildcard, string outputDir)
    {
        var pattern = new Regex("^" + Regex.Escape(wildcard).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        using var archive = Open(archivePath);

        // 名前表の名前は出力先のファイル名にそのまま使うので、1 つも書かないうちに、当たる名前をすべて確かめる（敵対的検証 game_detect-01）。
        // 途中で拒むと、それまでの名前のファイルだけが出力フォルダに残るため、確かめ終えてから書き始める
        var names = archive.Entries.Values.Select(e => e.Name).Where(n => pattern.IsMatch(n)).Order(StringComparer.OrdinalIgnoreCase).ToList();
        string outputDirFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDir));
        foreach (string name in names)
        {
            RequirePlainFileName(archivePath, name, outputDirFull);
        }
        Directory.CreateDirectory(outputDir);

        var extracted = ImmutableArray.CreateBuilder<string>();
        foreach (string name in names)
        {
            try
            {
                using var input = archive.OpenResource(name)
                    ?? throw new InvalidDataException($"{Path.GetFileName(archivePath)} の {name} を開けませんでした");
                using var output = File.Create(Path.Combine(outputDir, name));
                input.CopyTo(output);
            }
            catch (Exception ex) when (IsBrokenArchive(ex))
            {
                throw new InvalidDataException($"{Path.GetFileName(archivePath)} の {name} を取り出せませんでした: {ex.Message}", ex);
            }
            extracted.Add(name);
        }
        return extracted.ToImmutable();
    }

    /// <summary>
    /// 名前表の名前が、出力フォルダの直下のファイル名としてそのまま使えるかを確かめる（敵対的検証 game_detect-01）。
    /// </summary>
    /// <remarks>
    /// 取り出しは Path.Combine(出力フォルダ, 名前) に書く。Path.Combine は名前が rooted（"C:\…"・"\…"・ドライブ相対の "X:…"）なら出力フォルダを捨て、
    /// ".." もそのまま残すので、確かめないと細工したアーカイブの名前に従って出力フォルダの外に書く（既存のファイルなら上書きする。Zip Slip）。
    /// 名前が *_english.landb で終われば、利用者の「日本語化する」（ModBuilder → EnglishSourceExtractor）の道筋で起き、呼び出し元は
    /// 出力フォルダしか見ないので気づけない。そこで、空の名前・"."・".."、ファイル名に使えない文字（区切りの \ と /、ドライブの :、制御文字など）、
    /// rooted な名前、フォルダの部分を持つ名前を拒む。
    /// 二重の守りとして、正規化した後の書き込み先が「出力フォルダの直下の、名前どおりのファイル」であることも確かめる
    /// （Windows のパスの正規化で末尾の . や空白が切り詰められるなど、名前の見た目と違うファイルを指す場合も拒む）。
    /// 公式のアーカイブの名前（296 本・609,877 件）に区切り・ドライブ・制御文字・. と .. を含むものは無く、すべてここを通る。
    /// </remarks>
    /// <param name="archivePath">アーカイブのパス（メッセージにファイル名を出す）。</param>
    /// <param name="name">名前表の名前。</param>
    /// <param name="outputDirFull">出力フォルダの完全なパス（末尾の区切りなし）。</param>
    /// <exception cref="InvalidDataException">名前が出力フォルダの直下のファイル名にならない場合。</exception>
    private static void RequirePlainFileName(string archivePath, string name, string outputDirFull)
    {
        bool plain = name.Length > 0
            && name is not "." and not ".."
            && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
            && !Path.IsPathRooted(name)
            && Path.GetFileName(name) == name;
        if (plain)
        {
            string target = Path.GetFullPath(Path.Combine(outputDirFull, name));
            plain = string.Equals(Path.GetDirectoryName(target), outputDirFull, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(target) == name;
        }
        if (!plain)
        {
            throw new InvalidDataException($"{Path.GetFileName(archivePath)} の中のファイル名が不正です: {Visible(name)}");
        }
    }

    /// <summary>
    /// メッセージに入れる名前の制御文字を U+FFFD（�）に置き換える。名前は細工したアーカイブから来るので、改行などがそのまま入ると
    /// GUI の知らせ（MessageBox）やログの 1 行が崩れるため。
    /// </summary>
    private static string Visible(string name) => string.Concat(name.Select(c => char.IsControl(c) ? (char)0xFFFD : c));

    private static TTArchive2 Open(string archivePath)
    {
        if (!File.Exists(archivePath))
        {
            throw new FileNotFoundException($"アーカイブが見つかりません: {archivePath}", archivePath);
        }

        // パスを渡す Archive.Load<T>(string, …) は内部で File.OpenRead したストリームを、読み取り（Activate）に失敗しても
        // 閉じない（TelltaleToolKit 0.2.1）。そのままでは先頭が壊れたアーカイブで失敗したとき、書き込み・削除を許さないハンドルが
        // GC まで残り、ツールを開いたまま行う Steam の「整合性の確認」がそのファイルを直せないことがある（core_game-03）。
        // そこでストリームは自分で開いて渡し、失敗したら例外の種類に関わらず閉じる。
        // 成功したときは TTArchive2.Dispose（→ Archive.Dispose）が閉じるので、所有の形はパスを渡す場合と同じ。
        var stream = File.OpenRead(archivePath);
        try
        {
            return Archive.Load<TTArchive2>(stream, GameKey);
        }
        catch (Exception ex) when (IsBrokenArchive(ex))
        {
            stream.Dispose();
            throw new InvalidDataException($"アーカイブを読めませんでした: {Path.GetFileName(archivePath)}（{ex.Message}）", ex);
        }
        catch
        {
            // 使用中・権限などの環境のエラーは、包まずにそのまま伝える（ストリームは閉じてから）
            stream.Dispose();
            throw;
        }
    }

    /// <summary>
    /// アーカイブの中身が壊れていることによる例外か（InvalidDataException で包んでアーカイブ名を添える対象）。
    /// </summary>
    /// <remarks>
    /// 使用中・権限などの環境のエラー（IOException・UnauthorizedAccessException）は包まずに伝える。
    /// ただし EndOfStreamException は IOException の派生でも、途中で切れたアーカイブ（ヘッダーや圧縮ブロックの欠け）を
    /// TelltaleToolKit が知らせるものなので包む。包まないと「Unexpected end of stream after 3151 / 18341 bytes.」だけが出て、
    /// どのアーカイブ・どのファイルが壊れているかが画面にもログにも出ない（core_game-02）。
    /// HResult が ERROR_INVALID_PARAMETER（0x80070057）・ERROR_NEGATIVE_SEEK（0x80070083）の IOException も包む（敵対的検証 game_detect-04）。
    /// TelltaleToolKit は圧縮のチャンクの位置（u64）をそのまま FileStream.Seek に渡すので、位置が壊れて負になるとこの 2 つになる
    /// （OS の「パラメーターが間違っています。 : 'パス'」だけが出て、アーカイブの破損と分からなかった）。使用中・ロック・空き不足
    /// （ErrorText が説明を足す HResult）はこの 2 つと違うので、今までどおり包まない。
    /// </remarks>
    private static bool IsBrokenArchive(Exception ex) =>
        ex is EndOfStreamException
        || ex is IOException { HResult: InvalidParameter or NegativeSeek }
        || ex is not IOException and not UnauthorizedAccessException;

    /// <summary>ERROR_INVALID_PARAMETER（87）を HRESULT にした値。壊れたチャンクの位置で負の位置へ Seek したときなど。</summary>
    private const int InvalidParameter = unchecked((int)0x80070057);

    /// <summary>ERROR_NEGATIVE_SEEK（131）を HRESULT にした値。壊れた位置で、ファイルの先頭より前へ Seek したとき。</summary>
    private const int NegativeSeek = unchecked((int)0x80070083);
}
