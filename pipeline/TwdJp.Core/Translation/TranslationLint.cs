using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using TwdJp.Formats.Landb;

namespace TwdJp.Core.Translation;

/// <summary>訳文の表記上の問題の種類。</summary>
public enum LintKind
{
    /// <summary>フォントに無い文字（ゲーム内で表示できない）。</summary>
    Charset,

    /// <summary>記号の表記（半角の！？、三点リーダー、半角の句読点）。</summary>
    Punctuation,

    /// <summary>英単語の訳し残し。</summary>
    Latin,

    /// <summary>半角の角括弧（字幕の演技指示の消し忘れ、または選択肢の全角化漏れ）。</summary>
    Bracket,

    /// <summary>用語集の訳語が使われていない。</summary>
    Glossary,

    /// <summary>
    /// 英文には画面に表示する文字があるのに、訳文の画面に出る部分が空（空白・改行だけ、タグだけ等）。
    /// </summary>
    /// <remarks>
    /// <see cref="TranslationApplier"/> は原文のハッシュとタグしか見ないので、このような訳文も当て、台詞が画面から消える
    /// （英語のまま残るより悪い）。判定は <see cref="TranslationLint.IsDisplayEmpty"/>。
    /// 既存の値の数値を変えないよう、末尾に足している。
    /// </remarks>
    Empty,
}

/// <summary>訳文 1 件の表記上の問題。</summary>
public sealed record LintIssue(LintKind Kind, string Detail);

/// <summary>
/// 訳文の表記を検査する（純粋関数）。<see cref="TranslationApplier"/> の検査（ID・原文・タグ）を通った訳文に対して使う。
/// </summary>
/// <remarks>
/// <see cref="LintKind.Charset"/>（画面で文字が欠ける）と <see cref="LintKind.Empty"/>（台詞が画面から消える）は必ず直す
/// （<see cref="IsSevere"/>）。それ以外は注意喚起で、文脈上正しければそのままでよい。
/// </remarks>
public static partial class TranslationLint
{
    /// <summary>フォントに無いが、よく入力してしまう文字と、その代わりに使う文字。</summary>
    private static readonly ImmutableDictionary<char, char> Substitutes = new Dictionary<char, char>
    {
        ['〜'] = '～', // WAVE DASH → 全角チルダ（CP932 の「～」）
        ['−'] = '－', // MINUS SIGN → 全角ハイフンマイナス
        ['‖'] = '∥', // DOUBLE VERTICAL LINE → PARALLEL TO
        ['¢'] = '￠',
        ['£'] = '￡',
        ['¬'] = '￢',
    }.ToImmutableDictionary();

    /// <summary>ひらがな・カタカナ・漢字（日本語の文かどうかの判定用）。</summary>
    [GeneratedRegex(@"[\p{IsHiragana}\p{IsKatakana}\p{IsCJKUnifiedIdeographs}]", RegexOptions.CultureInvariant)]
    private static partial Regex JapaneseChar();

    /// <summary>日本語の文字の直後の半角読点・句点。</summary>
    [GeneratedRegex(@"[\p{IsHiragana}\p{IsKatakana}\p{IsCJKUnifiedIdeographs}][,.](?!\.)", RegexOptions.CultureInvariant)]
    private static partial Regex HalfwidthPunctuationAfterJapanese();

    /// <summary>英字 3 文字以上の語。</summary>
    [GeneratedRegex(@"[A-Za-z]{3,}", RegexOptions.CultureInvariant)]
    private static partial Regex LatinWord();

    /// <summary>URL・ドメイン名（"Telltale.com/profile"・"http://help.example.com/faq" 等。訳さずに残すもの）。</summary>
    /// <remarks>
    /// 先頭の "http://"・"https://" も URL に含める（敵対的検証 translation_data-04）。以前はスキームを含めなかったので、
    /// 訳文に残したスキーム付きの URL では、URL を除いた後に "http" が残って英単語の訳し残し（Latin）の注意が出ていた
    /// （今の訳文で translation-check の注意 10 件。MenuSeason3・MenuSeasonM の ui_menu の URL を残した行）。
    /// </remarks>
    [GeneratedRegex(@"(?:https?://)?[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+(?:/[A-Za-z0-9/._-]*)?", RegexOptions.CultureInvariant)]
    private static partial Regex UrlLike();

