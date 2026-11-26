using System.Collections.Immutable;
using TwdJp.Formats.Landb;

namespace TwdJp.Core.Translation;

/// <summary>
/// 翻訳メモリのキー: 話者名と英語原文（タグ込みの完全一致）。
/// </summary>
/// <remarks>
/// 日本語は話者によって口調が変わる（同じ "I'm sorry." でもリーは「すまない」、クレメンタインは「ごめんなさい」）ため、
/// 英文だけでなく話者も含めて一致を判定する。タグが違えば訳文に入れるタグも違うので、タグも含めて比べる。
/// </remarks>
public readonly record struct MemoryKey(string Speaker, string English)
{
    public static MemoryKey Of(LandbEntry entry) => new(entry.Speaker.Value, entry.Text.Value);
}

/// <summary>翻訳メモリに登録された訳文 1 件と、その出所。</summary>
public sealed record MemoryHit(string Ja, TranslationStatus Status, string Set, string Landb, int Id);

/// <summary>同じキーに異なる訳文が付いている箇所（表記の不統一）。</summary>
public sealed record MemoryConflict(MemoryKey Key, ImmutableArray<MemoryHit> Variants);

/// <summary>
/// 既存の訳文から作る翻訳メモリ。同じ「話者＋英文」の行に同じ訳を再利用するのに使う。
/// </summary>
/// <param name="Entries">キーごとの採用訳（状態が高いもの、同じなら先に見つかったもの）。</param>
/// <param name="Conflicts">同じキーで訳文が食い違っている箇所。</param>
public sealed record TranslationMemory(ImmutableDictionary<MemoryKey, MemoryHit> Entries, ImmutableArray<MemoryConflict> Conflicts)
{
    /// <summary>
    /// 訳文ファイルと、それに対応する英語 landb の組から作る。
    /// 原文のハッシュが合わない訳文と、タグが原文と合わない訳文（どちらも TranslationApplier が適用しないもの）は使わない。
    /// </summary>
    /// <remarks>
    /// タグの合わない訳文を採ると、状態の高いもの（手直し）が優先されるため、同じキーに正しい機械翻訳があっても壊れた方が採用訳になり、
    /// translation-fill が同じ「話者＋英文」の未訳の行にそれを写して、適用できない行が広がっていた（作業票の［メモリ］の提案も同じ）。
    /// 受け入れの条件を適用と同じにして、使える訳文だけを流用する。食い違いの一覧（Conflicts）からも外れるが、
    /// その訳文は translation-check が適用できない訳文（TagMismatch）として別に出す。
    /// </remarks>
    public static TranslationMemory Build(IEnumerable<(TranslationFile Translation, LandbFile English)> sources)
    {
        var hits = sources.SelectMany(s =>
        {
            // ID が重複するエントリは適用できない（TranslationApplier と同じ扱い）ので対象外
            var byId = s.English.Entries.GroupBy(e => e.Id).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());
            return s.Translation.Entries
                .Where(t => byId.TryGetValue(t.Id, out var e)
                    && SourceHash.Of(e.Text.Value) == t.Src
                    && LandbMarkup.CompareTags(e.Text.Value, t.Ja).Count == 0)
                .Select(t => (Key: MemoryKey.Of(byId[t.Id]), Hit: new MemoryHit(t.Ja, t.Status, s.Translation.Set, s.Translation.Landb, t.Id)));
        }).ToList();

        var groups = hits.GroupBy(h => h.Key, h => h.Hit).ToList();
        var entries = groups.ToImmutableDictionary(
            g => g.Key,
            // 状態の高いもの（校正済み > 手直し > 機械翻訳）を優先。OrderByDescending は安定なので同順位は先勝ち
            g => g.OrderByDescending(h => h.Status).First());
        var conflicts = groups
            .Where(g => g.Select(h => h.Ja).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(g => new MemoryConflict(g.Key, [.. g]))
            .ToImmutableArray();
        return new TranslationMemory(entries, conflicts);
    }

    /// <summary>キーに対応する採用訳。無ければ null。</summary>
    public MemoryHit? Find(MemoryKey key) => Entries.GetValueOrDefault(key);
}

/// <summary>
/// 翻訳メモリで未訳の行を埋める（純粋関数）。
/// </summary>
public static class TranslationFiller
{
    /// <summary>
    /// 訳文の無い翻訳対象行のうち、翻訳メモリに同じ「話者＋英文」があるものの訳文を作る。
    /// 埋めた訳文の状態は機械翻訳（<see cref="TranslationStatus.Machine"/>）とする（文脈が違うため、校正の対象に戻す）。
    /// </summary>
    /// <returns>追加する訳文（landb 内の出現順）。</returns>
    public static ImmutableArray<TranslationEntry> Fill(LandbFile english, TranslationFile? existing, TranslationMemory memory)
    {
        var translated = existing?.Entries.Select(e => e.Id).ToHashSet() ?? [];
        return english.Entries
            .GroupBy(e => e.Id).Where(g => g.Count() == 1).Select(g => g.Single())
            .Where(e => !translated.Contains(e.Id) && LandbMarkup.HasTranslatableText(e.Speaker.Value, e.Text.Value))
            .Select(e => (Entry: e, Hit: memory.Find(MemoryKey.Of(e))))
            .Where(x => x.Hit is not null)
            .Select(x => new TranslationEntry(x.Entry.Id, SourceHash.Of(x.Entry.Text.Value), x.Hit!.Ja, TranslationStatus.Machine))
            .ToImmutableArray();
    }
}
