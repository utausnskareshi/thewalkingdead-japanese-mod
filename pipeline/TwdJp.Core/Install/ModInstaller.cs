using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using TwdJp.Core.Sets;

namespace TwdJp.Core.Install;

/// <summary>日本語化の状態。</summary>
public enum ModState
{
    /// <summary>未適用（日本語化のファイルがない）。</summary>
    NotInstalled,

    /// <summary>適用済み（記録どおりのファイルがそろっている）。</summary>
    Installed,

    /// <summary>適用済みだが、記録と一致しないファイルがある（欠落・改変）。</summary>
    Damaged,

    /// <summary>記録がない（または読めない）のに日本語化のファイルが残っている。</summary>
    Leftover,
}

/// <summary>状態の判定結果。</summary>
/// <param name="State">状態。</param>
/// <param name="Manifest">適用記録（無い・読めないときは null）。</param>
/// <param name="Problems">
/// 状態の説明の行。破損（Damaged）では欠けた・変わったファイル、記録が読めない残り（Leftover）では読めない理由（decisions.md の W1）。
/// </param>
/// <param name="LeftoverFiles">記録なしで残っている日本語化のファイル（Leftover のときだけ。読めない記録ファイル自身を含む）。</param>
public sealed record ModStatus(ModState State, ModManifest? Manifest, ImmutableArray<string> Problems, ImmutableArray<string> LeftoverFiles);

/// <summary>元に戻した結果。</summary>
/// <param name="Removed">削除したファイル。</param>
/// <param name="Kept">内容が記録と異なるため削除しなかったファイル。</param>
/// <param name="Differences">適用前の一覧と比べて異なる点（元のファイルの増減・サイズ変化）。</param>
public sealed record RestoreReport(ImmutableArray<string> Removed, ImmutableArray<string> Kept, ImmutableArray<string> Differences);

/// <summary>
/// 日本語化ファイルの配置・取り外し・状態判定。原本ファイルには一切触れない。
/// </summary>
/// <remarks>
/// 消すのは、名前で日本語化ツールのものと分かるファイルだけ。元に戻すは適用記録の名前のファイルを消すが、記録の名前は
/// 読み込みのときに <see cref="IsModSetFile"/> で確かめる（..\x・絶対パス・原本の名前などの記録は「読めない記録」になる。core_install-04）ので、
/// 記録が壊れていたり書き換えられていたりしても、Archives の外や原本のファイルは消さない。
/// </remarks>
public static class ModInstaller
{
    /// <summary>コピー中の一時ファイルの接尾辞。</summary>
    private const string TempSuffix = ".twdjp_tmp";

    /// <summary>resdesc（セットの定義。ゲームは起動時に Archives の resdesc をすべて読む）のファイル名の接頭辞。</summary>
    private const string ResdescPrefix = "_resdesc_";

    /// <summary>読めない記録の理由に入れる文字列の最大の長さ（これを超えた分は「…」にする）。</summary>
    private const int MaxReasonTextLength = 300;

    /// <summary>
    /// 状態の判定で読む適用記録の大きさの上限（64 MiB）。これを超える記録は読まずに「読めない記録」（<see cref="ModState.Leftover"/>）にする
    /// （敵対的検証 install-03）。ツールが書く記録は、本物のゲームの Archives（約 480 本）でも数十 KB なので、その 1,000 倍以上の余裕がある。
    /// </summary>
    public const long MaxManifestBytes = 64L * 1024 * 1024;

    /// <summary>ゲーム（WDC.exe）が実行中か。</summary>
    public static bool IsGameRunning() => Process.GetProcessesByName("WDC").Length > 0;

