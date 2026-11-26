using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace TwdJp.Core.Install;

/// <summary>
/// 一時フォルダの確かめの結果（<see cref="TempFolderCheck.Check()"/> が返す。ローカル環境の全テスト L1・tempenv-01・F1）。
/// </summary>
/// <param name="Root">
/// 使える一時フォルダ（Path.GetTempPath() の結果そのもの。完全なパスで、末尾が区切り）。作業フォルダはこの中に作る。使えないときは null。
/// </param>
/// <param name="Location">
/// 表示用の場所（知らせの「一時フォルダ（場所）」に入れるもの）。使えるときは <paramref name="Root"/> と同じ。使えないときは、Windows が使う環境変数が
/// 空・空白だけなら「環境変数 TMP が空」「環境変数 TMP が空白だけ」のようにどの変数かが分かる形、そのほかは一時フォルダのパス
/// （制御文字の並びは 1 文字の U+FFFD にし、長すぎる分は「…」にしたもの。Win32 の MessageBox は NUL で文字列が切れるため）。
/// </param>
/// <param name="Problem">使えない理由（日本語。ログに書くためのもの）。使えるときは null。</param>
public sealed record TempFolderStatus(string? Root, string Location, string? Problem)
{
    /// <summary>一時フォルダを使えるか（<see cref="Root"/> が null でない）。</summary>
    [MemberNotNullWhen(true, nameof(Root))]
    public bool IsUsable => Root is not null;

    /// <summary>
    /// 使えないときの知らせの文「一時フォルダ（<see cref="Location"/>）を使えないため、<paramref name="consequence"/>。環境変数 TEMP と TMP が、
    /// 書き込みのできるフォルダを指しているか確かめてください。」を作る（ローカル環境の全テスト L1。持ち主の決定 L1 の文言と、開発用 CLI の文の案の形）。
    /// </summary>
    /// <remarks>
    /// GUI の起動の確かめは <paramref name="consequence"/> に「日本語化ツールを起動できません」を渡すと、決まった文言になる。
    /// 開発用 CLI の build は「作業フォルダを作れません」を渡す（InstallCommands.PrepareWorkFolder）。対処の文は <see cref="TempFolderCheck.Advice"/> で共通にする。
    /// </remarks>
    /// <param name="consequence">使えないために何ができないか（句点は付けない）。</param>
    /// <exception cref="ArgumentException"><paramref name="consequence"/> が null か空の場合。</exception>
    /// <exception cref="InvalidOperationException">一時フォルダを使える場合（知らせることが無い）。</exception>
    public string UnusableMessage(string consequence)
    {
        ArgumentException.ThrowIfNullOrEmpty(consequence);
        if (IsUsable)
        {
            throw new InvalidOperationException($"一時フォルダ（{Location}）は使えるので、使えないときの知らせは作りません。");
        }
        return $"一時フォルダ（{Location}）を使えないため、{consequence}。{TempFolderCheck.Advice}";
    }
}

/// <summary>
/// 一時フォルダ（作業フォルダを作る場所）を決めて、使えるかを確かめる（ローカル環境の全テスト L1・tempenv-01・F1）。UI に依らない。
/// </summary>
/// <remarks>
/// 以前は GUI と開発用 CLI の build が Path.GetTempPath() の結果を確かめずに使っていた。次の 2 つが起きていた:
/// <list type="bullet">
/// <item>(tempenv-01) Windows が一時フォルダを決めるときに最初に見る環境変数（TMP → TEMP → USERPROFILE の順で最初にあるもの）が空・空白だけだと、
/// Windows の GetTempPathW（GetTempPath2W も）は 1 文字も書かずに 1 を返し、.NET の Path.GetTempPath() はスタックの未初期化の 1 文字を
/// 「現在のフォルダ\&lt;1 文字&gt;」にして返す（1 文字が NUL なら IOException）。日本語化は NUL のパスの英語の知らせで止まるか、作業フォルダ（約 420 MB）を
/// 現在のフォルダの下の 1 文字の名前のフォルダに作っていた。</item>
/// <item>(F1) TEMP・TMP が無いフォルダ・ファイル・書けないフォルダを指すと、配布の exe が起動の最初に何も出さずに終わっていた（GUI の側の直しは別）。</item>
/// </list>
/// そこで次の順に確かめ、使えなければ場所と理由を持った結果を返す（例外にはしない。呼び出し側が場面に合う知らせを出す）:
/// <list type="number">
/// <item>Windows では、Windows と同じ順（TMP → TEMP → USERPROFILE）で最初に定義された環境変数が空・空白だけなら、Path.GetTempPath() を呼ばずに使えないとする。
/// 結果の形だけを見ると、未初期化の 1 文字がたまたま \ か / のときにドライブの根（「D:\」。完全なパスで末尾が区切り）を通してしまうので、変数を先に見る。</item>
/// <item>Path.GetTempPath() が例外を投げた・結果が完全なパスでない・末尾が区切りでないときも使えない（ふつうの結果は必ず完全なパスで末尾が区切り）。</item>
/// <item>フォルダが無い・フォルダでない（ファイル）・書けない（試しのファイルを作って消せない）ときも使えない。試しのファイルは
/// FileOptions.DeleteOnClose で作るので、閉じると消え、消す権利が無ければ作る時点で失敗する（何も残さない）。</item>
/// </list>
/// 使えるときの <see cref="TempFolderStatus.Root"/> は Path.GetTempPath() の結果そのもの（ふつうの PC では以前と同じ場所に作業フォルダを作る）。
/// </remarks>
public static class TempFolderCheck
{
    /// <summary>使えないときの知らせの後半（対処）。GUI の起動の確かめと開発用 CLI の build で同じ文にする（持ち主の決定 L1 の文言）。</summary>
    public const string Advice = "環境変数 TEMP と TMP が、書き込みのできるフォルダを指しているか確かめてください。";

