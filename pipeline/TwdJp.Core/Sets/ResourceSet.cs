using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TwdJp.Core.Sets;

/// <summary>
/// リソースセット定義（_resdesc_50_*.lua）のうち、日本語化に必要な項目。
/// </summary>
/// <param name="Name">set.name（例: "WalkingDead101"）。</param>
/// <param name="Priority">set.priority。同名ファイルは値の大きいセットが勝つ。</param>
/// <param name="EnableMode">set.enableMode（"bootable" / "constant" / "localization"）。</param>
/// <param name="Destination">set.logicalDestination（例: "&lt;&gt;", "&lt;WalkingDead102&gt;"）。</param>
/// <param name="Archives">set.gameDataArchives のファイル名（フォルダ部分を除く）。</param>
public sealed record ResourceSet(
    string Name,
    int Priority,
    string EnableMode,
    string Destination,
    ImmutableArray<string> Archives)
{
    /// <summary>言語パック（選択中の言語のときだけ有効）か。</summary>
    [JsonIgnore]
    public bool IsLocalization => EnableMode == "localization";

    /// <summary>
    /// 別セットの論理位置に重ねる上書きセット（公式パッチ等）なら、その基セット名。そうでなければ null。
    /// 例: logicalDestination "&lt;WalkingDead102&gt;" → "WalkingDead102"。
    /// </summary>
    [JsonIgnore]
    public string? OverlayTarget =>
        Destination.Length > 2 && Destination.StartsWith('<') && Destination.EndsWith('>')
            ? Destination[1..^1]
            : null;
}

/// <summary>
/// resdesc（平文 Lua）の解析と生成。
/// </summary>
/// <remarks>
/// 解析は公式の resdesc の書き方（各欄を行頭で 1 回だけ代入する・コメントなし・1 ファイルに 1 つの定義）だけを読む。その形から外れたもの
/// （Lua のコメント・同じ欄の 2 回目の代入・2 つ目の定義・gameDataArchives の表の中の読めない項目）は、黙って違う値を返さずに
/// FormatException にする（敵対的検証 game_detect-07）。以前は正規表現が行頭に固定されず、コメントも除かず、最初の一致を使い、
/// アーカイブをファイル全体から集めていたので、コメントアウトした古い行・subset.name・ほかの表（localDirExclude）の参照などの値を
/// 黙って返していた。公式の resdesc（183 本）にはどの形も無く、解析の結果は変わらない。
/// 欄の正規表現では見えない形も拒む（敵対的検証 core_game_build-r03）: 別の変数で書いた 2 つ目の定義（RegisterSetDescription が 2 回以上）と、
/// set.gameDataArchives を表の代入の外で変える形（table.insert・添字や角括弧の鍵での代入）。以前は 1 つ目のセットだけ・アーカイブの欠けたセットを
/// 黙って返していた。これらも公式の resdesc には無い。
/// </remarks>
public static partial class ResdescLua
{
    // 各欄は行頭（前の空白は可）からの代入だけに当てる（subset.name などに当てない）。値の後ろは行末まで空白だけ
    [GeneratedRegex("""^\s*set\.name\s*=\s*"([^"]*)"\s*$""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^\s*set\.priority\s*=\s*(-?\d+)\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex PriorityPattern();

    [GeneratedRegex("""^\s*set\.enableMode\s*=\s*"([^"]*)"\s*$""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex EnableModePattern();

