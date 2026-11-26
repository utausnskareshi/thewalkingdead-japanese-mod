using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TwdJp.Core.Translation;

/// <summary>訳文の状態。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TranslationStatus>))]
public enum TranslationStatus
{
    /// <summary>機械翻訳（LLM 下訳）のまま。</summary>
    Machine,

    /// <summary>人が手直しした。</summary>
    Edited,

    /// <summary>校正済み。</summary>
    Reviewed,
}

/// <summary>
/// 訳文 1 件。英語原文は持たず、原文のハッシュだけを持つ（リポジトリと配布物に原作テキストを含めないため）。
/// </summary>
/// <param name="Id">landb エントリの mID。訳文ファイルに必須の欄（欠けていれば読み込みで拒む。敵対的検証 translation_data-01）。</param>
/// <param name="Src">英語原文のハッシュ（<see cref="SourceHash"/>）。原文が変わっていたら適用しない。省いてもよい（適用で英語のまま残る）。</param>
/// <param name="Ja">訳文（原文のタグをすべて含む）。欠け・null は <see cref="TranslationFile.FromJson"/> が ID 付きのメッセージで拒む。</param>
/// <param name="Status">状態。訳文ファイルに必須の欄（欠けていれば読み込みで拒む。敵対的検証 translation_data-01）。</param>
/// <remarks>
/// id と status に JsonRequired を付けるのは、欠けた欄が既定値（id は 0、状態は機械翻訳の Machine）のまま黙って読まれないようにするため
/// （敵対的検証 translation_data-01・決めること A8）。以前は人が直した選択肢の status の欄が消えると Machine として読まれ、translation-align が
/// 「人が直した選択肢は変えない」をすり抜けて台詞の訳で上書きした。ja には付けない（欠けたときは FromJson が、どのファイルのどの ID かを
/// 並べた日本語のメッセージで拒む。JsonRequired の英語のメッセージには ID が入らない）。src は省いてよい（適用で SourceChanged になり英語のまま残る）。
/// </remarks>
public sealed record TranslationEntry(
    [property: JsonRequired] int Id,
    string Src,
    string Ja,
    [property: JsonRequired] TranslationStatus Status);

/// <summary>
/// landb 1 本分の訳文（translation\&lt;基セット&gt;\&lt;名前&gt;.json）。
/// </summary>
/// <param name="Schema">形式のバージョン。</param>
/// <param name="Set">基セット名（例: "WalkingDead101"）。</param>
/// <param name="Landb">対象の landb ファイル名（例: "env_drugstore_english.landb"）。</param>
/// <param name="Entries">訳文（landb 内の出現順）。</param>
public sealed record TranslationFile(int Schema, string Set, string Landb, ImmutableArray<TranslationEntry> Entries)
{
    /// <summary>現在の形式バージョン。</summary>
    public const int CurrentSchema = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // 日本語をエスケープせずに書く（差分を人が読めるように）
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
        // 未知の欄（綴り違いの "Status"・"Ja"、項目の "note"、ルートの "comment" など）と、同じ欄の重複（"entries" を 2 回書くと前の訳文が
        // 黙って消える）は、読み込みで拒む（敵対的検証 translation_data-01・決めること A8）。以前は未知の欄を黙って捨て（CLI が書き直すと消え、
        // 綴り違いの欄の値は既定値になった）、重複は後勝ちで受け入れていた。書き出し（ToJson）には効かない。
        // 用語集・人物設定（DataJson）と同じ設定。AllowDuplicateProperties は System.Text.Json 10 の設定で、TwdJp.Core.csproj が 10.0.0 を直接参照する。
        // 状態の綴りの揺れ（"edited"・"REVIEWED" など、読み方としては正しい状態になるもの）は拒まない（持ち主の決定）
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>エラーのメッセージに並べる項目の上限（壊れたファイルで数百件の ID が並ばないように）。</summary>
    private const int MaxListedItems = 10;

