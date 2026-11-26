using System.Collections.Immutable;
using System.Text.RegularExpressions;
using TwdJp.Formats.Landb;

namespace TwdJp.Core.Translation;

/// <summary>選択肢と台詞の組を自動でそろえず、人の判断に回す理由。</summary>
public enum ChoiceReviewReason
{
    /// <summary>同じ英文の台詞が近くに無く、離れた位置にだけある（同じ発言とは限らない）。</summary>
    FarLine,

    /// <summary>選択肢の英文に角括弧の指示やタグがある（台詞の訳をそのまま使うと［…］やタグが消える）。</summary>
    ChoiceMarkup,

    /// <summary>選択肢の末尾に句読点が無く、台詞にはある（"Manure" のような調べる物の名前かもしれない）。</summary>
    LabelLike,

    /// <summary>同じ範囲に同じ英文の台詞が複数あり、その訳が食い違っている。</summary>
    Ambiguous,

    /// <summary>
    /// 選択肢と台詞の英文で、文末の "..." の有無が違う（"Sure." と "Sure..."、"Sure?" と "Sure?..."）。
    /// </summary>
    /// <remarks>
    /// 組は末尾の句点を除いて探すので同じ組になるが、英語でも選択肢と台詞で "." と "..." を書き分けていることがあり、
    /// 台詞の訳（文末「……」）をそのまま入れると選択肢の文末が英語と逆になる。これまでの自動のそろえ 9 件はすべてこの形で、
    /// 人の判断で戻されていたため、自動ではそろえず人の判断に回す（2026-11-25 の決定 D5）。
    /// 既存の値の数値を変えないよう、末尾に足している。
    /// </remarks>
    EllipsisDiffers,
}

/// <summary>選択肢と、同じ英文の台詞の組。</summary>
/// <param name="ChoiceId">選択肢の mID。</param>
/// <param name="ChoiceEnglish">選択肢の英文。</param>
/// <param name="ChoiceJa">選択肢の現在の訳文。</param>
/// <param name="LineId">台詞の mID。</param>
/// <param name="Offset">選択肢から見た台詞の位置（landb 内の行数。後なら正、前なら負）。</param>
/// <param name="LineJa">台詞の訳文（タグ込み）。</param>
public sealed record ChoicePair(int ChoiceId, string ChoiceEnglish, string ChoiceJa, int LineId, int Offset, string LineJa);

/// <summary>台詞の訳にそろえた選択肢。</summary>
/// <param name="Pair">選択肢と台詞の組（<see cref="ChoicePair.ChoiceJa"/> は書き換える前の訳）。</param>
/// <param name="Updated">書き換えた後の訳文。</param>
public sealed record ChoiceAlignment(ChoicePair Pair, TranslationEntry Updated);

/// <summary>人の判断に回す組。</summary>
public sealed record ChoiceReview(ChoicePair Pair, ChoiceReviewReason Reason);

/// <summary>landb 1 本分の突き合わせの結果。</summary>
/// <param name="Aligned">台詞の訳にそろえた選択肢（landb 内の出現順）。</param>
/// <param name="Reviews">要確認の組（landb 内の出現順）。</param>
/// <param name="Untranslated">選択肢か台詞が未訳のため、突き合わせられなかった組の数。</param>
/// <param name="HumanEdited">訳が食い違っているが、人が直した選択肢なので変えなかった数。</param>
public sealed record ChoiceAlignResult(
    ImmutableArray<ChoiceAlignment> Aligned,
    ImmutableArray<ChoiceReview> Reviews,
    int Untranslated,
    int HumanEdited);

