using System.Text.RegularExpressions;

namespace TwdJp.Formats.Landb;

/// <summary>
/// landb 本文中の制御タグの扱い。
/// </summary>
/// <remarks>
/// 本文には表示されない制御タグが埋め込まれている（実データで確認済み）:
/// <code>
/// ^font:MenuBody.font^  ^glyphScale:1.3^  ^color:#99a5e5^  ^imageScale:0.8^  ^^   … キャレットタグ（^^ は設定の解除）
/// &lt;ui_boot_facebuttonDown.d3dtx:-15&gt;                                    … 画像の埋め込み
/// {AngryA}  {SPEED}  {EPISODE NUMBER}                                     … 表情指定・差し込み変数
/// </code>
/// このほか、"[To player]" のような角括弧の演技指示が本文に含まれる（字幕では表示されず、選択肢では表示される）。
/// バックスラッシュの付いた山括弧 "\&lt;…\&gt;" は画像の埋め込みではなく、字幕にそのまま出る山括弧（ほかの言語で話していることを示す印。
/// S2 でロシア語の台詞の代わりに出る印、S3 のスペイン語の台詞の英訳を囲む形）なので、タグとして扱わず本文の文字として扱う。
/// 本クラスはタグの抽出・比較、可視文字の有無判定、角括弧の指示の扱いを受け持つ。
/// </remarks>
public static partial class LandbMarkup
{
    // 画像の埋め込みの "<…>" は、直前がバックスラッシュでないものだけ（"\<…\>" は本文。2026-11-14 の決定）。
    // 以前は "\<…\>" も中身ごとタグとみなしていたため、山括弧で囲んだ台詞が訳す行に入らず、訳文に入れた英語も書き換えられなかった。

