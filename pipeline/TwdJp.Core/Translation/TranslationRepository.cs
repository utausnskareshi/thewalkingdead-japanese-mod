using System.Collections.Immutable;
using System.Text.Json;

namespace TwdJp.Core.Translation;

/// <summary>
/// 訳文フォルダ（translation\）の読み込み。
/// </summary>
/// <remarks>
/// 構成:
/// <code>
/// translation\
///   speakers.json                      … 話者名の対訳 { "speakers": { "LEE": "リー", ... } }（任意）
///   &lt;基セット&gt;\&lt;名前&gt;.json          … landb 1 本分の訳文（<see cref="TranslationFile"/>）
/// </code>
/// </remarks>
public sealed record TranslationRepository(
    ImmutableArray<TranslationFile> Files,
    ImmutableDictionary<string, string> Speakers)
{
    /// <summary>話者名の対訳ファイル名。</summary>
    public const string SpeakersFileName = "speakers.json";

    /// <summary>訳文のある基セット名。</summary>
    public IEnumerable<string> Sets => Files.Select(f => f.Set).Distinct(StringComparer.Ordinal);

    /// <summary>
    /// フォルダから読み込む。ファイルの置き場所と中身の set / landb が食い違う場合は例外。
    /// </summary>
    /// <remarks>
    /// 読むのは基セットのフォルダの中の *.json と、直下の speakers.json だけ（直下の glossary.json・characters.json は訳文ではないので読まない）。
    /// どの例外のメッセージにも、問題のあるファイルのパスを入れる（配布の 512 本のどれが壊れているかを利用者・開発者が探せるように）。
    /// </remarks>
    /// <exception cref="DirectoryNotFoundException">フォルダが無い場合。</exception>
    /// <exception cref="JsonException">
    /// JSON が不正（構文・型の誤り・空のファイル）、形式バージョンが未対応、必須の欄が無い、または訳文（ja）の無い項目がある場合。
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// UTF-8 として不正（Shift_JIS などで保存し直された。BOM 付きのファイルを含む）、置き場所と中身が食い違う（同じ landb の訳文が重複する場合と、
    /// 中身の set・landb の綴りが置き場所のフォルダ名・ファイル名と序数で一致しない場合を含む）、
    /// または中身の landb 名が英語 landb のファイル名（…_english.landb）でない場合。
    /// </exception>
    public static TranslationRepository Load(string root)
    {
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"訳文フォルダが見つかりません: {root}");
        }

        var files = Directory.EnumerateDirectories(root)
            .SelectMany(dir => Directory.EnumerateFiles(dir, "*.json"))
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(path => LoadFile(root, path))
            .ToImmutableArray();

        string speakersPath = Path.Combine(root, SpeakersFileName);
        var speakers = File.Exists(speakersPath)
            ? ReadSpeakers(speakersPath)
            : ImmutableDictionary<string, string>.Empty;

        return new TranslationRepository(files, speakers);
    }

    /// <summary>
    /// 訳文ファイル 1 本を、<see cref="Load"/> と同じ決まりで読む: 厳密な UTF-8 で読み（<see cref="StrictUtf8File"/>）、中身の set・landb が
    /// 置き場所（フォルダ名・ファイル名）と序数で一致することを確かめる。
    /// </summary>
    /// <remarks>
    /// <see cref="Load"/> の中の処理を、開発用 CLI の translation-import（訳文フォルダ全体ではなく、取り込む先の既存の訳文ファイル 1 本だけを読む）
    /// からも同じ決まりで使えるよう、関数にした（敵対的検証 translation_tools-01・cli-x02）。以前の translation-import は既存の訳文ファイルを
    /// File.ReadAllText(path, Encoding.UTF8)（置換付き）で読んだので、CP932 などで保存し直された訳文ファイルに 1 行取り込むと、ほかの全行の
    /// 日本語を U+FFFD に化けさせて書き直し、終了コード 0 になっていた（元のバイト列は失われ、書き直した後のファイルは正しい UTF-8 なので
    /// 配布の前の dotnet test の関門も通った）。中身と置き場所の照合も通らず、手で書き換えた中身の set・landb のファイルもそのまま統合していた。
    /// </remarks>
    /// <param name="root">訳文フォルダ（中身から決まる正しい置き場所をメッセージに入れるのに使う）。</param>
    /// <param name="path">訳文ファイルのパス（&lt;root&gt;\&lt;基セット&gt;\&lt;名前&gt;.json）。</param>
    /// <exception cref="JsonException"><see cref="TranslationFile.FromJson"/> と同じ（どのメッセージも先頭にパスが付く）。</exception>
    /// <exception cref="InvalidDataException">
    /// UTF-8 として不正、中身の set・landb が置き場所と序数で一致しない、または中身の landb 名が英語 landb のファイル名でない場合（<see cref="Load"/> と同じ）。
    /// </exception>
    public static TranslationFile LoadFile(string root, string path)
    {
        // 厳密な UTF-8 で読む（Shift_JIS などで保存し直された訳文を、日本語が置換文字に化けたまま当てない。StrictUtf8File の注）
        var file = TranslationFile.FromJson(StrictUtf8File.ReadAllText(path), path);
        string expected = ExpectedPath(root, file, path);
        // 置き場所と中身の照合は、パスの正規化（GetFullPath）に頼らず、名前どうしを序数で比べる（敵対的検証 translation_data-02）。
        // 以前は両方のパスを GetFullPath で正規化してから大文字小文字を区別せずに比べたので、中身の set・landb の綴り違い
        // （大文字小文字・末尾のドット・「..\」の回り道）が読み込みを通った。下流（範囲の判定・ModPlanner・開発用 CLI の
        // (基セット, landb) の辞書と訳了率）は序数で比べるので、translation-align が黙ってそのファイルを飛ばし、translation-check が
        // 訳了率から外し、作業票が既訳を［メモリ］として出し、set の綴り違いではどのファイルかの分からないエラーで止まっていた。
        // NUL を含む名前では、GetFullPath の英語の ArgumentException（「Null character in path.」）がパスなしで Load の外へ出ていた。
        // 名前を先に比べるので、NUL などの制御文字も Path の正規化に渡る前に止まる。
        string? mismatch = DescribeMismatch(file, path);
        if (mismatch is not null)
        {
            throw new InvalidDataException(
                $"{path}: 中身（{Printable(file.Set)}/{Printable(file.Landb)}）と置き場所が一致しません（正: {Printable(expected)}）。{mismatch}");
        }
        return file;
    }

    /// <summary>
    /// 訳文ファイルの中身（set / landb）から決まる正しい置き場所。landb 名が不正なら、パスを入れた <see cref="InvalidDataException"/> にする。
    /// </summary>
    private static string ExpectedPath(string root, TranslationFile file, string path)
    {
        try
        {
            return TranslationFile.PathFor(root, file.Set, file.Landb);
        }
        catch (ArgumentException ex)
        {
            // PathFor の ArgumentException（「英語 landb のファイル名ではありません: … (Parameter 'landb')」）にはどの JSON かが入らないので、
            // パスを付け、Load の説明にある型（InvalidDataException）にそろえる。landb 名の制御文字（NUL など）は Printable で見える形にする
            throw new InvalidDataException(
                $"{path}: 中身の landb 名「{Printable(file.Landb)}」が英語 landb のファイル名（…_english.landb）ではありません", ex);
        }
    }

    /// <summary>
    /// 訳文ファイルの中身の set・landb が、置き場所（フォルダ名・ファイル名）と序数で一致するかを調べる。一致すれば null、
    /// 違えばどこが違うかの説明（大文字小文字だけの違いはその旨を添える）を返す（敵対的検証 translation_data-02）。
    /// </summary>
    /// <remarks>
    /// - set は、ファイルのあるフォルダの名前と完全に同じでなければならない（"walkingdead101"・"WalkingDead101."・"WalkingDead101\..\WalkingDead101" は不可）。
    /// - landb は、ファイル名（&lt;名前&gt;.json）から決まる名前（&lt;名前&gt;_english.landb。<see cref="TranslationFile.PathFor"/> の逆）と
    ///   完全に同じでなければならない。末尾の "_english.landb" の大文字小文字も含めて比べるので、パスの区切り（\ /）・「..」・ドライブの「:」・
    ///   制御文字を含む landb 名や、"_ENGLISH.landb" のような綴りもここで止まる（実際のファイル名にはそれらが無いため）。
    /// - 置き場所の側（フォルダ名・ファイル名）だけを大文字小文字違いに改名した場合も、同じく不一致として止まる。
    /// 配布の訳文 512 本は、どれも set＝フォルダ名、landb＝ファイル名＋"_english.landb" で、この照合を通る。
    /// 開発用 CLI の translation-import は、実際のフォルダ名・英語原文のファイル名にそろえてから書くので、ふつうの作業の流れでは起きない
    /// （人が手で中身の set・landb を書き換えたときに止める）。
    /// </remarks>
    private static string? DescribeMismatch(TranslationFile file, string path)
    {
        string folder = Path.GetFileName(Path.GetDirectoryName(path)) ?? "";
        if (!string.Equals(file.Set, folder, StringComparison.Ordinal))
        {
            return $"中身の set「{Printable(file.Set)}」がフォルダ名「{folder}」と違います{CaseOnlyNote(file.Set, folder)}";
        }
        string landbOfPlace = Path.GetFileNameWithoutExtension(path) + TranslationFile.EnglishLandbSuffix;
        if (!string.Equals(file.Landb, landbOfPlace, StringComparison.Ordinal))
        {
            return $"中身の landb 名「{Printable(file.Landb)}」がファイル名「{Path.GetFileName(path)}」から決まる「{landbOfPlace}」と違います"
                + CaseOnlyNote(file.Landb, landbOfPlace);
        }
        return null;
    }

    /// <summary>2 つの名前が大文字小文字だけ違うときの注（それ以外は空）。</summary>
    private static string CaseOnlyNote(string content, string place) =>
        string.Equals(content, place, StringComparison.OrdinalIgnoreCase) ? "（大文字小文字だけが違います）" : "";

    /// <summary>メッセージに入れる中身の名前・パスの最大の長さ（これを超えた分は「…」にする）。</summary>
    private const int MaxShownLength = 300;

    /// <summary>
    /// 訳文ファイルの中身から取った文字列（set・landb とそれから作ったパス）をメッセージに入れる形にする:
    /// 制御文字（NUL など）の並びを 1 文字の U+FFFD（�）に置き換え、長すぎる文字列は切り詰める。
    /// </summary>
    /// <remarks>
    /// 中身の名前の NUL などが生のまま入ると、GUI の MessageBox では文字列が途中で切れ、CLI・ログの 1 行も崩れる
    /// （GameLocator・ModInstaller の Printable と同じ扱い。敵対的検証 translation_data-02）。
    /// </remarks>
    private static string Printable(string text)
    {
        var sb = new System.Text.StringBuilder(Math.Min(text.Length, MaxShownLength + 1));
        foreach (char c in text)
        {
            if (sb.Length >= MaxShownLength)
            {
                sb.Append('…');
                break;
            }
            if (!char.IsControl(c))
            {
                sb.Append(c);
            }
            else if (sb.Length == 0 || sb[^1] != (char)0xFFFD)
            {
                sb.Append((char)0xFFFD);
            }
        }
        return sb.ToString();
    }

    /// <summary>speakers.json を読む。JSON の誤りの例外にはパスを付け直す。</summary>
    private static ImmutableDictionary<string, string> ReadSpeakers(string path)
    {
        string json = StrictUtf8File.ReadAllText(path);
        SpeakersFile? file;
        try
        {
            file = JsonSerializer.Deserialize<SpeakersFile>(json, SpeakersFile.JsonOptions);
        }
        catch (JsonException ex)
        {
            // 訳文ファイル（TranslationFile.FromJson）と同じく、型は JsonException のままでパスと位置を付け直す
            throw new JsonException($"{path}: {ex.Message}", ex.Path, ex.LineNumber, ex.BytePositionInLine, ex);
        }
        return file?.Speakers ?? throw new JsonException($"{path}: 空のファイルです");
    }

    /// <summary>speakers.json の形。</summary>
    private sealed record SpeakersFile(ImmutableDictionary<string, string> Speakers)
    {
        public static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    }
}