    /// <summary>Windows が一時フォルダを決めるときに見る環境変数（この順に見て、最初に定義されているものを使う）。</summary>
    private static readonly string[] WindowsVariables = ["TMP", "TEMP", "USERPROFILE"];

    /// <summary>表示用の場所に入れる文字列の最大の長さ（これを超えた分は「…」にする）。</summary>
    private const int MaxLocationLength = 300;

    /// <summary>このプロセスの環境変数と Path.GetTempPath() で、一時フォルダを決めて確かめる。</summary>
    public static TempFolderStatus Check() => Check(Environment.GetEnvironmentVariable, Path.GetTempPath);

    /// <summary>
    /// 環境変数の読み取りと Path.GetTempPath を差し替えて、一時フォルダを決めて確かめる（テスト用。プロセスの環境変数を変えずに確かめられる）。
    /// </summary>
    /// <param name="getVariable">環境変数の値を返す関数（定義されていなければ null、定義されていて空なら空文字列）。</param>
    /// <param name="getTempPath">一時フォルダのパスを返す関数（本番は Path.GetTempPath）。1 の確かめで使えないと分かったときは呼ばない。</param>
    /// <returns>確かめの結果（使えないときも例外にはせず、場所と理由を入れて返す）。</returns>
    public static TempFolderStatus Check(Func<string, string?> getVariable, Func<string> getTempPath)
    {
        ArgumentNullException.ThrowIfNull(getVariable);
        ArgumentNullException.ThrowIfNull(getTempPath);

        // 1. Windows が使う環境変数が空・空白だけなら、Path.GetTempPath() は未初期化の 1 文字のパスを返すので、呼ばずに止める
        (string Name, string Value)? source = OperatingSystem.IsWindows() ? FirstDefinedVariable(getVariable) : null;
        if (source is { } variable && string.IsNullOrWhiteSpace(variable.Value))
        {
            string state = variable.Value.Length == 0 ? "空" : "空白だけ";
            return Unusable($"環境変数 {variable.Name} が{state}", $"Windows が一時フォルダに使う環境変数 {variable.Name} が{state}です");
        }

        // 2. Path.GetTempPath() の結果の形を確かめる（変数がふつうでも、念のため。元の例外のメッセージは理由に残す）
        string root;
        try
        {
            root = getTempPath();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            return Unusable(source is { } used ? Printable(used.Value) : "不明", $"一時フォルダの場所を求められません: {ex.Message}");
        }
        if (!Path.IsPathFullyQualified(root) || !Path.EndsInDirectorySeparator(root))
        {
            return Unusable(Printable(root), "一時フォルダの場所が、完全なパスでないか、末尾が区切りではありません");
        }

        // 3. フォルダがあり、書けるか（試しのファイルを作って消せるか）
        if (!Directory.Exists(root))
        {
            // 末尾の区切りを外して見る（区切りの付いたパスでは、同じ名前のファイルがあっても File.Exists は false を返す）
            return Unusable(Printable(root),
                File.Exists(Path.TrimEndingDirectorySeparator(root)) ? "フォルダではなくファイルです" : "フォルダがありません");
        }
        string probe = Path.Combine(root, $"{TempCleaner.FolderPrefix}check_{Guid.NewGuid():N}.tmp");
        try
        {
            // DeleteOnClose: 閉じると消える。消す権利が無ければ開く（作る）時点で失敗するので、作れて消せないファイルを残さない
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose))
            {
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Unusable(Printable(root), $"試しのファイルを作って消せません: {ex.Message}");
        }
        return new TempFolderStatus(root, root, null);
    }

    /// <summary>使えない結果を作る。</summary>
    private static TempFolderStatus Unusable(string location, string problem) => new(null, location, problem);

    /// <summary>Windows と同じ順（TMP → TEMP → USERPROFILE）で、最初に定義されている環境変数の名前と値（空・空白だけの値も「定義されている」）。無ければ null。</summary>
    private static (string Name, string Value)? FirstDefinedVariable(Func<string, string?> getVariable)
    {
        foreach (string name in WindowsVariables)
        {
            if (getVariable(name) is { } value)
            {
                return (name, value);
            }
        }
        return null;
    }

    /// <summary>
    /// 表示用の場所にする: 制御文字の並びを 1 文字の U+FFFD に置き換え、長すぎる文字列は切り詰めて「…」を付ける
    /// （Win32 の MessageBox は NUL で文字列が切れ、ログの 1 行も崩れるため。GameLocator の理由の文言と同じ扱い）。
    /// </summary>
    private static string Printable(string text)
    {
        var sb = new StringBuilder(Math.Min(text.Length, MaxLocationLength + 1));
        foreach (char c in text)
        {
            if (sb.Length >= MaxLocationLength)
            {
                sb.Append('…');
                break;
            }
            if (!char.IsControl(c))
            {
                sb.Append(c);
            }
            else if (sb.Length == 0 || sb[^1] != (char)0xFFFD)
            {
                sb.Append((char)0xFFFD);
            }
        }
        return sb.ToString();
    }
}
