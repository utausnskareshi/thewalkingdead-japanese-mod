using System.Net.Http.Headers;
using System.Text.Json;

namespace TwdJp.App;

/// <summary>最新リリースの情報。</summary>
internal sealed record ReleaseInfo(string Version, string Url);

/// <summary>
/// GitHub Releases の最新版を確認する（利用者が「更新を確認」を押したときだけ通信する）。
/// </summary>
/// <remarks>
/// 応答の読み取り（<see cref="ParseRelease"/>）と版の比べ（<see cref="IsNewer"/>）は通信に依らないので、TwdJp.Tests がこのファイルを
/// ソースのまま取り込んで確かめる（敵対的検証 gui-05・gui-06）。このファイルでは WinForms を使わないこと。
/// </remarks>
internal static class UpdateChecker
{
    /// <exception cref="HttpRequestException">通信に失敗した場合。</exception>
    /// <exception cref="JsonException">応答の形式が想定と異なる場合。</exception>
    public static async Task<ReleaseInfo> GetLatestAsync(string repository, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("TWDDS_JP", AppInfo.Version));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        string json = await http.GetStringAsync($"https://api.github.com/repos/{repository}/releases/latest", ct).ConfigureAwait(false);
        return ParseRelease(json);
    }

    /// <summary>
    /// GitHub Releases の最新版の応答（JSON の文字列）から、版（tag_name の先頭の v・V を除いたもの）と URL（html_url）を読む（通信しない）。
    /// </summary>
    /// <remarks>
    /// 以前は JsonElement の GetProperty・GetString をそのまま呼んでいたため、一番外側が配列・文字列のときや、tag_name・html_url が数値・
    /// オブジェクトのときに InvalidOperationException になり、MainForm.CheckUpdateAsync の catch を抜けて「想定外のエラー」になっていた
    /// （項目が無いときは英語のメッセージの KeyNotFoundException だった。敵対的検証 gui-05）。形を確かめ、違えばどれも JsonException
    /// （catch が受ける種類）にする。メッセージは以前からある日本語の 2 つ（「tag_name がありません」「html_url がありません」）にそろえ、
    /// 画面の文言を増やさない。html_url の中身（URL として正しいか）は確かめない（gui-07 の範囲）。
    /// </remarks>
    /// <exception cref="JsonException">
    /// JSON として読めない場合と、形が想定と異なる場合（一番外側がオブジェクトでない・tag_name・html_url が無い・文字列でない（null を含む））。
    /// </exception>
    public static ReleaseInfo ParseRelease(string json)
    {
        using var doc = JsonDocument.Parse(json);
        string tag = ReadString(doc.RootElement, "tag_name") ?? throw new JsonException("tag_name がありません");
        string url = ReadString(doc.RootElement, "html_url") ?? throw new JsonException("html_url がありません");
        return new ReleaseInfo(tag.TrimStart('v', 'V'), url);
    }

    /// <summary>
    /// オブジェクトの項目の文字列を返す。<paramref name="element"/> がオブジェクトでない・項目が無い・値が文字列でない（null を含む）ときは null
    /// （例外にしない。呼び出し側が日本語のメッセージの JsonException にする）。
    /// </summary>
    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>
    /// 版 <paramref name="a"/>（最新の版）が版 <paramref name="b"/>（今の版）より新しいか。どちらかを版として読めなければ「新しくない」（false）。
    /// </summary>
    /// <remarks>
    /// 版は「数字の部分（Version の書き方。2〜4 桁）」に、試験版の接尾辞（- の後。空でないこと）とビルドの付記（+ の後。比べない）が付いてもよい。
    /// 数字の部分は欠けた桁を 0 とみなして比べ（0.1.0 と 0.1.0.0 は同じ）、同じなら、接尾辞の無い正式版だけをその試験版より新しいとする
    /// （試験版どうしは比べず、新しくないとする）。以前は、どちらかを Version として読めないと「文字列が違えば新しい」とし、4 桁と 3 桁の Version を
    /// 欠けた桁（-1）と 0 の違いで比べていたので、最新の版を使っていても「新しいバージョンがあります」と出続け、今の版に接尾辞があると
    /// 古い版へ戻すことも勧めた（IsNewer(a, b) と IsNewer(b, a) が両方 true になる組もあった。敵対的検証 gui-06）。
    /// この比べ方では、IsNewer(a, b) と IsNewer(b, a) が両方 true になることも、IsNewer(a, a) が true になることも無い。
    /// </remarks>
    public static bool IsNewer(string a, string b) =>
        TryParseVersion(a, out Version? va, out bool preA)
        && TryParseVersion(b, out Version? vb, out bool preB)
        && (va > vb || (va == vb && !preA && preB));

    /// <summary>
    /// 版の文字列を、数字の部分（欠けた Build・Revision は 0 にそろえる）と、試験版の接尾辞があるかに分ける。読めなければ false。
    /// </summary>
    private static bool TryParseVersion(string text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Version? version, out bool prerelease)
    {
        version = null;
        prerelease = false;
        // ビルドの付記（+ の後）は版の新しさに関わらないので外す
        int plus = text.IndexOf('+', StringComparison.Ordinal);
        string core = plus >= 0 ? text[..plus] : text;
        // 試験版の接尾辞（- の後）。空の接尾辞（"0.2.0-"）は読めない版とする
        int dash = core.IndexOf('-', StringComparison.Ordinal);
        if (dash >= 0)
        {
            if (string.IsNullOrWhiteSpace(core[(dash + 1)..]))
            {
                return false;
            }
            prerelease = true;
            core = core[..dash];
        }
        if (!Version.TryParse(core, out Version? parsed))
        {
            return false;
        }
        // Version は欠けた桁を -1 にするので、0 にそろえる（0.1.0 と 0.1.0.0 を同じ版とする）
        version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0));
        return true;
    }
}
