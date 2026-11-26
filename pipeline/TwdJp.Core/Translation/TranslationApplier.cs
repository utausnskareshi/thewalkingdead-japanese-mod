using System.Collections.Immutable;
using TwdJp.Formats.Landb;

namespace TwdJp.Core.Translation;

/// <summary>訳文を適用できなかった理由。</summary>
public enum ApplyIssueKind
{
    /// <summary>landb にその ID のエントリが無い。</summary>
    UnknownId,

    /// <summary>同じ ID のエントリが landb に複数ある。</summary>
    AmbiguousId,

    /// <summary>英語原文がハッシュと一致しない（ゲームのバージョン違い等）。</summary>
    SourceChanged,

    /// <summary>訳文のタグが原文と一致しない。</summary>
    TagMismatch,
}

/// <summary>適用できなかった訳文 1 件。</summary>
public sealed record ApplyIssue(int Id, ApplyIssueKind Kind, string Detail);

/// <summary>適用結果。</summary>
/// <param name="File">訳文を適用した landb。</param>
/// <param name="Applied">適用した件数。</param>
/// <param name="Issues">適用しなかった訳文（該当エントリは英語のまま残る）。</param>
public sealed record ApplyResult(LandbFile File, int Applied, ImmutableArray<ApplyIssue> Issues);

/// <summary>
/// 英語 landb に訳文を適用する（純粋関数。入力は変更しない）。
/// </summary>
/// <remarks>
/// 安全側に倒す: 原文が想定と違う・タグが合わない訳文は適用せず英語のまま残し、理由を報告する。
/// 1 件の問題でファイル全体を失敗させない（日本語化の他の部分は使えるようにするため）。
/// </remarks>
public static class TranslationApplier
{
    /// <param name="english">利用者のゲームから取り出した英語 landb。</param>
    /// <param name="translation">訳文。</param>
    /// <param name="speakers">話者名の対訳（英語名 → 日本語名）。空なら話者名は変えない。</param>
    public static ApplyResult Apply(LandbFile english, TranslationFile translation, IReadOnlyDictionary<string, string> speakers)
    {
        var byId = english.Entries.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.ToList());
        var issues = ImmutableArray.CreateBuilder<ApplyIssue>();
        var accepted = new Dictionary<int, string>();

        foreach (var t in translation.Entries)
        {
            var matches = byId.GetValueOrDefault(t.Id) ?? [];
            if (matches.Count == 0)
            {
                issues.Add(new ApplyIssue(t.Id, ApplyIssueKind.UnknownId, "原文にこの ID がありません"));
                continue;
            }
            if (matches.Count > 1)
            {
                issues.Add(new ApplyIssue(t.Id, ApplyIssueKind.AmbiguousId, $"同じ ID が {matches.Count} 件あります"));
                continue;
            }

            string source = matches[0].Text.Value;
            if (SourceHash.Of(source) != t.Src)
            {
                issues.Add(new ApplyIssue(t.Id, ApplyIssueKind.SourceChanged, "英語原文が訳文作成時と異なります"));
                continue;
            }
            var tagProblems = LandbMarkup.CompareTags(source, t.Ja);
            if (tagProblems.Count > 0)
            {
                issues.Add(new ApplyIssue(t.Id, ApplyIssueKind.TagMismatch, string.Join(", ", tagProblems)));
                continue;
            }
            accepted[t.Id] = t.Ja;
        }

        var entries = english.Entries
            .Select(e => e with
            {
                Text = accepted.TryGetValue(e.Id, out string? ja) ? LandbString.Utf8(ja) : e.Text,
                Speaker = speakers.TryGetValue(e.Speaker.Value, out string? name) ? LandbString.Utf8(name) : e.Speaker,
            })
            .ToImmutableArray();

        return new ApplyResult(english with { Entries = entries }, accepted.Count, issues.ToImmutable());
    }
}