    /// <summary>
    /// 訳文 1 件を検査する。
    /// </summary>
    /// <param name="speaker">話者名（空なら選択肢・UI）。</param>
    /// <param name="english">英語原文（タグ・指示込み）。</param>
    /// <param name="ja">訳文（タグ込み）。</param>
    /// <param name="displayable">フォントで表示できる文字。</param>
    /// <param name="glossary">この範囲の用語集。</param>
    public static ImmutableArray<LintIssue> Check(string speaker, string english, string ja, IReadOnlySet<char> displayable, GlossaryMatcher glossary)
    {
        string visible = LandbMarkup.StripTags(ja);
        var issues = ImmutableArray.CreateBuilder<LintIssue>();

        // まず、表示部分が空の訳文（英文には画面に出る文字があるのに、字幕・選択肢が空になる。ほかの検査はどれも当たらないので、ここで拾う）
        if (IsDisplayEmpty(speaker, english, ja))
        {
            issues.Add(new LintIssue(LintKind.Empty, "訳文の表示部分が空（英文には表示する文字がある）"));
        }

        // 1. フォントに無い文字（改行 LF は対象外。CR・タブ・NUL などほかの制御文字は表示できない文字として扱う。理由は IsDisplayable）
        var missing = visible.Where(c => !IsDisplayable(c, displayable)).Distinct().ToList();
        if (missing.Count > 0)
        {
            issues.Add(new LintIssue(LintKind.Charset, "フォントに無い文字: " + string.Join(" ", missing.Select(DescribeChar))));
        }

        // 2. 記号（日本語の文のときだけ）
        if (JapaneseChar().IsMatch(visible))
        {
            if (visible.Contains('!') || visible.Contains('?'))
            {
                issues.Add(new LintIssue(LintKind.Punctuation, "感嘆符・疑問符は全角（！？）にする"));
            }
            if (visible.Contains("...", StringComparison.Ordinal) || visible.Contains("・・・", StringComparison.Ordinal))
            {
                issues.Add(new LintIssue(LintKind.Punctuation, "三点リーダーは「……」にする"));
            }
            if (HalfwidthPunctuationAfterJapanese().IsMatch(visible))
            {
                issues.Add(new LintIssue(LintKind.Punctuation, "句読点は全角（、。）にする"));
            }
        }

        // 3. 英単語の残り（用語集の訳語に含まれる英字と URL は許可。大文字だけの 4 文字以下は略語として許可）
        var allowed = glossary.Terms.SelectMany(t => LatinWord().Matches(t.Ja).Select(m => m.Value)).ToHashSet(StringComparer.Ordinal);
        var latin = LatinWord().Matches(UrlLike().Replace(visible, " ")).Select(m => m.Value)
            .Where(w => !allowed.Contains(w) && !(w.Length <= 4 && w.All(char.IsAsciiLetterUpper)))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (latin.Count > 0)
        {
            issues.Add(new LintIssue(LintKind.Latin, "英単語が残っている: " + string.Join(", ", latin)));
        }

        // 4. 半角の角括弧（字幕では、演技指示の中のタグを残した「[{FearA}]」の形は除いて見る。
        //    選択肢・UI では角括弧がそのまま表示されるので、この形も対象のまま）
        string bracketCheck = speaker.Length > 0 ? LandbMarkup.StripTags(LandbMarkup.RemoveTagOnlyDirections(ja)) : visible;
        if (bracketCheck.Contains('[') || bracketCheck.Contains(']'))
        {
            issues.Add(new LintIssue(LintKind.Bracket, speaker.Length > 0
                ? "字幕の演技指示（[…]）は訳文から除く"
                : "選択肢の角括弧は全角［］にする"));
        }

        // 5. 用語集（字幕では表示されない演技指示の中の語と、長い用語の一致の中に入った短い用語は対象外。理由は TermsToCheck）
        string source = LandbMarkup.StripTags(speaker.Length > 0 ? LandbMarkup.RemoveDirections(english) : english);
        foreach (var term in TermsToCheck(glossary, source).Where(t => t.IsChecked && !ja.Contains(t.Ja, StringComparison.Ordinal)))
        {
            issues.Add(new LintIssue(LintKind.Glossary, $"用語「{term.En}」の訳語「{term.Ja}」が無い"));
        }

        return issues.ToImmutable();
    }

    /// <summary>
    /// 必ず直す種類か（translation-check では「問題」、translation-verify では「NG」として数え、終了コードを 1 にする）。
    /// </summary>
    /// <remarks>
    /// <see cref="LintKind.Charset"/> は画面で文字が欠け、<see cref="LintKind.Empty"/> は台詞が画面から消える。
    /// どちらも文脈で正しくなることが無いので、注意ではなく問題として止める。
    /// </remarks>
    public static bool IsSevere(LintKind kind) => kind is LintKind.Charset or LintKind.Empty;