/// <summary>
/// 選択肢（話者なし）の訳を、同じ英文の主人公の台詞の訳にそろえる（純粋関数）。
/// </summary>
/// <remarks>
/// 選択肢を選ぶと、主人公が同じ英文の台詞を話すことが多い（"Sure." を選ぶと LEE が "{happyA}Sure." と言う）。
/// 翻訳メモリは「話者＋英文」で訳を流用するため、短い選択肢には別の場面の訳が入り、その後の台詞と食い違うことがある。
/// 台詞は場面の中で訳している（メモリの訳が合わなければ翻訳担当が報告して直す）ので、台詞の訳を正として選択肢をそろえる。
/// 台詞の探し方（S1 第 1・2 話の実データで確かめた範囲）:
/// <code>
/// 1. 選択肢の直後 15 行 → 無ければ直前 6 行で、いちばん近い主人公の台詞。ここで見つかった組だけを自動でそろえる
/// 2. 直後 16～50 行 → 直前 7～50 行。話題を選ぶ選択肢では台詞が遠いことがある一方、
///    別の場面の "Yeah." なども拾ってしまうので、訳が違っても要確認として報告するだけにする
/// </code>
/// 英文は、タグ・角括弧の指示・末尾の句点を除き、大文字と小文字を区別せずに比べる（組は末尾の句点を除いて探すが、
/// 文末の "..." の有無が違う組は自動でそろえず要確認にする）。訳文はタグと、タグだけを入れた角括弧（"[{FearA}]"）を除いて比べる。
/// 人が直した選択肢（手直し・校正済み）は、人の判断を優先して変えない。
/// </remarks>
public static partial class ChoiceAligner
{
    /// <summary>自動でそろえる範囲: 選択肢の直後の行数。</summary>
    public const int NearAfter = 15;

    /// <summary>自動でそろえる範囲: 直後に無いときに探す、選択肢の直前の行数。</summary>
    public const int NearBefore = 6;

    /// <summary>要確認として探す範囲: 選択肢の前後の行数。</summary>
    public const int FarRange = 50;

    /// <summary>
    /// 台詞を探す範囲（選択肢からの相対位置を近い順に並べたもの）。先頭から試し、同じ英文の台詞が見つかった範囲を使う。
    /// Far は要確認にする範囲。
    /// </summary>
    private static readonly ImmutableArray<(bool Far, ImmutableArray<int> Offsets)> SearchRanges =
    [
        (false, [.. Enumerable.Range(1, NearAfter)]),
        (false, [.. Enumerable.Range(1, NearBefore).Select(o => -o)]),
        (true, [.. Enumerable.Range(NearAfter + 1, FarRange - NearAfter)]),
        (true, [.. Enumerable.Range(NearBefore + 1, FarRange - NearBefore).Select(o => -o)]),
    ];

    /// <summary>連続する空白（改行を含む）。</summary>
    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    /// <summary>
    /// landb 1 本分の選択肢を、同じ英文の主人公の台詞と突き合わせる。
    /// </summary>
    /// <param name="english">英語 landb（並び順が台本順）。</param>
    /// <param name="translation">この landb の訳文。</param>
    /// <param name="players">主人公の話者名（S1 は "LEE"）。選択肢を選んだときに話すのはこの話者。</param>
    public static ChoiceAlignResult Align(LandbFile english, TranslationFile translation, IReadOnlySet<string> players)
    {
        var entries = english.Entries;

        // ID が重複するエントリは訳文を適用できない（TranslationApplier と同じ扱い）ので対象外
        var byId = entries.GroupBy(e => e.Id).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());

        // 原文が変わった訳文は使わない（未訳として扱う）
        var translated = translation.Entries
            .Where(t => byId.TryGetValue(t.Id, out var e) && SourceHash.Of(e.Text.Value) == t.Src)
            .ToDictionary(t => t.Id);

        // 英文の比較用の形は全エントリについて一度だけ作る
        var keys = entries.Select(e => MatchKey(e.Text.Value)).ToImmutableArray();

        var outcomes = Enumerable.Range(0, entries.Length)
            .Where(i => byId.ContainsKey(entries[i].Id) && IsChoice(entries[i]) && keys[i].Length > 0)
            .Select(i => Judge(entries, keys, i, players, byId, translated))
            .OfType<Outcome>()
            .ToList();

