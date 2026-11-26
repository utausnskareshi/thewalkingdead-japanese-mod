using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using TwdJp.Core.Translation;
using TwdJp.Formats.Fonts;
using TwdJp.Formats.Landb;

namespace TwdJp.Pipeline;

/// <summary>
/// 各サブコマンドの実装。ファイルの読み書き（副作用）はここに集め、変換処理は TwdJp.Formats の純粋関数に任せる。
/// </summary>
internal static class Commands
{
    /// <summary>JSON 出力設定（日本語をエスケープせず読みやすく出す）。</summary>
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>BOM なし UTF-8。</summary>
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>landb-dump: エントリを JSON で出力する（確認用）。</summary>
    public static int LandbDump(CommandArgs a) => LandbDump(a, Console.IsOutputRedirected, WriteToScreen);

    /// <summary>
    /// landb-dump の本体。標準出力がリダイレクト・パイプかどうかと、画面に書く道を引数で受け取る（敵対的検証 cli-r02）。
    /// </summary>
    /// <remarks>
    /// 以前は画面の道（Console.OutputEncoding を替えて書き、finally で戻す）をこの関数の中に直に書いていた。テストのプロセスは標準出力が
    /// リダイレクトなので画面の道を通せず、ConsoleDumpEncoding_IsUtf16 はプロパティの値だけを見るので、画面の道の 1 行を直す前
    /// （敵対的検証 cli-x01 の前）の UTF-8 に戻しても全テストが通っていた（戻した exe は、画面に出す間コンソールを 65001 に替える不具合を戻す）。
    /// 文字コードを替えて書き、元に戻す所を <see cref="WriteToScreen"/> に分け、ここからは画面に書く道に <see cref="ConsoleDumpEncoding"/> と
    /// 書き手を渡すだけにした。テストは outputRedirected を false にし、writeToScreen に記録する関数を渡して、渡す文字コードと書く JSON を確かめ、
    /// <see cref="WriteToScreen"/> は書く間の Console.OutputEncoding と戻しを別に確かめる。
    /// </remarks>
    /// <param name="a">コマンドの引数。</param>
    /// <param name="outputRedirected">標準出力がリダイレクト・パイプか（本番は Console.IsOutputRedirected）。--out があるときは使わない。</param>
    /// <param name="writeToScreen">
    /// 画面（リダイレクトでないコンソール）に書く道（本番は <see cref="WriteToScreen"/>）。書く間の文字コードと、渡された TextWriter に書く処理を受け取る。
    /// </param>
    internal static int LandbDump(CommandArgs a, bool outputRedirected, Action<Encoding, Action<TextWriter>> writeToScreen)
    {
        a.RequirePositional(1, 1);
        // --out が入力の landb と同じファイルなら、入力を JSON で上書きする前に止める（敵対的検証 cli-02）
        if (a.Optional("out") is string requestedOut)
        {
            RequireOutputNotInput("--out", requestedOut, ("<in.landb>", a.Positional[0]));
        }
        var file = LandbCodec.Parse(File.ReadAllBytes(a.Positional[0]));
        var rows = file.Entries.Select(e => new LandbDumpRow(
            e.Id, e.Key, e.Speaker.Value, e.Text.Value, e.Text.Encoding.ToString(), $"0x{e.Flags:X}"));
        string json = JsonSerializer.Serialize(rows, JsonOptions);

        if (a.Optional("out") is string outPath)
        {
            // 親フォルダが無ければ作る（jis-charset・landb-patch・font-embed と同じ。敵対的検証 x-dump-parent）。以前は landb-dump だけが作らず、
            // 無いフォルダの下を指すと英語の「Could not find a part of the path」で終了コード 1 になっていた。入力を読んで JSON にした後
            // （入力の誤りで止まるときはフォルダを作らない）・出力先が入力と同じかの確かめ（cli-02）の後に作る
            EnsureParentDirectory(outPath);
            File.WriteAllText(outPath, json, Utf8NoBom);
            Console.WriteLine($"{file.Entries.Length} 件を出力しました: {outPath}");
        }
        else if (outputRedirected)
        {
            // リダイレクト・パイプのときは、コンソールのコードページを変えずに UTF-8（BOM なし）のバイト列を直接書く（cli-09）。
            // 以前は Console.OutputEncoding を UTF-8 にして戻さなかった。これはコンソール自体のコードページ（SetConsoleOutputCP）を変えるので、
            // 同じコンソールで後に動かす CLI の出力（CP932 の前提）が UTF-8 になり、コンソールの無いプロセスでは「ハンドルが無効です」で失敗していた。
            // 書くバイト列は以前と同じ（BOM なしの UTF-8 と改行）
            var stdout = Console.OpenStandardOutput();
            stdout.Write(Utf8NoBom.GetBytes(json + Environment.NewLine));
            stdout.Flush();
        }
        else
        {
            // 画面に出すときだけ UTF-16 にする（コンソールのコードページは変わらない。ConsoleDumpEncoding の注。敵対的検証 cli-x01）。
            // 文字コードを替えて書き、終わったら元に戻すのは WriteToScreen が受け持つ（敵対的検証 cli-r02 で分けた）
            writeToScreen(ConsoleDumpEncoding, writer => writer.WriteLine(json));
        }
        return 0;
    }

