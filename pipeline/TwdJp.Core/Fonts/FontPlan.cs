using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TwdJp.Core.Fonts;

/// <summary>
/// 差し替えるフォント 1 枠の設定。
/// </summary>
/// <param name="Set">元のフォントが入っている基セット（例: "ProjectSeason3"）。この論理位置に重ねる。</param>
/// <param name="Name">ファイル名（例: "MenuBodyLarge.font"）。</param>
/// <param name="Face">書体の種類（<see cref="FontPlan.Faces"/> のキー。例: "regular", "bold"）。</param>
/// <param name="PointSize">mBasePointSize（グリフの大きさ）。</param>
/// <param name="Height">mHeight（行送り, px）。</param>
/// <param name="Base">mBase（行の上端からベースラインまで, px）。</param>
/// <param name="Preferred">mPreferredPointSizes のプリセット名（<see cref="FontPlan.PreferredSizes"/> のキー）。</param>
/// <param name="Note">元の英語フォント等のメモ（生成には使わない）。</param>
public sealed record FontSlot(string Set, string Name, string Face, float PointSize, float Height, float Base, string Preferred, string? Note = null);

/// <summary>
/// フォント差し替えの設定表（配布データ data/fonts.json）。
/// </summary>
/// <remarks>
/// 行送り・ベースライン・グリフの大きさは公式中国語版の各枠の値に合わせている（開発時に fonts-init で初期生成し、実機確認で調整する）。
/// 数値と名前だけで、ゲームのデータそのものは含まない。
/// </remarks>
/// <param name="Schema">形式のバージョン。</param>
/// <param name="DisplayName">mName の接頭辞（例: "Noto Sans CJK JP"）。</param>
/// <param name="Faces">書体の種類 → 同梱フォントのファイル名（data\fonts\ からの相対）。</param>
/// <param name="PreferredSizes">プリセット名 → mPreferredPointSizes。</param>
/// <param name="Slots">差し替える枠。</param>
public sealed record FontPlan(
    int Schema,
    string DisplayName,
    ImmutableDictionary<string, string> Faces,
    ImmutableDictionary<string, ImmutableArray<int>> PreferredSizes,
    ImmutableArray<FontSlot> Slots)
{
    public const int CurrentSchema = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // 必須の欄（既定値の無いコンストラクター引数）が無い・綴りが違う JSON と、null を許さない欄の null を、
        // 欄の名前付きの JsonException にする（core_game-07）。既定ではどちらも null や default(ImmutableArray) のまま読み込まれ、
        // 後の検証や生成で欄の名前の無い NullReferenceException などになる。任意の欄は note だけ（省いてよい）。
        // どちらも System.Text.Json 9 以降の設定で、TelltaleToolKit 0.2.1 が引き込む 10.0.0 を使っている
        // （net8.0 に同梱の 8.0 には無いので、依存が外れればビルドが失敗して気づける）。
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    /// <summary>
    /// JSON に書き出す。<see cref="Faces"/> と <see cref="PreferredSizes"/> のキーは序数（Ordinal）順に並べる。
    /// </summary>
    /// <remarks>
    /// ImmutableDictionary の列挙順は文字列のハッシュ値の順で、.NET の文字列のハッシュはプロセスごとに乱数化されるため、
    /// そのまま書き出すとキーの順が実行ごとに変わり、fonts-init で作り直すたびに中身と関係の無い差分が出る（core_game-06）。
    /// 型（ImmutableDictionary）は読み込み側（ModBuilder・GUI）でも使うので変えず、書き出すときだけ序数順の辞書に写す。
    /// 欄の名前と順（schema, displayName, faces, preferredSizes, slots）は FontPlan をそのまま書き出した場合と同じ。
    /// </remarks>
    public string ToJson() => JsonSerializer.Serialize(
        new
        {
            Schema,
            DisplayName,
            Faces = new SortedDictionary<string, string>(Faces, StringComparer.Ordinal),
            PreferredSizes = new SortedDictionary<string, ImmutableArray<int>>(PreferredSizes, StringComparer.Ordinal),
            Slots,
        },
        JsonOptions);

    /// <summary>
    /// JSON から読み込み、参照の整合（書体・プリセットの存在、枠の重複）を検証する。
    /// </summary>
    /// <exception cref="JsonException">JSON が不正、必須の欄が無い・null の場合、枠の要素・書体の値が null の場合、または整合が取れない場合。</exception>
    public static FontPlan FromJson(string json)
    {
        var plan = JsonSerializer.Deserialize<FontPlan>(json, JsonOptions) ?? throw new JsonException("fonts.json が空です");
        if (plan.Schema != CurrentSchema)
        {
            throw new JsonException($"fonts.json: 未対応の形式バージョン {plan.Schema}");
        }

        // RespectNullableAnnotations（core_game-07）は欄の null だけを拒み、ImmutableArray の要素・ImmutableDictionary の値の null は通す。
        // 直す前は、枠（slots）の null は下の整合の検証で英語の NullReferenceException になり、書体（faces）の値の null は読み込みを通って、
        // GUI の作業領域の見積もりと ModBuilder の Path.Combine で ArgumentNullException（"Value cannot be null. (Parameter 'path2')"）になっていた。
        // 整合の検証の前に、最初の null を位置の分かる JsonException にする（敵対的検証 game_detect-03）。
        // プリセット（preferredSizes）の値は構造体（ImmutableArray<int>）なので、null は System.Text.Json が読み込みで拒む
        string? nullElement = plan.Slots
            .Select((slot, i) => slot is null ? $"slots[{i}] が null です" : null)
            .Concat(plan.Faces
                .Where(face => face.Value is null)
                .OrderBy(face => face.Key, StringComparer.Ordinal)
                .Select(face => $"faces の \"{face.Key}\" が null です"))
            .OfType<string>()
            .FirstOrDefault();
        if (nullElement is not null)
        {
            throw new JsonException($"fonts.json: {nullElement}");
        }

        var problems = plan.Slots
            .SelectMany(s => new[]
            {
                plan.Faces.ContainsKey(s.Face) ? null : $"{s.Set}/{s.Name}: 書体 '{s.Face}' が定義されていません",
                plan.PreferredSizes.ContainsKey(s.Preferred) ? null : $"{s.Set}/{s.Name}: プリセット '{s.Preferred}' が定義されていません",
                // 数値は正の有限値に限る。"pointSize": 1e39 のように float の範囲を超える値は +∞ として読まれ、「> 0」だけでは通るため、
                // 有限かも確かめる（.font を組み立てる TelltaleFontCodec.Create と同じ条件。読み込みの時点で分かるようにする）
                IsPositiveFinite(s.PointSize) && IsPositiveFinite(s.Height) && IsPositiveFinite(s.Base) ? null : $"{s.Set}/{s.Name}: 数値が不正です",
            })
            .OfType<string>()
            .Concat(plan.Slots.GroupBy(s => (s.Set, s.Name.ToLowerInvariant())).Where(g => g.Count() > 1)
                .Select(g => $"{g.Key.Set}/{g.Key.Item2}: 枠が重複しています"))
            .ToList();
        if (problems.Count > 0)
        {
            throw new JsonException("fonts.json の整合が取れません:\n  " + string.Join("\n  ", problems));
        }
        return plan;
    }

    /// <summary>正の有限値か（NaN・0 以下・無限大は false）。</summary>
    private static bool IsPositiveFinite(float value) => float.IsFinite(value) && value > 0;
}
