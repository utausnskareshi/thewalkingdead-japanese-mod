using System.Collections.Immutable;
using System.Text;

namespace TwdJp.Core.Translation;

/// <summary>校正用の対訳表の 1 行。</summary>
/// <param name="Set">基セット名。</param>
/// <param name="Landb">landb ファイル名。</param>
/// <param name="Id">landb エントリの mID。</param>
/// <param name="Speaker">話者名（空なら選択肢・UI）。</param>
/// <param name="English">英語原文。</param>
/// <param name="Ja">現在の訳文。</param>
/// <param name="Correction">修正後の訳文（校正者が記入。空なら修正なし）。</param>
/// <param name="Status">状態の表示名（<see cref="ReviewSheet.StatusLabel"/>）。校正者が「校正済み」に変えてよい。</param>
/// <param name="Notes">検査の注意（参考情報。取り込み時は使わない）。</param>
public sealed record ReviewRow(
    string Set, string Landb, int Id, string Speaker, string English, string Ja, string Correction, string Status, string Notes);

/// <summary>
/// 校正用の対訳表（CSV。Excel で開ける UTF-8 BOM 付き）。英語原文を含むため work\ にだけ出力する。
/// </summary>
/// <remarks>
/// 校正者は「修正」列に直した訳文を書き、確認が済んだ行は「状態」列を「校正済み」にする。
/// 取り込み（<see cref="Parse"/>）で使うのは 基セット・ファイル・ID・修正・状態 の列だけで、英語や現在の訳文は参考表示。
/// </remarks>
public static class ReviewSheet
{
    /// <summary>列見出し（この順で出力し、取り込み時は見出し名で列を探す）。</summary>
    public static readonly ImmutableArray<string> Headers = ["基セット", "ファイル", "ID", "話者", "英語", "日本語", "修正", "状態", "注意"];