    /// <summary>
    /// 画面（リダイレクトでないコンソール）に書く: Console.OutputEncoding を encoding にしてから、そのときの Console.Out を write に渡して書かせ、
    /// 終わったら（例外でも）元の文字コードに戻す（敵対的検証 cli-r02 で LandbDump から分けた。動きは分ける前と同じ）。
    /// </summary>
    /// <remarks>
    /// 元の文字コードに戻すのは、同じプロセスで後に出すエラー（Console.Error）を元の文字コードで書くため（.NET は Console.OutputEncoding を
    /// 替えると、Console.SetOut・SetError で差し替えていない Console.Out・Console.Error を新しい文字コードで作り直す）。
    /// Console.Out は文字コードを替えた後に取る（替える前に取った書き手は、元の文字コードのまま書く）。
    /// </remarks>
    /// <param name="encoding">書く間の Console.OutputEncoding（landb-dump は <see cref="ConsoleDumpEncoding"/>）。</param>
    /// <param name="write">Console.Out を受け取って書く処理。</param>
    internal static void WriteToScreen(Encoding encoding, Action<TextWriter> write)
    {
        var original = Console.OutputEncoding;
        Console.OutputEncoding = encoding;
        try
        {
            write(Console.Out);
        }
        finally
        {
            Console.OutputEncoding = original;
        }
    }

    /// <summary>
    /// landb-dump が画面（リダイレクトでないコンソール）に出すときの文字コード: UTF-16（敵対的検証 cli-x01）。
    /// </summary>
    /// <remarks>
    /// .NET は Console.OutputEncoding が UTF-16（コードページ 1200）のときだけ、コンソールそのもののコードページを変えず（SetConsoleOutputCP を
    /// 呼ばない）、WriteConsoleW で文字を書く。そのため、日本語などがどのコードページのコンソールでも正しく出て、出力の途中で Ctrl+C・Ctrl+Break で
    /// 止められても、戻すべきものが残らない。以前の UTF-8（65001）は、コンソールのコードページを 65001 に変えて finally で戻していたので、
    /// 既定の Ctrl+C・Ctrl+Break の処理（プロセスをその場で終わらせ、finally が流れない）で止めると 65001 のまま残り、同じコンソールで後に流す
    /// CLI の出力（CP932 の前提。取り込みのスクリプトは CP932 として読む）が、パイプ・リダイレクトでも UTF-8 になっていた。
    /// リダイレクト・パイプ・--out の出力（BOM なしの UTF-8）は変えない。
    /// </remarks>
    internal static Encoding ConsoleDumpEncoding => Encoding.Unicode;

