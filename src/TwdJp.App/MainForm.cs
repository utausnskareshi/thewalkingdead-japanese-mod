using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using TwdJp.Core.Fonts;
using TwdJp.Core.Install;
using TwdJp.Core.Steam;

namespace TwdJp.App;

/// <summary>
/// メイン画面。状態に応じて「日本語化する」「元に戻す」を切り替える。
/// </summary>
/// <remarks>
/// 画面は表示と操作の受付だけを行い、実際の処理は TwdJp.Core（生成・配置・取り外し）に任せる。
/// 時間のかかる処理はバックグラウンドで実行し、その間はボタンを無効にする。
/// </remarks>
internal sealed class MainForm : Form
{
    /// <summary>
    /// 検出したゲーム（起動のときに Program.Main が検出したもの）。フォルダは起動のときのまま変えないが、ビルド（BuildId）は日本語化の前に
    /// appmanifest から読み直して差し替える（ローカル環境の全テスト L2・space-04。以前は readonly で、窓を開いたままの間にゲームが更新されても
    /// 起動のときのビルドで比べ・記録していた）。
    /// </summary>
    private GameInstallation _game;

    private readonly AppLog _log;

    /// <summary>二重起動を防ぐ Mutex（管理者として起動し直すときに手放し、取り消し・失敗なら取り直す。gui-04・D3）。</summary>
    private readonly SingleInstance _instance;

    /// <summary>
    /// 一時フォルダ（作業フォルダの置き場所と、古い作業フォルダの片付けの場所）。起動の最初に Program.Main が TempFolderCheck.Check() で
    /// 使えると確かめたもの（ローカル環境の全テスト L1・F1。以前はここで Path.GetTempPath() を確かめずに使っていた）。
    /// </summary>
    private readonly string _tempRoot;

    private readonly DataPackage _data = DataPackage.FromDirectory(AppInfo.DataDir);

    private readonly Label _gameLabel = new() { AutoSize = true };
    private readonly Label _buildLabel = new() { AutoSize = true };
    private readonly Label _stateLabel = new() { AutoSize = true, Font = new Font("Yu Gothic UI", 11f, FontStyle.Bold) };

    /// <summary>
    /// 日本語化した後にゲームやツールが更新されたときの案内（状態の欄の下に橙色で出す。案内が無いときは隠して行の高さを 0 にする。
    /// gui-02・cross_safety_rules-05・D2・W4）。
    /// </summary>
    private readonly Label _noticeLabel = new() { AutoSize = true, ForeColor = Color.DarkOrange, Visible = false };

