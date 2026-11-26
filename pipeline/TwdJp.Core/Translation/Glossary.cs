using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TwdJp.Core.Translation;

/// <summary>
/// 用語集の 1 項目（人名・地名・団体・物・用語）。
/// </summary>
/// <param name="En">英語の見出し語（固有名詞・用語の単語レベル。台詞は入れない）。</param>
/// <param name="Ja">訳語。</param>
/// <param name="Kind">種別（<see cref="Glossary.Kinds"/> のいずれか）。</param>
/// <param name="Note">訳し分けの注意など（任意）。</param>
/// <param name="Check">訳文に訳語が含まれるかを検査するか（省略時は検査する）。文脈で訳が変わる一般語は false にする。</param>
/// <param name="Scopes">適用する範囲（<see cref="TranslationScope"/>）。省略時は全範囲。</param>
public sealed record GlossaryTerm(
    string En,
    string Ja,
    string Kind,
    string? Note = null,
    bool? Check = null,
    ImmutableArray<string> Scopes = default)
{
    /// <summary>訳文の検査対象か。</summary>
    public bool IsChecked => Check ?? true;

    /// <summary>指定した範囲に適用するか。</summary>
    public bool AppliesTo(string scope) => Scopes.IsDefaultOrEmpty || Scopes.Contains(scope, StringComparer.Ordinal);
}

/// <summary>
/// 用語集（translation\glossary.json）。訳語の統一と、訳文の検査に使う。
/// </summary>
/// <param name="Schema">形式のバージョン。</param>
/// <param name="Rules">表記・文体の決まり（翻訳時に必ず守る規則。人と翻訳担当の両方が読む）。</param>
/// <param name="Terms">用語。</param>
public sealed record Glossary(int Schema, ImmutableArray<string> Rules, ImmutableArray<GlossaryTerm> Terms)
{
    public const int CurrentSchema = 1;
    public const string FileName = "glossary.json";

    /// <summary>用語の種別。</summary>
    public static readonly ImmutableArray<string> Kinds = ["person", "place", "group", "item", "term", "title"];

    /// <summary>空の用語集（ファイルが無い場合に使う）。</summary>
    public static readonly Glossary Empty = new(CurrentSchema, [], []);

    /// <summary>
    /// ファイルから読み込む。
    /// </summary>
    /// <remarks>
    /// 用語集は人と作業のスクリプトが直接書くファイルなので、誤りを黙って既定値で埋めず、どのファイルのどこが誤りかを示して止める
    /// （敵対的検証 translation_data-03。開発用 CLI の translation-check・translation-verify・translation-workbook・review-export が読む）:
    /// - 厳密な UTF-8 で読む（<see cref="StrictUtf8File"/>）。CP932 などで保存し直された用語集は、訳語が置換文字に化けたまま読まず止める。
    /// - JSON の構文・型の誤り、未知の欄（"Check" のような綴り違い・ルートの "Terms"）、同じ欄の重複は、パスを付けた JsonException にする（<see cref="DataJson"/>）。
    /// - terms の欠け、配列の null の要素（"terms": [null]・"rules": [null]）は、ほかの誤りと一緒に「用語集に誤りがあります」に並べる
    ///   （以前は terms の欠けは用語 0 語として黙って読み、null の要素は検査の中の NullReferenceException で CLI ごと落ちていた）。
    /// </remarks>
    /// <exception cref="InvalidDataException">UTF-8 として不正なバイト列がある（メッセージにパスが入る）。</exception>
    /// <exception cref="JsonException">
    /// JSON が不正、または必須項目の欠落・重複・未知の欄や種別や範囲・配列の null がある場合。どのメッセージも先頭にパスが付く。
    /// </exception>
    public static Glossary Load(string path)
    {
        var glossary = DataJson.Deserialize<Glossary>(StrictUtf8File.ReadAllText(path), path)
            ?? throw new JsonException($"{path}: 空のファイルです");
        if (glossary.Schema != CurrentSchema)
        {
            throw new JsonException($"{path}: 未対応の形式バージョン {glossary.Schema}（対応: {CurrentSchema}）");
        }

        var problems = new List<string>();
        if (glossary.Terms.IsDefault)
        {
            // "terms" の欠けを用語 0 語の用語集として黙って読むと、translation-check の用語の検査と、訳語の英字（社名など）を許す働きが
            // 全部消える（綴り違いの "Terms" は未知の欄として Deserialize が拒む）。用語が無いときの空の配列 [] は今までどおり許す
            problems.Add("terms がありません（用語が無いときは \"terms\": [] と書きます）");
        }
        var rules = glossary.Rules.IsDefault ? [] : glossary.Rules;
        var terms = glossary.Terms.IsDefault ? [] : glossary.Terms;
        // 配列の null の要素は、要素に触れる前に位置で示す（System.Text.Json は型の null 許容の注釈を見ずに null のまま通す）
        problems.AddRange(rules.Select((r, i) => r is null ? $"rules[{i}] が null です" : null).OfType<string>());
        problems.AddRange(terms.SelectMany((t, i) => t is null ? [$"terms[{i}] が null です"] : ValidateTerm(t, i)));
        var present = terms.Where(t => t is not null).ToList();
        // 同じ見出し語が同じ範囲に 2 回あると、どちらの訳語を使うか決まらない
        problems.AddRange(present
            .SelectMany(t => (t.Scopes.IsDefaultOrEmpty ? TranslationScope.All : t.Scopes).Select(s => (t.En, Scope: s)))
            .GroupBy(x => x, x => x)
            .Where(g => g.Count() > 1)
            .Select(g => $"見出し語「{g.Key.En}」が範囲 {g.Key.Scope} で重複しています"));
        problems.AddRange(CaseOnlyConflicts(present));
        if (problems.Count > 0)
        {
            throw new JsonException($"{path}: 用語集に誤りがあります:\n  " + string.Join("\n  ", problems));
        }
        return glossary with { Rules = rules, Terms = terms };
    }