    /// <summary>
    /// Archives に書き込めるか（一時ファイルを作って消してみる）。権限が無ければ false（呼び出し側が管理者としての再起動を勧める）。
    /// </summary>
    /// <remarks>
    /// false にするのは権限不足（UnauthorizedAccessException）だけ。それ以外の書けない理由（Archives が無い・試しのファイルが使用中・
    /// 書き込み禁止の媒体・空き不足）は例外のまま伝える。false にすると、管理者として起動し直しても直らないのに再起動を勧めてしまうため
    /// （core_install-05）。呼び出し側（GUI の操作の前の確認）は、この例外を「{操作}に失敗しました」として出す。
    /// </remarks>
    /// <exception cref="DirectoryNotFoundException">Archives が無い場合（ゲームのアンインストール・移動・外付けドライブを外した など）。</exception>
    /// <exception cref="IOException">試しのファイルがほかのプロセスに開かれている（共有違反）、書き込み禁止の媒体、空き不足などで書けない場合。</exception>
    public static bool CanWrite(string archivesDir)
    {
        string probe = Path.Combine(archivesDir, "twdjp_write_test" + TempSuffix);
        try
        {
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// 日本語化ツールが作ったファイル名か（resdesc / ttarch2 / 記録ファイル / 一時ファイル）。
    /// </summary>
    public static bool IsModFile(string fileName) =>
        fileName.StartsWith("_resdesc_50_" + ModPlanner.ModSetPrefix, StringComparison.OrdinalIgnoreCase)
        || fileName.StartsWith("WDC_pc_" + ModPlanner.ModSetPrefix, StringComparison.OrdinalIgnoreCase)
        || fileName.Equals(ModManifest.FileName, StringComparison.OrdinalIgnoreCase)
        || fileName.EndsWith(TempSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 配置して適用記録に載せるファイル（日本語化セットの resdesc と ttarch2）の名前か。
    /// </summary>
    /// <remarks>
    /// 元に戻すは記録の名前を Archives のパスにつないで削除するので、記録に載せてよい名前をここで絞る（core_install-04）。
    /// フォルダの区切りやドライブ名（..\x・C:\x・x/y・C:x）、ファイル名に使えない文字（「:」による代替データストリームなど）を含まない
    /// 単純なファイル名で、日本語化セットの接頭辞で始まり（<see cref="IsModFile"/>）、記録ファイル自身・一時ファイルでないものだけを true にする。
    /// 記録の読み込み（<see cref="ModManifest.FromJson"/>）と配置（<see cref="Install"/>）の両方で同じ条件を使い、
    /// ツールが書いた記録をツール自身が「読めない記録」として拒むことが無いようにする。
    /// </remarks>
    public static bool IsModSetFile(string fileName) =>
        fileName.Length > 0
        && fileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && Path.GetFileName(fileName) == fileName
        && IsModFile(fileName)
        && !fileName.Equals(ModManifest.FileName, StringComparison.OrdinalIgnoreCase)
        && !fileName.EndsWith(TempSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>現在の状態を判定する（読み取りのみ）。</summary>
    /// <remarks>
    /// 適用記録が読めない（途中で切れた・空・0 埋め・形式のバージョンが違う・項目が欠けている・名前が不正・<see cref="MaxManifestBytes"/> を
    /// 超えて大きすぎる）ときは、例外にせず「記録なしの残り」（<see cref="ModState.Leftover"/>）として返す（decisions.md の D1。
    /// core_install-01・cross_safety_rules-01・敵対的検証 install-03）。
    /// Problems に理由（W1 の文言「適用記録を読めません（理由）: ModJapanese_manifest.json」）を入れ、LeftoverFiles には名前で
    /// 日本語化ツールのものと分かるファイル（<see cref="IsModFile"/>。読めない記録ファイル自身を含む）を入れる。
    /// これで配置は「未適用ではない」として拒み、GUI の「残ったファイルを削除する」（<see cref="RemoveLeftovers"/>）で片付けられる。
    /// 以前は JsonException（または項目の欠けによる NullReferenceException）をそのまま投げたため、元に戻すも残りの削除も
    /// 同じ例外で止まり、ツールから片付ける手段が無かった。
    /// 記録を開けない・読めない I/O の失敗（ほかのプロセスが共有なしで開いている等の IOException、UnauthorizedAccessException）は
    /// 一時的なことが多く、中身が壊れているとは限らない（消してよいかを判断できない）ので、受け止めずにそのまま投げる。
    /// </remarks>
    /// <exception cref="IOException">Archives や適用記録を読めない場合。</exception>
    /// <exception cref="UnauthorizedAccessException">Archives や適用記録を読む権限が無い場合。</exception>
    public static ModStatus GetStatus(string archivesDir)
    {
        string manifestPath = Path.Combine(archivesDir, ModManifest.FileName);
        if (!File.Exists(manifestPath))
        {
            var leftovers = ListModFiles(archivesDir);
            return new ModStatus(leftovers.IsEmpty ? ModState.NotInstalled : ModState.Leftover, null, [], leftovers);
        }

        // 大きすぎる記録は読まずに「読めない記録」として返す（敵対的検証 install-03）。全体を文字列に読むので、.NET の文字列の上限
        // （約 10 億文字）を超える記録（1 GiB を超える。改ざんや、ファイルシステムの壊れでサイズだけが伸びた場合）は OutOfMemoryException になり、
        // 下の JsonException の枝に届かないため、状態の判定・元に戻す・残りの削除のどれもツールから片付けられなかった。
        // 大きさはファイルを開かずに分かるので、理由の形も JsonException の枝（W1 の文言）とそろえ、残りの削除で片付けられるようにする
        long manifestBytes = new FileInfo(manifestPath).Length;
        if (manifestBytes > MaxManifestBytes)
        {
            string problem = string.Create(CultureInfo.InvariantCulture,
                $"適用記録を読めません（大きすぎます: {manifestBytes:N0} バイト）: {ModManifest.FileName}");
            return new ModStatus(ModState.Leftover, null, [problem], ListModFiles(archivesDir));
        }

        ModManifest manifest;
        try
        {
            manifest = ModManifest.FromJson(File.ReadAllText(manifestPath, Encoding.UTF8));
        }
        catch (JsonException ex)
        {
            // 読めない記録は「記録なしの残り」と同じ扱い（D1）。理由はログと CLI に出るので、制御文字を除いて長さを抑える
            string problem = $"適用記録を読めません（{Printable(ex.Message)}）: {ModManifest.FileName}";
            return new ModStatus(ModState.Leftover, null, [problem], ListModFiles(archivesDir));
        }

        var problems = manifest.Files
            .Select(f => (f, path: Path.Combine(archivesDir, f.Name)))
            .Select(x => !File.Exists(x.path) ? $"見つかりません: {x.f.Name}" : x.f.Matches(x.path) ? null : $"内容が異なります: {x.f.Name}")
            .OfType<string>()
            .ToImmutableArray();
        return new ModStatus(problems.IsEmpty ? ModState.Installed : ModState.Damaged, manifest, problems, []);
    }

    /// <summary>
    /// 生成済みのファイルを Archives に配置し、記録を書く。途中で失敗したら置いたファイルを消して元に戻す。
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// 未適用でない、ゲームが実行中、生成物に日本語化のファイルでないものがある、生成物が空・resdesc とアーカイブの組がそろっていない
    /// （敵対的検証 install-04）、同名ファイルがある等で配置できない場合。
    /// </exception>
    public static ModManifest Install(string archivesDir, string builtDir, string toolVersion, string buildId, IProgress<string>? log)
    {
        if (IsGameRunning())
        {
            throw new InvalidOperationException("ゲームが実行中です。終了してから操作してください。");
        }
        var status = GetStatus(archivesDir);
        if (status.State != ModState.NotInstalled)
        {
            // 状態は日本語の名前で入れる（ローカル環境の全テスト L2。以前は列挙の名前のまま「（現在: Installed）」と GUI・CLI に出ていた）
            throw new InvalidOperationException($"日本語化の状態が「未適用」ではないため配置できません（現在: {ModStateText.Name(status.State)}）。");
        }

        // 生成物の名前を、ハッシュの計算（全体を読む）より前に確かめる。記録に載せられない名前（日本語化セットの resdesc・ttarch2 でないもの）が
        // あれば、何も置かずに止める。記録の読み込み（ModManifest.FromJson）が同じ条件（IsModSetFile）で名前を確かめるので、
        // ここで止めないと、配置は済んだのにツールが自分で書いた記録を「読めない記録」として扱うことになる（core_install-04）。
        // GUI の生成物（ModBuilder の出力）では起こらず、開発用 CLI の install --built のフォルダに別のファイルが混ざったときに起こる
        var builtPaths = Directory.GetFiles(builtDir).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var foreign = builtPaths.Select(Path.GetFileName).OfType<string>().Where(name => !IsModSetFile(name)).ToList();
        if (foreign.Count > 0)
        {
            throw new InvalidOperationException(
                "生成物のフォルダに日本語化のファイル（_resdesc_50_Mod_Japanese_*・WDC_pc_Mod_Japanese_*）でないものがあるため配置できません: "
                + string.Join(", ", foreign));
        }

        // 生成物が空でないこと、resdesc とアーカイブが組でそろっていることも、ハッシュの計算より前に確かめ、欠けていれば何も置かずに止める
        // （敵対的検証 install-04）。名前だけを確かめていたときは、空のフォルダでは 0 本の記録を書いて「適用済み」になり、resdesc だけの
        // フォルダでは、参照先の無い resdesc（ゲームは起動時に Archives の resdesc をすべて読む。Restore・RemoveLeftovers が消す順で避けている形）を
        // 配置そのものが置いていた。ModBuilder の出力はセットごとに組で書かれる（どのセットも作らなければ空）ので、組のそろった生成物の扱いは
        // 変わらない。起こるのは、開発用 CLI の install --built に、途中で止まった build の出力や手で選んで写したフォルダを渡したとき
        if (builtPaths.Length == 0)
        {
            throw new InvalidOperationException($"生成物のフォルダに日本語化のファイルがありません: {builtDir}");
        }
        var unpaired = FindUnpaired([.. builtPaths.Select(Path.GetFileName).OfType<string>()]);
        if (unpaired.Count > 0)
        {
            throw new InvalidOperationException(
                "生成物のフォルダの resdesc（_resdesc_50_<セット>.lua）とアーカイブ（WDC_pc_<セット>_compressed.ttarch2）が組でそろっていないため配置できません: "
                + string.Join(", ", unpaired));
        }

        var built = builtPaths.Select(FileRecord.Of).ToImmutableArray();
        var conflicts = built.Where(f => File.Exists(Path.Combine(archivesDir, f.Name))).Select(f => f.Name).ToList();
        if (conflicts.Count > 0)
        {
            throw new InvalidOperationException("Archives に同名のファイルがあるため配置できません: " + string.Join(", ", conflicts));
        }

        // 適用前の一覧（復元後に元どおりかを確認するため）。
        // 以前は列挙したパスを new FileInfo(パス) で開き直して大きさを読み、名前を確かめずに全部記録していた。そのため、Archives に
        // 末尾が「.」や空白の名前・NUL という名前の原本があると、パスの整えで別の（無い）ファイルやデバイスを開いて配置が英語の例外で止まり
        // （ntfsnames-03）、対の無いサロゲートの名前・大文字小文字だけ違う組があると、自分の記録を読めない・偽の差分を出す記録を書いていた
        // （ntfsnames-01・04）。元に戻した後の比べ（CompareWithOriginal）と同じ関数で、記録の読み込みが受け付ける名前だけを、
        // 名前どおりのファイル（\\?\ の形）の大きさで記録する（ローカル環境の全テスト N1。ComparableFiles の説明を参照）
        var originals = ComparableFiles(archivesDir)
            .OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .ToImmutableArray();

        var placed = new List<string>();
        try
        {
            foreach (var file in built)
            {
                string target = Path.Combine(archivesDir, file.Name);
                string temp = target + TempSuffix;
                File.Copy(Path.Combine(builtDir, file.Name), temp, overwrite: true);
                // File.Copy は属性も写すので、生成物が読み取り専用だと、置いたファイルも読み取り専用になり、元に戻す・配置の巻き戻し・
                // 残りの削除の File.Delete が UnauthorizedAccessException で止まり続ける（敵対的検証 install-05。開発用 CLI の install --built に
                // 属性ごと写した・展開したフォルダを渡したとき）。ツールが置く時点の読み取り専用だけを外し、ほかの属性は変えない
                // （利用者が後から付けた読み取り専用を元に戻すで外すかどうかは別の話で、ここでは扱わない）
                File.SetAttributes(temp, File.GetAttributes(temp) & ~FileAttributes.ReadOnly);
                // 置くファイルの中身を、OS のキャッシュからディスクまで書き出してから移す（ローカル環境の全テスト N4・space-01）。
                // 以前は記録（下の WriteFlushed）だけを書き出していたので、完了の知らせの直後（遅延書き込みが置いた中身を届け終えるまでの
                // 約 1 分。約 190 MiB が未書き出しで残っていた）に停電・強制電源断・OS の異常終了が起きると、ディスクに届いた記録が、
                // 中身の欠けた（0 埋め・長さ 0・途中まで）ファイルを指して残った。状態は「破損」になり、元に戻すはそのファイルを
                // 「利用者が変えたもの」として残し続け、日本語化のやり直しも「未適用ではない」で拒まれて、ツールからは元に戻せなかった。
                // 置くファイルを 1 本ずつ書き出してから記録を書き出すので、記録がディスクに届いた時点で、記録の指す中身も届いている
                // （記録の改名が届かなかったときは「記録なしの残り」になり、残りの削除で片付く）。書き込みで開くので、読み取り専用を
                // 外した後に呼ぶ（前に呼ぶと UnauthorizedAccessException になる）。配置は約 0.1〜0.3 秒のびる（約 190 MiB を NVMe で）
                FlushToDisk(temp);
                File.Move(temp, target);
                placed.Add(target);
                if (!file.Matches(target))
                {
                    throw new IOException($"コピー後の内容が一致しません: {file.Name}");
                }
                log?.Report($"配置: {file.Name}");
            }

            var manifest = new ModManifest(ModManifest.CurrentSchema, toolVersion, DateTimeOffset.Now, buildId, built, originals);
            string manifestPath = Path.Combine(archivesDir, ModManifest.FileName);
            // 一時ファイルに書いてディスクまで書き出して（flush）から移す。移した直後に OS ごと落ちても、
            // 中身が空や 0 埋めの記録が残りにくくする（core_install-03。後片付けは下の catch が一時ファイルも消す）
            WriteFlushed(manifestPath + TempSuffix, manifest.ToJson());
            File.Move(manifestPath + TempSuffix, manifestPath);
            return manifest;
        }
        catch (Exception ex)
        {
            // 途中まで置いたファイルを消して、配置前の状態に戻してから例外を伝える。
            // 片付け自体が失敗した場合は、元の例外と合わせて報告する（どちらも握りつぶさない）
            var cleanupErrors = new List<Exception>();

            // (a) 置いたファイルは、Restore・RemoveLeftovers と同じく resdesc を先に、アーカイブを後に消す（敵対的検証 install-01）。
            // 置いた順（名前順で WDC_pc_* のアーカイブが先）のまま消すと、巻き戻しの途中で強制終了・停電したときや、resdesc を消せなかった
            // とき（ほかのプロセスが削除の共有なしで開いている・読み取り専用）に、消えたアーカイブを指す resdesc が残る（ゲームは起動時に
            // Archives の resdesc をすべて読む）。さらに、resdesc を 1 本でも消せなかったら、アーカイブは 1 本も消さずに残す。順を逆にする
            // だけでは、消せなかった resdesc の後でそれが指すアーカイブを消してしまうため。残ったものは記録が無いので次の状態の判定で
            // 「記録なしの残り」（Leftover）になり、原因を除いた後の「残ったファイルを削除する」（RemoveLeftovers）で片付く
            bool resdescRemains = false;
            foreach (string path in ResdescFirst(placed, p => Path.GetFileName(p)))
            {
                bool isResdesc = IsResdescName(Path.GetFileName(path));
                if (!isResdesc && resdescRemains)
                {
                    continue;
                }
                try
                {
                    File.Delete(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    cleanupErrors.Add(e);
                    resdescRemains |= isResdesc;
                }
            }

            // (b) 一時ファイル（写しの途中の生成物・書きかけの記録）は、resdesc を消せたかに関わらず今までどおり消す。
            // 名前が *.twdjp_tmp なのでゲームは resdesc として読まず、残っても参照先の無い resdesc にはならない
            var temps = built.Select(f => Path.Combine(archivesDir, f.Name) + TempSuffix)
                .Append(Path.Combine(archivesDir, ModManifest.FileName + TempSuffix));
            foreach (string path in temps)
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    cleanupErrors.Add(e);
                }
            }
            if (cleanupErrors.Count > 0)
            {
                throw new AggregateException("配置に失敗し、途中まで置いたファイルの削除も一部失敗しました。", [ex, .. cleanupErrors]);
            }
            throw;
        }
    }

    /// <summary>
    /// 記録にあるファイルのうち、内容が記録と一致するものを削除して元に戻す。
    /// </summary>
    /// <remarks>
    /// resdesc を先に、ttarch2 を後に消す（core_install-02・cross_safety_rules-03）。記録の Files は名前順で
    /// WDC_pc_*（ttarch2）が _resdesc_50_* より前に並ぶため、その順のまま消すと、途中で止まったとき（読み取り専用の属性・
    /// ほかのプロセスが開いている・強制終了）に、消えたアーカイブを指す resdesc が残る（ゲームは起動時に resdesc をすべて読む）。
    /// resdesc を先に消せば、途中で止まっても残るのはどの resdesc からも参照されないアーカイブだけで、もう一度元に戻せば片付く。
    /// 消せなかったファイルが残ったときの記録の書き直しは、一時ファイルを経由して置き換える（core_install-03・cross_safety_rules-02）。
    /// </remarks>
    /// <exception cref="InvalidOperationException">ゲームが実行中、または記録がない・読めない場合。</exception>
    public static RestoreReport Restore(string archivesDir, IProgress<string>? log)
    {
        if (IsGameRunning())
        {
            throw new InvalidOperationException("ゲームが実行中です。終了してから操作してください。");
        }
        var status = GetStatus(archivesDir);
        var manifest = status.Manifest ?? throw new InvalidOperationException(
            status.Problems.IsEmpty
                ? "適用記録がないため元に戻せません。"
                // 記録が読めないとき（D1）は、GetStatus が理由（W1 の文言）付きの Leftover を返す。「記録がない」とは言わず、理由を出す
                // （片付けは RemoveLeftovers で行う）
                : "元に戻せません: " + string.Join(" ", status.Problems));

        var removed = ImmutableArray.CreateBuilder<string>();
        var kept = ImmutableArray.CreateBuilder<string>();
        foreach (var file in ResdescFirst(manifest.Files, f => f.Name))
        {
            string path = Path.Combine(archivesDir, file.Name);
            if (!File.Exists(path))
            {
                continue;
            }
            if (file.Matches(path))
            {
                File.Delete(path);
                removed.Add(file.Name);
                log?.Report($"削除: {file.Name}");
            }
            else
            {
                kept.Add(file.Name);
            }
        }

        string manifestPath = Path.Combine(archivesDir, ModManifest.FileName);
        if (kept.Count == 0)
        {
            File.Delete(manifestPath);
        }
        else
        {
            // 消せなかったファイルだけを記録に残す（次回の判定で「破損」として表示される）
            var rest = manifest with { Files = [.. manifest.Files.Where(f => kept.Contains(f.Name))] };
            ReplaceManifest(manifestPath, rest);
        }

        return new RestoreReport(removed.ToImmutable(), kept.ToImmutable(), CompareWithOriginal(archivesDir, manifest.OriginalFiles));
    }

    /// <summary>
    /// 記録のない（または読めない記録の）日本語化ファイル（<see cref="ModState.Leftover"/>）を削除する。
    /// ファイル名で日本語化ツールのものと判定できるもの（<see cref="IsModFile"/>）だけを消す。
    /// </summary>
    /// <returns>消したファイルの名前（消した順。resdesc が先）。状態が Leftover でなければ空（何も消さない）。</returns>
    /// <remarks>
    /// <see cref="Restore"/> と同じ理由で resdesc を先に消す（core_install-02）。Archives の列挙の順（NTFS では名前順で WDC_pc_* が先）の
    /// まま消すと、途中で止まったときに消えたアーカイブを指す resdesc が残る。
    /// </remarks>
    public static ImmutableArray<string> RemoveLeftovers(string archivesDir)
    {
        if (IsGameRunning())
        {
            throw new InvalidOperationException("ゲームが実行中です。終了してから操作してください。");
        }
        var status = GetStatus(archivesDir);
        if (status.State != ModState.Leftover)
        {
            return [];
        }
        var targets = ResdescFirst(status.LeftoverFiles, name => name).ToImmutableArray();
        foreach (string name in targets)
        {
            // 列挙した名前どおりのファイルを、\\?\ の形の完全なパスで消す（ローカル環境の全テスト N1・ntfsnames-05）。
            // 以前は Path.Combine のふつうのパスで消していたので、末尾が「.」や空白の日本語化の名前（手で名前を変えた・別の道具が作った）では、
            // パスの整えで末尾を消した名前（無いファイル）を消そうとし、File.Delete は無いファイルでは何もせずに戻るため、消したと返したのに
            // ファイルが残り、何度押しても「記録なしの残り」から抜けなかった。消す対象は今までどおり名前で日本語化ツールのものと分かる
            // ファイル（IsModFile）だけで、整えた名前も同じ接頭辞の形なので、原本を消す道は以前から無い
            File.Delete(ExtendedPath(archivesDir, name));
        }
        return targets;
    }

    /// <summary>
    /// 生成物の名前のうち、組の相手（resdesc ならアーカイブ、アーカイブなら resdesc）が無いものを、何が無いかの説明付きで返す（敵対的検証 install-04）。
    /// </summary>
    /// <remarks>
    /// 組の形は、ModBuilder がセットごとに書く 2 本の名前（<see cref="ResdescLua.ResdescFileName"/> の _resdesc_50_&lt;セット&gt;.lua と
    /// <see cref="ResdescLua.ArchiveFileName"/> の WDC_pc_&lt;セット&gt;_compressed.ttarch2）。どちらの形でもない名前（日本語化セットの接頭辞は
    /// 付いているが組になれない名前）も、相手が無いものとして返す。名前は大文字小文字を区別せずに突き合わせる（NTFS のファイル名と
    /// <see cref="IsModFile"/> の判定に合わせる）。
    /// </remarks>
    private static List<string> FindUnpaired(IReadOnlyCollection<string> names)
    {
        var present = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var unpaired = new List<string>();
        foreach (string name in names)
        {
            string? partner = PartnerName(name);
            if (partner is null)
            {
                unpaired.Add($"{name}（組になる resdesc・アーカイブの名前の形ではありません）");
            }
            else if (!present.Contains(partner))
            {
                unpaired.Add($"{name}（{partner} がありません）");
            }
        }
        return unpaired;
    }

    /// <summary>
    /// 生成物の名前の組の相手の名前（_resdesc_50_&lt;セット&gt;.lua なら WDC_pc_&lt;セット&gt;_compressed.ttarch2、その逆も）。
    /// どちらの形でもなければ null。相手の名前は <see cref="ResdescLua"/> の名前の作り方で作る（ModBuilder の出力の名前と同じ形にするため）。
    /// </summary>
    private static string? PartnerName(string fileName) =>
        SetNameBetween(fileName, "_resdesc_50_", ".lua") is string resdescSet ? ResdescLua.ArchiveFileName(resdescSet)
        : SetNameBetween(fileName, "WDC_pc_", "_compressed.ttarch2") is string archiveSet ? ResdescLua.ResdescFileName(archiveSet)
        : null;

    /// <summary>
    /// 名前が <paramref name="start"/> で始まり <paramref name="end"/> で終わるとき、その間（セットの名前。空でない）を返す。当たらなければ null。
    /// 大文字小文字は区別しない。
    /// </summary>
    private static string? SetNameBetween(string fileName, string start, string end) =>
        fileName.Length > start.Length + end.Length
        && fileName.StartsWith(start, StringComparison.OrdinalIgnoreCase)
        && fileName.EndsWith(end, StringComparison.OrdinalIgnoreCase)
            ? fileName[start.Length..^end.Length]
            : null;

    /// <summary>Archives にある、名前で日本語化ツールのものと分かるファイル（<see cref="IsModFile"/>）の名前。</summary>
    private static ImmutableArray<string> ListModFiles(string archivesDir) =>
        Directory.EnumerateFiles(archivesDir).Select(Path.GetFileName).OfType<string>().Where(IsModFile).ToImmutableArray();

    /// <summary>
    /// フォルダ <paramref name="dir"/> と、その直下の名前 <paramref name="name"/>（列挙で得たそのままの名前）を、\\?\ の形の完全なパス
    /// （Win32 のパスの整えを通さない形）につなぐ（ローカル環境の全テスト N1・ntfsnames-02・03・05）。Windows 以外では Path.Combine と同じ。
    /// </summary>
    /// <remarks>
    /// Win32 のふつうのパスは、開く前に GetFullPathName で整えられ、名前の末尾の「.」と空白が消え、NUL（nul）はデバイス（\\.\NUL）になる。
    /// そのため、Archives を列挙して得た名前を Path.Combine でつないで開く・消すと、末尾が「.」や空白の名前・NUL という名前のファイル
    /// （ツールは作らないが、Git Bash の「&gt; nul」・WSL・Cygwin・Linux からの同期の道具などでできる）では、別の（無い）ファイルやデバイスを指し、
    /// 配置が FileNotFoundException・IOException で止まり、残りの削除が無いファイルを「消した」ことになっていた。\\?\ の形はパスを整えずに
    /// そのまま渡すので、列挙した名前どおりのファイルを指す。
    /// フォルダの側は Path.GetFullPath で完全なパスにしてから前に付ける。UNC（\\server\share\…）に \\?\ をそのまま付けると別の意味のパスになるので、
    /// 形ごとに分ける: ドライブのパス（C:\…）は \\?\C:\…、UNC は \\?\UNC\server\share\…、既に \\?\ の形ならそのまま、
    /// デバイスの形（\\.\…・\??\…。Path.GetFullPath が整えた後）は前の 4 文字を \\?\ に替える。
    /// </remarks>
    public static string ExtendedPath(string dir, string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            // \\?\ の形は Windows だけのもの。ほかの OS にはこの整えが無いので、今までどおりつなぐ
            return Path.Combine(dir, name);
        }
        string full = Path.GetFullPath(dir);
        string root =
            full.StartsWith(@"\\?\", StringComparison.Ordinal) ? full
            : full.StartsWith(@"\\.\", StringComparison.Ordinal) || full.StartsWith(@"\??\", StringComparison.Ordinal) ? @"\\?\" + full[4..]
            : full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..]
            : @"\\?\" + full;
        return Path.Join(root, name);
    }

    /// <summary>
    /// Archives の直下のファイルのうち、適用前の一覧（記録の originalFiles）と、元に戻した後の比べ（<see cref="CompareWithOriginal"/>）に
    /// 使うものの名前と大きさ（ローカル環境の全テスト N1。ntfsnames-01〜04）。配置の前の一覧と、元に戻した後の今の一覧の両方をこの関数で作る
    /// （書く側と比べる側で、入れる名前と大きさの読み方をそろえるため）。
    /// </summary>
    /// <remarks>
    /// 次の名前は、記録にも比べにも入れない（そのファイルには触れず、差分にも出ない）:
    /// <list type="bullet">
    /// <item>対の無いサロゲートを含む名前（UTF-16 として不正）。記録の JSON（System.Text.Json の既定）は U+FFFD に置き換えて書き、元の名前に
    /// 戻らないので、記録すると元に戻した後に「増えたファイル」「なくなったファイル」の偽の差分になり（ntfsnames-04）、サロゲートだけが違う 2 本は
    /// 記録の中で同じ名前になって、配置の直後から自分の記録を読めなかった（ntfsnames-01）。</item>
    /// <item>大文字小文字を区別せずに比べて（OrdinalIgnoreCase）同じ名前の相手がいる名前（組ごと）。記録の読み込み（<see cref="ModManifest.FromJson"/>）は
    /// originalFiles の重複をこの比べ方で拒み、比べもこの比べ方の辞書を作る。NTFS の名前の同一視は .NET より狭く（ギリシャ文字の語末の ς と σ、
    /// µ と μ など）、大文字小文字を区別するフォルダもあるので、そうした 2 本があると、配置は済んだのに自分の記録を読めずに「記録なしの残り」になり
    /// （ntfsnames-01）、元に戻すの比べが ArgumentException になった（ntfsnames-02）。配置の後に相手ができた名前は、比べからも外れるので
    /// 「なくなったファイル」と出る（正確ではないが落ちない。持ち主の決定 N1 のとおり、記録の形式と読み込みは変えない）。</item>
    /// </list>
    /// 大きさは、列挙した名前を <see cref="ExtendedPath"/> の形で開いて読む。ふつうのパスで開き直すと、末尾が「.」や空白の名前・NUL で別のファイルや
    /// デバイスを開いて例外になり（ntfsnames-02・03）、列挙の項目の大きさ（ディレクトリの項目に書かれた値）は、ハードリンクの別名から書き足すと
    /// 古いままのことがあるので使わない（反証の担当が確かめた）。
    /// ふつうの Archives（公式のファイルは ASCII の名前で、重複も無い）では、以前と同じ名前と大きさになる。
    /// </remarks>
    private static IEnumerable<OriginalFile> ComparableFiles(string archivesDir) =>
        Directory.EnumerateFiles(archivesDir).Select(Path.GetFileName).OfType<string>()
            .Where(name => !HasLoneSurrogate(name))
            .GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .Select(group => group.First())
            .Select(name => new OriginalFile(name, new FileInfo(ExtendedPath(archivesDir, name)).Length));

    /// <summary>
    /// 名前に対の無いサロゲート（上位・下位のサロゲートが組になっていない UTF-16 の符号単位）があるか（<see cref="ComparableFiles"/> で使う）。
    /// 正しい組（補助面の文字）は対の無いものとみなさない。
    /// </summary>
    private static bool HasLoneSurrogate(string name)
    {
        for (int i = 0; i < name.Length; i++)
        {
            if (char.IsHighSurrogate(name[i]) && i + 1 < name.Length && char.IsLowSurrogate(name[i + 1]))
            {
                // 正しい組は 2 つの符号単位をまとめて飛ばす
                i++;
            }
            else if (char.IsSurrogate(name[i]))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 消す順に並べる: resdesc（_resdesc_*）を先、それ以外（ttarch2・記録・一時ファイル）を後にする。
    /// 同じ種類の中では元の順を保つ（OrderBy は安定な並べ替え）。
    /// </summary>
    private static IEnumerable<T> ResdescFirst<T>(IEnumerable<T> items, Func<T, string> nameOf) =>
        items.OrderBy(item => IsResdescName(nameOf(item)) ? 0 : 1);

    /// <summary>
    /// resdesc（_resdesc_*）の名前か。<see cref="ResdescFirst"/> の並べ方と、配置の巻き戻し（resdesc を消せなかったらアーカイブを残す。
    /// 敵対的検証 install-01）が、同じ見分け方を使うように 1 か所にまとめている。
    /// </summary>
    private static bool IsResdescName(string fileName) => fileName.StartsWith(ResdescPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// ファイルの中身を、OS のキャッシュからディスクまで書き出す（FileStream.Flush(true) が FlushFileBuffers を呼ぶ）。
    /// 何も書かずに書き出しだけを頼むので、中身・大きさ・最終更新の時刻は変えない。配置で、置くファイルを記録より先にディスクへ届けるために使う
    /// （ローカル環境の全テスト N4・space-01。<see cref="Install"/> の中の説明を参照）。
    /// </summary>
    /// <remarks>
    /// FlushFileBuffers は書き込みの権限の付いたハンドルにしか使えないので、書き込みで開く（FileMode.Open なので、無いファイルは作らない）。
    /// 書き出しの間も、ほかのプロセスが読むのは妨げない（FileShare.Read）。
    /// </remarks>
    /// <exception cref="FileNotFoundException">ファイルが無い場合。</exception>
    /// <exception cref="UnauthorizedAccessException">読み取り専用のファイル、または書き込みの権限が無い場合。</exception>
    /// <exception cref="IOException">ほかのプロセスが書き込みを許さずに開いている、ディスクの障害などで開けない・書き出せない場合。</exception>
    public static void FlushToDisk(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>
    /// テキストを UTF-8（BOM なし）で書き、OS のキャッシュからディスクまで書き出す（Flush(true) は FlushFileBuffers を呼ぶ）。
    /// </summary>
    private static void WriteFlushed(string path, string text)
    {
        byte[] bytes = new UTF8Encoding(false).GetBytes(text);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>
    /// 適用記録を書き直す: 一時ファイルに書いてディスクまで書き出してから、File.Move で置き換える（core_install-03・cross_safety_rules-02）。
    /// </summary>
    /// <remarks>
    /// 以前は File.WriteAllText で記録をその場で上書きしていた（先に 0 バイトに切り詰めてから書く）ため、書いている最中の強制終了・停電で
    /// 記録が空や途中までの JSON になりえた。置き換えは同じフォルダの中の移動なので、残るのは古い記録か新しい記録のどちらかになる。
    /// 失敗したときは一時ファイルを消してから元の例外を伝える（一時ファイルも消せなかったときは、両方を AggregateException で伝える）。
    /// 万一一時ファイルが残っても、名前が <see cref="IsModFile"/> に当たるので、記録が消えた後に「残ったファイル」として片付けられる。
    /// </remarks>
    private static void ReplaceManifest(string manifestPath, ModManifest manifest)
    {
        string temp = manifestPath + TempSuffix;
        try
        {
            WriteFlushed(temp, manifest.ToJson());
            File.Move(temp, manifestPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                throw new AggregateException("適用記録の書き直しに失敗し、一時ファイルの削除も失敗しました。", ex, cleanup);
            }
            throw;
        }
    }

    /// <summary>
    /// 例外のメッセージを、読めない記録の理由として画面・ログ・CLI に出せる形にする: 制御文字の並びを 1 文字の U+FFFD（�）に置き換え、
    /// 長すぎる文字列は切り詰める。
    /// </summary>
    /// <remarks>
    /// 理由には記録の中身（壊れた名前など）が入りうる。NUL などの制御文字が入ると、Win32 の MessageBox やテキストボックスで
    /// 文字列が途中で切れ、ログの 1 行も崩れるため、見える 1 文字にまとめる。でたらめな中身の記録では名前がとても長くなりうるので、長さにも上限を設ける。
    /// </remarks>
    private static string Printable(string text)
    {
        var sb = new StringBuilder(Math.Min(text.Length, MaxReasonTextLength + 1));
        foreach (char c in text)
        {
            if (sb.Length >= MaxReasonTextLength)
            {
                sb.Append('…');
                break;
            }
            if (!char.IsControl(c))
            {
                sb.Append(c);
            }
            else if (sb.Length == 0 || sb[^1] != '\uFFFD')
            {
                sb.Append('\uFFFD');
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// 適用前の一覧と現在の Archives を比べる（名前とサイズ）。日本語化のファイル以外の差分を返す。
    /// </summary>
    /// <remarks>
    /// 今の一覧は、適用前の一覧と同じ関数（<see cref="ComparableFiles"/>）で作る（ローカル環境の全テスト N1・ntfsnames-02）。以前は列挙したパスを
    /// new FileInfo(パス) で開き直し、大文字小文字を区別しない辞書にそのまま入れていたので、配置の後に珍しい名前の原本が Archives に増えると、
    /// 日本語化のファイルと記録を消し終えた後のここで、ArgumentException（大文字小文字だけ違う組）・FileNotFoundException（末尾の「.」や空白）・
    /// IOException（NUL）を投げ、元に戻せていたのに「元に戻すに失敗しました」と出ていた。
    /// </remarks>
    public static ImmutableArray<string> CompareWithOriginal(string archivesDir, ImmutableArray<OriginalFile> originals)
    {
        var now = ComparableFiles(archivesDir)
            .Where(o => !IsModFile(o.Name))
            .ToDictionary(o => o.Name, o => o.Size, StringComparer.OrdinalIgnoreCase);
        var before = originals.Where(o => !IsModFile(o.Name)).ToDictionary(o => o.Name, o => o.Size, StringComparer.OrdinalIgnoreCase);

        return before.Keys.Union(now.Keys, StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(name => (before.TryGetValue(name, out long b), now.TryGetValue(name, out long n)) switch
            {
                (true, false) => $"なくなったファイル: {name}",
                (false, true) => $"増えたファイル: {name}",
                (true, true) when before[name] != now[name] => $"サイズが変わったファイル: {name}",
                _ => null,
            })
            .OfType<string>()
            .ToImmutableArray();
    }
}