    // 主ボタンは最小の大きさ（96 DPI で 260×52。高 DPI では AutoScale で拡大する）を保ち、文言がそれより長いときは文言に合わせて広がる
    // （以前は 260×52 の固定で、高 DPI で「残ったファイルを削除する」が収まらず 2 行目が切れていた。gui-08）
    private readonly Button _mainButton = new()
    {
        AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(260, 52),
        Font = new Font("Yu Gothic UI", 13f, FontStyle.Bold),
    };
    // 処理していないときは空のバー（Blocks・値 0）。処理中だけ SetBusy で Marquee に切り替えて動かす
    private readonly ProgressBar _progress = new() { Dock = DockStyle.Fill, Style = ProgressBarStyle.Blocks, Value = 0, Height = 14 };
    // ログの欄は等幅の MS Gothic にする。以前の BIZ UDGothic は、複数行の TextBox（Edit コントロール）では「_」が行の下端で
    // 欠け、文字の大きさによっては（9pt と、表示倍率 150% の 13.5pt で確かめた）ファイル名の「_」がまったく見えなかった
    // （_resdesc_50_Mod_Japanese_… が「resdesc 50 Mod Japanese …」に見えた）。MS Gothic は 9〜18pt（表示倍率 100〜200%）の
    // どれでも「_」が見え、等幅で行の詰まり方も BIZ UDGothic とほぼ同じ（どちらも Windows の日本語のフォントに入っている）
    private readonly TextBox _logBox = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
        Font = new Font("MS Gothic", 9f), BackColor = SystemColors.Window,
    };
    private readonly Button _openLogButton = new() { Text = "ログを開く", AutoSize = true };
    private readonly Button _updateButton = new() { Text = "更新を確認", AutoSize = true };
    private readonly Button _closeButton = new() { Text = "閉じる", AutoSize = true };

    /// <summary>現在の状態（null は最初の判定の前、または判定に失敗したとき。主ボタンは「状態を再確認」になる）。</summary>
    private ModStatus? _status;

    /// <summary>管理者として再起動するために画面を閉じたか。</summary>
    private bool _restarting;

    public MainForm(GameInstallation game, AppLog log, SingleInstance instance, string tempRoot)
    {
        _game = game;
        _log = log;
        _instance = instance;
        _tempRoot = tempRoot;

        // 高 DPI（表示スケール 125%・150% など）では、px で指定した大きさ（窓・主ボタン・注意書きの幅・進捗の行の高さ・余白）も
        // 文字と一緒に拡大する（gui-08）。PerMonitorV2 では pt で指定したフォントだけが DPI に応じて大きくなり、AutoScaleMode を
        // 設定しない（既定の Inherit で、親が無いので拡大しない）と px の大きさは 96 DPI のままなので、文字がボタンや窓に収まらなかった。
        // 大きさはすべて 96 DPI（100%）での値として書き、ResumeLayout のときに今の DPI に合わせて拡大させる（100% では拡大率が 1 なので見た目は変わらない）。
        // AutoScaleDimensions は AutoScaleMode より先に設定する（デザイナーが書くコードと同じ順）
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;

        Text = $"{AppInfo.Title} v{AppInfo.Version}";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(760, 600);
        MinimumSize = new Size(640, 520);
        Padding = new Padding(16);

        Controls.Add(BuildLayout());
        _mainButton.Click += async (_, _) => await OnMainButtonAsync();
        _openLogButton.Click += (_, _) => OpenLogFolder();
        _updateButton.Click += async (_, _) => await CheckUpdateAsync();
        _updateButton.Visible = AppInfo.UpdateRepository.Length > 0;
        _closeButton.Click += (_, _) => Close();
        FormClosing += OnFormClosing;
        Load += (_, _) => FitToWorkingArea();
        // 起動の直後の状態の確認では、古い作業フォルダの片付けも流す（ふつうの権限の窓だけ。敵対的検証 gui_scripts-r04）
        Shown += async (_, _) => await RefreshStatusAsync(sweepStaleTempFolders: true);
        ResumeLayout(false);
        PerformLayout();
    }

    /// <summary>
    /// 窓が画面の作業領域（タスクバーを除いた範囲）に収まるようにする（gui-08）。
    /// </summary>
    /// <remarks>
    /// 高 DPI で拡大した窓は、小さい画面（例: 1920×1080 で 175% 以上）では作業領域より大きくなり、下の「閉じる」やログの欄が画面の外に出る。
    /// 拡大の後（Load のとき）に、作業領域を超えた分だけ縮め、最小の大きさも作業領域に合わせて下げてから、画面の中央に置き直す。
    /// 作業領域に収まっているとき（100% の普通の画面など）は何もしない。
    /// </remarks>
    private void FitToWorkingArea()
    {
        var area = Screen.FromControl(this).WorkingArea;
        if (Width <= area.Width && Height <= area.Height)
        {
            return;
        }
        MinimumSize = new Size(Math.Min(MinimumSize.Width, area.Width), Math.Min(MinimumSize.Height, area.Height));
        Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
        CenterToScreen();
    }

    /// <summary>画面の部品を並べる。</summary>
    private Control BuildLayout()
    {
        var notes = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(700, 0),
            Text =
                "ご注意\n" +
                "・ゲーム内の言語設定は English のままにしてください（英語の表示部分を日本語に置き換えます）。\n" +
                "・会話を日本語で表示するには、ゲーム内の設定で字幕（Subtitles）をオンにしてください。\n" +
                "・日本語化・元に戻す操作は、ゲームを終了してから行ってください。\n" +
                "・元に戻すと、ゲームのファイルは日本語化する前と同じ状態になります（セーブデータには影響しません）。\n" +
                "・画像に描かれた文字（タイトルロゴ等）は英語のままです。",
        };

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        buttons.Controls.AddRange([_openLogButton, _updateButton]);
        var right = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        right.Controls.Add(_closeButton);
        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        bottom.Controls.Add(buttons, 0, 0);
        bottom.Controls.Add(right, 1, 0);

        var center = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        center.Controls.Add(_mainButton);
        // 主ボタンを左右の中央に置く。窓の幅が変わったとき（center の Resize）に加えて、主ボタンが文言に合わせて広がった・縮んだとき
        // （SizeChanged）にも置き直す（gui-08）。上下の余白は 96 DPI で 8 px（今の DPI に合わせて広げる）。
        // 同じ値を設定し直すと配置がやり直しになるので、変わるときだけ設定する
        void CenterMainButton()
        {
            int vertical = _mainButton.LogicalToDeviceUnits(8);
            var margin = new Padding(Math.Max(0, (center.ClientSize.Width - _mainButton.Width) / 2), vertical, 0, vertical);
            if (_mainButton.Margin != margin)
            {
                _mainButton.Margin = margin;
            }
        }
        center.Resize += (_, _) => CenterMainButton();
        _mainButton.SizeChanged += (_, _) => CenterMainButton();

        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
        // 列の幅を表の幅に固定する（gui-08）。列の幅を中身に合わせる（列の既定）と、長いゲームの場所（高 DPI の C:\Program Files (x86)\… など）が
        // 列を広げ、ログの欄と「閉じる」が窓の外へ押し出されていた。固定すると、長い文言のラベルは列の幅で折り返す（場所・更新の案内など）
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // ゲームの場所
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // ビルド
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 状態
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 更新の案内（無いときは隠すので高さ 0）
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // ボタン
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 22)); // 進捗
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); // ログ
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 注意
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 下部ボタン
        table.Controls.Add(_gameLabel, 0, 0);
        table.Controls.Add(_buildLabel, 0, 1);
        table.Controls.Add(_stateLabel, 0, 2);
        table.Controls.Add(_noticeLabel, 0, 3);
        table.Controls.Add(center, 0, 4);
        table.Controls.Add(_progress, 0, 5);
        table.Controls.Add(_logBox, 0, 6);
        table.Controls.Add(notes, 0, 7);
        table.Controls.Add(bottom, 0, 8);

        _gameLabel.Text = $"ゲームの場所: {_game.GameDir}";
        return table;
    }

    /// <summary>状態を判定して画面に反映する（ファイルのハッシュ計算があるためバックグラウンドで行う）。</summary>
    /// <param name="sweepStaleTempFolders">
    /// 起動の直後（Shown）だけ true: 状態の判定の前に、前回までに消し損ねた古い作業フォルダの片付けも流す（ふつうの権限の窓だけ。
    /// 敵対的検証 gui_scripts-r04）。日本語化の後・「状態を再確認」の判定し直しでは流さない（日本語化の前には ApplyAsync が流す）。
    /// </param>
    /// <param name="afterFailedOperation">
    /// 操作（日本語化・元に戻す・残りの削除）が失敗して「{操作}に失敗しました」を出した直後の判定し直しなら true: 判定にも失敗したとき、
    /// 「状態の判定に失敗しました」のダイアログを出さず、状態の欄（「状態を判定できませんでした。」・主ボタン「状態を再確認」）とログだけにする
    /// （ローカル環境の全テスト L4・F4。以前は、元に戻すの途中でファイルがほかのプロセスに共有なしで開かれていると、同じ理由のダイアログが続けて 2 つ出た）。
    /// ほかの場面（起動の直後・「状態を再確認」・操作が済んだ・取りやめた後）は false（今までどおりダイアログを出す）。
    /// </param>
    private async Task RefreshStatusAsync(bool sweepStaleTempFolders = false, bool afterFailedOperation = false)
    {
        SetBusy(true, "状態を確認しています…");
        try
        {
            // 以前は片付けを日本語化の前（ApplyAsync）にだけ流したので、ゲームが Program Files にあるなど Archives に書けずに管理者として
            // 起動し直す利用者では、日本語化をいつも管理者の窓でする（管理者の窓では片付けない。gui-01）ため、強制終了などで残った作業フォルダ
            // （約 420 MB）が一度も片付かなかった。そこで、ふつうの権限の窓では起動の直後にも片付ける（判断は日本語化の前と同じ TempCleaner.ShouldSweep）。
            // 処理中の表示の中で裏で流す（画面は止めず、片付けの間は主ボタンを押せない）。状態の判定の前に流すので、起動の直後は判定の結果
            // （_status）がまだ無く、片付けの間も窓は閉じられる（OnFormClosing は判定の結果があるときだけ閉じるのを止める）。
            // 書き方は日本語化の前の片付けと同じ（TempCleaner.DescribeSweep。画面の文言は増やさない）。管理者の窓では何も書かない
            // （省いたことは日本語化の前の ApplyAsync がログのファイルに書く）
            if (sweepStaleTempFolders && TempCleaner.ShouldSweep(Elevation.IsAdministrator()))
            {
                // 片付ける場所は、起動の最初に確かめた一時フォルダ（ローカル環境の全テスト L1。以前は Path.GetTempPath() を確かめずに使っていた）
                await SweepStaleTempFoldersAsync(_tempRoot);
            }
            await ShowBuildAsync();
            _status = await Task.Run(() => ModInstaller.GetStatus(_game.ArchivesDir));
            ApplyStatusToView(_status);
        }
        catch (Exception ex)
        {
            // 操作が失敗した直後なら、失敗のダイアログはもう出ているので、判定の失敗はダイアログにしない（ローカル環境の全テスト L4・F4）
            ShowStatusFailure(ex, showDialog: !afterFailedOperation);
        }
        finally
        {
            SetBusy(false, null);
        }
    }

    /// <summary>
    /// 状態を判定できなかったときの表示（状態の欄・主ボタン「状態を再確認」・「状態の判定に失敗しました」）。RefreshStatusAsync と、主ボタンを押した時点の
    /// 判定し直し（ConfirmStatusUnchangedAsync。ローカル環境の全テスト L2）で同じ扱いにする。
    /// </summary>
    /// <param name="ex">判定の失敗。</param>
    /// <param name="showDialog">
    /// 「状態の判定に失敗しました」のダイアログを出すか。操作が失敗した直後の判定し直しでは false（状態の欄とログだけにする。ローカル環境の全テスト L4）。
    /// </param>
    private void ShowStatusFailure(Exception ex, bool showDialog)
    {
        // 状態を判定できない（Archives が無い・適用記録がほかのプロセスに開かれている など）。主ボタンを「状態を再確認」にして、
        // 押したら判定し直せるようにする（gui-01・D1・W2）。以前は主ボタンの文言が空（起動直後）か前の状態のままで押せたが、
        // 押しても何も起きず、判定し直す手段も無かった。読めない適用記録は Core が「記録なしの残り」として返すので、ここには来ない
        _status = null;
        _stateLabel.Text = "状態を判定できませんでした。";
        _mainButton.Text = "状態を再確認";
        ShowNotices([]);
        ReportError("状態の判定", ex, showDialog);
    }

    /// <summary>
    /// ゲームのビルドと、動作確認済みのビルド（data\setmap.json）との比べをビルドの欄に出す。
    /// </summary>
    /// <remarks>
    /// 構成表が読めない（壊れている・使用中など）ときは例外を外に出さず、欄を「動作確認済みのビルドを確かめられません」（W3）にして、
    /// 理由とファイルの場所をログに出す（gui-01）。以前は構成表の読み込みと状態の判定が同じ try にあったため、構成表が壊れているだけで
    /// 状態の判定ごと止まり、構成表を使わない「元に戻す」もできなくなっていた。
    /// 日本語化データ（data フォルダ）が不足しているときも、構成表を読む前に、今の文言と不足の一覧をログに出して欄を同じ形にする
    /// （ローカル環境の全テスト L3・F3。以前は exe だけで起動すると、構成表が無いので欄が「ゲームのビルド: 番号」（印も説明も無い）になり、
    /// 主ボタンを押して初めて「日本語化データが不足しています」が出た）。主ボタンは今のまま押せる（押せば今の知らせが出る）。
    /// </remarks>
    private async Task ShowBuildAsync()
    {
        // 日本語化データの不足（ローカル環境の全テスト L3・F3）。不足の一覧は行に分けて 1 行ずつログに出す（画面のログの欄は \n では改行しないため）
        var missing = await Task.Run(() => GuiRules.MissingDataLines(_data));
        if (!missing.IsEmpty)
        {
            foreach (string line in missing)
            {
                AppendLog(line);
            }
            ShowBuildUnverifiable();
            return;
        }

        string? verifiedBuild;
        try
        {
            verifiedBuild = await Task.Run(_data.ReadVerifiedBuildId);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _log.Write("動作確認済みのビルドの読み込み", ex);
            AppendLog($"動作確認済みのビルドを確かめられません: {ex.Message}");
            ShowBuildUnverifiable();
            return;
        }
        _buildLabel.Text = verifiedBuild is null
            ? $"ゲームのビルド: {_game.BuildId}"
            : _game.BuildId == verifiedBuild
                ? $"ゲームのビルド: {_game.BuildId}（動作確認済み）"
                : $"ゲームのビルド: {_game.BuildId}（⚠ 動作確認済みのビルド {verifiedBuild} と異なります）";
        _buildLabel.ForeColor = verifiedBuild is not null && _game.BuildId != verifiedBuild ? Color.DarkOrange : SystemColors.ControlText;
    }

    /// <summary>
    /// ビルドの欄を「ゲームのビルド: 番号（動作確認済みのビルドを確かめられません）」（橙色。W3）にする。構成表を読めないとき（gui-01）と、
    /// 日本語化データが不足しているとき（ローカル環境の全テスト L3）で同じ形にする。
    /// </summary>
    private void ShowBuildUnverifiable()
    {
        _buildLabel.Text = $"ゲームのビルド: {_game.BuildId}（動作確認済みのビルドを確かめられません）";
        _buildLabel.ForeColor = Color.DarkOrange;
    }

    private void ApplyStatusToView(ModStatus status)
    {
        (_stateLabel.Text, _mainButton.Text) = status.State switch
        {
            ModState.NotInstalled => ("状態: 日本語化されていません", "日本語化する"),
            // 日付は西暦で表示する（OS の設定が和暦だと書式 yyyy が元号の年になるため、インバリアント カルチャで書式化する）
            ModState.Installed => ($"状態: 日本語化済み（{status.Manifest!.InstalledAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} に適用、v{status.Manifest.ToolVersion}）", "元に戻す"),
            ModState.Damaged => ("状態: 日本語化済み（一部のファイルが欠けているか変更されています）", "元に戻す"),
            ModState.Leftover => ("状態: 日本語化のファイルが記録なしで残っています", "残ったファイルを削除する"),
            _ => ("状態: 不明", "—"),
        };
        // 確認の開始（「状態を確認しています…」）だけがログに残ると処理が止まって見えるため、判定の結果も 1 行出す
        AppendLog(_stateLabel.Text);
        foreach (string problem in status.Problems.Concat(status.LeftoverFiles))
        {
            AppendLog("  " + problem);
        }

        // 日本語化した後にゲームが更新された・ツールの版が違うときは、作り直しの案内を状態の欄の下に橙色で添える（ボタンは今のまま。
        // gui-02・cross_safety_rules-05・D2・W4）。日本語化のファイルは適用した時点のゲームとツールの訳文から作ったもので、そのままでは
        // 作り直されないため。比べ方（大小でなく「違うか」）と文言は Core の ModManifest.UpdateNotices が決める。破損（Damaged）も記録があるので比べる
        ShowNotices(status.State is ModState.Installed or ModState.Damaged && status.Manifest is not null
            ? status.Manifest.UpdateNotices(AppInfo.Version, _game.BuildId)
            : []);
    }

    /// <summary>更新の案内（W4）を状態の欄の下に出し、ログにも出す。空なら欄を隠す。</summary>
    private void ShowNotices(ImmutableArray<string> notices)
    {
        _noticeLabel.Text = string.Join("\n", notices);
        _noticeLabel.Visible = !notices.IsEmpty;
        foreach (string notice in notices)
        {
            AppendLog(notice);
        }
    }

    private async Task OnMainButtonAsync()
    {
        if (_status is null)
        {
            // 状態の判定に失敗した後（主ボタンは「状態を再確認」）は、押したら判定し直す（gui-01・W2）
            await RefreshStatusAsync();
            return;
        }
        // 操作を選ぶ前に、押した時点の状態で判定し直す（ローカル環境の全テスト L2・F2・space-03・space-04）。画面の状態は起動のとき・前の操作の後の
        // 判定なので、窓を開いたままほかの手段（開発用 CLI・別のログオンセッションの窓・手でのファイル操作）で状態が変わると、以前は古い状態のまま操作を選び、
        // 生成を全部してから配置を拒まれる・すでに元に戻っているのに失敗と出る・「残ったファイルを削除する」が確認に見せていないファイルまで消す、が起きた。
        // 画面と違えば、操作をせずに表示を更新して知らせる（判定し直しに失敗したら「状態を再確認」にする）
        if (!await ConfirmStatusUnchangedAsync(_status))
        {
            return;
        }
        // 操作が失敗して「{操作}に失敗しました」を出したか（操作の後の判定し直しに伝える。ローカル環境の全テスト L4）
        bool failed = false;
        switch (_status.State)
        {
            case ModState.NotInstalled:
                failed = await RunOperationAsync("日本語化", ApplyAsync);
                break;
            case ModState.Installed or ModState.Damaged:
                failed = await RunOperationAsync("元に戻す", RestoreAsync);
                break;
            case ModState.Leftover:
                failed = await RunOperationAsync("残ったファイルの削除", RemoveLeftoversAsync);
                break;
        }
        if (_restarting)
        {
            return;
        }
        if (!_instance.IsHeld)
        {
            // 管理者としての起動し直しを取り消した・失敗した間に別の窓が起動して、二重起動の確認を取り直せなかった（TryElevate）。
            // この窓は確認を持たないまま動き続けると窓が 2 つ動くので、W5 を出して閉じる（敵対的検証 gui-03・決めること A5。
            // 以前はログに 1 行出すだけで動き続けていた）。閉じた後は状態の確認をしない（画面は閉じている）。Program.Main の using の
            // Dispose は、持っていない Mutex を手放さずに閉じるだけなので、起動している別の窓の確認は奪わない
            _log.Write("二重起動の確認を取り直せなかったため終了します");
            MessageBox.Show(this, "日本語化ツールはすでに起動しています。", AppInfo.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
            return;
        }
        // 操作が失敗した直後の判定し直しが同じ理由で失敗しても、ダイアログを続けて出さない（ローカル環境の全テスト L4・F4。状態の欄とログには出す）
        await RefreshStatusAsync(afterFailedOperation: failed);
    }

    /// <summary>
    /// 主ボタンを押した時点で状態を裏で判定し直し、画面に出している状態（<paramref name="shown"/>。残りのときは残りの一覧も）と同じなら true を返す
    /// （ローカル環境の全テスト L2・F2・space-03・space-04）。
    /// </summary>
    /// <remarks>
    /// 違えば、操作をせずに表示を判定し直した状態に更新し、持ち主の決めた文言（<see cref="GuiRules.StatusChangedMessage"/>）で知らせて false を返す
    /// （比べ方は <see cref="GuiRules.StatusChanged"/>）。判定し直しに失敗したら、起動のとき・操作の後の判定の失敗と同じく、主ボタンを「状態を再確認」にして
    /// 「状態の判定に失敗しました」を出し（<see cref="ShowStatusFailure"/>）、false を返す。
    /// 判定はファイルのハッシュの計算があるので裏で流し、その間は処理中の表示にする（ログの欄には何も足さない。同じなら画面は何も変わらない）。
    /// 残りの削除は、ここで確かめた一覧を確認に見せる。確認の「はい」から削除までの間にほかの手段で変わった分は、ここでは防げない（持ち主の決定 L2 の範囲）。
    /// </remarks>
    private async Task<bool> ConfirmStatusUnchangedAsync(ModStatus shown)
    {
        ModStatus current;
        SetBusy(true, null);
        try
        {
            current = await Task.Run(() => ModInstaller.GetStatus(_game.ArchivesDir));
        }
        catch (Exception ex)
        {
            // 押した時点の判定し直しの失敗は、操作の前の新しい失敗なので、今までどおりダイアログを出す（ローカル環境の全テスト L4 で消すのは、
            // 操作が失敗した直後の判定し直しの失敗だけ）
            ShowStatusFailure(ex, showDialog: true);
            return false;
        }
        finally
        {
            SetBusy(false, null);
        }
        if (!GuiRules.StatusChanged(shown, current))
        {
            return true;
        }
        // 不具合の報告のために、変わったことをログのファイルに残す（画面のログの欄には、ApplyStatusToView が今の状態の行を出す）
        _log.Write($"主ボタンを押した時点で状態が変わっていたため、操作をせずに表示を更新しました（表示: {ModStateText.Name(shown.State)} → 今: {ModStateText.Name(current.State)}）");
        _status = current;
        ApplyStatusToView(current);
        MessageBox.Show(this, GuiRules.StatusChangedMessage, AppInfo.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return false;
    }

    /// <summary>
    /// 操作の共通処理: 実行中のゲーム・書き込み権限を確認し、例外はログと画面に出す。
    /// </summary>
    /// <param name="name">操作の名前（ログと「{name}に失敗しました」に出す）。</param>
    /// <param name="operation">操作。実行したら true、利用者が確認で取りやめたら false を返す。</param>
    /// <returns>
    /// 操作（または操作の前の確認）が失敗して「{name}に失敗しました」を出したら true。済んだ・取りやめた・ゲームが実行中・管理者としての再起動を
    /// しなかったときは false（呼び出し元は、true のとき、続く判定し直しの失敗をダイアログにしない。ローカル環境の全テスト L4・F4）。
    /// </returns>
    private async Task<bool> RunOperationAsync(string name, Func<Task<bool>> operation)
    {
        // 操作の前の確認（実行中のゲーム・書き込みの可否・管理者としての再起動）の例外も「{name}に失敗しました」として出す（gui-05・
        // cross_safety_rules-07・core_install-05）。以前はこの確認が下の try の外にあったため、Archives が無い（ツールを開いたままゲームを
        // 消した・移した）・試しのファイルが使用中（CanWrite の IOException）・管理者としての起動が拒否以外の理由で失敗した（Win32Exception）
        // ときに、例外が「想定外のエラー」として出て、状態の確認もされなかった。
        // この確認は処理中の表示（SetBusy）より前に、下の try とは別に行う。TryElevate は管理者として起動し直すときに Close() するが、
        // 処理中は OnFormClosing が閉じるのを取り消すので、下の try に入れると古い窓が「処理中です」を出して残ってしまうため
        try
        {
            if (ModInstaller.IsGameRunning())
            {
                MessageBox.Show(this, "ゲームが実行中です。ゲームを終了してから、もう一度お試しください。", AppInfo.Title,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            if (!ModInstaller.CanWrite(_game.ArchivesDir) && !TryElevate())
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            // 呼び出し元（OnMainButtonAsync）はこの後に状態を確認し直す（Archives が無くなっていれば「状態を再確認」になる。
            // 失敗のダイアログはここで出したので、判定し直しの失敗はダイアログにしない。ローカル環境の全テスト L4）
            ReportError(name, ex);
            return true;
        }

        SetBusy(true, $"{name}を実行しています…");
        _log.Write($"--- {name} 開始");
        try
        {
            // 利用者が確認で取りやめたときは「完了」と書かない（不具合報告に使うログで、何もしていない回が完了に見えないように。gui-10）
            bool done = await operation();
            _log.Write(done ? $"--- {name} 完了" : $"--- {name} 取りやめ");
            return false;
        }
        catch (Exception ex)
        {
            ReportError(name, ex);
            return true;
        }
        finally
        {
            SetBusy(false, null);
        }
    }

    /// <summary>日本語化: 利用者のゲームファイルから日本語化ファイルを生成して配置する。利用者が取りやめたら false。</summary>
    private async Task<bool> ApplyAsync()
    {
        _data.Validate();
        // ゲームのビルドを appmanifest から読み直してから、動作確認済みのビルドと比べる（ローカル環境の全テスト L2・space-04）。変わっていれば、
        // 下の比べ・生成（ModBuilder の注意）・適用記録に新しいビルドを使う（確認の文言は今のまま）
        await RefreshBuildIdAsync();
        // 構成表が壊れているときは、ファイルのパスと対処（配布 Zip の展開し直し）の入った InvalidDataException になる（gui-01）
        string? verifiedBuild = await Task.Run(_data.ReadVerifiedBuildId);
        if (verifiedBuild != _game.BuildId &&
            MessageBox.Show(this,
                $"ゲームのビルド（{_game.BuildId}）は、動作確認済みのビルド（{verifiedBuild}）と異なります。\n" +
                "一部が日本語にならない、または正しく表示されない可能性があります。続けますか？",
                AppInfo.Title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            AppendLog("ビルドが異なるため中止しました。");
            return false;
        }

        // 前回までに消し損ねた古い作業フォルダ（生成・配置の途中の強制終了などで残った、最終更新から 1 日以上たったもの）を片付ける。
        // 消せなくても日本語化は止めず、消したものと失敗をログに出すだけにする（gui-03・cross_safety_rules-11）。ふつうの権限の窓では
        // 起動の直後にも同じ片付けを流している（敵対的検証 gui_scripts-r04。RefreshStatusAsync）。
        // ただし管理者として動いているときは片付けない（敵対的検証 gui-01）。%TEMP% は管理者の窓でも利用者が書けるフォルダのままで、
        // 消している最中に同じ利用者の別のプログラムが下のフォルダをジャンクションに入れ替えると、片付けがその先をたどって、利用者には
        // 消せない作業フォルダの外のファイルまで消してしまうため（判断は TempCleaner.ShouldSweep）。管理者として動くのは、Archives に書けずに
        // 起動し直した窓のほか、UAC を無効にした PC の管理者・組み込みの Administrator・「管理者として実行」で起動した窓など、いつも管理者で
        // 動く環境もある。そうした環境では GUI の片付けは流れず、残った作業フォルダは自動では消えない（敵対的検証 gui_scripts-r04。gui-01 で
        // 決めた、管理者の窓では片付けないことは変えない）。
        // 省いたことは画面のログ欄には出さず（画面の文言は変えない）、不具合の報告のためにログのファイルにだけ 1 行残す。
        // 一時フォルダは、起動の最初に TempFolderCheck.Check() で使えると確かめた場所を使う（ローカル環境の全テスト L1・F1。以前は Path.GetTempPath() を
        // 確かめずに使っていた。環境変数はプロセスの中では変わらないので、場所は以前と同じ）
        string tempRoot = _tempRoot;
        if (TempCleaner.ShouldSweep(Elevation.IsAdministrator()))
        {
            await SweepStaleTempFoldersAsync(tempRoot);
        }
        else
        {
            _log.Write("管理者として動いているため、前回までの一時フォルダの片付けを省きました");
        }

        // 作業フォルダの名前の形（TWDDS_JP_＋GUID）は、上の片付けが見分ける形と同じものを TempCleaner で作る
        string temp = Path.Combine(tempRoot, TempCleaner.NewFolderName());
        string work = Path.Combine(temp, "work");
        string output = Path.Combine(temp, "out");
        Directory.CreateDirectory(work);
        Directory.CreateDirectory(output);
        try
        {
            // 作業領域の空き容量（フォントは枠ごとに埋め込むため数百 MB になる）。
            // 書体のファイルが欠けていれば、大きさを測る前に「日本語化データが不足しています。配布 Zip を展開し直してください。」と
            // 欠けたファイルで止める（敵対的検証 build-04・決めること A2。以前は下の FileInfo.Length の英語の FileNotFoundException だけだった）
            var fontPlan = FontPlan.FromJson(await File.ReadAllTextAsync(_data.FontPlanPath, Encoding.UTF8));
            _data.EnsureFaceFiles(fontPlan);
            long largestFace = fontPlan.Faces.Values.Max(f => new FileInfo(Path.Combine(_data.FontsDir, f)).Length);
            DiskSpace.Ensure(temp, DiskSpace.EstimateBuildBytes(fontPlan.Slots.Length, largestFace), "一時フォルダのドライブ");

            var progress = new Progress<string>(AppendLog);
            var report = await Task.Run(() => ModBuilder.Build(_game, _data, work, output, progress));
            foreach (string warning in report.Warnings)
            {
                AppendLog("注意: " + warning);
            }
            AppendLog($"生成: セット {report.SetCount} 組 / 訳文 {report.AppliedTranslations:N0} 件 / フォント {report.FontCount} 本");

            // 配置では読まない作業フォルダ（work。英語の landb の source と、アーカイブに入れる前の stage。今のデータで約 208 MiB）を、ゲームのドライブの
            // 空きを確かめる前に消す（ローカル環境の全テスト N5・space-02）。一時フォルダと Archives が同じドライブのとき（既定の %TEMP% と Steam の
            // ライブラリはどちらも C:）、以前は work を残したまま配置の分の空きを確かめたので、生成の前の確かめ（約 554 MiB）を通っても、空きが
            // 約 554〜643 MiB だと生成の後に「空き容量が不足」で止まり、知らせの空きも作業フォルダを消す前の値だった。消すと、配置の時点で要るのは
            // 生成物（out。約 193 MiB）の分と置くファイルの分（約 243 MiB）になり、生成の前の確かめの量に収まる。配置で読む out は残す。
            // DeleteTemp は消せなくてもログに書くだけなので、消せないときは今までと同じ動き（残りは下の finally でもう一度消す）
            DeleteTemp(work);
            DiskSpace.Ensure(_game.ArchivesDir, report.Outputs.Sum(o => o.Size) + 50L * 1024 * 1024, "ゲームのドライブ");
            var manifest = await Task.Run(() => ModInstaller.Install(_game.ArchivesDir, output, AppInfo.Version, _game.BuildId, progress));
            AppendLog($"{manifest.Files.Length} ファイルを配置し、内容を照合しました。");
        }
        finally
        {
            DeleteTemp(temp);
        }

        // 完了の知らせは、作業フォルダ（約 420 MB）を消してから出す（gui-03）。以前は知らせが try の中にあり、利用者が OK を押すまで
        // 作業フォルダが消えなかったため、知らせを出したままのシャットダウン・強制終了で %TEMP% に残っていた。失敗したときは
        // 上の finally で作業フォルダを消した後に例外がそのまま伝わるので、ここには来ない
        MessageBox.Show(this,
            "日本語化が完了しました。\n\n" +
            "・ゲーム内の言語設定は English のままにしてください。\n" +
            "・会話を日本語で表示するには、ゲーム内の設定で字幕（Subtitles）をオンにしてください。",
            AppInfo.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return true;
    }

    /// <summary>
    /// 日本語化の前に、ゲームのビルド（buildid）だけを appmanifest から読み直す（ローカル環境の全テスト L2・space-04）。
    /// </summary>
    /// <remarks>
    /// ゲームの検出は起動のときの 1 回だけなので、窓を開いたままの間に Steam がゲームを更新すると、以前は起動のときのビルドのまま動作確認済みの
    /// ビルドと比べ（「動作確認済みのビルドと異なります」の確認が出ない）、適用記録にも古いビルドを書いて、次の起動で事実と違う更新の案内が出た。
    /// 変わっていれば、以後の比べ・生成・記録に新しいビルドを使い（<see cref="_game"/> のビルドを差し替える）、ビルドの欄を出し直す。
    /// 読めない（壊れている・使用中・権限・buildid が無い）ときは、ログのファイルに理由を書いて、今のビルドのまま続ける（持ち主の決定 L2）。
    /// GameLocator.Locate は流し直さない（直さないと決めた core_game-05 の扱いを変えないため。フォルダの場所・更新中かどうかは見ない）。
    /// 画面のログの欄には何も足さない（ビルドの欄が変わる）。
    /// </remarks>
    private async Task RefreshBuildIdAsync()
    {
        string? latest;
        try
        {
            latest = await Task.Run(() => GameLocator.ReadBuildId(_game.ManifestPath));
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            _log.Write("ゲームのビルドの読み直し（今のビルドのまま続けます）", ex);
            return;
        }
        if (latest is null)
        {
            _log.Write($"ゲームのビルドの読み直し: appmanifest に buildid がありません（今のビルドのまま続けます）: {_game.ManifestPath}");
            return;
        }
        if (latest == _game.BuildId)
        {
            return;
        }
        _log.Write($"ゲームのビルドが変わっていたため、新しいビルドで日本語化します（{_game.BuildId} → {latest}）");
        _game = _game with { BuildId = latest };
        await ShowBuildAsync();
    }

    /// <summary>
    /// 一時フォルダの中の、前回までに消し損ねた古い作業フォルダ（最終更新から 1 日以上）を、画面を止めないよう裏で片付け、消したものと
    /// 消せなかったものをログに出す（gui-03・cross_safety_rules-11・敵対的検証 gui_scripts-r04）。
    /// </summary>
    /// <remarks>
    /// 起動の直後（RefreshStatusAsync）と日本語化の前（ApplyAsync）の両方から呼ぶ。消せなくても例外にはしない（TempCleaner.Sweep が結果に入れる）。
    /// 行の書き方は TempCleaner.DescribeSweep にまとめ、どちらの片付けでも同じにする。管理者かどうかの判断（TempCleaner.ShouldSweep）は呼び出し側でする。
    /// </remarks>
    private async Task SweepStaleTempFoldersAsync(string tempRoot)
    {
        var sweep = await Task.Run(() => TempCleaner.Sweep(tempRoot, DateTime.UtcNow));
        foreach (string line in TempCleaner.DescribeSweep(tempRoot, sweep))
        {
            AppendLog(line);
        }
    }

    /// <summary>元に戻す: 配置したファイルを削除し、日本語化前の状態と比べる。取りやめる確認は無いので、例外が無ければ true。</summary>
    private async Task<bool> RestoreAsync()
    {
        // Progress は画面のスレッドで作る（通知が画面のスレッドに戻るようにするため）
        var progress = new Progress<string>(AppendLog);
        var report = await Task.Run(() => ModInstaller.Restore(_game.ArchivesDir, progress));
        foreach (string d in report.Differences)
        {
            AppendLog("差分: " + d);
        }

        if (!report.Kept.IsEmpty)
        {
            // 削除しなかったファイルはすべてログに出し、知らせには先頭の 10 本だけを出す（多いとダイアログが画面からはみ出して
            // OK が押せなくなるため。gui-x01・W7）
            foreach (string name in report.Kept)
            {
                AppendLog("削除しなかったファイル: " + name);
            }
            MessageBox.Show(this,
                "内容が変更されていたため、削除しなかったファイルがあります:\n" + FileListText.Format(report.Kept) +
                "\n\nSteam の「ゲームファイルの整合性を確認」は日本語化ファイルを消さないため、必要なら手動で削除してください。",
                AppInfo.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        else
        {
            MessageBox.Show(this,
                report.Differences.IsEmpty
                    ? "元に戻しました。ゲームのファイルは日本語化する前と同じ状態です。"
                    : "日本語化のファイルを削除しました。\nただし、日本語化した後にゲームのファイルが更新されたため、一覧に差分があります（ログを参照）。",
                AppInfo.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        return true;
    }

    /// <summary>記録なしで残った日本語化ファイルを削除する。利用者が確認で取りやめたら false。</summary>
    private async Task<bool> RemoveLeftoversAsync()
    {
        // 確認の文には先頭の 10 本だけを出す（配置の途中で落ちた後などは残りが数十本になり、ダイアログが画面より高くなって
        // 「はい」「いいえ」が見えなくなるため。gui-x01・W7）。すべての名前は状態の判定のときに ApplyStatusToView がログに出している
        if (MessageBox.Show(this,
                "日本語化ツールが作ったファイルが、適用記録なしで残っています。\n削除して元の状態に戻しますか？\n\n" +
                FileListText.Format(_status!.LeftoverFiles),
                AppInfo.Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return false;
        }
        var removed = await Task.Run(() => ModInstaller.RemoveLeftovers(_game.ArchivesDir));
        foreach (string name in removed)
        {
            AppendLog("削除: " + name);
        }
        return true;
    }

    /// <summary>書き込み権限がないとき、管理者として再起動するか尋ねる。続行できない場合は false。</summary>
    /// <exception cref="Win32Exception">管理者としての起動が、UAC の拒否以外の理由で失敗した場合（呼び出し側が「{操作}に失敗しました」として出す）。</exception>
    private bool TryElevate()
    {
        if (Elevation.IsAdministrator())
        {
            MessageBox.Show(this, $"ゲームのフォルダに書き込めません:\n{_game.ArchivesDir}", AppInfo.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        if (MessageBox.Show(this,
                $"ゲームのフォルダに書き込む権限がありません:\n{_game.ArchivesDir}\n\n管理者としてツールを起動し直しますか？",
                AppInfo.Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return false;
        }

        // 管理者として起動する新しい窓が二重起動の確認で止まらないよう、起動の直前に Mutex を手放す（gui-04・D3）。
        // UAC で取り消された・起動に失敗したときは取り直す（取り直せないのは、その間に別の窓が起動して取ったとき）。
        // 取り直せなかった窓は、操作の後に OnMainButtonAsync が W5 を出して閉じる（敵対的検証 gui-03・決めること A5。起動が例外で
        // 失敗したときも、その失敗を「{操作}に失敗しました」として出した後に閉じるため、ここでは閉じない）
        _instance.Release();
        bool restarted = false;
        try
        {
            restarted = Elevation.RestartAsAdministrator();
        }
        finally
        {
            if (_instance.AfterRestartAttempt(restarted) == RestartOutcome.AnotherInstanceRunning)
            {
                AppendLog("二重起動の確認を取り直せませんでした（ほかの窓が起動しています）。");
            }
        }

        if (restarted)
        {
            _log.Write("管理者として再起動します");
            _restarting = true;
            Close();
        }
        else
        {
            AppendLog("管理者としての再起動はキャンセルされました。");
        }
        return false;
    }

    private async Task CheckUpdateAsync()
    {
        try
        {
            var latest = await UpdateChecker.GetLatestAsync(AppInfo.UpdateRepository, CancellationToken.None);
            if (UpdateChecker.IsNewer(latest.Version, AppInfo.Version))
            {
                if (MessageBox.Show(this, $"新しいバージョン {latest.Version} があります（現在 {AppInfo.Version}）。\nダウンロードページを開きますか？",
                        AppInfo.Title, MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                {
                    Process.Start(new ProcessStartInfo(latest.Url) { UseShellExecute = true });
                }
            }
            else
            {
                MessageBox.Show(this, $"最新版です（{AppInfo.Version}）。", AppInfo.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or KeyNotFoundException
                                       or InvalidOperationException)
        {
            // 応答の形の誤りは UpdateChecker.ParseRelease が JsonException にそろえる（敵対的検証 gui-05。以前は InvalidOperationException が
            // この catch を抜け、「想定外のエラー」になっていた）。InvalidOperationException も受けるのは、ほかの道（ダウンロードページを開く
            // Process.Start の URL が空のときなど）で出ても、更新の確認の失敗として知らせるため
            ReportError("更新の確認", ex);
        }
    }

    private void OpenLogFolder()
    {
        Directory.CreateDirectory(AppInfo.LocalDir);
        Process.Start(new ProcessStartInfo(AppInfo.LocalDir) { UseShellExecute = true });
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        // 処理中に閉じると Archives が中途半端な状態になり得るため、閉じさせない
        if (!_mainButton.Enabled && _status is not null && _progress.MarqueeAnimationSpeed > 0)
        {
            e.Cancel = true;
            MessageBox.Show(this, "処理中です。完了するまでお待ちください。", AppInfo.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void SetBusy(bool busy, string? message)
    {
        _mainButton.Enabled = !busy;
        if (busy)
        {
            _progress.MarqueeAnimationSpeed = 30;
            _progress.Style = ProgressBarStyle.Marquee;
        }
        else
        {
            // Marquee のまま速度を 0 にすると、止まった位置に緑のブロックが残る。Blocks に戻して値を 0 にし、バーを空にする
            _progress.MarqueeAnimationSpeed = 0;
            _progress.Style = ProgressBarStyle.Blocks;
            _progress.Value = 0;
        }
        if (message is not null)
        {
            AppendLog(message);
        }
    }

    private void AppendLog(string line)
    {
        _log.Write(line);
        // 画面のログの欄（TextBox）は CRLF でだけ改行するので、文の中の改行を CRLF にそろえてから足す（ローカル環境の全テスト・GUI のログの欄の改行。
        // 以前は文に Environment.NewLine を付けて足すだけで、「エラー（日本語化）: …\n不足: …」の不足の一覧が 1 つの段落につながっていた）。
        // ログのファイルには元の文のまま書く
        _logBox.AppendText(GuiRules.ToLogBoxText(line));
        if (_log.LastError is string logError && !_logBox.Text.Contains(logError.ReplaceLineEndings("\r\n"), StringComparison.Ordinal))
        {
            _logBox.AppendText(GuiRules.ToLogBoxText(logError));
        }
    }

    /// <summary>失敗をログ（ファイルと画面の欄）に出し、「{context}に失敗しました」のダイアログを出す。</summary>
    /// <param name="context">操作の名前（「元に戻す」「状態の判定」など）。</param>
    /// <param name="ex">失敗。</param>
    /// <param name="showDialog">
    /// ダイアログを出すか（既定は出す）。操作が失敗した直後の判定し直しの失敗では false にして、ログだけにする（ローカル環境の全テスト L4・F4）。
    /// </param>
    private void ReportError(string context, Exception ex, bool showDialog = true)
    {
        _log.Write(context, ex);
        // ファイルの使用中・空き不足・権限の 3 種は、.NET の英語のメッセージの前に日本語の説明（何をすればよいか）を置く（gui-09・D4・W6）。
        // 英語の詳細は原因を調べるために残す。操作名（context。「元に戻す」など）は持ち主の決定（D4）により変えない
        string? hint = ErrorText.Describe(ex);
        AppendLog(hint is null ? $"エラー（{context}）: {ex.Message}" : $"エラー（{context}）: {hint} {ex.Message}");
        if (!showDialog)
        {
            return;
        }
        MessageBox.Show(this,
            $"{context}に失敗しました。\n\n{(hint is null ? "" : hint + "\n\n")}{ex.Message}\n\n詳細はログに記録しました:\n{AppInfo.LogPath}",
            AppInfo.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private void DeleteTemp(string temp)
    {
        try
        {
            if (Directory.Exists(temp))
            {
                Directory.Delete(temp, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppendLog($"一時フォルダを削除できませんでした（後で手動で削除できます）: {temp} ({ex.Message})");
        }
    }
}