    /// <param name="json">訳文ファイルの中身。</param>
    /// <param name="sourceName">エラーのメッセージに入れるファイル名（パス）。</param>
    /// <exception cref="JsonException">
    /// JSON として不正（構文・型の誤り・空）、未知の欄・同じ欄の重複・項目の id か status の欠けがある（敵対的検証 translation_data-01）、
    /// 形式バージョンが未対応、set / landb / entries が無い、または訳文（ja）の無い項目がある場合。どのメッセージも先頭に <paramref name="sourceName"/> が付く。
    /// </exception>
    public static TranslationFile FromJson(string json, string sourceName)
    {
        TranslationFile? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<TranslationFile>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            // 構文の誤り・型の誤り・空の文字列の例外にはファイル名が入らず、512 本のどれが壊れているかが分からないので付け直す。
            // 型は JsonException のままにして、呼び出し側（Program の catch・GUI）の扱いを変えない。位置の情報も引き継ぐ
            throw new JsonException($"{sourceName}: {ex.Message}", ex.Path, ex.LineNumber, ex.BytePositionInLine, ex);
        }
        var file = parsed ?? throw new JsonException($"{sourceName}: 空のファイルです");
        if (file.Schema != CurrentSchema)
        {
            throw new JsonException($"{sourceName}: 未対応の形式バージョン {file.Schema}（対応: {CurrentSchema}）");
        }
        if (string.IsNullOrEmpty(file.Set) || string.IsNullOrEmpty(file.Landb) || file.Entries.IsDefault)
        {
            throw new JsonException($"{sourceName}: set / landb / entries が必要です");
        }