    private static IEnumerable<string> ValidateTerm(GlossaryTerm t, int index)
    {
        string where = $"terms[{index}]（{t.En}）";
        if (string.IsNullOrWhiteSpace(t.En) || string.IsNullOrWhiteSpace(t.Ja))
        {
            yield return $"{where}: en と ja が必要です";
        }
        if (!Kinds.Contains(t.Kind))
        {
            yield return $"{where}: 未知の種別 {t.Kind}（{string.Join(" / ", Kinds)}）";
        }
        foreach (string scope in t.Scopes.IsDefault ? [] : t.Scopes.Where(s => !TranslationScope.All.Contains(s)))
        {
            yield return $"{where}: 未知の範囲 {scope}";
        }
    }

    /// <summary>
    /// 同じ範囲に、大文字小文字だけが違う見出し語の組（一般語 "walker" と固有名詞 "Walker" など）があり、訳語が違うものを問題として返す
    /// （敵対的検証 translation_data-05）。
    /// </summary>
    /// <remarks>
    /// 小文字で始まる見出し語は大文字小文字を区別せずに照合する（<see cref="GlossaryMatcher.IsCaseSensitive"/>）ので、固有名詞だけの文
    /// "Walker stood up." にも一般語の "walker" が固有名詞と同じ位置・同じ長さで当たる。長さの同じ一致は入れ子として除かない
    /// （<see cref="GlossaryMatch.IsInside"/>）ので、訳語が違うと、どちらの訳語で訳しても片方の「訳語が無い」が必ず出る。
    /// 以前の重複の検査は見出し語を序数で比べるので、この組を読んでいた。
    /// - 訳語が同じ組（今の用語集の "New Frontier" と "new frontier"）は、どちらが当たっても求める訳語が同じなので通す。
    /// - どちらも大文字で始まる組（大文字小文字を区別して照合する）は、同じ語に両方が当たることが無いので対象外。
    /// - en が空・空白の項目は <see cref="ValidateTerm"/> が別に拒むので、ここでは見ない（en[0] に触れないため）。
    /// </remarks>
    private static IEnumerable<string> CaseOnlyConflicts(IEnumerable<GlossaryTerm> terms) => terms
        .Where(t => !string.IsNullOrWhiteSpace(t.En))
        .SelectMany(t => (t.Scopes.IsDefaultOrEmpty ? TranslationScope.All : t.Scopes).Select(s => (Term: t, Scope: s)))
        .GroupBy(x => (Key: x.Term.En.ToLowerInvariant(), x.Scope))
        .Where(g => g.Select(x => x.Term.En).Distinct(StringComparer.Ordinal).Count() > 1
            && g.Any(x => !GlossaryMatcher.IsCaseSensitive(x.Term.En))
            && g.Select(x => x.Term.Ja).Distinct(StringComparer.Ordinal).Count() > 1)
        .Select(g =>
            $"見出し語「{string.Join("」「", g.Select(x => x.Term.En).Distinct(StringComparer.Ordinal))}」が範囲 {g.Key.Scope} で"
            + $"大文字小文字だけ違い、訳語が違います（「{string.Join("」「", g.Select(x => x.Term.Ja).Distinct(StringComparer.Ordinal))}」。"
            + "小文字で始まる見出し語は大文字小文字を区別せずに当たるので、同じ語に両方が当たります）");

