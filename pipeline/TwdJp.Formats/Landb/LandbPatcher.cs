using System.Collections.Immutable;

namespace TwdJp.Formats.Landb;

/// <summary>
/// 差し替え指示 1 件。null の項目は元のまま残す。
/// </summary>
/// <param name="Id">対象エントリの mID。</param>
/// <param name="Speaker">新しい話者名（null なら変更しない）。</param>
/// <param name="Text">新しい本文（null なら変更しない）。</param>
public sealed record LandbReplacement(int Id, string? Speaker, string? Text);

/// <summary>
/// landb のエントリを ID 指定で差し替える。
/// </summary>
public static class LandbPatcher
{
    /// <summary>
    /// 差し替えを適用した新しい <see cref="LandbFile"/> を返す（元のインスタンスは変更しない）。
    /// 差し替え文字列は常に UTF-8 で格納する。
    /// </summary>
    /// <exception cref="ArgumentException">
    /// 同じ ID の指示が重複している、ファイルに存在しない ID がある、または同じ ID のエントリが複数ある場合。
    /// </exception>
    public static LandbFile Apply(LandbFile file, IReadOnlyCollection<LandbReplacement> replacements)
    {
        var duplicated = replacements.GroupBy(r => r.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicated.Count > 0)
        {
            throw new ArgumentException($"差し替え指示の ID が重複しています: {string.Join(", ", duplicated)}");
        }

        var ambiguous = file.Entries.GroupBy(e => e.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var byId = replacements.ToDictionary(r => r.Id);
        var missing = byId.Keys.Where(id => !file.Entries.Any(e => e.Id == id)).ToList();
        if (missing.Count > 0)
        {
            throw new ArgumentException($"ファイルに存在しない ID があります: {string.Join(", ", missing)}");
        }
        var conflicting = byId.Keys.Where(ambiguous.Contains).ToList();
        if (conflicting.Count > 0)
        {
            throw new ArgumentException($"同じ ID のエントリが複数あり、差し替え先を特定できません: {string.Join(", ", conflicting)}");
        }

        var entries = file.Entries
            .Select(e => byId.TryGetValue(e.Id, out var r) ? ApplyOne(e, r) : e)
            .ToImmutableArray();
        return file with { Entries = entries };
    }

    /// <summary>
    /// 指定 ID 以外で、画面に表示される文字を持つ全エントリの本文先頭（タグの後ろ）に目印を付ける。
    /// 実機確認で「画面上のどの文字列が MOD 由来か」を見分けるためのデバッグ用。
    /// </summary>
    /// <remarks>
    /// 表示されるかどうかは <see cref="IsShownOnScreen"/> で話者の有無によって判定する
    /// （以前は話者を見ない <see cref="LandbMarkup.HasVisibleText"/> を使っていたため、角括弧ごと表示される選択肢に目印が付かず、
    /// 字幕では表示されない演技指示だけの行に目印だけが出ていた）。
    /// </remarks>
    public static LandbFile MarkOthers(LandbFile file, IReadOnlySet<int> excludedIds, string marker)
    {
        var entries = file.Entries
            .Select(e => !excludedIds.Contains(e.Id) && IsShownOnScreen(e)
                ? e with { Text = LandbString.Utf8(LandbMarkup.InsertAfterLeadingTags(e.Text.Value, marker)) }
                : e)
            .ToImmutableArray();
        return file with { Entries = entries };
    }

    /// <summary>
    /// 本文に、画面に表示される文字（文字または数字）があるか。<see cref="MarkOthers"/> の対象の判定。
    /// </summary>
    /// <remarks>
    /// 話者で角括弧の扱いを変える（<see cref="LandbMarkup.HasTranslatableText"/> と同じ実機の挙動に基づく）:
    /// - 話者のある行（字幕）: 角括弧の演技指示は表示されないので、指示を除いてから判定する（"{SadA}[…]" や "[…] […]" は対象外）
    /// - 話者のない行（選択肢・UI）: 角括弧もそのまま表示されるので、角括弧の中も表示文字として扱う（"[…]" の選択肢も対象）
    /// HasTranslatableText と違い、元から日本語の行も対象から外さない。目印は「差し替えなかったが MOD の landb から出ている文字列」を
    /// 見分けるためのものなので、差し替えていない日本語の行にも付けないと、差し替えた日本語と見分けられなくなる。
    /// </remarks>
    private static bool IsShownOnScreen(LandbEntry entry)
    {
        string shown = entry.Speaker.Value.Length > 0 ? LandbMarkup.RemoveDirections(entry.Text.Value) : entry.Text.Value;
        return LandbMarkup.StripTags(shown).Any(char.IsLetterOrDigit);
    }

    private static LandbEntry ApplyOne(LandbEntry entry, LandbReplacement r) => entry with
    {
        Speaker = r.Speaker is null ? entry.Speaker : LandbString.Utf8(r.Speaker),
        Text = r.Text is null ? entry.Text : LandbString.Utf8(r.Text),
    };
}