    /// <summary>先頭に連続するタグ列。</summary>
    [GeneratedRegex(@"^(?:\^[^\^]*\^|(?<!\\)<[^<>]*>|\{[^{}]*\})*", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingTags();

    /// <summary>任意のタグ 1 個。</summary>
    [GeneratedRegex(@"\^[^\^]*\^|(?<!\\)<[^<>]*>|\{[^{}]*\}", RegexOptions.CultureInvariant)]
    private static partial Regex AnyTag();

    /// <summary>"[Exerting self 1]" のような非言語指示だけの行。</summary>
    [GeneratedRegex(@"^\s*\[[^\[\]]*\]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex BracketedDirection();

    /// <summary>"[To player]" のような角括弧の指示 1 個。</summary>
    [GeneratedRegex(@"\[[^\[\]]*\]", RegexOptions.CultureInvariant)]
    private static partial Regex Direction();

    /// <summary>ほかの言語で話していることを示す山括弧の開きと閉じ（"\&lt;" と "\&gt;"）1 個。</summary>
    [GeneratedRegex(@"\\[<>]", RegexOptions.CultureInvariant)]
    private static partial Regex LanguageMark();

    /// <summary>
    /// 山括弧の開き・閉じ（"\&lt;"・"\&gt;"）1 個か、タグ 1 個（<see cref="AnyTag"/> と同じ形）。対にならない区切り文字を数える前に、
    /// これらを左から順に除くために使う（敵対的検証 build-01）。山括弧の開き・閉じを先に試すので、"\&lt;" の &lt; が画像のタグの始まりに数えられることは無い。
    /// </summary>
    [GeneratedRegex(@"\\[<>]|\^[^\^]*\^|(?<!\\)<[^<>]*>|\{[^{}]*\}", RegexOptions.CultureInvariant)]
    private static partial Regex LanguageMarkOrTag();

    /// <summary>タグの区切りに使う文字（キャレットタグの ^、表情・差し込み変数の { }、画像の埋め込みの &lt; &gt;）。</summary>
    private const string TagDelimiters = "^{}<>";

    /// <summary>"[{FearA}]" のように、{…} のタグだけを入れた角括弧（字幕の演技指示の中のタグを訳文に残した形）。</summary>
    [GeneratedRegex(@"\[(?:\{[^{}]*\})+\]", RegexOptions.CultureInvariant)]
    private static partial Regex TagOnlyDirection();

    /// <summary>連続する空白（指示を除いた跡）。</summary>
    [GeneratedRegex(@" {2,}", RegexOptions.CultureInvariant)]
    private static partial Regex RepeatedSpaces();

    /// <summary>ひらがな・カタカナ・漢字。</summary>
    [GeneratedRegex(@"[\p{IsHiragana}\p{IsKatakana}\p{IsCJKUnifiedIdeographs}]", RegexOptions.CultureInvariant)]
    private static partial Regex JapaneseChar();

    /// <summary>
    /// タグを除いた文字列に文字または数字が含まれるか。ただし本文全体が角括弧 1 組だけの行（"[…]"。前後の空白は可）は false。
    /// </summary>
    /// <remarks>
    /// 話者は見ないので、字幕の演技指示がタグの後ろにある行（"{SadA}[…]"）や、指示が 2 つ以上の行（"[…] […]"）は、
    /// 字幕では表示されなくても true になる。逆に、角括弧ごと表示される選択肢の "[…]" は false になる。
    /// 字幕と選択肢を区別して判定するときは <see cref="HasTranslatableText"/> を使う（ただし元から日本語の行は、
    /// 表示される文字があっても false になる。日本語の行も含めて表示の有無だけを見るなら、LandbPatcher.MarkOthers の判定のように、
    /// 話者のある行だけ <see cref="RemoveDirections"/> してから <see cref="StripTags"/> する）。
    /// （英語 landb の規模の集計 stats が、この判定で「表示文字を含むエントリ」を数えている。）
    /// </remarks>
    public static bool HasVisibleText(string text) =>
        !BracketedDirection().IsMatch(text) && StripTags(text).Any(char.IsLetterOrDigit);

    /// <summary>
    /// 翻訳が必要な行か（画面に表示される文字があり、元から日本語でない行か）。話者の有無で角括弧の扱いを変える。
    /// </summary>
    /// <remarks>
    /// 実機で確認した挙動（S1E1 冒頭）:
    /// - 話者のある行（字幕）: 角括弧の指示（"[To player]" 等）は表示されない → 指示を除いて判定する
    /// - 話者のない行（選択肢・UI）: 角括弧もそのまま表示される（"[Remain Silent]" 等）→ 角括弧も表示文字として扱う
    /// また、英語の landb にも元から日本語の項目がある（S1 のメニュー等。旧日本語版の名残）。
    /// これらは訳す必要がなく、公式の訳文を流用しないためにも翻訳の対象から外す。
    /// </remarks>
    public static bool HasTranslatableText(string speaker, string text)
    {
        string visible = StripTags(text);
        if (speaker.Length > 0)
        {
            visible = Direction().Replace(visible, string.Empty);
        }
        return visible.Any(char.IsLetterOrDigit) && !JapaneseChar().IsMatch(visible);
    }

    /// <summary>角括弧の指示を出現順に取り出す（"[To player]" 等。括弧を含む）。</summary>
    public static IReadOnlyList<string> ExtractDirections(string text) =>
        Direction().Matches(text).Select(m => m.Value).ToList();

    /// <summary>
    /// 角括弧の指示を取り除く（タグは残す）。字幕に表示されない演技指示を、訳す対象から外すために使う。
    /// 取り除いた跡の連続する空白は 1 つにまとめ、前後の空白は除く。
    /// </summary>
    public static string RemoveDirections(string text) =>
        RepeatedSpaces().Replace(Direction().Replace(text, " "), " ").Trim();

    /// <summary>
    /// {…} のタグだけを入れた角括弧（"[{FearA}]" 等）を取り除く。
    /// </summary>
    /// <remarks>
    /// 英文の演技指示の中に表情・体の動きのタグが入っている行（ミショーン第 1 話 373985501 など）は、
    /// 訳文では指示の文だけを除き、タグを角括弧ごと同じ位置に残す（"[{FearA}]そっちが先だ。"）。
    /// 字幕では角括弧が表示されないので、ゲームがタグを使うかどうかにかかわらず英語版と同じ形になる（2026-11-14 の決定）。
    /// 字幕の lint で、この形を演技指示の消し忘れと見なさないために使う。
    /// </remarks>
    public static string RemoveTagOnlyDirections(string text) => TagOnlyDirection().Replace(text, string.Empty);

    /// <summary>タグをすべて取り除いた文字列（画面に表示される文字だけ）。</summary>
    public static string StripTags(string text) => AnyTag().Replace(text, string.Empty);

    /// <summary>
    /// 先頭のタグ列の直後（＝最初に表示される文字の前）に文字列を挿入する。
    /// フォント指定タグより前に挿入すると別フォントで描画されてしまうため、必ずタグの後ろに入れる。
    /// </summary>
    public static string InsertAfterLeadingTags(string text, string insertion) =>
        text.Insert(LeadingTags().Match(text).Length, insertion);

    /// <summary>
    /// 本文中のタグを出現順に取り出す（^…^, &lt;…&gt;, {…}）。
    /// </summary>
    public static IReadOnlyList<string> ExtractTags(string text) =>
        AnyTag().Matches(text).Select(m => m.Value).ToList();

    /// <summary>
    /// 訳文が原文と同じタグを同じ数だけ含むかを調べる（順序は問わない。日本語では語順が変わるため）。
    /// </summary>
    /// <remarks>
    /// 角括弧の指示の中にあるタグ風の文字列は比較しない。開発用のメモ（"[DIR: (&lt;&lt;author&gt;&gt; …)]" 等）が
    /// 入っていることがあり、字幕では指示ごと表示されないため、訳文で指示を除いても問題がない。
    /// ほかの言語で話していることを示す山括弧 "\&lt;…\&gt;" の開き "\&lt;" と閉じ "\&gt;" も、タグと同じく数を比べる
    /// （中身は本文なので比べない）。訳文では山括弧を残して中を訳す決まり（2026-11-14 の決定）なので、
    /// 山括弧を落とした訳・全角の＜＞にした訳・片方だけの訳を、タグの過不足と同じく NG にする。
    ///
    /// このほか、訳文の方が多いときだけ次の 3 つも不一致として返す（1・2 は敵対的検証 build-01・決めること A1、3 はその続きの formats-r01）。
    /// 以前はどれも数えず、形の崩れたタグの訳文が開発側の関門（translation-verify・translation-import・translation-check・配布前のテスト）にも、
    /// 利用者の PC の適用（TranslationApplier）にも止められずに日本語化の出力に入っていた。
    /// <list type="number">
    /// <item>対にならない区切り文字: 角括弧の指示を除いた後、タグと山括弧の開き・閉じを除いて残る ^ { } &lt; &gt; を文字ごとに数え、
    /// 訳文の方が多い文字を「余分 ^ ×1」のように返す（1 個だけの ^、{ だけ、"{{AngryA}}" の余分な { } など。ゲームがどう扱うかは確かめていない）。
    /// 原文より少ないのは問題にしない。英文には、メニューの道順の区切りの &gt; や、[ の打ち間違いの { } のように、タグでない区切り文字が
    /// そのまま入っている行があり、訳文ではそれを正しく落としているため（「原文と違えば不一致」にすると、その行が利用者の PC で英語に戻る）。</item>
    /// <item>角括弧の中のタグ: 訳文の角括弧の中のタグ（山括弧の開き・閉じを含む）のうち、原文の角括弧の中のタグ（多重集合）を超えるものを
    /// 「余分（角括弧の中） {AngryA} ×1」のように返す。選択肢では角括弧ごと画面に出るので、中に足したタグ（存在しないフォント・画像を指すもの）を
    /// ゲームが解釈しうるため。原文の角括弧の中のタグを角括弧ごと残す決まり（"[{FearA}]…"。2026-11-14 の決定）は、原文の側にあるので通る。</item>
    /// <item>本文全体（敵対的検証 formats-r01）: 1・2 と、上のタグの過不足で何も見つからなかったときだけ、角括弧の指示を除かない本文全体でも、
    /// 対にならない区切り文字（1 と同じ数え方）とタグ・山括弧の開き閉じのそれぞれについて、訳文の方が多いものを「余分（本文全体） ^ ×1」
    /// 「余分（本文全体のタグ） ^][^ ×1」のように返す。1 は角括弧の外だけ、2 は角括弧 1 つずつの中で対になったタグだけを数えるので、
    /// 角括弧の中に足した 1 個だけの ^（"[行く^]"）・閉じない "^font:…" や "&lt;画像…"・{ だけ・} だけ・&gt; だけと、2 つの角括弧にまたがって
    /// タグの形になる区切り（"[行く^][^戻る]" は本文全体では "^][^" のタグ）を見逃し、同じ ^ でも置き場所だけで判定が変わっていた
    /// （角括弧の外なら止まり、中なら通る）。選択肢では角括弧ごと画面に出るので、2 と同じ理由で、中の区切り文字もゲームが解釈しうる。
    /// 1 を本文全体の比べに置き換えるだけにはしない（指示の中にだけ区切り文字がある原文で、訳文が外へ足した区切り文字を見逃しうるため）。
    /// 何か見つかったときに足さないのは、同じ区切り文字を「余分 ^ ×1」と「余分（本文全体） ^ ×1」のように重ねて出さないため
    /// （不一致かどうかの判定は、足しても足さなくても同じ）。今の訳文で新しく不一致になる行は無い（配布前のテストの
    /// RepositoryData_AllTranslationsApplyToEnglishSourceAndShowText が通る。退行チェックでは訳文の履歴・対訳表の組でも結果が変わらなかった）。</item>
    /// </list>
    /// </remarks>
    /// <returns>過不足のあるタグの説明。問題がなければ空。</returns>
    public static IReadOnlyList<string> CompareTags(string source, string translation)
    {
        // 角括弧の指示の外（指示を空白に置き換えたもの）。タグの過不足と対にならない区切り文字は、まずこの外側で比べる
        // （本文全体の比べは、何も見つからなかったときだけ下で足す。remarks の 3）
        string sourceOutside = Direction().Replace(source, " ");
        string translationOutside = Direction().Replace(translation, " ");
        var expected = TagsAndLanguageMarks(sourceOutside).GroupBy(t => t).ToDictionary(g => g.Key, g => g.Count());
        var actual = TagsAndLanguageMarks(translationOutside).GroupBy(t => t).ToDictionary(g => g.Key, g => g.Count());
        var problems = expected.Keys.Union(actual.Keys)
            .Select(tag => (tag, diff: actual.GetValueOrDefault(tag) - expected.GetValueOrDefault(tag)))
            .Where(x => x.diff != 0)
            .Select(x => x.diff < 0 ? $"不足 {x.tag} ×{-x.diff}" : $"余分 {x.tag} ×{x.diff}")
            .ToList();

        // 敵対的検証 build-01: 訳文の方が多いときだけの 2 つの検査（remarks の 1・2）
        problems.AddRange(Excess(StrayDelimiters(sourceOutside), StrayDelimiters(translationOutside))
            .Select(x => $"余分 {x.Item} ×{x.Extra}"));
        problems.AddRange(Excess(TagsInDirections(source), TagsInDirections(translation))
            .Select(x => $"余分（角括弧の中） {x.Item} ×{x.Extra}"));

        // 敵対的検証 formats-r01: 上で何も見つからなかったときだけ、角括弧の指示を除かない本文全体でも「訳文の方が多い」を比べる（remarks の 3）。
        // 角括弧の中に足した対にならない区切り文字（"[行く^]"）と、2 つの角括弧にまたがってタグの形になる区切り（"[行く^][^戻る]"）を止める。
        // 見つかったときに足さないのは、外側の「余分 ^ ×1」と同じものを重ねて出さないため（不一致かどうかの判定は変わらない）
        if (problems.Count == 0)
        {
            problems.AddRange(Excess(StrayDelimiters(source), StrayDelimiters(translation))
                .Select(x => $"余分（本文全体） {x.Item} ×{x.Extra}"));
            problems.AddRange(Excess(TagsAndLanguageMarks(source), TagsAndLanguageMarks(translation))
                .Select(x => $"余分（本文全体のタグ） {x.Item} ×{x.Extra}"));
        }
        return problems;
    }

    /// <summary>タグ（出現順）に続けて、山括弧の開き "\&lt;" と閉じ "\&gt;"（出現順）を並べる。CompareTags の比較用。</summary>
    private static IEnumerable<string> TagsAndLanguageMarks(string text) =>
        ExtractTags(text).Concat(LanguageMark().Matches(text).Select(m => m.Value));

    /// <summary>
    /// 山括弧の開き・閉じとタグを除いて（空白に置き換えて、前後の文字が新しくつながらないようにして）残る区切り文字（^ { } &lt; &gt;）を、
    /// 1 文字ずつの文字列で返す。CompareTags の対にならない区切り文字の比較用（敵対的検証 build-01）。
    /// </summary>
    private static IEnumerable<string> StrayDelimiters(string text) =>
        LanguageMarkOrTag().Replace(text, " ").Where(c => TagDelimiters.Contains(c)).Select(c => c.ToString());

    /// <summary>
    /// 角括弧の指示（"[…]"）の中にあるタグと山括弧の開き・閉じを、出現順に返す。CompareTags の角括弧の中のタグの比較用（敵対的検証 build-01）。
    /// </summary>
    private static IEnumerable<string> TagsInDirections(string text) =>
        Direction().Matches(text).SelectMany(m => TagsAndLanguageMarks(m.Value));

    /// <summary>
    /// <paramref name="actual"/> の各要素のうち、<paramref name="allowed"/>（多重集合）にある数を超える分を、要素と超えた数で返す
    /// （序数で比べる。少ないものは返さない）。
    /// </summary>
    private static IEnumerable<(string Item, int Extra)> Excess(IEnumerable<string> allowed, IEnumerable<string> actual)
    {
        var limit = allowed.GroupBy(x => x, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        return actual.GroupBy(x => x, StringComparer.Ordinal)
            .Select(g => (Item: g.Key, Extra: g.Count() - limit.GetValueOrDefault(g.Key)))
            .Where(x => x.Extra > 0);
    }
}