        // 訳文（ja）の欠け・綴り違い（"Ja" などの未知の欄は無視される）・null は、System.Text.Json が null のまま通す。
        // 以前は、ID が landb に 1 つあり原文のハッシュも合う行の ja の null だけが、適用（TranslationApplier の CompareTags）の
        // ArgumentNullException で、どのファイル・ID かも分からないまま日本語化全体を止めていた。ID 不明・同じ ID が複数・
        // 原文の変わった行の ja の null は、その行を英語のまま残して（Issues に出して）日本語化を続けていた。
        // ここでは、どの行の ja の null でも読み込みで止め、どのファイルのどの ID かを出す（訳文ファイルは開発側で直すもので、
        // 配布の前は translation-check と RepositoryData のテストで止まる。利用者の PC で起きるのは訳文ファイルが壊されたときだけで、
        // 黙って英語に残すより気づきやすい）。TranslationApplier の「1 件の問題でファイル全体を失敗させない」方針の例外。
        // entries の中の null（"entries": [null]）は、以前も適用（NullReferenceException）で必ず落ちていたので一緒に調べる。
        // src の欠けは適用で SourceChanged（英語のまま残る）になる安全な動きなので、ここでは拒まない。
        // ID の重複・定義に無い状態も利用者の PC では止めない（FindProblems で開発側の translation-check が止める）。
        var broken = file.Entries
            .Select((e, i) => e is null ? $"entries[{i}]（null）" : e.Ja is null ? $"id={e.Id}" : null)
            .OfType<string>()
            .ToList();
        if (broken.Count > 0)
        {
            throw new JsonException($"{sourceName}: 訳文（ja）の無い項目が {broken.Count} 件あります: {ListWithLimit(broken)}");
        }
        return file;
    }

    /// <summary>
    /// 訳文ファイルの中身の問題（同じ ID の重複・定義に無い状態）を、説明の一覧で返す。問題が無ければ空。
    /// </summary>
    /// <remarks>
    /// 開発側の検査（translation-check）で NG として止めるために使う。どちらも利用者の PC では止めない
    /// （1 件の問題でファイル全体を失敗させない、という <see cref="TranslationApplier"/> の方針のため、<see cref="FromJson"/> では拒まない。
    /// 訳文（ja）の欠けだけはこの方針の例外で、<see cref="FromJson"/> が読み込みで拒む）:
    /// - 同じ ID が 2 件あると、適用は後の方を黙って採り、<see cref="Merge"/> と translation-import は「同じキーが既にある」で止まる。
    /// - 定義に無い状態（"status": 7 など。JsonStringEnumConverter は数値も受け付ける）は、翻訳メモリで最も高い状態として優先され、
    ///   対訳表の書き出し（review-export）が止まる。
    /// </remarks>
    public ImmutableArray<string> FindProblems()
    {
        var duplicates = Entries
            .GroupBy(e => e.Id)
            .Where(g => g.Count() > 1)
            .Select(g => $"id={g.Key}: 同じ ID が {g.Count()} 件あります");
        var undefinedStatus = Entries
            .Where(e => !Enum.IsDefined(e.Status))
            .Select(e => $"id={e.Id}: 定義に無い状態 {(int)e.Status} です（{string.Join(" / ", Enum.GetNames<TranslationStatus>())}）");
        return [.. duplicates, .. undefinedStatus];
    }

    /// <summary>項目を読点で並べる。<see cref="MaxListedItems"/> を超える分は「ほか n 件」にまとめる。</summary>
    private static string ListWithLimit(IReadOnlyList<string> items) =>
        string.Join("、", items.Take(MaxListedItems))
        + (items.Count > MaxListedItems ? $"、ほか {items.Count - MaxListedItems} 件" : "");

    /// <summary>
    /// 既存の訳文に追加・更新分を統合した新しい訳文ファイルを返す（同じ ID は更新分を優先）。
    /// 並びは landb 内の出現順にそろえる（差分を読みやすくするため）。
    /// </summary>
    /// <remarks>
    /// 英語 landb に無い ID の訳文（ゲームの更新で ID が振り直された後の、translation-check の UnknownId）は、結果に入らない（消える）。
    /// 開発用 CLI は、この結果を書き込む前に、消える訳文の件数と ID を標準エラーに警告する（core_translation_data-05）。
    /// </remarks>
    /// <param name="english">並び順の基準にする英語 landb。</param>
    /// <param name="existing">既存の訳文（無ければ null）。</param>
    /// <param name="updates">追加・更新する訳文。</param>
    public static TranslationFile Merge(string set, string landb, Formats.Landb.LandbFile english, TranslationFile? existing, IEnumerable<TranslationEntry> updates)
    {
        var merged = (existing?.Entries ?? []).ToDictionary(e => e.Id);
        foreach (var u in updates)
        {
            merged[u.Id] = u;
        }
        var ordered = english.Entries.Select(e => e.Id).Distinct().Where(merged.ContainsKey).Select(id => merged[id]).ToImmutableArray();
        return new TranslationFile(CurrentSchema, set, landb, ordered);
    }

    /// <summary>
    /// 英語 landb のファイル名の末尾。訳文ファイルの名前は、landb 名からこれを除いて ".json" を付けたもの。
    /// </summary>
    /// <remarks>
    /// <see cref="TranslationRepository.Load"/> が、置き場所のファイル名から中身の landb 名を逆に作って照合するのにも使う
    /// （敵対的検証 translation_data-02。<see cref="PathFor"/> と同じ値を使うため、ここで 1 か所に置いている）。
    /// </remarks>
    internal const string EnglishLandbSuffix = "_english.landb";

    /// <summary>
    /// 訳文ファイルの置き場所: &lt;root&gt;\&lt;基セット&gt;\&lt;landb 名から "_english.landb" を除いたもの&gt;.json。
    /// </summary>
    public static string PathFor(string root, string set, string landb)
    {
        const string suffix = EnglishLandbSuffix;
        if (!landb.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"英語 landb のファイル名ではありません: {landb}", nameof(landb));
        }
        return Path.Combine(root, set, landb[..^suffix.Length] + ".json");
    }
}

/// <summary>
/// 英語原文のハッシュ。訳文が想定している原文と、利用者のゲームの原文が同じかを確かめるのに使う。
/// </summary>
public static class SourceHash
{
    /// <summary>ハッシュの長さ（16 進の文字数）。改変の検出用で、暗号的な強度は不要。</summary>
    public const int Length = 12;

    /// <summary>原文（UTF-8）の SHA-256 の先頭 <see cref="Length"/> 文字（小文字 16 進）。</summary>
    public static string Of(string englishText) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(englishText)))[..Length].ToLowerInvariant();
}