    /// <summary>指定した範囲の用語で、英文中の出現を調べる照合器を作る。</summary>
    public GlossaryMatcher MatcherFor(string scope) => new(Terms.Where(t => t.AppliesTo(scope)));
}

/// <summary>英文の中の用語の一致 1 か所。</summary>
/// <param name="Term">一致した用語。</param>
/// <param name="Index">英文の中の開始位置（文字単位）。</param>
/// <param name="Length">一致の長さ（複数形の語尾を含む）。</param>
public readonly record struct GlossaryMatch(GlossaryTerm Term, int Index, int Length)
{
    /// <summary>
    /// この一致の範囲が、より長い別の一致の範囲に完全に含まれるか（"Paper Crane Inn" の中の "Crane" など）。
    /// </summary>
    /// <remarks>長さが同じ一致（同じ範囲に当たる別の用語）は含まれるとみなさない。どちらの訳語を使うかを決められないため。</remarks>
    public bool IsInside(GlossaryMatch other) =>
        other.Length > Length && other.Index <= Index && Index + Length <= other.Index + other.Length;
}

/// <summary>
/// 英文に現れる用語を探す（用語ごとの正規表現を作り置きする）。
/// </summary>
/// <remarks>
/// - 大文字で始まる見出し語（固有名詞）は大文字・小文字を区別する（"Duck" と動詞 "duck" を分けるため）。
/// - 小文字の見出し語は区別せず、複数形も一致とみなす（s。語尾が s・x・z・ch・sh・o の語は es も。<see cref="PluralSuffix"/>）。
/// - 前後が英字でないことを単語の境界とする（"Lee's" の "Lee" は一致、"Leeway" は不一致）。
/// </remarks>
public sealed class GlossaryMatcher
{
    private readonly ImmutableArray<(GlossaryTerm Term, Regex Pattern)> _patterns;

    public GlossaryMatcher(IEnumerable<GlossaryTerm> terms)
    {
        _patterns = terms.Select(t => (t, PatternFor(t.En))).ToImmutableArray();
    }

    /// <summary>照合する用語。</summary>
    public IEnumerable<GlossaryTerm> Terms => _patterns.Select(p => p.Term);

    /// <summary>英文に現れる用語（用語集の順）。</summary>
    /// <remarks>
    /// 用語ごとに独立して探すので、長い見出し語（"Paper Crane Inn"）の中に入った短い見出し語（"crane"）も返す。
    /// 作業票の用語の一覧はこれを使う（短い用語の訳語も参考に示す）。訳文の検査で入れ子を除くときは <see cref="FindMatches"/> を使う。
    /// </remarks>
    public IReadOnlyList<GlossaryTerm> FindIn(string english) =>
        _patterns.Where(p => p.Pattern.IsMatch(english)).Select(p => p.Term).ToList();

    /// <summary>
    /// 英文に現れる用語の一致を、位置と長さ付きですべて返す（用語集の順。同じ用語の中では出現順）。
    /// </summary>
    /// <remarks>
    /// 長い用語の一致の範囲に入った短い用語の一致を見分けるために使う（<see cref="GlossaryMatch.IsInside"/>）。
    /// 用語ごとの一致の判定（単語の境界・大文字小文字・複数形）は <see cref="FindIn"/> と同じ。
    /// </remarks>
    public IReadOnlyList<GlossaryMatch> FindMatches(string english) =>
        _patterns.SelectMany(p => p.Pattern.Matches(english).Select(m => new GlossaryMatch(p.Term, m.Index, m.Length))).ToList();