    /// <summary>
    /// 英文には画面に表示する文字があるのに、訳文の画面に出る部分が空（空白・改行だけを含む）か。
    /// </summary>
    /// <remarks>
    /// - 英文に表示する文字が無い行（タグや演技指示だけの行・元から日本語の行。<see cref="LandbMarkup.HasTranslatableText"/> が false）は
    ///   訳す対象ではないので、空の訳文でも false。
    /// - 字幕（話者のある行）は角括弧の指示が表示されないので、指示（タグだけを入れた "[{FearA}]" も）を除いてから見る。
    /// - 選択肢・UI（話者のない行）は角括弧もそのまま表示されるので、タグだけを除いて見る。
    /// - 空白は全角の空白・改行も含む（<see cref="string.IsNullOrWhiteSpace"/>）。
    /// 空の訳文は <see cref="TranslationApplier"/> のハッシュとタグの検査を通ってしまうので、開発側の検査で止める
    /// （translation-check・translation-verify は <see cref="Check"/> の <see cref="LintKind.Empty"/> で、review-import はこの関数を直接使う）。
    /// </remarks>
    /// <param name="speaker">話者名（空なら選択肢・UI）。</param>
    /// <param name="english">英語原文（タグ・指示込み）。</param>
    /// <param name="ja">訳文（タグ込み）。</param>
    public static bool IsDisplayEmpty(string speaker, string english, string ja)
    {
        if (!LandbMarkup.HasTranslatableText(speaker, english))
        {
            return false;
        }
        string shown = speaker.Length > 0 ? LandbMarkup.RemoveDirections(ja) : ja;
        return string.IsNullOrWhiteSpace(LandbMarkup.StripTags(shown));
    }

    /// <summary>
    /// 訳文の 1 文字が画面に表示できるか（フォントにある文字か、改行の LF か）。
    /// </summary>
    /// <remarks>
    /// 英語 landb（532 本・89,447 件）の本文と話者名に出る制御文字は LF だけで、CR・タブ・NUL などは 0 件。
    /// 訳文にそれらが入ってもゲームでの表示（豆腐・余分な改行・無視）を確かめられないので、表示できない文字として扱う
    /// （以前は制御文字をすべて対象外にしていたため、翻訳担当の出力の "\r\n" やタブが検査を素通りして landb に入りえた）。
    /// review-import の自前の文字の検査も同じ判定を使う。
    /// </remarks>
    public static bool IsDisplayable(char c, IReadOnlySet<char> displayable) => c == '\n' || displayable.Contains(c);

    /// <summary>
    /// 表示できない文字 1 文字の説明（例: "〜(U+301C→～)"。代わりに使う文字があれば矢印の後に示す）。
    /// </summary>
    /// <remarks>
    /// 制御文字（CR・タブ・NUL など）・行や段落の区切り・書式文字・サロゲートの片割れは、生のまま出すと端末の行が崩れたり
    /// 見えなかったり化けたりするので、コードだけを出す（"U+000D"）。
    /// </remarks>
    public static string DescribeChar(char c) =>
        IsInvisibleOrBreaking(c) ? $"U+{(int)c:X4}"
        : Substitutes.TryGetValue(c, out char alt) ? $"{c}(U+{(int)c:X4}→{alt})"
        : $"{c}(U+{(int)c:X4})";

    /// <summary>生のまま表示すると見えない・行を崩す・化ける文字か（<see cref="DescribeChar"/> 用）。</summary>
    private static bool IsInvisibleOrBreaking(char c) =>
        char.IsControl(c) || char.IsSurrogate(c)
        || char.GetUnicodeCategory(c) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Format;

    /// <summary>
    /// 訳語を検査する用語（用語集の順・重複なし）。長い用語の一致の範囲に完全に入った短い用語の一致は数えない。
    /// </summary>
    /// <remarks>
    /// 照合器（<see cref="GlossaryMatcher"/>）は用語ごとに独立して探すので、固有名詞 "Paper Crane Inn" の中の一般語 "crane" のように、
    /// 長い見出し語の中に入った短い見出し語も返す。訳文はその箇所を長い方の訳語で訳すので、短い方の訳語が無いのは誤りではない
    /// （以前はここで誤った「訳語が無い」注意が出ていた。用語集の注に「その注意は無視してよい」と書いて回避していたもの）。
    /// 短い用語が長い用語の外にも現れていれば（"A crane stood by Paper Crane Inn."）、その一致が残るので今までどおり検査する。
    /// 作業票（Workbook.Render）の用語の一覧は <see cref="GlossaryMatcher.FindIn"/> のまま（短い用語の訳語も参考に示す）。
    /// </remarks>
    private static IEnumerable<GlossaryTerm> TermsToCheck(GlossaryMatcher glossary, string english)
    {
        var matches = glossary.FindMatches(english);
        return matches
            .Where(m => !matches.Any(other => m.IsInside(other)))
            .Select(m => m.Term)
            .Distinct();
    }
}
