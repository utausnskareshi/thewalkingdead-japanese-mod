using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TwdJp.Core.Sets;

/// <summary>
/// ゲームのリソースセット構成表（配布データ data/setmap.json）。
/// </summary>
/// <remarks>
/// 検証済みビルドの resdesc とアーカイブ一覧から開発時に生成する。中身はセット名・優先度・アーカイブ名だけで、
/// ゲームの本文データは含まない。利用者の PC で日本語化データを生成するときに、
/// どのアーカイブから英語 landb を取り出し、どの論理位置に重ねるかを決めるのに使う。
/// </remarks>
/// <param name="BuildId">生成元のゲームのビルド ID（Steam の buildid）。</param>
/// <param name="Sets">言語パックを除く全セット（基セットと上書きセット）。</param>
/// <param name="TextArchives">英語 landb（*_english.landb）を含むアーカイブ名。</param>
public sealed record SetMap(string BuildId, ImmutableArray<ResourceSet> Sets, ImmutableArray<string> TextArchives)
{
    /// <summary>英語 landb のファイル名の接尾辞。</summary>
    public const string EnglishLandbSuffix = "_english.landb";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // 必須の欄（buildId・sets・textArchives と各セットの全欄）が無い・綴りが違う JSON と、null を許さない欄の null を、
        // 欄の名前付きの JsonException にする（core_game-07）。既定では null や default(ImmutableArray) のまま読み込まれ、
        // 後の BaseSets・TextSourcesOf で欄の名前の無い例外になる（buildId が無いと null のまま通り、GUI のビルドの表示が崩れる）。
        // どちらも System.Text.Json 9 以降の設定で、TelltaleToolKit 0.2.1 が引き込む 10.0.0 を使っている
        // （net8.0 に同梱の 8.0 には無いので、依存が外れればビルドが失敗して気づける）。
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    /// <summary>
    /// 基セット（ルートに配置されるセット）。言語パックは除く。
    /// </summary>
    [JsonIgnore]
    public IEnumerable<ResourceSet> BaseSets => Sets.Where(s => s.Destination == "<>" && !s.IsLocalization);

    /// <summary>
    /// 指定した基セットに重なる上書きセット（公式パッチ等）を優先度の低い順に返す。
    /// </summary>
    public IEnumerable<ResourceSet> OverlaysOf(string baseSetName) =>
        Sets.Where(s => !s.IsLocalization && s.OverlayTarget == baseSetName).OrderBy(s => s.Priority);

    /// <summary>
    /// 基セットの英語 landb を取り出す元アーカイブを、適用順（基セットと上書きセットを優先度の低い順。同じ優先度なら基セットが先）に返す。
    /// 後のアーカイブにある同名ファイルが前のものを上書きする。
    /// </summary>
    /// <remarks>
    /// エンジンでは同名ファイルは優先度の高いセットが勝つ（<see cref="ResourceSet.Priority"/>）ので、基セットも優先度で並べる。
    /// 以前は基セットのアーカイブを優先度に関わらず先頭に置いていたため、基セットより優先度の低い上書きセットがあると、
    /// その landb を「実効の原文」に選んでいた（敵対的検証 game_detect-09）。
    /// OrderBy は安定な並べ替えなので、同じ優先度なら基セットが先（今までどおり上書きセットが勝つ）。
    /// 上書きセットの選び方（<see cref="OverlaysOf"/>。行き先の大文字小文字を区別する）は、エンジンの扱いを実機で確かめるまで変えない。
    /// 今の配布データでは上書きセット（400〜402）がどれも基セットより優先度が高いので、並びは今までと同じ。
    /// </remarks>
    public IEnumerable<string> TextSourcesOf(string baseSetName)
    {
        var text = TextArchives.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var baseSet = Find(baseSetName) ?? throw new ArgumentException($"セットが見つかりません: {baseSetName}");
        return new[] { baseSet }
            .Concat(OverlaysOf(baseSetName))
            .OrderBy(s => s.Priority)
            .SelectMany(s => s.Archives)
            .Where(text.Contains);
    }

    /// <summary>名前でセットを探す。</summary>
    public ResourceSet? Find(string name) => Sets.FirstOrDefault(s => s.Name == name);

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <exception cref="JsonException">
    /// JSON として不正な場合、必須の欄が無い・null の場合、配列の要素が null の場合、または同じ名前のセットが 2 つ以上ある場合。
    /// </exception>
    public static SetMap FromJson(string json)
    {
        var map = JsonSerializer.Deserialize<SetMap>(json, JsonOptions)
            ?? throw new JsonException("setmap.json が空です");

        // RespectNullableAnnotations（core_game-07）は欄（コンストラクターの引数）の null だけを拒み、ImmutableArray の要素の null は通す
        // （.NET の仕様。コレクションの要素の注釈は見ない）。直す前は、sets の null が後の BaseSets（ModPlanner.Plan の最初）で英語の
        // NullReferenceException（ファイル名も欄も出ない）になり、textArchives・archives の null は黙って無視されて、その基セットの英語 landb を
        // 取り出さないまま日本語化が「完了」していた。同じ名前のセットは ModPlanner.Plan の ToDictionary で英語の ArgumentException になっていた。
        // 読み込みの時点で、最初の問題を位置と欄の分かる JsonException にする（敵対的検証 game_detect-03。GUI の状態の確認
        // DataPackage.ReadVerifiedBuildId は、これを構成表のパスと対処の入った知らせにする）
        string? problem = ElementProblems(map).FirstOrDefault();
        if (problem is not null)
        {
            throw new JsonException($"setmap.json: {problem}");
        }
        return map;
    }

    /// <summary>
    /// 読み込んだ構成表の、配列の要素の null と、同じ名前のセット（2 つ目以降）を、見つけた順に位置の分かる文にして返す（敵対的検証 game_detect-03）。
    /// </summary>
    /// <remarks>
    /// セット名の比較は序数（大文字小文字を区別する）。名前でセットを引く <see cref="Find"/> と ModPlanner.Plan の辞書と同じ比べ方にそろえる。
    /// 要素の型は null を許さない注釈だが、JSON の null はそのまま入るので、ここでは null になりうるものとして調べる。
    /// </remarks>
    private static IEnumerable<string> ElementProblems(SetMap map)
    {
        var firstIndexOfName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < map.Sets.Length; i++)
        {
            ResourceSet? set = map.Sets[i];
            if (set is null)
            {
                yield return $"sets[{i}] が null です";
                continue;
            }
            for (int k = 0; k < set.Archives.Length; k++)
            {
                if (set.Archives[k] is null)
                {
                    yield return $"sets[{i}].archives[{k}] が null です";
                }
            }
            if (!firstIndexOfName.TryAdd(set.Name, i))
            {
                yield return $"sets[{i}] のセット名 \"{set.Name}\" が sets[{firstIndexOfName[set.Name]}] と重複しています";
            }
        }
        for (int k = 0; k < map.TextArchives.Length; k++)
        {
            if (map.TextArchives[k] is null)
            {
                yield return $"textArchives[{k}] が null です";
            }
        }
    }
}