    /// <summary>landb-patch: JSON の差し替え指示を適用した landb を書き出す。</summary>
    public static int LandbPatch(CommandArgs a)
    {
        a.RequirePositional(3, 3);
        var (input, patchPath, output) = (a.Positional[0], a.Positional[1], a.Positional[2]);
        // 出力が入力の landb か差し替え指示と同じファイルなら、読む前に止める（敵対的検証 cli-02）
        RequireOutputNotInput("<out.landb>", output, ("<in.landb>", input), ("<patch.json>", patchPath));

        var patch = ReadPatchFile(patchPath);
        var replacements = patch.Entries.Select(e => new LandbReplacement(e.Id, e.Speaker, e.Text)).ToList();

        var patched = LandbPatcher.Apply(LandbCodec.Parse(File.ReadAllBytes(input)), replacements);

        // --mark-others: 差し替えなかった表示文字列に目印を付ける（実機でどこが MOD 由来かを見分けるため）
        if (a.Optional("mark-others") is string marker)
        {
            patched = LandbPatcher.MarkOthers(patched, replacements.Select(r => r.Id).ToHashSet(), marker);
        }
        byte[] bytes = LandbCodec.Serialize(patched);

        // 書き出したものを読み直し、差し替えが反映されていることを確認する（壊れたファイルを残さない）
        var verify = LandbCodec.Parse(bytes);
        var mismatch = replacements
            .Where(r => verify.Entries.Single(e => e.Id == r.Id) is var e
                        && ((r.Text is not null && e.Text.Value != r.Text) || (r.Speaker is not null && e.Speaker.Value != r.Speaker)))
            .Select(r => r.Id)
            .ToList();
        if (mismatch.Count > 0)
        {
            throw new FormatException($"書き出し後の検証で差し替えが反映されていません: {string.Join(", ", mismatch)}");
        }

        EnsureParentDirectory(output);
        File.WriteAllBytes(output, bytes);
        Console.WriteLine($"{replacements.Count} 件を差し替えました: {output} ({bytes.Length:N0} バイト)");
        return 0;
    }

    /// <summary>font-info: .font の概要を表示する。</summary>
    public static int FontInfo(CommandArgs a)
    {
        if (a.Positional.Length == 0)
        {
            throw new UsageException(".font を 1 つ以上指定してください");
        }
        foreach (string path in a.Positional)
        {
            byte[] data = File.ReadAllBytes(path);
            var s = TelltaleFontCodec.ReadSummary(data);
            string detail = s.IsVector ? DescribeVector(TelltaleFontCodec.ParseVector(data)) : "bitmap";
            Console.WriteLine(
                $"{Path.GetFileName(path),-32} {data.Length,12:N0}  name='{s.Name}' height={s.Height:0.###} base={s.Base:0.###}  {detail}");
        }
        return 0;
    }

    /// <summary>font-embed: 雛形のベクター .font にフォントを埋め込む。</summary>
    public static int FontEmbed(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        string templatePath = a.Required("template");
        string fontPath = a.Required("font");
        string output = a.Required("out");
        // --out が入力（雛形・埋め込むフォント・行の高さを合わせる .font）と同じファイルなら、読む前に止める（敵対的検証 cli-02）。
        // そのために、以前は雛形を読んだ後に取っていた --font・--out の値を先に取る（必須のオプションが欠けたときのメッセージは同じ）
        RequireOutputNotInput("--out", output,
            ("--template", templatePath), ("--font", fontPath), ("--match-height-of", a.Optional("match-height-of")));
        var template = TelltaleFontCodec.ParseVector(File.ReadAllBytes(templatePath));
        byte[] fontData = File.ReadAllBytes(fontPath);
        string name = a.Optional("name") ?? "Noto Sans CJK JP Regular";

        // ポイント数の決め方: 明示指定 > 指定フォントの行の高さに合わせる > 雛形と同じ
        float pointSize = (a.Optional("point-size"), a.Optional("match-height-of")) switch
        {
            (string p, null) => ParsePointSize(p),
            (null, string reference) => TelltaleFontCodec.PointSizeForHeight(
                fontData, TelltaleFontCodec.ReadSummary(File.ReadAllBytes(reference)).Height),
            (null, null) => template.BasePointSize,
            _ => throw new UsageException("--point-size と --match-height-of は同時に指定できません"),
        };

        var embedded = TelltaleFontCodec.Embed(template, fontData, pointSize, name);
        byte[] bytes = TelltaleFontCodec.SerializeVector(embedded);

        // 読み直して埋め込み内容が一致することを確認する
        var verify = TelltaleFontCodec.ParseVector(bytes);
        if (!verify.FontData.AsSpan().SequenceEqual(fontData))
        {
            throw new FormatException("書き出し後の検証で埋め込みフォントが一致しません");
        }

        EnsureParentDirectory(output);
        File.WriteAllBytes(output, bytes);
        Console.WriteLine($"{Path.GetFileName(output)}: {DescribeVector(verify)} ({bytes.Length:N0} バイト)");
        return 0;
    }