    /// <summary>
    /// 見出し語を大文字小文字を区別して照合するか（大文字で始まる見出し語＝固有名詞）。区別しない見出し語は複数形も一致とみなす。
    /// </summary>
    /// <remarks>
    /// <see cref="Glossary.Load"/> の「同じ範囲で大文字小文字だけ違う見出し語」の検査も同じ判定を使う（照合と検査の判定を食い違わせないため。
    /// 敵対的検証 translation_data-05）。en は空でないこと（用語集の読み込みが空・空白の en を拒む）。
    /// </remarks>
    internal static bool IsCaseSensitive(string en) => char.IsUpper(en[0]);

    /// <summary>複数形に "es" を付ける語の語尾（box → boxes・church → churches・dish → dishes・bus → buses・waltz → waltzes・domino → dominoes）。</summary>
    private static readonly ImmutableArray<string> EsPluralEndings = ["s", "x", "z", "ch", "sh", "o"];

    /// <summary>
    /// 小文字の見出し語の後ろに付ける、複数形の語尾の正規表現。
    /// </summary>
    /// <remarks>
    /// "es" は語尾が s・x・z・ch・sh・o の語だけに許し、ほかの語は "s" だけにする（敵対的検証 translation_data-05）。
    /// 以前は一律に "(?:e?s)?" を付けていたので、hat が "hates"、plan が "planes"、car が "cares" のような別の語にも当たり、
    /// 訳文の検査で誤った「訳語が無い」を出し、作業票の用語の一覧にも誤った用語が載った。
    /// s・x・z・ch・sh・o で終わる語は、今までどおり "s" だけの形も許す（o で終わる語には radio → radios のような s だけの複数形も多い）。
    /// 今の用語集（766 語）と英語原文では、照合の結果は直す前と変わらない（"es" の一致は domino → dominoes・juice box → juice boxes だけで、
    /// どちらも o・x で終わる語）。
    /// </remarks>
    private static string PluralSuffix(string en) =>
        EsPluralEndings.Any(ending => en.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) ? "(?:e?s)?" : "s?";

    private static Regex PatternFor(string en)
    {
        bool properNoun = IsCaseSensitive(en);
        string body = Regex.Escape(en) + (properNoun ? "" : PluralSuffix(en));
        var options = RegexOptions.CultureInvariant | (properNoun ? RegexOptions.None : RegexOptions.IgnoreCase);
        return new Regex($"(?<![A-Za-z]){body}(?![A-Za-z])", options);
    }
}

/// <summary>
/// 話者 1 名の、ある範囲（シーズン）での人物設定と口調。
/// </summary>
/// <param name="Speaker">landb の話者名（大文字。例: "LEE"）。</param>
/// <param name="Scope">範囲（<see cref="TranslationScope"/>）。</param>
/// <param name="Ja">日本語の呼び名（例: "リー"）。</param>
/// <param name="FirstPerson">一人称（例: "俺"）。</param>
/// <param name="Profile">人物像（年齢・立場・性格など）。</param>
/// <param name="Speech">口調（文末・語彙・相手の呼び方など）。</param>
public sealed record CharacterProfile(string Speaker, string Scope, string Ja, string FirstPerson, string Profile, string Speech);

/// <summary>
/// キャラクター設定（translation\characters.json）。話者ごとの口調を訳者間で揃えるために使う。
/// </summary>
public sealed record CharacterSheet(int Schema, ImmutableArray<CharacterProfile> Characters)
{
    public const int CurrentSchema = 1;
    public const string FileName = "characters.json";

    /// <summary>空の設定（ファイルが無い場合に使う）。</summary>
    public static readonly CharacterSheet Empty = new(CurrentSchema, []);

