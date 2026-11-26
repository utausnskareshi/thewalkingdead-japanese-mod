using System.Collections.Immutable;
using System.Text;
using TwdJp.Formats.Landb;

namespace TwdJp.Core.Translation;

/// <summary>作業票の行の状態。</summary>
public enum WorkbookLineKind
{
    /// <summary>訳す（この landb の訳文はあるが、原文が変わってハッシュが合わない行も含む）。</summary>
    Todo,

    /// <summary>この landb の訳文が既にある（訳さない。文脈として表示）。</summary>
    Translated,

    /// <summary>翻訳メモリに同じ「話者＋英文」の訳がある（訳さない。後で translation-fill が埋める）。</summary>
    Memory,

    /// <summary>同じ回の作業票で先に「訳す」になった行と同じ（訳さない。後で translation-fill が埋める）。</summary>
    Duplicate,
}

/// <summary>作業票の 1 行。</summary>
/// <param name="Id">landb エントリの mID。</param>
/// <param name="Speaker">話者名（空なら選択肢・UI）。</param>
/// <param name="English">訳す対象の英文（字幕では演技指示を除いたもの。タグは残す）。</param>
/// <param name="Directions">字幕から除いた演技指示（口調の手がかり）。</param>
/// <param name="Kind">状態。</param>
/// <param name="Ja">既にある訳文（<see cref="WorkbookLineKind.Translated"/> / <see cref="WorkbookLineKind.Memory"/> のとき）。</param>
public sealed record WorkbookLine(int Id, string Speaker, string English, ImmutableArray<string> Directions, WorkbookLineKind Kind, string? Ja)
{
    /// <summary>翻訳メモリのキー（元の英文から作る）。</summary>
    public required MemoryKey Key { get; init; }
}

/// <summary>landb 1 本分の作業票。</summary>
public sealed record WorkbookPage(string Set, string Landb, string Scope, ImmutableArray<WorkbookLine> Lines)
{
    /// <summary>訳す行の数。</summary>
    public int TodoCount => Lines.Count(l => l.Kind == WorkbookLineKind.Todo);

    /// <summary>この作業票で「訳す」にした行のキー（後続の作業票で重複を避けるため）。</summary>
    public IEnumerable<MemoryKey> TodoKeys => Lines.Where(l => l.Kind == WorkbookLineKind.Todo).Select(l => l.Key);
}

/// <summary>
/// 翻訳の作業票（翻訳担当に渡す、場面ごとの台本）を作る。英語を含むため work\ にだけ出力する。
/// </summary>
/// <remarks>
/// 台本順（landb 内の出現順）に、話者・状態・英文を並べる。同じ「話者＋英文」は 1 回だけ「訳す」にして、
/// 残りは translation-fill で同じ訳を埋める（訳の統一と作業量の削減のため）。
/// </remarks>
public static class Workbook
{
    /// <summary>出力形式の説明（作業票の先頭に書く）。</summary>
    public const string OutputFormat = """{"entries":[{"id":<ID>,"text":"<訳文>"}]}""";

    /// <summary>
    /// 作業票を作る（純粋関数）。
    /// </summary>
    /// <param name="english">英語 landb。</param>
    /// <param name="existing">この landb の既存の訳文（無ければ null）。</param>
    /// <param name="memory">翻訳メモリ。</param>
    /// <param name="pending">同じ回の先行する作業票で「訳す」にしたキー。</param>
    public static WorkbookPage Build(string set, string landb, LandbFile english, TranslationFile? existing, TranslationMemory memory, IReadOnlySet<MemoryKey> pending)
    {
        var translated = (existing?.Entries ?? []).ToDictionary(e => e.Id);
        var seen = new HashSet<MemoryKey>(pending);
        var lines = english.Entries
            .GroupBy(e => e.Id).Where(g => g.Count() == 1).Select(g => g.Single())
            .Where(e => LandbMarkup.HasTranslatableText(e.Speaker.Value, e.Text.Value))
            .Select(e =>
            {
                string speaker = e.Speaker.Value, text = e.Text.Value;
                var key = MemoryKey.Of(e);
                bool subtitle = speaker.Length > 0;
                string shown = subtitle ? LandbMarkup.RemoveDirections(text) : text;
                var directions = subtitle ? LandbMarkup.ExtractDirections(text).ToImmutableArray() : [];

                // 状態の判定順: この landb の既訳 → 原文が変わった既訳 → 翻訳メモリ → 同じ回の重複 → 訳す
                WorkbookLineKind kind;
                string? ja = null;
                if (translated.TryGetValue(e.Id, out var t) && t.Src == SourceHash.Of(text))
                {
                    (kind, ja) = (WorkbookLineKind.Translated, t.Ja);
                }
                else if (t is not null)
                {
                    // 訳文はあるが原文のハッシュが合わない行（ゲームの更新で英文が変わった等）。translation-fill は訳文ファイルに
                    // ID がある行を埋めないので、［メモリ］や［重複］にすると誰も訳し直さず古い訳文のまま残る（translation-check の
                    // SourceChanged も消えない）。メモリと重複を見ずに「訳す」にする（取り込むと translation-import が同じ ID を置き換える）。
                    // キーは登録し、後の同じキーの行は今までどおり［重複］にする（その行は訳文が無いので translation-fill が埋める）
                    seen.Add(key);
                    kind = WorkbookLineKind.Todo;
                }
                else if (memory.Find(key) is { } hit)
                {
                    (kind, ja) = (WorkbookLineKind.Memory, hit.Ja);
                }
                else
                {
                    kind = seen.Add(key) ? WorkbookLineKind.Todo : WorkbookLineKind.Duplicate;
                }
                return new WorkbookLine(e.Id, speaker, shown, directions, kind, ja) { Key = key };
            })
            .ToImmutableArray();
        return new WorkbookPage(set, landb, TranslationScope.Of(set), lines);
    }

