using System.Collections.Immutable;

namespace TwdJp.Pipeline;

/// <summary>
/// サブコマンド 1 つの定義。
/// </summary>
/// <param name="Usage">使い方の文（引数の誤りのときと、コマンド名が無い・違うときに表示する）。</param>
/// <param name="Options">
/// 受け付けるオプション名（先頭の "--" を除いたもの）。処理（<paramref name="Run"/>）が <see cref="CommandArgs.Required"/> /
/// <see cref="CommandArgs.Optional"/> で実際に読む名前を並べる。使い方の文に出てくる名前と同じであることをテストで確かめている。
/// </param>
/// <param name="Run">処理。</param>
internal sealed record CommandSpec(string Usage, ImmutableArray<string> Options, Func<CommandArgs, int> Run);

/// <summary>
/// サブコマンドの表（コマンド名 → 使い方・受け付けるオプション名・処理）。
/// </summary>
/// <remarks>
/// 以前は Program.cs の最上位のステートメントの中の変数で、テストから表を確かめられなかった（cli-06・cli-16）。
/// 受け付けるオプション名の一覧は、Program が処理の前に <see cref="CommandArgs.RequireKnownOptions"/> で照合し、
/// 綴り違いのオプションが黙って無視されて既定値で動くことを防ぐ。
/// 表の並び（使い方の一覧の表示順）は以前のままにしている（Dictionary は削除しなければ追加の順に列挙される）。
/// </remarks>
internal static class CommandCatalog
{
    /// <summary>コマンド名（大文字小文字を問わない）→ 定義。</summary>
    public static readonly IReadOnlyDictionary<string, CommandSpec> All = new Dictionary<string, CommandSpec>(StringComparer.OrdinalIgnoreCase)
    {
        ["landb-dump"] = Spec("landb-dump <in.landb> [--out <file.json>]", Commands.LandbDump, "out"),
        ["landb-patch"] = Spec("landb-patch <in.landb> <patch.json> <out.landb> [--mark-others <目印>]", Commands.LandbPatch, "mark-others"),
        ["font-info"] = Spec("font-info <file.font>...", Commands.FontInfo),
        ["font-embed"] = Spec(
            "font-embed --template <vector.font> --font <otf/ttf/ttc> --out <out.font> "
            + "[--point-size <n> | --match-height-of <any.font>] [--name <表示名>]",
            Commands.FontEmbed, "template", "font", "out", "name", "point-size", "match-height-of"),
        ["jis-charset"] = Spec("jis-charset --out <chars.txt>", Commands.JisCharset, "out"),
        ["setmap"] = Spec("setmap --game <ゲームフォルダ> --out <setmap.json>", DevCommands.GenerateSetMap, "game", "out"),
        ["extract-english"] = Spec(
            "extract-english --game <ゲームフォルダ> --setmap <setmap.json> --out <出力フォルダ>",
            DevCommands.ExtractEnglish, "game", "setmap", "out"),
        ["stats"] = Spec("stats <extract-english の出力フォルダ>", DevCommands.Stats),
        ["tags"] = Spec("tags <extract-english の出力フォルダ>", DevCommands.Tags),
        ["translation-import"] = Spec(
            "translation-import --source <英語原文フォルダ> --translation <訳文フォルダ> --set <基セット> --landb <名前_english.landb> "
            + "--input <entries の JSON> [--status machine|edited|reviewed（省略時は edited）]",
            TranslationCommands.Import, "source", "translation", "set", "landb", "input", "status"),
        ["translation-check"] = Spec(
            "translation-check --source <英語原文フォルダ> --translation <訳文フォルダ>",
            TranslationCommands.Check, "source", "translation"),
        ["translation-workbook"] = Spec(
            "translation-workbook --source <英語原文フォルダ> --translation <訳文フォルダ> --set <基セット[,基セット…]> --out <work 下の出力フォルダ> "
            + "[--skip <訳さない landb 名の先頭[,…]>]",
            TranslationCommands.ExportWorkbook, "source", "translation", "set", "out", "skip"),
        ["translation-verify"] = Spec(
            "translation-verify --source <英語原文フォルダ> --translation <訳文フォルダ> --set <基セット> --landb <名前_english.landb> --input <entries の JSON>",
            TranslationCommands.Verify, "source", "translation", "set", "landb", "input"),
        ["review-export"] = Spec(
            "review-export --source <英語原文フォルダ> --translation <訳文フォルダ> --out <work 下の .csv> [--set <基セット[,基セット…]>]",
            TranslationCommands.ReviewExport, "source", "translation", "out", "set"),
        ["review-import"] = Spec(
            "review-import --source <英語原文フォルダ> --translation <訳文フォルダ> --input <校正した .csv>",
            TranslationCommands.ReviewImport, "source", "translation", "input"),
        ["translation-fill"] = Spec(
            "translation-fill --source <英語原文フォルダ> --translation <訳文フォルダ> [--set <基セット[,基セット…]>]",
            TranslationCommands.Fill, "source", "translation", "set"),
        ["translation-align"] = Spec(
            "translation-align --source <英語原文フォルダ> --translation <訳文フォルダ> --set <基セット[,基セット…]> --player <主人公の話者名[,…]>",
            TranslationCommands.Align, "source", "translation", "set", "player"),
        ["symbol-find"] = Spec("symbol-find --dir <フォルダ> <16 進のシンボル値>...", DevCommands.SymbolFind, "dir"),
        ["font-refs"] = Spec("font-refs --fonts <.font のフォルダ> --files <調べるファイルのフォルダ>", DevCommands.FontRefs, "fonts", "files"),
        ["fonts-init"] = Spec(
            "fonts-init --chinese <中国語版フォント> --english <英語版フォント> --out <fonts.json>",
            DevCommands.FontsInit, "chinese", "english", "out"),
        ["build"] = Spec(
            "build [--game <ゲームフォルダ>] --setmap <setmap.json> --fonts-plan <fonts.json> --fonts-dir <OTF フォルダ> "
            + "--translation <訳文フォルダ> --out <出力フォルダ>",
            InstallCommands.Build, "game", "setmap", "fonts-plan", "fonts-dir", "translation", "out"),
        ["install"] = Spec("install [--game <ゲームフォルダ>] --built <build の出力フォルダ>", InstallCommands.Install, "game", "built"),
        ["uninstall"] = Spec("uninstall [--game <ゲームフォルダ>]", InstallCommands.Uninstall, "game"),
        ["status"] = Spec("status [--game <ゲームフォルダ>]", InstallCommands.Status, "game"),
    };

    /// <summary>表の 1 行を作る（オプション名は可変長で並べる）。</summary>
    private static CommandSpec Spec(string usage, Func<CommandArgs, int> run, params string[] options) =>
        new(usage, [.. options], run);
}
