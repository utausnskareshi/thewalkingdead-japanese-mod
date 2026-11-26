using System.Text.RegularExpressions;

namespace TwdJp.Core.Translation;

/// <summary>
/// 基セットが属する作品の範囲（シーズン）。用語集・キャラクター設定を作品ごとに切り替えるのに使う。
/// </summary>
/// <remarks>
/// 同じ話者名でもシーズンによって年齢や口調が変わる（例: CLEMENTINE は S1 で 8 歳、S4 では 10 代）ため、
/// キャラクター設定は範囲ごとに持つ。範囲の名前は JSON に書く値そのもの。
/// </remarks>
public static partial class TranslationScope
{
    public const string Common = "Common";
    public const string Season1 = "S1";
    public const string FourHundredDays = "400Days";
    public const string Season2 = "S2";
    public const string Michonne = "Michonne";
    public const string Season3 = "S3";
    public const string Season4 = "S4";

    /// <summary>範囲の一覧（公開順）。</summary>
    public static readonly IReadOnlyList<string> All = [Common, Season1, FourHundredDays, Season2, Michonne, Season3, Season4];

    /// <summary>WalkingDead101 … WalkingDead404（各話）。</summary>
    [GeneratedRegex(@"^WalkingDead(?<season>[1-4])0(?<episode>[1-6])$", RegexOptions.CultureInvariant)]
    private static partial Regex Episode();

    /// <summary>MenuSeason1 … / ProjectSeason2 …（シーズンごとのメニュー・共通データ）。</summary>
    [GeneratedRegex(@"^(?:MenuSeason|ProjectSeason)(?<season>[1-4M])$", RegexOptions.CultureInvariant)]
    private static partial Regex SeasonData();

    /// <summary>
    /// 基セット名から範囲を求める。
    /// </summary>
    /// <exception cref="ArgumentException">どの範囲にも当てはまらないセット名（新しいセットを黙って誤分類しないため）。</exception>
    public static string Of(string set)
    {
        if (set is "Boot" or "Menu")
        {
            return Common;
        }
        if (set.StartsWith("WalkingDeadM10", StringComparison.Ordinal) && set.Length == "WalkingDeadM101".Length && char.IsAsciiDigit(set[^1]))
        {
            return Michonne;
        }

        var episode = Episode().Match(set);
        if (episode.Success)
        {
            // 400 Days は S1 の 6 話目（WalkingDead106）として収録されている
            return episode.Groups["season"].Value == "1" && episode.Groups["episode"].Value == "6"
                ? FourHundredDays
                : SeasonOf(episode.Groups["season"].Value);
        }

        var data = SeasonData().Match(set);
        if (data.Success)
        {
            return SeasonOf(data.Groups["season"].Value);
        }

        throw new ArgumentException($"作品の範囲が分からないセットです: {set}", nameof(set));
    }

    private static string SeasonOf(string season) => season switch
    {
        "1" => Season1,
        "2" => Season2,
        "3" => Season3,
        "4" => Season4,
        "M" => Michonne,
        _ => throw new ArgumentException($"未知のシーズン記号です: {season}", nameof(season)),
    };
}