    /// <summary>
    /// 作業票を文字列にする。
    /// </summary>
    /// <param name="glossary">この範囲の用語集。</param>
    /// <param name="characters">キャラクター設定。</param>
    public static string Render(WorkbookPage page, GlossaryMatcher glossary, CharacterSheet characters)
    {
        var sb = new StringBuilder();
        int count(WorkbookLineKind k) => page.Lines.Count(l => l.Kind == k);
        sb.AppendLine($"# 作業票: {page.Set} / {page.Landb}（範囲 {page.Scope}）");
        sb.AppendLine($"# 訳す {page.TodoCount} 行 / 表示行 {page.Lines.Length} 行"
            + $"（既訳 {count(WorkbookLineKind.Translated)}・メモリ {count(WorkbookLineKind.Memory)}・重複 {count(WorkbookLineKind.Duplicate)}）");
        sb.AppendLine($"# 出力: {OutputFormat}（［訳す］の行だけ）");
        sb.AppendLine();

        sb.AppendLine("## 話者");
        foreach (string speaker in page.Lines.Select(l => l.Speaker).Where(s => s.Length > 0).Distinct())
        {
            var c = characters.Find(speaker, page.Scope);
            sb.AppendLine(c is null
                ? $"- {speaker}: （設定なし。文脈から判断する）"
                : $"- {speaker} →「{c.Ja}」 一人称「{c.FirstPerson}」。{c.Profile} 口調: {c.Speech}");
        }
        sb.AppendLine();

        var terms = page.Lines.SelectMany(l => glossary.FindIn(LandbMarkup.StripTags(l.English))).Distinct().ToList();
        if (terms.Count > 0)
        {
            sb.AppendLine("## この場面の用語");
            foreach (var t in terms)
            {
                sb.AppendLine($"- {t.En} → {t.Ja}" + (t.Note is null ? "" : $"（{t.Note}）"));
            }
            sb.AppendLine();
        }

        sb.AppendLine("## 本文（台本順）");
        foreach (var l in page.Lines)
        {
            string who = l.Speaker.Length > 0 ? l.Speaker : "（話者なし・選択肢など）";
            string state = l.Kind switch
            {
                WorkbookLineKind.Todo => "［訳す］",
                WorkbookLineKind.Translated => "［既訳］",
                WorkbookLineKind.Memory => "［メモリ］",
                _ => "［重複・訳さない］",
            };
            // 演技指示（角括弧）の中の改行も、英文・訳文と同じく \n の 2 文字で表す（敵対的検証 translation_tools-07）。以前はそのまま出したので、
            // 角括弧の指示が改行をまたぐ字幕（LandbMarkup の角括弧の正規表現は改行も含む）で見出しが 2 行に割れ、見出しの次の行が英文で
            // なくなっていた（1 行 = 1 エントリの書式が崩れる）。改行の無い指示の見出しは今までと同じ文字列
            string directions = l.Directions.IsEmpty ? "" : $"（演技指示: {string.Join(" ", l.Directions.Select(EscapeLineBreaks))}）";
            sb.AppendLine($"### {l.Id} {who}{state}{directions}");
            sb.AppendLine(EscapeLineBreaks(l.English));
            if (l.Ja is not null)
            {
                sb.AppendLine("→ " + EscapeLineBreaks(l.Ja));
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// 本文中の改行を "\n" の 2 文字で表す（1 行 = 1 エントリの書式を崩さないため。訳文の JSON でも "\n" と書けば改行になる）。
    /// </summary>
    public static string EscapeLineBreaks(string text) => text.Replace("\r", "\\r").Replace("\n", "\\n");
}
