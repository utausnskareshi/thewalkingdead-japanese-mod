using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace TwdJp.Core.Install;

/// <summary>ファイル 1 件の記録（名前・サイズ・SHA-256）。</summary>
public sealed record FileRecord(string Name, long Size, string Sha256)
{
    /// <summary>ファイルから記録を作る（全体を読んでハッシュを計算する）。</summary>
    public static FileRecord Of(string path)
    {
        using var stream = File.OpenRead(path);
        string hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        return new FileRecord(Path.GetFileName(path), stream.Length, hash);
    }

    /// <summary>ファイルの中身がこの記録と一致するか（サイズを先に比べ、同じときだけハッシュを計算する）。</summary>
    public bool Matches(string path)
    {
        var info = new FileInfo(path);
        return info.Exists && info.Length == Size && Of(path).Sha256 == Sha256;
    }
}

/// <summary>元のファイルの一覧の 1 件（名前とサイズ。原本は読まないのでハッシュは持たない）。</summary>
public sealed record OriginalFile(string Name, long Size);

/// <summary>
/// 日本語化の適用記録（Archives\ModJapanese_manifest.json）。
/// 元に戻すときは、ここに記録したファイルのうちハッシュが一致するものだけを削除する。
/// </summary>
/// <param name="Schema">形式のバージョン。</param>
/// <param name="ToolVersion">適用したツールのバージョン。</param>
/// <param name="InstalledAt">適用日時。</param>
/// <param name="BuildId">適用時のゲームのビルド ID。</param>
/// <param name="Files">追加したファイル。</param>
/// <param name="OriginalFiles">適用前の Archives のファイル一覧（復元後の確認用）。</param>
public sealed record ModManifest(
    int Schema,
    string ToolVersion,
    DateTimeOffset InstalledAt,
    string BuildId,
    ImmutableArray<FileRecord> Files,
    ImmutableArray<OriginalFile> OriginalFiles)
{
    public const int CurrentSchema = 1;

    /// <summary>Archives 内での記録ファイル名。</summary>
    public const string FileName = "ModJapanese_manifest.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>
    /// JSON から読み込み、中身を確かめる。
    /// </summary>
    /// <remarks>
    /// 記録は停電・強制終了・手での編集・別の版のツールによって、壊れたり形が変わったりしうる。System.Text.Json は欠けた項目を
    /// null や既定値（default(ImmutableArray) など）のまま読み込むので、そのまま返すと状態の判定や元に戻すが
    /// 意味の無い NullReferenceException になる。また元に戻すは記録の名前を Archives のパスにつないで削除するので、
    /// 名前が「..\x」・絶対パス・原本の名前だと、Archives の外や原本のファイルを消しうる。
    /// そこで次の条件を満たさない記録は、日本語のメッセージの JsonException にする（core_install-01・04、cross_safety_rules-01）。
    /// 呼び出し側（<see cref="ModInstaller.GetStatus"/>）は JsonException を「読めない記録」として扱い、名前で判定した残りとして片付けさせる。
    /// <list type="bullet">
    /// <item>形式のバージョンが <see cref="CurrentSchema"/>。</item>
    /// <item>toolVersion・buildId・installedAt・files・originalFiles がある。toolVersion・buildId は空文字列を許す
    /// （appmanifest に buildid が無いゲームでは、配置のときに空のまま記録するため。拒むとツールが書いた記録をツール自身が読めなくなる）。</item>
    /// <item>files の各項目: name が配置するファイルの名前（<see cref="ModInstaller.IsModSetFile"/>。フォルダの区切り・ドライブ名を含まず、
    /// 日本語化セットの resdesc・ttarch2 で、記録ファイル自身・一時ファイルでない）、size が 0 以上、sha256 が 64 桁の 16 進。</item>
    /// <item>originalFiles の各項目: name があり、大文字小文字を区別せずに重複しない
    /// （元に戻した後の比較 <see cref="ModInstaller.CompareWithOriginal"/> が、この名前で辞書を作るため）。</item>
    /// </list>
    /// </remarks>
    /// <exception cref="JsonException">JSON が不正、形式バージョンが未対応、または中身が上の条件を満たさない場合。</exception>
    public static ModManifest FromJson(string json)
    {
        var manifest = JsonSerializer.Deserialize<ModManifest>(json, JsonOptions)
            ?? throw new JsonException("適用記録が空です");
        if (manifest.Schema != CurrentSchema)
        {
            throw new JsonException($"適用記録の形式バージョン {manifest.Schema} には対応していません");
        }
        string? problem = FindProblem(manifest);
        if (problem is not null)
        {
            throw new JsonException(problem);
        }
        return manifest;
    }

    /// <summary>
    /// 読み込んだ記録の中身の、最初の問題を返す（問題が無ければ null）。条件は <see cref="FromJson"/> の説明のとおり。
    /// </summary>
    /// <remarks>
    /// 上の項目から順に確かめ、最初に見つかった問題で止める（files が無いのに files の各項目を確かめる、といったことをしないため）。
    /// 型の上では null にならない欄も、JSON に無ければ null で読み込まれるので、null と比べて確かめる。
    /// </remarks>
    private static string? FindProblem(ModManifest manifest)
    {
        if (manifest.ToolVersion is null)
        {
            return "適用記録に toolVersion がありません";
        }
        if (manifest.BuildId is null)
        {
            return "適用記録に buildId がありません";
        }
        if (manifest.InstalledAt == default)
        {
            return "適用記録に installedAt がありません";
        }
        if (manifest.Files.IsDefault)
        {
            return "適用記録に files がありません";
        }
        if (manifest.OriginalFiles.IsDefault)
        {
            return "適用記録に originalFiles がありません";
        }

        for (int i = 0; i < manifest.Files.Length; i++)
        {
            var file = manifest.Files[i];
            if (file is null)
            {
                return $"適用記録の files[{i}] が空です";
            }
            if (string.IsNullOrEmpty(file.Name))
            {
                return $"適用記録の files[{i}] に name がありません";
            }
            if (!ModInstaller.IsModSetFile(file.Name))
            {
                return $"適用記録の files[{i}] の名前 \"{file.Name}\" は、日本語化ツールが置くファイルの名前ではありません";
            }
            if (file.Size < 0)
            {
                return $"適用記録の files[{i}]（{file.Name}）の size が負の値です";
            }
            // FileRecord.Of は SHA-256 を 64 桁の 16 進（小文字）で書く。大文字は一致しないだけで害は無いので、桁と文字の種類だけを確かめる
            if (file.Sha256 is not { Length: 64 } || !file.Sha256.All(char.IsAsciiHexDigit))
            {
                return $"適用記録の files[{i}]（{file.Name}）の sha256 が 64 桁の 16 進ではありません";
            }
        }

        var originalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < manifest.OriginalFiles.Length; i++)
        {
            var original = manifest.OriginalFiles[i];
            if (original is null)
            {
                return $"適用記録の originalFiles[{i}] が空です";
            }
            if (string.IsNullOrEmpty(original.Name))
            {
                return $"適用記録の originalFiles[{i}] に name がありません";
            }
            if (!originalNames.Add(original.Name))
            {
                return $"適用記録の originalFiles に同じ名前 \"{original.Name}\" が複数あります";
            }
        }
        return null;
    }

    /// <summary>
    /// 日本語化した後にゲームやツールが更新されたときの案内（decisions.md の D2・W4 の文言）を返す。0〜2 行。
    /// </summary>
    /// <param name="currentToolVersion">今のツールの版（GUI の AppInfo.Version）。null なら版は比べない（版を持たない開発用 CLI など）。</param>
    /// <param name="currentBuildId">今のゲームのビルド ID（Steam の buildid）。null なら比べない。</param>
    /// <returns>ゲームが更新された案内、ツールの版が違う案内の順。どちらも同じなら空。</returns>
    /// <remarks>
    /// 日本語化のファイルは適用した時点のゲーム・ツールの訳文から作ったもので、公式パッチより優先度が高いため、
    /// 後でゲームが更新されたり新しい版のツール（直した訳文）に入れ替えたりしても、そのままでは作り直されない（core_install-06）。
    /// 画面（GUI の状態の欄・CLI の status）に依らずに確かめられるよう、文言を作るところまでをここで行う。
    /// 版は大小でなく「違うか」で比べる（古い版のツールで開いた場合も、その版の訳文にするには作り直しが要るため）。比べ方は序数（Ordinal）の一致。
    /// 記録か今の値のどちらかが空（appmanifest に buildid が無かったなど）のときは、更新されたかを判断できないので案内しない。
    /// </remarks>
    public ImmutableArray<string> UpdateNotices(string? currentToolVersion, string? currentBuildId)
    {
        var notices = ImmutableArray.CreateBuilder<string>();
        if (Differs(BuildId, currentBuildId))
        {
            notices.Add($"日本語化した後にゲームが更新されています（適用時のビルド {BuildId} → 今 {currentBuildId}）。「元に戻す」の後に「日本語化する」を押して作り直してください。");
        }
        if (Differs(ToolVersion, currentToolVersion))
        {
            notices.Add($"この日本語化は v{ToolVersion} で適用したものです。この版（v{currentToolVersion}）の訳文にするには、「元に戻す」の後に「日本語化する」を押してください。");
        }
        return notices.ToImmutable();
    }

    /// <summary>記録の値と今の値が、どちらも空でなく、序数（Ordinal）で違うか。</summary>
    private static bool Differs(string? recorded, string? current) =>
        !string.IsNullOrEmpty(recorded) && !string.IsNullOrEmpty(current) && !string.Equals(recorded, current, StringComparison.Ordinal);
}