    /// <summary>font-embed の --point-size で受け付ける最小のポイント数。</summary>
    private const float MinPointSize = 1f;

    /// <summary>font-embed の --point-size で受け付ける最大のポイント数（ゲームの .font のポイント数は数十。打ち間違いを止めるための上限）。</summary>
    private const float MaxPointSize = 1000f;

    /// <summary>
    /// font-embed の --point-size を読む: 数字と小数点（.）だけの、1 以上 1000 以下の数（敵対的検証 cli-09）。
    /// </summary>
    /// <remarks>
    /// 以前は float.Parse の既定の書式（Float | AllowThousands）で読んでいたので、桁区切りのカンマを読み飛ばして "1,5" を 15 と読み、
    /// 指数の "3e38"・"1e-45" も通して、mHeight が ∞・0 に見える .font を終了コード 0 で書いていた。
    /// 桁区切り・指数・符号を受け付けない書式で読み、範囲の外は使い方の誤りにする。"NaN"・"Infinity" は書式に関係なく読めてしまう
    /// （.NET の決まり）が、範囲の比較（NaN はどの比較も偽）で使い方の誤りになる。"1,000" のような桁区切りの書き方も使い方の誤りになる。
    /// </remarks>
    /// <exception cref="UsageException">数として読めない、または 1 以上 1000 以下でない場合（指定された値を示す）。</exception>
    private static float ParsePointSize(string text)
    {
        const NumberStyles Styles = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowDecimalPoint;
        // メッセージの範囲は「〜」ではなく「以上・以下」で書く（CLI の出力は CP932 で、波ダッシュ U+301C は「?」に化けるため）
        return float.TryParse(text, Styles, CultureInfo.InvariantCulture, out float value) && value >= MinPointSize && value <= MaxPointSize
            ? value
            : throw new UsageException($"--point-size は 1 以上 1000 以下の数（小数点は .）で指定してください: {text}");
    }

    /// <summary>jis-charset: サブセット化用の文字一覧を書き出す。</summary>
    public static int JisCharset(CommandArgs a)
    {
        a.RequirePositional(0, 0);
        string output = a.Required("out");
        string chars = Charsets.JapaneseDisplaySet();
        EnsureParentDirectory(output);
        File.WriteAllText(output, chars, Utf8NoBom);
        Console.WriteLine($"{chars.Length:N0} 文字を出力しました: {output}");
        return 0;
    }