    /// <summary>状態の表示名。</summary>
    public static string StatusLabel(TranslationStatus status) => status switch
    {
        TranslationStatus.Machine => "機械翻訳",
        TranslationStatus.Edited => "手直し",
        TranslationStatus.Reviewed => "校正済み",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "未知の状態です"),
    };

    /// <summary>表示名から状態に戻す。英語名（Machine 等。大文字小文字は問わない）も受け付ける。</summary>
    /// <remarks>
    /// 受け付けるのは表示名と英語名だけ。Enum.TryParse は数値の文字列（"3"・"-1"）やカンマ区切り（"edited,reviewed" はビットの和の 3）も通し、
    /// 定義に無い状態を返していた（訳文ファイルに "status": 3 と書かれ、対訳表の書き出しが止まり、翻訳メモリでは最も高い状態として優先される）ので、
    /// 名前との完全一致だけにする。CLI の translation-import の --status もこの関数で読む想定（公開のまま）。
    /// </remarks>
    /// <exception cref="FormatException">どの状態にも当たらない場合（数値・カンマ区切り・空を含む）。</exception>
    public static TranslationStatus ParseStatus(string label) => label.Trim() switch
    {
        "機械翻訳" => TranslationStatus.Machine,
        "手直し" => TranslationStatus.Edited,
        "校正済み" => TranslationStatus.Reviewed,
        var s when Enum.GetNames<TranslationStatus>().FirstOrDefault(n => string.Equals(n, s, StringComparison.OrdinalIgnoreCase)) is { } name
            => Enum.Parse<TranslationStatus>(name),
        var s => throw new FormatException($"状態「{s}」が分かりません（機械翻訳 / 手直し / 校正済み）"),
    };

    /// <summary>CSV の文字列にする（改行は CRLF。Excel の既定に合わせる）。</summary>
    public static string Write(IEnumerable<ReviewRow> rows)
    {
        var sb = new StringBuilder();
        AppendRecord(sb, Headers);
        foreach (var r in rows)
        {
            AppendRecord(sb, [r.Set, r.Landb, r.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), r.Speaker, r.English, r.Ja, r.Correction, r.Status, r.Notes]);
        }
        return sb.ToString();
    }

    /// <summary>
    /// CSV を読み取る。見出し名で列を探すので、校正者が列を並べ替えたり列を足したりしても読める。
    /// </summary>
    /// <remarks>
    /// 取り込みに使う列（基セット・ファイル・ID・修正・状態）は、同じ見出しが 2 つ以上あると例外にする
    /// （以前は最初の列だけを使い、2 人目の校正者が足した「修正」列などの記入を黙って取りこぼしていた）。
    /// 参考表示の列（話者・英語・日本語）と、取り込みに使わない列（メモなど）は、同じ見出しが重なっても読める。
    /// </remarks>
    /// <exception cref="FormatException">
    /// 必要な列が無い、取り込みに使う列の見出しが重複している、ID が数値でない、引用符が閉じていない場合。
    /// </exception>
    public static ImmutableArray<ReviewRow> Parse(string csv)
    {
        var records = ReadRecords(csv);
        if (records.Count == 0)
        {
            throw new FormatException("空の表です");
        }
        var header = records[0];
        int Column(string name)
        {
            var hits = header.Select((h, i) => (Header: h, Index: i)).Where(x => x.Header.Trim() == name).Select(x => x.Index).ToList();
            return hits.Count switch
            {
                1 => hits[0],
                0 => throw new FormatException($"列「{name}」がありません"),
                _ => throw new FormatException($"列「{name}」が {hits.Count} つあります。1 つにしてください（どちらに記入したかを決められないため）"),
            };
        }
        int set = Column("基セット"), landb = Column("ファイル"), id = Column("ID"), correction = Column("修正"), status = Column("状態");
        int? speaker = header.FindIndex(h => h.Trim() == "話者") is var s and >= 0 ? s : null;
        int? english = header.FindIndex(h => h.Trim() == "英語") is var en and >= 0 ? en : null;
        int? ja = header.FindIndex(h => h.Trim() == "日本語") is var j and >= 0 ? j : null;

        string Cell(List<string> record, int? index) => index is int i && i < record.Count ? record[i] : "";
        return records.Skip(1)
            .Select((r, n) => (Record: r, Line: n + 2))
            .Where(x => x.Record.Any(c => c.Length > 0)) // 空行は無視
            .Select(x => new ReviewRow(
                Cell(x.Record, set),
                Cell(x.Record, landb),
                int.TryParse(Cell(x.Record, id), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int value)
                    ? value
                    : throw new FormatException($"{x.Line} 行目: ID「{Cell(x.Record, id)}」が数値ではありません"),
                Cell(x.Record, speaker),
                Cell(x.Record, english),
                Cell(x.Record, ja),
                Cell(x.Record, correction),
                Cell(x.Record, status),
                ""))
            .ToImmutableArray();
    }

    /// <summary>
    /// 表の見出しに、指定した名前の列があるか（前後の空白は無視する。<see cref="Parse"/> の列の探し方と同じ）。
    /// </summary>
    /// <remarks>
    /// <see cref="Parse"/> は無い列を空文字列として読むので、列が無いのか値が空なのかを見分けられない。
    /// review-import は、「日本語」列（書き出し時の訳文）のある表でだけ、書き出しの後に訳文が変わった行を確かめるのに使う（cli-02）。
    /// </remarks>
    /// <exception cref="FormatException">引用符が閉じていない場合。</exception>
    public static bool HasColumn(string csv, string name)
    {
        var records = ReadRecords(csv);
        return records.Count > 0 && records[0].Any(h => h.Trim() == name);
    }

    /// <summary>
    /// 保存し直すときの案内（文字コードが読めない表のエラーに添える）。UTF-8 の保存だけを勧める（敵対的検証 translation_tools-04・決めること A9）。
    /// </summary>
    /// <remarks>
    /// 以前は「CSV（コンマ区切り）」での保存も勧めていたが、日本語の Windows の Excel ではそれが CP932 の保存になり、CP932 に無い文字
    /// （— é ™ など。フォントでは表示できる）が ? などに置き換わって、そのまま取り込まれていた。
    /// </remarks>
    private const string SaveAsHint = "Excel では「CSV UTF-8（コンマ区切り）」で保存し直してください";

    /// <summary>
    /// 表の文字コードを判定して文字列にする。BOM 付き UTF-8 → BOM なし UTF-8（厳密） → Shift_JIS（CP932）の順に試す。
    /// Excel で「CSV（コンマ区切り）」として保存し直すと CP932 になるため。
    /// </summary>
    /// <exception cref="FormatException">
    /// UTF-16 の BOM で始まる（Excel の「Unicode テキスト」で保存した）、または UTF-8 としても CP932 としても読めない場合。
    /// 元の例外（DecoderFallbackException）は InnerException に残す。
    /// </exception>
    public static string Decode(byte[] bytes) => Decode(bytes, out _);

    /// <summary>
    /// <see cref="Decode(byte[])"/> と同じく表を文字列にし、CP932（Shift_JIS）として読んだかどうかも返す（敵対的検証 translation_tools-04・決めること A9）。
    /// </summary>
    /// <remarks>
    /// CP932 の表は、保存のときに CP932 に無い文字を Excel が ? など（最適マッピングでは é を e など）に置き換えた後のもので、読む側では
    /// 置き換えの前の文字が分からない。CP932 の表は今までどおり受け付け、review-import がこの印を見て、「修正」の半角の ?（訳文の決まりでは
    /// 疑問符は全角なので、置き換えの跡とみなせる）がある行を止める。
    /// </remarks>
    /// <param name="bytes">表のファイルの中身。</param>
    /// <param name="fromCp932">CP932 として読んだなら true（UTF-8 として読めたなら false）。</param>
    /// <exception cref="FormatException"><see cref="Decode(byte[])"/> と同じ。</exception>
    public static string Decode(byte[] bytes, out bool fromCp932)
    {
        fromCp932 = false;
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }
        // UTF-16（Excel の「Unicode テキスト」）の表は、CP932 として読むと途中の文字で失敗するか、化けた文字列になる。
        // 原因がはっきり分かるよう、UTF-16 の BOM で始まる表は先に止める（0xFF・0xFE は UTF-8 には現れず、CP932 の表の先頭にも来ない）
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            throw new FormatException($"表の文字コードが UTF-16（Unicode テキスト）です。{SaveAsHint}");
        }
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            try
            {
                string text = Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(bytes);
                fromCp932 = true;
                return text;
            }
            catch (DecoderFallbackException ex)
            {
                // そのままでは .NET の英語のメッセージ（Unable to translate bytes …）だけになり、表の文字コードが原因だと分からない
                throw new FormatException($"表の文字コードが UTF-8 でも Shift_JIS（CP932）でもありません。{SaveAsHint}", ex);
            }
        }
    }

    private static void AppendRecord(StringBuilder sb, IReadOnlyList<string> fields)
    {
        sb.AppendJoin(',', fields.Select(Quote));
        sb.Append("\r\n");
    }

    /// <summary>引用符・カンマ・改行を含む値は二重引用符で囲み、中の引用符は 2 つ重ねる（RFC 4180）。</summary>
    private static string Quote(string field) =>
        field.IndexOfAny(['"', ',', '\r', '\n']) >= 0 || field.StartsWith(' ') || field.EndsWith(' ')
            ? "\"" + field.Replace("\"", "\"\"") + "\""
            : field;

    /// <summary>RFC 4180 の CSV を読み取る（引用符内の改行・カンマ・二重引用符に対応）。</summary>
    private static List<List<string>> ReadRecords(string csv)
    {
        var records = new List<List<string>>();
        var record = new List<string>();
        var field = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < csv.Length; i++)
        {
            char c = csv[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < csv.Length && csv[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    field.Append(c);
                }
                continue;
            }
            switch (c)
            {
                case '"' when field.Length == 0:
                    quoted = true;
                    break;
                case ',':
                    record.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r' when i + 1 < csv.Length && csv[i + 1] == '\n':
                    break; // CRLF の CR は読み飛ばし、LF で行を閉じる
                case '\n':
                case '\r':
                    record.Add(field.ToString());
                    field.Clear();
                    records.Add(record);
                    record = [];
                    break;
                default:
                    field.Append(c);
                    break;
            }
        }
        if (quoted)
        {
            throw new FormatException("引用符が閉じられていない値があります");
        }
        if (field.Length > 0 || record.Count > 0)
        {
            record.Add(field.ToString());
            records.Add(record);
        }
        return records;
    }
}