    /// <remarks>
    /// 用語集（<see cref="Glossary.Load"/>）と同じく、厳密な UTF-8 で読み、JSON の誤り・未知の欄・同じ欄の重複にはパスを付け、
    /// characters の欠けと配列の null の要素も「キャラクター設定に誤りがあります」に並べる（敵対的検証 translation_data-03。
    /// 以前は "characters": [null] が検査の中の NullReferenceException で translation-workbook ごと落ちていた）。
    /// </remarks>
    /// <exception cref="InvalidDataException">UTF-8 として不正なバイト列がある（メッセージにパスが入る）。</exception>
    /// <exception cref="JsonException">
    /// JSON が不正、または必須項目の欠落・重複・未知の欄や範囲・配列の null がある場合。どのメッセージも先頭にパスが付く。
    /// </exception>
    public static CharacterSheet Load(string path)
    {
        var sheet = DataJson.Deserialize<CharacterSheet>(StrictUtf8File.ReadAllText(path), path)
            ?? throw new JsonException($"{path}: 空のファイルです");
        if (sheet.Schema != CurrentSchema)
        {
            throw new JsonException($"{path}: 未対応の形式バージョン {sheet.Schema}（対応: {CurrentSchema}）");
        }

        var problems = new List<string>();
        if (sheet.Characters.IsDefault)
        {
            // "characters" の欠けを 0 人として黙って読まない（綴り違いの "Characters" は未知の欄として Deserialize が拒む）。空の配列 [] は許す
            problems.Add("characters がありません（設定が無いときは \"characters\": [] と書きます）");
        }
        var characters = sheet.Characters.IsDefault ? [] : sheet.Characters;
        // null の要素は、要素の欄に触れる前に位置で示し、ほかの検査からは除く
        problems.AddRange(characters
            .Select((c, i) => (c, i))
            .Where(x => x.c is null || new[] { x.c.Speaker, x.c.Scope, x.c.Ja, x.c.FirstPerson, x.c.Profile, x.c.Speech }.Any(string.IsNullOrWhiteSpace))
            .Select(x => x.c is null
                ? $"characters[{x.i}] が null です"
                : $"characters[{x.i}]（{x.c.Speaker}）: speaker / scope / ja / firstPerson / profile / speech が必要です"));
        var present = characters.Where(c => c is not null).ToList();
        problems.AddRange(present.Where(c => !TranslationScope.All.Contains(c.Scope)).Select(c => $"{c.Speaker}: 未知の範囲 {c.Scope}"));
        problems.AddRange(present.GroupBy(c => (c.Speaker, c.Scope)).Where(g => g.Count() > 1)
            .Select(g => $"{g.Key.Speaker}（{g.Key.Scope}）が重複しています"));
        if (problems.Count > 0)
        {
            throw new JsonException($"{path}: キャラクター設定に誤りがあります:\n  " + string.Join("\n  ", problems));
        }
        return sheet with { Characters = characters };
    }

    /// <summary>話者と範囲で探す。見つからなければ null。</summary>
    public CharacterProfile? Find(string speaker, string scope) =>
        Characters.FirstOrDefault(c => c.Speaker == speaker && c.Scope == scope);
}

/// <summary>人が編集するデータファイル（用語集・人物設定）の JSON 設定と読み込み。</summary>
internal static class DataJson
{
    /// <remarks>
    /// コメントと末尾のカンマは許す（人が編集するため）。
    /// 未知の欄（UnmappedMemberHandling.Disallow）と同じ欄の重複（AllowDuplicateProperties = false）は拒む（敵対的検証 translation_data-03）。
    /// 以前は、項目の "Check": false（大文字の C）が黙って捨てられて検査が有効のまま、ルートの "terms" を "Terms" と綴ると
    /// 用語 0 語の用語集として黙って読まれ（translation-check の用語の注意がすべて消えた）、同じ欄を 2 回書くと後の値が黙って勝った。
    /// 今の用語集・人物設定の欄（en・ja・kind・note・check・scopes、speaker・scope・ja・firstPerson・profile・speech）はこの設定でそのまま読める。
    /// AllowDuplicateProperties は System.Text.Json 10 の設定（TelltaleToolKit が参照する System.Text.Json 10.0.0 を使っている）。
    /// </remarks>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
    };

    /// <summary>
    /// JSON を <see cref="Options"/> で読む。JSON の誤り（構文・型・未知の欄・同じ欄の重複・空の文字列）の例外には、ファイルのパスを付け直す。
    /// </summary>
    /// <remarks>
    /// System.Text.Json の例外のメッセージにはファイル名が入らず、用語集・人物設定・訳文のどれが壊れているかが分からないので、
    /// 訳文ファイル（<see cref="TranslationFile.FromJson"/>）と同じく、型は JsonException のままでパスと位置を付け直す
    /// （呼び出し側（開発用 CLI の catch）の扱いを変えない。敵対的検証 translation_data-03）。
    /// </remarks>
    /// <param name="json">ファイルの中身。</param>
    /// <param name="path">エラーのメッセージの先頭に付けるファイルのパス。</param>
    /// <returns>読んだ値。JSON が null のときは null。</returns>
    public static T? Deserialize<T>(string json, string path) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (JsonException ex)
        {
            throw new JsonException($"{path}: {ex.Message}", ex.Path, ex.LineNumber, ex.BytePositionInLine, ex);
        }
    }
}