    /// <summary>
    /// { "entries": [ { "id", "speaker"?, "text"? } ] } 形式の入力を読む（landb-patch の差し替え指示と、translation-import・translation-verify の訳文）。
    /// </summary>
    /// <remarks>
    /// System.Text.Json は欠けた欄を既定値のまま読むので、entries が無い（{} や、大文字の "Entries"）と default の ImmutableArray になり、
    /// 使ったところで NullReferenceException（Program の catch の対象外）になってスタックトレースを出して落ちていた。
    /// entries の中の null も同じく後で落ちていた。どれも何が悪いかが分かる日本語の FormatException にする（cli-08）。
    /// "entries": null（と数値・文字列・オブジェクトなど配列でない値）は、ImmutableArray が構造体で null を入れられないため、
    /// 上の判定に届く前に System.Text.Json が英語の JsonException（ImmutableArray に変換できない）を投げていた。これも日本語の
    /// FormatException にする（x-verify-null-entries）。entries の要素の中の誤り（entries[0].id の型など）は今までどおり JsonException。
    /// <para>
    /// 文字コード（敵対的検証 cli-01・translation_tools-x01）: 訳文フォルダの読み込みと同じ厳密な UTF-8（<see cref="StrictUtf8File"/>。
    /// BOM 付きでも厳密）で読む。以前は File.ReadAllText(path, Encoding.UTF8)（不正なバイト列を U+FFFD に黙って置き換える）で読んだので、
    /// CP932（Shift_JIS）で保存した入力の日本語が U+FFFD の列になり、ID とタグ（ASCII）は壊れないので translation-import の検査をすべて通って、
    /// 既存の手直し済みの訳文を化けた文字で置き換え「1 件を取り込みました」終了コード 0 になっていた（landb-patch も化けた本文の landb を書いた）。
    /// CP932 の 2 バイト目が 0x5C の文字（「表」「ソ」など）は置換の解読で \ になって JSON のエスケープを壊し、原因の分からない英語の
    /// JsonException になっていた。どちらも JSON の解析より前に「UTF-8 で保存されていません（…）: パス」で止まる。
    /// UTF-8（BOM の有無とも）と、BOM 付きの UTF-16・UTF-32 は今までどおり読める。
    /// </para>
    /// <para>
    /// 一番外側の形（敵対的検証 cli-06）: 一番外側が配列・文字列・数値・真偽値の入力（翻訳の出力に { "entries": … } の包みを付け忘れた
    /// [ { "id": …, "text": … } ] など）は、以前は内部の型名入りの英語の JsonException（「… could not be converted to TwdJp.Pipeline.LandbPatchFile.
    /// Path: $ …」）だった。逆シリアル化の前に最初のトークンだけを読んで見分け、日本語の FormatException にする（<see cref="DescribeNonObjectRoot"/>）。
    /// 例外の場所（Path が $）で見分けないのは、一番外側の構文の誤り（オブジェクトの後のごみ・引用符の無い名前）も Path が $ になり、
    /// 取り違えたメッセージを出すため。最初のトークンが読めない構文の誤りは、今までどおり逆シリアル化の JsonException に任せる。
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidDataException">UTF-8 として不正なバイト列がある場合（CP932 などで保存された。メッセージにパスが入る）。</exception>
    /// <exception cref="FormatException">
    /// 一番外側がオブジェクトでない、中身が null、entries が無い・配列として読めない、または entries に null の項目がある場合。
    /// </exception>
    /// <exception cref="JsonException">JSON として不正な場合（entries の値そのものの誤りと、一番外側がオブジェクトでない場合を除く）。</exception>
    internal static LandbPatchFile ReadPatchFile(string path)
    {
        // 厳密な UTF-8 で読む（不正なバイト列は、JSON の解析より前にパス入りの InvalidDataException になる。敵対的検証 cli-01・translation_tools-x01）
        string json = StrictUtf8File.ReadAllText(path);
        // entries の包みを忘れた配列などは、内部の型名入りの英語の JsonException にせず、何が悪いかを日本語で示す（敵対的検証 cli-06）
        if (DescribeNonObjectRoot(json) is { } root)
        {
            throw new FormatException(
                $"入力の一番外側が {{ \"entries\": [ … ] }} のオブジェクトではありません（一番外側が{root}です。"
                + $"配列だけなら {{ \"entries\": … }} で包んでください）: {path}");
        }
        LandbPatchFile? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<LandbPatchFile>(json, JsonOptions);
        }
        catch (JsonException ex) when (ex.Path == "$.entries")
        {
            // 例外の場所（Path）が entries の値そのもの: null・数値・文字列・オブジェクトなどの配列でない値か、値の書き損じ（nul など）。
            // 何が悪いかを日本語で示し、System.Text.Json の英語の詳細（行と位置）は後ろに添える。元の例外は InnerException に残す
            throw new FormatException(
                $"entries を配列として読めません（null などの値になっています。[ ] で囲んだ配列にしてください）: {path}（{ex.Message}）", ex);
        }
        var file = parsed ?? throw new FormatException($"入力が空です（null）: {path}");
        if (file.Entries.IsDefault)
        {
            throw new FormatException($"entries がありません（名前は小文字の entries）: {path}");
        }
        for (int i = 0; i < file.Entries.Length; i++)
        {
            if (file.Entries[i] is null)
            {
                throw new FormatException($"entries[{i}] が null です: {path}");
            }
        }
        return file;
    }

    /// <summary>
    /// 入力 JSON の一番外側（最初のトークン）が、オブジェクトでない値（配列・文字列・数値・真偽値）なら、その種類の名前を返す（敵対的検証 cli-06）。
    /// オブジェクト・null、または最初のトークンが読めない（構文の誤り・空）なら null を返す。
    /// </summary>
    /// <remarks>
    /// 読み方は <see cref="JsonOptions"/> にそろえる（コメントを読み飛ばし、末尾のカンマを許す）。読むのは最初のトークンだけなので、
    /// 一番外側の構文の誤り（{ … } の後のごみ・引用符の無い名前・空のファイル）は、今までどおり逆シリアル化の JsonException のメッセージになる。
    /// null は今までどおり「入力が空です（null）」の道（<see cref="ReadPatchFile"/>）に任せる。
    /// </remarks>
    private static string? DescribeNonObjectRoot(string json)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json),
            new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        try
        {
            if (!reader.Read())
            {
                return null;
            }
        }
        catch (JsonException)
        {
            // 最初のトークンが読めない（構文の誤り・空のファイル）。ここでは何も言わず、逆シリアル化の JsonException（場所付き）に任せる
            return null;
        }
        return reader.TokenType switch
        {
            JsonTokenType.StartArray => "配列",
            JsonTokenType.String => "文字列",
            JsonTokenType.Number => "数値",
            JsonTokenType.True or JsonTokenType.False => "真偽値（true / false）",
            _ => null, // StartObject（正しい形）と Null（「入力が空です」の道）
        };
    }

    private static string DescribeVector(VectorFont f) =>
        $"vector {SfntReader.DetectKind(f.FontData.AsSpan())} {f.FontData.Length:N0}B "
        + $"name='{f.Name}' height={f.Height:0.###} base={f.Base:0.###} pt={f.BasePointSize:0.##} "
        + $"flags={Encoding.ASCII.GetString(f.Flags.AsSpan())}";

    private static void EnsureParentDirectory(string path)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (dir is not null)
        {
            Directory.CreateDirectory(dir);
        }
    }

    /// <summary>
    /// 出力先が入力のどれかと同じファイルなら、何も書かずに使い方の誤りで止める（landb-dump・landb-patch・font-embed。敵対的検証 cli-02）。
    /// </summary>
    /// <remarks>
    /// 以前はこの 3 つのコマンドが出力先を確かめずに書いたので、入力と出力に同じパスを渡す打ち間違い（補完・履歴の編集）で、
    /// 入力の landb が JSON に、差し替え指示が landb に、埋め込む OTF/TTF・雛形が .font に置き換わり、終了コード 0 になっていた
    /// （review-export・build・extract-english は出力先の中身を確かめてから書く）。
    /// 比べるのは Path.GetFullPath で正規化したパスどうしで、大文字小文字を区別しない（Windows のファイルシステムは区別しないので、
    /// IN.LANDB のような書き方違い・「.」「..」の回り道・区切りの / も同じファイルとして止める）。ジャンクション・ハードリンク・8.3 の短い名前を
    /// 介した同じファイルまでは追わない（打ち間違いを止めるのが目的）。出力先に入力と別の既存のファイルを指定したときは、今までどおり上書きする。
    /// </remarks>
    /// <param name="outputLabel">出力先の名前（使い方の文の書き方。例: "--out"、"&lt;out.landb&gt;"）。</param>
    /// <param name="output">出力先のパス。</param>
    /// <param name="inputs">入力の名前（使い方の文の書き方）とパス。指定されていない任意の入力はパスを null にする（比べない）。</param>
    /// <exception cref="UsageException">出力先が入力のどれかと同じファイルの場合（どの入力と同じかと、出力先のパスを示す）。</exception>
    internal static void RequireOutputNotInput(string outputLabel, string output, params (string Label, string? Path)[] inputs)
    {
        string fullOutput = Path.GetFullPath(output);
        foreach (var (label, path) in inputs)
        {
            if (path is not null && string.Equals(fullOutput, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            {
                throw new UsageException($"出力先（{outputLabel}）が入力（{label}）と同じファイルです（入力を上書きしません）: {output}");
            }
        }
    }
}

/// <summary>landb-dump の出力行。</summary>
internal sealed record LandbDumpRow(int Id, int Key, string Speaker, string Text, string Encoding, string Flags);

/// <summary>landb-patch の入力ファイル。</summary>
internal sealed record LandbPatchFile(ImmutableArray<LandbPatchEntry> Entries);

/// <summary>landb-patch の差し替え指示 1 件。</summary>
internal sealed record LandbPatchEntry(int Id, string? Speaker, string? Text);