        return new ChoiceAlignResult(
            [.. outcomes.OfType<AlignedOutcome>().Select(o => o.Value)],
            [.. outcomes.OfType<ReviewOutcome>().Select(o => o.Value)],
            outcomes.OfType<UntranslatedOutcome>().Count(),
            outcomes.OfType<HumanEditedOutcome>().Count());
    }

    /// <summary>
    /// 選択肢 1 件を判定する。同じ英文の台詞が無い、または訳が既に同じなら null。
    /// </summary>
    private static Outcome? Judge(
        ImmutableArray<LandbEntry> entries,
        ImmutableArray<string> keys,
        int index,
        IReadOnlySet<string> players,
        IReadOnlyDictionary<int, LandbEntry> byId,
        IReadOnlyDictionary<int, TranslationEntry> translated)
    {
        var choice = entries[index];

        // 近い範囲から順に試し、同じ英文の主人公の台詞が最初に見つかった範囲を使う
        bool IsPartner(int offset)
        {
            int j = index + offset;
            return j >= 0 && j < entries.Length
                && players.Contains(entries[j].Speaker.Value)
                && byId.ContainsKey(entries[j].Id)
                && keys[j] == keys[index];
        }
        var found = SearchRanges
            .Select(r => (r.Far, Offsets: r.Offsets.Where(IsPartner).ToImmutableArray()))
            .FirstOrDefault(r => !r.Offsets.IsDefaultOrEmpty);
        if (found.Offsets.IsDefaultOrEmpty)
        {
            return null;
        }

        // 範囲内の台詞のうち訳のあるもの（近い順）。範囲内の台詞が未訳なら、遠い範囲には進まず未訳として数える
        var candidates = found.Offsets.Where(o => translated.ContainsKey(entries[index + o].Id)).ToImmutableArray();
        if (!translated.TryGetValue(choice.Id, out var current) || candidates.IsEmpty)
        {
            return new UntranslatedOutcome();
        }

        int offset = candidates[0];
        var line = translated[entries[index + offset].Id];
        string proposed = Visible(line.Ja);
        if (Visible(current.Ja) == proposed)
        {
            return null;
        }
        if (current.Status != TranslationStatus.Machine)
        {
            return new HumanEditedOutcome();
        }

        var pair = new ChoicePair(choice.Id, choice.Text.Value, current.Ja, line.Id, offset, line.Ja);
        ChoiceReviewReason? reason =
            found.Far ? ChoiceReviewReason.FarLine
            : HasMarkup(choice.Text.Value) ? ChoiceReviewReason.ChoiceMarkup
            : IsLabelLike(choice.Text.Value, entries[index + offset].Text.Value) ? ChoiceReviewReason.LabelLike
            : EndsWithEllipsis(choice.Text.Value) != EndsWithEllipsis(entries[index + offset].Text.Value) ? ChoiceReviewReason.EllipsisDiffers
            : candidates.Select(o => Visible(translated[entries[index + o].Id].Ja)).Distinct(StringComparer.Ordinal).Count() > 1
                ? ChoiceReviewReason.Ambiguous
            : null;

        // 選択肢の原文にはタグが無い（あれば上で要確認にしている）ので、台詞の訳からタグと、タグだけを入れた角括弧
        // （字幕の演技指示の中のタグを残した "[{FearA}]" の形。選択肢では角括弧がそのまま表示される）を除いたものをそのまま使う
        return reason is { } r
            ? new ReviewOutcome(new ChoiceReview(pair, r))
            : new AlignedOutcome(new ChoiceAlignment(pair, current with { Ja = proposed }));
    }

    /// <summary>選択肢（話者が無く、画面に表示される文字がある行）か。</summary>
    private static bool IsChoice(LandbEntry entry) =>
        entry.Speaker.Value.Length == 0 && LandbMarkup.HasTranslatableText(entry.Speaker.Value, entry.Text.Value);

    /// <summary>
    /// 英文の比較用の形: タグと角括弧の指示を除き、空白をまとめ、末尾の句点（"..." を含む）を除いて小文字にする。
    /// 選択肢の "Sure." と台詞の "[To player] {happyA}Sure" は同じ形になる。
    /// 組は末尾の句点を除いて探す（"Sure." と "Sure..." も組になる）が、文末の "..." の有無が違う組は
    /// <see cref="EndsWithEllipsis"/> で見分けて要確認にする（<see cref="ChoiceReviewReason.EllipsisDiffers"/>）。
    /// </summary>
    private static string MatchKey(string english) =>
        Whitespace().Replace(LandbMarkup.StripTags(LandbMarkup.RemoveDirections(english)), " ")
            .Trim().TrimEnd('.').TrimEnd().ToLowerInvariant();

    /// <summary>
    /// 英文の文末が "..."（句点 2 つ以上）か。タグと角括弧の指示を除いて見る（"[sad] {sadA}Sure..." は true、"Sure?..." も true）。
    /// </summary>
    /// <remarks>
    /// <see cref="MatchKey"/> は組を見つけるために末尾の句点をまとめて除くので、"Sure." と "Sure..." の区別はここで付ける。
    /// MatchKey で "..." を除かないようにすると組そのものが見つからなくなり、翻訳メモリの訳が入った選択肢を見つける目的が弱まる。
    /// </remarks>
    private static bool EndsWithEllipsis(string english) =>
        LandbMarkup.StripTags(LandbMarkup.RemoveDirections(english)).TrimEnd().EndsWith("..", StringComparison.Ordinal);

    /// <summary>
    /// 訳文の比較用の形: タグだけを入れた角括弧（"[{FearA}]"）とタグを除き、前後の空白を除く。
    /// </summary>
    /// <remarks>
    /// 台詞の訳には、英文の演技指示の中のタグを角括弧ごと残した形（"[{FearA}]待て。" 2026-11-14 の決定）がある。
    /// タグだけを除くと "[]" が残り、選択肢（角括弧がそのまま表示される）に「[]…」を書き込んでいたので、角括弧ごと除く
    /// （TranslationLint の字幕の角括弧の検査と同じ組み合わせ）。行の途中の "[{WorryA}]" も同じく除く。
    /// </remarks>
    private static string Visible(string ja) => LandbMarkup.StripTags(LandbMarkup.RemoveTagOnlyDirections(ja)).Trim();

    /// <summary>英文に角括弧の指示かタグがあるか。</summary>
    private static bool HasMarkup(string english) =>
        LandbMarkup.ExtractDirections(english).Count > 0 || LandbMarkup.ExtractTags(english).Count > 0;

    /// <summary>
    /// 選択肢の末尾に句読点が無く、台詞の末尾にはあるか。
    /// 調べる物の名前（"Manure"）と、それを見た主人公の台詞（"[pickup1] Manure."）の組がこの形になる。
    /// 本物の選択肢（"Definitely" と "[grim]Definitely."）もこの形になりうるので、自動ではそろえず人が判断する。
    /// </summary>
    private static bool IsLabelLike(string choiceEnglish, string lineEnglish)
    {
        static bool EndsWithLetterOrDigit(string s) => s.Length > 0 && char.IsLetterOrDigit(s[^1]);
        return EndsWithLetterOrDigit(LandbMarkup.StripTags(choiceEnglish).TrimEnd())
            && !EndsWithLetterOrDigit(LandbMarkup.StripTags(LandbMarkup.RemoveDirections(lineEnglish)).TrimEnd());
    }

    /// <summary>選択肢 1 件の判定結果。</summary>
    private abstract record Outcome;

    /// <summary>台詞の訳にそろえた。</summary>
    private sealed record AlignedOutcome(ChoiceAlignment Value) : Outcome;

    /// <summary>要確認にした。</summary>
    private sealed record ReviewOutcome(ChoiceReview Value) : Outcome;

    /// <summary>選択肢か台詞が未訳。</summary>
    private sealed record UntranslatedOutcome : Outcome;

    /// <summary>人が直した選択肢なので変えなかった。</summary>
    private sealed record HumanEditedOutcome : Outcome;
}
