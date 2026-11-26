using TwdJp.Pipeline;

// 日本語化データ生成パイプラインのコマンドライン入口。
// サブコマンドごとの処理は Commands / DevCommands / TranslationCommands / InstallCommands に置き、
// ここでは振り分けと例外の表示だけを行う。コマンドの表（使い方・受け付けるオプション名）は CommandCatalog にある
// （テストから表を確かめられるように、最上位のステートメントの外に置いている。cli-06・cli-16）。
// 終了コード: 0 成功・1 失敗（処理の失敗と、translation-check などの検査の NG）・2 使い方の誤り（コマンド名の誤りと、オプション・位置引数の誤り）。
// 以前はコマンド名の誤りだけが 2 で、オプションの誤り（UsageException）は処理の失敗・検査の NG と同じ 1 だったので、スクリプトが終了コードで
// 見分けられなかった（敵対的検証 cli-10・決めること A7。検査の NG は 1 のまま別の値に分けない）。決まりは使い方の一覧の先頭にも出す
var commands = CommandCatalog.All;

if (args.Length == 0 || !commands.TryGetValue(args[0], out var command))
{
    Console.Error.WriteLine("使い方: TwdJp.Pipeline <コマンド> [引数]");
    Console.Error.WriteLine("終了コード: 0 成功・1 失敗（検査の NG を含む）・2 使い方の誤り");
    foreach (var (_, spec) in commands)
    {
        Console.Error.WriteLine("  " + spec.Usage);
    }
    return 2;
}

try
{
    // 知らないオプション名（綴り違い）は、既定値で黙って最後まで進まないよう、処理の前に止める（cli-06）
    return command.Run(CommandArgs.Parse(args[1..]).RequireKnownOptions(command.Options));
}
catch (Exception ex) when (ex is FormatException or ArgumentException or IOException or UsageException
                               or UnauthorizedAccessException or System.Text.Json.JsonException
                               or InvalidDataException or InvalidOperationException or AggregateException)
{
    // 想定内の失敗（入力不正・ファイル I/O・アーカイブの読み取り失敗）は原因を表示して異常終了する。想定外の例外はそのまま落とす。
    // 使い方の誤り（UsageException）は使い方を添えて 2、ほかの失敗は 1 で終わる（敵対的検証 cli-10・決めること A7）
    Console.Error.WriteLine($"エラー ({args[0]}): {ex.Message}");
    if (ex is UsageException)
    {
        Console.Error.WriteLine("使い方: " + command.Usage);
        return 2;
    }
    return 1;
}