    [GeneratedRegex("""^\s*set\.logicalDestination\s*=\s*"([^"]*)"\s*$""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex DestinationPattern();

    /// <summary>
    /// set.gameDataArchives への代入。値が { … } の表なら body に中身が入る（表でない値のときは body が無い）。
    /// </summary>
    [GeneratedRegex(@"^\s*set\.gameDataArchives\s*=(\s*\{(?<body>[^}]*)\})?", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ArchiveTablePattern();

    [GeneratedRegex("""_currentDirectory\s*\.\.\s*"([^"]+)"\s*""", RegexOptions.CultureInvariant)]
    private static partial Regex ArchivePattern();

    /// <summary>
    /// 平文 resdesc から <see cref="ResourceSet"/> を読み取る。RegisterSetDescription を含まない補助スクリプトは null。
    /// </summary>
    /// <exception cref="FormatException">
    /// セット定義なのに必須項目が欠けている場合、または公式の書き方から外れていて正しく読めない場合（コメントがある・同じ欄が 2 回以上ある・
    /// gameDataArchives の表に読めない項目がある・RegisterSetDescription が 2 回以上ある・gameDataArchives が表の代入の外に出てくる）。
    /// </exception>
    public static ResourceSet? Parse(string lua, string sourceName)
    {
        if (!lua.Contains("RegisterSetDescription", StringComparison.Ordinal))
        {
            return null;
        }

        // コメントを正しく取り除くには Lua の字句解析（文字列の中の -- を除く・--[[ ]] の入れ子など）が要る。公式の resdesc には
        // -- が 1 つも無いので、取り除かずにコメントを含むファイルを拒む（コメントアウトした古い値を読まないため。RegisterSetDescription を
        // コメントアウトした補助スクリプトも、セットとして読まずにここで止まる）
        if (lua.Contains("--", StringComparison.Ordinal))
        {
            throw new FormatException($"{sourceName}: コメント（--）を含む resdesc は読めません");
        }

        // 各欄はちょうど 1 回だけ代入されていること（2 回目の代入・2 つ目の定義は、どちらの値が使われるかを正規表現では決められない）
        string Require(Regex pattern, string field)
        {
            var matches = pattern.Matches(lua);
            return matches.Count switch
            {
                0 => throw new FormatException($"{sourceName}: {field} がありません"),
                1 => matches[0].Groups[1].Value,
                _ => throw new FormatException($"{sourceName}: {field} が複数あります"),
            };
        }

        // 欄とアーカイブを今までと同じ順で読み（既存の確かめの知らせを変えないため）、その後で、欄の正規表現では見えない形を確かめる
        string name = Require(NamePattern(), "set.name");
        int priority = int.Parse(Require(PriorityPattern(), "set.priority"), CultureInfo.InvariantCulture);
        string enableMode = Require(EnableModePattern(), "set.enableMode");
        string destination = Require(DestinationPattern(), "set.logicalDestination");
        var archives = ReadArchives(lua, sourceName);

        // 欄の正規表現は行頭の「set.」の代入にだけ当たるので、別の変数（local set2 = {} … RegisterSetDescription(set2)）で書いた 2 つ目の定義は
        // 数えられず、1 つ目のセットだけを黙って返していた（敵対的検証 core_game_build-r03。同じ変数 set を使い直す形は、上の「set.name が複数あります」で止まる）。
        // 登録の呼び出しが 2 回以上あれば、変数の名前によらず 2 つ目の定義とみなして拒む（公式の resdesc はどれも 1 回だけ）
        if (CountOrdinal(lua, "RegisterSetDescription") > 1)
        {
            throw new FormatException($"{sourceName}: セットの定義が複数あります");
        }

        // アーカイブは set.gameDataArchives の表の代入の中だけから読むので、表の外で足した・変えたアーカイブ（table.insert(set.gameDataArchives, …)・
        // set.gameDataArchives[1] = …・set["gameDataArchives"] = …）は黙って落ち、アーカイブの欠けた（空の）セットになっていた（敵対的検証 core_game_build-r03）。
        // gameDataArchives という文字列が、表の代入（ArchiveTablePattern に当たる行）のほかに出てくれば拒む。出てこない（0 回）のは許す
        // （公式の定義 182 件のうち 41 件はアーカイブを持たず、gameDataArchives を書かない。「ちょうど 1 回」にすると、それらで setmap が止まる）。
        // 公式の resdesc には、表の代入の外の gameDataArchives は 1 つも無い
        if (CountOrdinal(lua, "gameDataArchives") != ArchiveTablePattern().Count(lua))
        {
            throw new FormatException($"{sourceName}: set.gameDataArchives を表の代入の外で変えている resdesc は読めません");
        }

        return new ResourceSet(name, priority, enableMode, destination, archives);
    }

    /// <summary>
    /// <paramref name="text"/> の中の <paramref name="value"/> の出現の数（大文字小文字を区別する。重なる出現は数えない）。
    /// </summary>
    /// <remarks>
    /// 識別子の一部として出てくるもの（例: RegisterSetDescriptionX）も数える。公式の書き方から外れた形を、黙って違う値にせず拒む側に倒すため。
    /// </remarks>
    private static int CountOrdinal(string text, string value)
    {
        int count = 0;
        for (int at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }

    /// <summary>
    /// set.gameDataArchives の表の中だけから、アーカイブ名（_currentDirectory .. "名前"）を書かれた順に読む（敵対的検証 game_detect-07）。
    /// 表が無ければ空（今までどおり）。
    /// </summary>
    /// <remarks>
    /// 以前はファイル全体から _currentDirectory .. "…" を集めていたので、ほかの表（localDirExclude の "_dev/" など）の参照も混ざった。
    /// 表の中に _currentDirectory .. "名前" とコンマ・空白以外のもの（単引用符の名前・変数など）があると、黙って落とさずに FormatException にする。
    /// </remarks>
    /// <exception cref="FormatException">代入が 2 回以上ある、値が表でない、または表の中に読めない項目がある場合。</exception>
    private static ImmutableArray<string> ReadArchives(string lua, string sourceName)
    {
        var tables = ArchiveTablePattern().Matches(lua);
        if (tables.Count == 0)
        {
            return [];
        }
        if (tables.Count > 1)
        {
            throw new FormatException($"{sourceName}: set.gameDataArchives が複数あります");
        }
        var body = tables[0].Groups["body"];
        if (!body.Success)
        {
            throw new FormatException($"{sourceName}: set.gameDataArchives の値が表（{{ … }}）ではありません");
        }

        // 読めた項目を除いた残りが、コンマと空白だけであること
        string rest = ArchivePattern().Replace(body.Value, "");
        if (rest.Any(c => !char.IsWhiteSpace(c) && c != ','))
        {
            // メッセージには残りを 1 行にして出す（空白とコンマの並びを 1 つの空白にまとめる）
            string shown = string.Join(" ", string.Concat(rest.Select(c => char.IsWhiteSpace(c) || c == ',' ? ' ' : c))
                .Split(' ', StringSplitOptions.RemoveEmptyEntries));
            throw new FormatException($"{sourceName}: set.gameDataArchives に読めない項目があります（{shown}）");
        }
        return [.. ArchivePattern().Matches(body.Value).Select(m => m.Groups[1].Value)];
    }

    /// <summary>
    /// 日本語化セットの resdesc（平文 Lua）を作る。書式は公式 PC パッチ（_resdesc_50_PC_P01_*.lua）に合わせ、改行は CRLF。
    /// </summary>
    /// <param name="setName">セット名（例: "Mod_Japanese_WalkingDead101"）。</param>
    /// <param name="destination">logicalDestination（例: "&lt;WalkingDead101&gt;"）。</param>
    /// <param name="priority">優先度。</param>
    /// <param name="archiveName">gameDataArchives に入れる ttarch2 のファイル名。</param>
    public static string Create(string setName, string destination, int priority, string archiveName)
    {
        string[] lines =
        [
            "local set = {}",
            $"set.name = \"{setName}\"",
            $"set.setName = \"{setName}\"",
            $"set.descriptionFilenameOverride = \"{ResdescFileName(setName)}\"",
            $"set.logicalName = \"<{setName}>\"",
            $"set.logicalDestination = \"{destination}\"",
            $"set.priority = {priority.ToString(CultureInfo.InvariantCulture)}",
            "set.localDir = _currentDirectory",
            "set.enableMode = \"constant\"",
            "set.version = \"patch\"",
            "set.descriptionPriority = 0",
            $"set.gameDataName = \"{setName} Game Data\"",
            "set.gameDataPriority = 0",
            "set.gameDataEnableMode = \"constant\"",
            "set.localDirIncludeBase = true",
            "set.localDirRecurse = false",
            "set.localDirIncludeOnly = nil",
            "set.localDirExclude = ",
            "{",
            "    \"_dev/\"",
            "}",
            "set.gameDataArchives = ",
            "{",
            $"    _currentDirectory .. \"{archiveName}\"",
            "}",
            "RegisterSetDescription(set)",
        ];
        return string.Join("\r\n", lines);
    }

    /// <summary>セット名から resdesc のファイル名を作る。</summary>
    public static string ResdescFileName(string setName) => $"_resdesc_50_{setName}.lua";

    /// <summary>セット名から ttarch2 のファイル名を作る。</summary>
    public static string ArchiveFileName(string setName) => $"WDC_pc_{setName}_compressed.ttarch2";

    /// <summary>平文 Lua を UTF-8（BOM なし）にする。</summary>
    public static byte[] ToBytes(string lua) => new UTF8Encoding(false).GetBytes(lua);
}
