<#
.SYNOPSIS
  配布用 Zip（dist\TWDDS_JP_v<版>.zip）を作る。

.DESCRIPTION
  手順:
    1. テスト（Release）
    2. 日本語フォントのサブセット（build\fonts。無ければ build-fonts.ps1 で作る）
    3. GUI を単一 exe で発行（.NET ランタイム同梱、win-x64）。使う .NET SDK と、同梱した .NET ランタイムの版を表示する
    4. 配布フォルダを組み立てる（build\package\TWDDS_JP_v<版>\）
         TWDDS_JP.exe
         data\setmap.json, data\fonts.json, data\fonts\*.otf + LICENSE-OFL.txt, data\translation\（基セットのフォルダの訳文 *.json）
         リポジトリ直下にあれば README / LICENSE / THIRD_PARTY_NOTICES も入れる（無い場合は警告のみ）
       translation の下に訳文でないファイルがあるとき、組み立てた配布フォルダに許可の一覧に無いファイルがあるときは止める
    5. Zip にまとめる（一時の名前で書き、書き終えてから正式な名前にする）
  ゲーム由来のファイル（英語 landb・ゲームのフォント等）は一切含めない。
  日本語化データは利用者の PC 上で、利用者のゲームファイルから生成する。
  dotnet はリポジトリの根を作業フォルダにして流す（リポジトリに global.json を置けば、どこから流しても効く）。
  リポジトリのパスに「,」「;」があると dotnet publish の出力先が切れるので、最初に止める。
#>
param(
  # リポジトリのフォルダ（既定はこのスクリプトの 1 つ上）。
  # 既定値は、ワイルドカードを解さない .NET の関数で求める（敵対的検証 scripts_rules-05）。以前の Resolve-Path（-Path）はパスの「[ ]」を
  # ワイルドカードの文字の集合として読むので、リポジトリを 'X [m]' のようなフォルダに置くと、名前の合う隣のフォルダ（'X m'）があればそちらの
  # リポジトリでテスト・発行・Zip 化をして「完了」し（隣の build・dist を消して作り直した）、無ければ何も返さず、分かりにくいエラーで止まった。
  [string]$RepoRoot = [IO.Path]::GetFullPath([IO.Path]::Combine($PSScriptRoot, '..')),
  [switch]$SkipTests
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# -RepoRoot に相対パスが渡されたときも、PowerShell の今の場所を基準にした絶対パスにしておく（ワイルドカードは解さない）。
# dotnet をリポジトリの根で流す（Invoke-Native の -WorkingDirectory。scripts_rules-07）ので、相対パスのままだと、移った先を基準に読み違える。
$RepoRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($RepoRoot)

# リポジトリのパスに「,」「;」があれば、何もしないうちに止める（敵対的検証 scripts_rules-03）。
# 手順 3 の dotnet publish の -o は MSBuild のプロパティとして渡され、MSBuild のコマンド行は「,」「;」をプロパティの区切りとして読むので、
# 出力先がそこで切れる。以前は、後ろが name=value の形でなければ（文字化けした）MSB1006 で止まり、「,」の後に「=」があると（'v1,rc=2' など）
# 発行は成功して exe をリポジトリの外（切れた名前のフォルダ。あれば同じ名前の exe を上書き）に書き、「発行結果に TWDDS_JP.exe がありません」で
# 止まっていた。-o の値を MSBuild 向けに逃がす（%2C・%3B）案もあるが、動きを変える範囲が大きいので、ここでは止めて理由を示すだけにする。
if ($RepoRoot -match '[,;]') {
  throw "リポジトリのパスに「,」か「;」があると、dotnet publish の出力先がそこで切れるため、配布物を作れません。「,」「;」の無いフォルダに置いてください: $RepoRoot"
}

# 外部コマンドを実行し、終了コードが 0 以外なら、終了コードと全出力（標準出力・標準エラー）付きの例外にする。
# Windows PowerShell 5.1 では、$ErrorActionPreference = 'Stop' のまま 2>&1 で標準エラーを受けると、コマンドが標準エラーに
# 1 行書いた時点で NativeCommandError（RemoteException）が投げられ、終了コードの判定に届かず、メッセージも標準エラーの
# 最初の 1 行だけになる（テストの失敗の中身・件数・終了コードが消え、終了コード 0 で警告を書くコマンドでも止まる）。
# そのため、この関数の中だけ 'Continue' にして出力を最後まで集め、成否は終了コードだけで決める（scripts_config-04）。
# 'Continue' にする前に、コマンドがあるかを確かめる（無いときに、前に流したコマンドの $LASTEXITCODE で素通りしないように）。
# 関数の中で代入した $ErrorActionPreference はこの関数の中だけに効き、呼び出し元は 'Stop' のまま。
# -Encoding: コマンドの出力（標準出力・標準エラー）を読む文字コード（敵対的検証 scripts_rules-04）。Windows PowerShell 5.1 は外部コマンドの
#   出力を [Console]::OutputEncoding（日本語の Windows では CP932）で読むが、dotnet は英語以外の表示言語では UTF-8 で書くので、以前は
#   テストの失敗の中身・MSBuild のエラーが文字化けし、テストの件数の行も絞り込み（手順 1）に当たらず表示されなかった。渡したときだけ、
#   コマンドを流す間だけコンソールの文字コードを替え、終わったら（失敗しても）元に戻す。コンソールの無いプロセスで流したときは替えられない
#   ので、警告を出してそのまま読む（成否は終了コードで決まるので、メッセージが読みにくくなるだけ）。
# -WorkingDirectory: コマンドを流す作業フォルダ（敵対的検証 scripts_rules-07）。dotnet は使う SDK を作業フォルダから上の global.json で
#   選ぶので、リポジトリの根で流す（流した場所で SDK と、同梱するランタイムのパッチの版が変わらないように）。終わったら元の場所に戻す。
# コマンドのパスは、「[ ]」をワイルドカードとして読まないよう逃がしてから探し・流す（Get-Command と & はパスのワイルドカードを解き、
# 名前の合う隣のフォルダのものを選ぶ。敵対的検証 scripts_rules-05）。
function Invoke-Native([string]$Exe, [string[]]$Arguments, [string]$What, [Text.Encoding]$Encoding = $null, [string]$WorkingDirectory = '') {
  $command = [Management.Automation.WildcardPattern]::Escape($Exe)
  $null = Get-Command $command -CommandType Application -ErrorAction Stop
  if ($WorkingDirectory) { Push-Location -LiteralPath $WorkingDirectory -ErrorAction Stop }
  $oldEncoding = [Console]::OutputEncoding
  $encodingChanged = $false
  try {
    if ($null -ne $Encoding) {
      try {
        [Console]::OutputEncoding = $Encoding
        $encodingChanged = $true
      }
      catch [System.IO.IOException] {
        Write-Warning "コンソールが無いため、$What の出力を $($Encoding.WebName) として読めません（日本語のメッセージが文字化けすることがあります）: $($_.Exception.Message)"
      }
    }
    $ErrorActionPreference = 'Continue'
    # 標準エラーの行は ErrorRecord で届くので、ToString() で本文の文字列にしてからまとめる
    $output = & $command @Arguments 2>&1 | ForEach-Object { $_.ToString() } | Out-String
    $exitCode = $LASTEXITCODE
  }
  finally {
    if ($encodingChanged) { [Console]::OutputEncoding = $oldEncoding }
    if ($WorkingDirectory) { Pop-Location }
  }
  if ($exitCode -ne 0) { throw "$What に失敗しました (終了コード $exitCode)`n$output" }
  return $output
}

# 手順 4 で配布物に入れる、リポジトリ直下の文書（あれば写す）。配布フォルダの中身の確かめ（Assert-PackageContents）も同じ一覧を使う。
function Get-PackageDocNames {
  return @('README.md', 'LICENSE', 'LICENSE.txt', 'THIRD_PARTY_NOTICES.txt', 'THIRD_PARTY_NOTICES.md')
}

# 訳文フォルダ（translation）のうち、利用者の PC で読むファイルだけを、配布フォルダの data\translation に写す（敵対的検証 scripts_rules-02）。
# 写すのは、基セットのフォルダの中の *.json（訳文）と、直下の speakers.json（話者名の対訳。あれば）だけ（TranslationRepository.Load が読むもの）。
# 直下の glossary.json・characters.json は翻訳作業用（実行時には使わない）なので写さない。
# それ以外のファイル（.json でないもの、基セットのフォルダの下のフォルダの中のもの、直下のほかのファイル。隠しファイルも見る）が 1 つでもあれば、
# 黙って除かずに名前を挙げて止め、何も写さない。以前は translation を丸ごと写していたので、CLI の出力先（--out）の誤りなどで translation の下に
# できたゲーム由来のファイル（英語の landb など。.gitignore で隠れるので git status にも出ない）や、ほかのツールの一時ファイルが、テストも通って
# 配布 Zip にそのまま入った。Zip を作る PC に Git を求めないよう、追跡中かどうかではなく、置き場所と拡張子で決める。
# 写す基セットのフォルダの *.json は、写す前に中身の形も確かめる（Get-TranslationShapeProblem。敵対的検証 gui_scripts-r05）。訳文の形でないもの
# （JSON として読めないもの、開発用 CLI の landb-dump の出力のような一番外側が配列のもの、別の基セットの訳文など）が 1 つでもあれば、名前と
# 理由を挙げて止め、何も写さない。以前は置き場所と拡張子だけで決めたので、landb-dump の --out を基セットのフォルダに誤って向けた出力
# （ゲームの英文の JSON）が、手順 1 のテスト（訳文の読み込みが形の違いで止める）を飛ばす -SkipTests では、配布 Zip にそのまま入った。
function Copy-TranslationForPackage([string]$Source, [string]$Destination) {
  $devOnly = @('glossary.json', 'characters.json')
  $root = (Get-Item -LiteralPath $Source).FullName.TrimEnd('\')
  $copies = New-Object 'System.Collections.Generic.List[string]'
  $unexpected = New-Object 'System.Collections.Generic.List[string]'
  foreach ($file in @(Get-ChildItem -LiteralPath $root -Recurse -File -Force)) {
    $relative = $file.FullName.Substring($root.Length + 1)
    $depth = @($relative.Split('\')).Count
    $isJson = [IO.Path]::GetExtension($file.Name) -eq '.json'
    if ($depth -eq 2 -and $isJson) { $copies.Add($relative) }
    elseif ($depth -eq 1 -and $file.Name -eq 'speakers.json') { $copies.Add($relative) }
    elseif ($depth -eq 1 -and $devOnly -contains $file.Name) { continue }
    else { $unexpected.Add($relative) }
  }
  if ($unexpected.Count -gt 0) {
    throw ("translation の下に、配布物に入れないファイルがあります（ゲーム由来のファイルや一時ファイルが紛れていないか確かめ、" +
      "要らなければ消してから流し直してください）: $root`n  " + ($unexpected -join "`n  "))
  }
  # 基セットのフォルダの訳文の形を、写す前にすべて確かめる（直下の speakers.json は訳文の形ではないので除く。敵対的検証 gui_scripts-r05）
  $malformed = New-Object 'System.Collections.Generic.List[string]'
  foreach ($relative in $copies) {
    if ($relative -eq 'speakers.json') { continue }
    $problem = Get-TranslationShapeProblem (Join-Path $root $relative) ([IO.Path]::GetDirectoryName($relative))
    if ($problem) { $malformed.Add("$relative（$problem）") }
  }
  if ($malformed.Count -gt 0) {
    throw ("translation の基セットのフォルダに、訳文の形でない JSON があります（開発用 CLI の出力などが紛れていないか確かめ、" +
      "要らなければ消してから流し直してください）: $root`n  " + ($malformed -join "`n  "))
  }
  foreach ($relative in $copies) {
    $target = Join-Path $Destination $relative
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
    Copy-Item -LiteralPath (Join-Path $root $relative) -Destination $target
  }
}

# 訳文ファイル（translation の基セットのフォルダの *.json）の中身の形を確かめ、違えばその理由を、合っていれば空文字列を返す（敵対的検証 gui_scripts-r05）。
# 確かめるのは、一番外側がオブジェクトで、set がフォルダの名前と同じ（大文字小文字も。TranslationRepository の置き場所の確かめと同じ）文字列、
# entries が配列であることだけ（項目の欄・状態などの詳しい確かめは、手順 1 のテストと利用者の PC の読み込み（TranslationRepository.Load）がする）。
# 一番外側は、読んだ文字列の最初の文字（{）でも確かめる（Windows PowerShell 5.1 の ConvertFrom-Json は一番外側の配列を 1 つの値として返すが、
# 版によっては要素を 1 つずつ返し、要素が 1 つの配列をオブジェクトと見誤るため）。ファイルは .NET の関数で読む（パスの「[ ]」をワイルドカードとして
# 読まないように。BOM があれば従い、無ければ UTF-8）。今の訳文 512 本（一番大きいものは約 290 KB）で 1 秒ほど。
function Get-TranslationShapeProblem([string]$Path, [string]$SetName) {
  try {
    $text = [IO.File]::ReadAllText($Path, (New-Object Text.UTF8Encoding($false)))
  }
  catch {
    return "読めません: $($_.Exception.Message)"
  }
  if (-not $text.TrimStart().StartsWith('{')) { return '一番外側がオブジェクトではありません' }
  try {
    $json = ConvertFrom-Json -InputObject $text
  }
  catch {
    # Windows PowerShell 5.1 の JSON の読み取りの誤りは「説明 (位置): 読んだ文字列の全体」の形なので、位置までにして、ファイルの中身
    # （大きな訳文なら数百 KB）を画面に流さない。ほかの形の説明も 200 字までにする
    $reason = $_.Exception.Message
    $cut = $reason.IndexOf('): ')
    if ($cut -ge 0) { $reason = $reason.Substring(0, $cut + 1) }
    if ($reason.Length -gt 200) { $reason = $reason.Substring(0, 200) + '…' }
    return "JSON として読めません: $reason"
  }
  if ($json -isnot [Management.Automation.PSCustomObject]) { return '一番外側がオブジェクトではありません' }
  $set = $json.PSObject.Properties['set']
  if ($null -eq $set -or $set.Value -isnot [string] -or -not [string]::Equals($set.Value, $SetName, [StringComparison]::Ordinal)) {
    return "set がフォルダの名前（$SetName）と違います"
  }
  $entries = $json.PSObject.Properties['entries']
  if ($null -eq $entries -or $entries.Value -isnot [Array]) { return 'entries が配列ではありません' }
  return ''
}

# 配布フォルダの中身を許可の一覧で確かめ、外れたファイルがあれば名前を挙げて止める（敵対的検証 scripts_rules-02・M11）。
# 許すのは、TWDDS_JP.exe・直下の文書（Get-PackageDocNames）・data\setmap.json・data\fonts.json・data\fonts\*.otf・data\fonts\LICENSE-OFL.txt・
# data\translation\<基セット>\*.json・data\translation\speakers.json だけ（翻訳作業用の glossary.json・characters.json は入れない）。
# 手順 4 の写し方の誤り（除く一覧の書き忘れなど）や、思わぬファイルを、Zip にする前に止めるための最後の確かめ。以前はこの確かめが無く、
# 開発用のファイルやゲーム由来のファイルが配布フォルダに入っても、気づく手がかりは「展開後 N ファイル」の数の違いだけだった。
function Assert-PackageContents([string]$PackageDir) {
  $root = (Get-Item -LiteralPath $PackageDir).FullName.TrimEnd('\')
  $docs = Get-PackageDocNames
  $unexpected = New-Object 'System.Collections.Generic.List[string]'
  foreach ($file in @(Get-ChildItem -LiteralPath $root -Recurse -File -Force)) {
    $relative = $file.FullName.Substring($root.Length + 1)
    $allowed = ($relative -eq 'TWDDS_JP.exe') -or ($docs -contains $relative) -or
      ($relative -eq 'data\setmap.json') -or ($relative -eq 'data\fonts.json') -or
      ($relative -match '^data\\fonts\\[^\\]+\.otf$') -or ($relative -eq 'data\fonts\LICENSE-OFL.txt') -or
      ($relative -match '^data\\translation\\[^\\]+\\[^\\]+\.json$') -or ($relative -eq 'data\translation\speakers.json')
    if (-not $allowed) { $unexpected.Add($relative) }
  }
  if ($unexpected.Count -gt 0) {
    throw ("配布フォルダに、配布物に入れないファイルがあります（build-release.ps1 の手順 4 を確かめてください）: $root`n  " + ($unexpected -join "`n  "))
  }
}

# Zip の書きかけに使う一時の名前（TWDDS_JP_v<版>.partial.zip。Compress-Archive は拡張子 .zip のものしか受け付けない）。
function Get-PartialZipPath([string]$ZipPath) {
  return [IO.Path]::ChangeExtension($ZipPath, '.partial.zip')
}

# 配布フォルダを Zip にまとめる（手順 5）。
# 一時の名前に書き、書き終えてから正式な名前に変える（敵対的検証 scripts_rules-06）。以前は正式な名前に直接書いたので、書いている最中に
# PowerShell そのものが止められる（窓の強制終了・停電など）と、中身の欠けた壊れた Zip が正式な名前で dist に残った。名前の変更は同じフォルダの
# 中なので一瞬で終わる。前の回の書きかけは、書き始める前に消す（スクリプトの最初でも消す）。
# Compress-Archive の -DestinationPath には -LiteralPath が無く、パスの「[ ]」をワイルドカードとして解き、名前の合う隣のフォルダがあると
# そちらに書くので、逃がしてから渡す（敵対的検証 scripts_rules-05）。
function New-ReleaseZip([string]$PackageDir, [string]$ZipPath) {
  $partial = Get-PartialZipPath $ZipPath
  if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial -Force }
  Compress-Archive -LiteralPath $PackageDir -DestinationPath ([Management.Automation.WildcardPattern]::Escape($partial)) -CompressionLevel Optimal
  Move-Item -LiteralPath $partial -Destination $ZipPath
}

# 発行で単一 exe に束ねた依存の表（*.deps.json）から、同梱した .NET ランタイムのパック（libraries の runtimepack.*）の名前と版を返す
# （敵対的検証 scripts_rules-07）。自己完結の発行は、使った SDK が知る最新の .NET 8 のパッチのランタイムを同梱するので、入っている SDK や
# global.json で黙って変わる。版は固定しないが（.NET 10 への移行と一緒に決める）、毎回表示して、違えば分かるようにする。
# 表が無い・ランタイムのパックが見つからないときは、確かめられないことを黙って通さずに止める。
function Get-BundledRuntimeVersions([string]$DepsJson) {
  if (-not (Test-Path -LiteralPath $DepsJson -PathType Leaf)) {
    throw "同梱した .NET ランタイムの版を確かめる依存の表がありません: $DepsJson"
  }
  $deps = Get-Content -LiteralPath $DepsJson -Raw -Encoding UTF8 | ConvertFrom-Json
  $libraries = $deps.PSObject.Properties['libraries']
  $packs = @()
  if ($null -ne $libraries -and $null -ne $libraries.Value) {
    $packs = @($libraries.Value.PSObject.Properties | Where-Object { $_.Name -like 'runtimepack.*' } |
      ForEach-Object { $_.Name.Substring('runtimepack.'.Length).Replace('/', ' ') })
  }
  if ($packs.Count -eq 0) {
    throw "依存の表に、同梱した .NET ランタイムのパック（libraries の runtimepack.*）がありません: $DepsJson"
  }
  return $packs
}

# 単一ファイルの束（.NET の単一 exe）の中のファイルのうち、起動のたびに .NET のホストが一時フォルダ（%TEMP%\.net）へ取り出すものを、
# 「種類: 束の中の相対パス」の形で返す（ローカル環境の全テスト L1・F1・tempenv-01）。無ければ何も返さない。
# 束から直接読むのは、アセンブリ・deps.json・runtimeconfig.json だけで、ほか（ネイティブ DLL・シンボル・そのほかのファイル）は取り出す。
# すべてを取り出す形（.NET Core 3 と同じ形。フラグの最下位のビット）の束では、アセンブリも取り出す（.NET のホストの bundle の file_entry の決まり）。
# 束の形（.NET 6 以降の版 6。圧縮後の大きさの欄の無い .NET 5 の版 2 も読める）: apphost の中の目印（32 バイト）の直前 8 バイトが、束のヘッダーの位置
# （束にしていない apphost では 0）。ヘッダー: 主版・副版（uint32）、ファイル数（int32）、束の ID（長さ付きの文字列）、deps.json と runtimeconfig.json の
# 位置と大きさ（int64 × 4）、フラグ（uint64）。続いてファイルごとに、位置・大きさ（int64 × 2）、版 6 以降は圧縮後の大きさ（int64）、種類（byte。
# 0 そのほか・1 アセンブリ・2 ネイティブ・3 deps.json・4 runtimeconfig.json・5 シンボル）、相対パス（長さ付きの文字列）。長さ付きの文字列は .NET の
# BinaryWriter の形（7 ビットずつの長さと UTF-8）なので、BinaryReader.ReadString で読む。
# 束として読めない（目印が無い・ヘッダーの位置がおかしい・知らない版・一覧が途中で切れている）ときは、確かめられないことを黙って通さずに止める。
function Get-BundleExtractedFiles([string]$Exe) {
  if (-not (Test-Path -LiteralPath $Exe -PathType Leaf)) { throw "束を確かめる exe がありません: $Exe" }
  $bytes = [IO.File]::ReadAllBytes($Exe)
  # 束の目印（.NET のホストの bundle_signature。".net core bundle" の SHA-256）
  $signature = [byte[]](0x8b, 0x12, 0x02, 0xb9, 0x6a, 0x61, 0x20, 0x38, 0x72, 0x7b, 0x93, 0x02, 0x14, 0xd7, 0xa0, 0x32,
    0x13, 0xf5, 0xb9, 0xe6, 0xef, 0xae, 0x33, 0x18, 0xee, 0x3b, 0x2d, 0xce, 0x24, 0xb3, 0x6a, 0xae)
  # 目印は、1 バイトを同じ番号の 1 文字にする Latin-1（28591）で文字列にして、序数の比べで探す（PowerShell のループで 1 バイトずつ比べると、
  # 70 MB ほどの exe では数分かかるため）
  $latin1 = [Text.Encoding]::GetEncoding(28591)
  $at = $latin1.GetString($bytes).IndexOf($latin1.GetString($signature), [StringComparison]::Ordinal)
  if ($at -lt 8) { throw "exe に .NET の単一ファイルの束の目印がありません（単一ファイルで発行されていません）: $Exe" }
  $header = [BitConverter]::ToInt64($bytes, $at - 8)
  if ($header -le 0 -or $header -ge $bytes.Length) { throw "exe が単一ファイルの束になっていません（束のヘッダーの位置が $header）: $Exe" }

  $kinds = @{ 0 = 'そのほか'; 1 = 'アセンブリ'; 2 = 'ネイティブ'; 3 = 'deps.json'; 4 = 'runtimeconfig.json'; 5 = 'シンボル' }
  $extracted = New-Object 'System.Collections.Generic.List[string]'
  $problem = ''
  $stream = [IO.MemoryStream]::new($bytes, $false)
  $reader = [IO.BinaryReader]::new($stream, [Text.Encoding]::UTF8)
  try {
    $stream.Position = $header
    $major = $reader.ReadUInt32()
    $minor = $reader.ReadUInt32()
    $count = $reader.ReadInt32()
    if ($major -lt 2 -or $major -gt 6) { $problem = "束の形の版 $major.$minor は読めません（読めるのは版 2〜6）" }
    elseif ($count -lt 0 -or $count -gt 100000) { $problem = "束のファイルの数（$count）がおかしく、壊れています" }
    else {
      [void]$reader.ReadString()
      for ($i = 0; $i -lt 4; $i++) { [void]$reader.ReadInt64() }
      # フラグ（uint64）は最下位のバイトの最下位のビットだけを見る（PowerShell 5.1 のビット演算は uint64 の大きな値を扱えないため、バイトで読む）
      $compat = ($reader.ReadByte() -band 1) -ne 0
      [void]$reader.ReadBytes(7)
      for ($i = 0; $i -lt $count; $i++) {
        [void]$reader.ReadInt64()
        [void]$reader.ReadInt64()
        if ($major -ge 6) { [void]$reader.ReadInt64() }
        $type = [int]$reader.ReadByte()
        $path = $reader.ReadString()
        $readFromBundle = ($type -eq 3) -or ($type -eq 4) -or (($type -eq 1) -and -not $compat)
        if (-not $readFromBundle) {
          $kind = if ($kinds.ContainsKey($type)) { $kinds[$type] } else { "種類 $type" }
          $extracted.Add("${kind}: $path")
        }
      }
    }
  }
  catch {
    $problem = "束の一覧が途中で切れているか壊れています（$($_.Exception.Message)）"
  }
  finally {
    $reader.Dispose()
  }
  if ($problem) { throw "exe の束を読めません: ${problem}: $Exe" }
  return $extracted
}

# 発行した exe の束に、起動のたびに一時フォルダへ取り出すファイルがあれば、名前を挙げて止める（手順 3 の後。ローカル環境の全テスト L1・F1）。
# 取り出すファイルがあると、環境変数 TEMP・TMP が使えない PC で、exe が画面もログも出さずに終わる（.NET のホストが取り出しに失敗して止まる）。
# GUI の計画（TwdJp.App.csproj の RemoveWpfNativeLibraries）で WPF のネイティブ DLL を外してあるので、ふつうは何も無い。設定の書き換えや
# SDK の変化で戻ったときに、配布物を作る前に気づくための確かめ。
function Assert-NoBundleExtraction([string]$Exe) {
  $extracted = @(Get-BundleExtractedFiles $Exe)
  if ($extracted.Count -gt 0) {
    throw ("発行した exe の束に、起動のたびに一時フォルダへ取り出すファイルがあります。環境変数 TEMP・TMP が使えない PC では、exe が何も出さずに終わります。" +
      "src\TwdJp.App\TwdJp.App.csproj の RemoveWpfNativeLibraries（発行から外すファイル）を確かめてください: $Exe`n  " + ($extracted -join "`n  "))
  }
}

# dotnet の出力を読む文字コード（Invoke-Native の -Encoding。scripts_rules-04）
$utf8 = New-Object Text.UTF8Encoding($false)

# パスを扱うコマンドレットは、どれも -LiteralPath で渡す（パスの「[ ]」をワイルドカードとして読まない。敵対的検証 scripts_rules-05）。
# Copy-Item・Move-Item の -Destination と New-Item の -Path は、隣のフォルダがあっても文字どおりに扱われることを確かめてある。
$appProj = Join-Path $RepoRoot 'src\TwdJp.App\TwdJp.App.csproj'
[xml]$csproj = Get-Content -LiteralPath $appProj -Encoding UTF8
# 版は、中身が空でない最初の /Project/PropertyGroup/Version から取る（scripts_config-14）。
# 以前の「$csproj.Project.PropertyGroup | ForEach-Object { $_.Version }」は、Set-StrictMode -Version Latest の下で、
# Version の無い PropertyGroup（条件付きの設定など）が 1 つでもあると PropertyNotFoundException になり、Version が空だと
# 空の配列の [0] で IndexOutOfRangeException になって、下の分かりやすいメッセージに届かなかった。
# SelectSingleNode は見つからなければ $null を返すので、どちらの場合も下の「Version がありません」になる。
$versionNode = $csproj.SelectSingleNode('/Project/PropertyGroup/Version[normalize-space(.) != ""]')
$version = if ($null -ne $versionNode) { $versionNode.InnerText.Trim() } else { '' }
if (-not $version) { throw "src\TwdJp.App\TwdJp.App.csproj に Version がありません" }
$name = "TWDDS_JP_v$version"
$buildDir = Join-Path $RepoRoot 'build'
$packageDir = Join-Path $buildDir "package\$name"
$publishDir = Join-Path $buildDir 'publish'
$distDir = Join-Path $RepoRoot 'dist'
Write-Host "== 配布物 $name を作成します"

# 前回の同じ名前の Zip は、手順 1 の前に消す（scripts_config-03）。
# 手順 5 で消していたときは、手順 1〜4 のどこかで止まると前回の Zip が同じ名前のまま dist に残り、
# 版を上げずに作り直したときに、失敗に気づかず古い Zip を新しいものと取り違えて配るおそれがあった。
# 前の回が手順 5 の最中に強制終了して残した書きかけ（一時の名前の Zip。scripts_rules-06）も、ここで消す。
$zip = Join-Path $distDir "$name.zip"
foreach ($old in @($zip, (Get-PartialZipPath $zip))) {
  if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old }
}

# 使う .NET SDK の版を表示する（敵対的検証 scripts_rules-07）。dotnet はリポジトリの根で流すので、リポジトリに global.json があれば
# それに従う（求める SDK が無ければここで止まる）。同梱するランタイムの版は手順 3 の後に表示する。
$sdkVersion = (Invoke-Native 'dotnet' @('--version') '.NET SDK の版の確認' -Encoding $utf8 -WorkingDirectory $RepoRoot).Trim()
Write-Host "   .NET SDK: $sdkVersion"

# 1. テスト
if (-not $SkipTests) {
  Write-Host '== 1. テスト'
  $out = Invoke-Native 'dotnet' @('test', (Join-Path $RepoRoot 'TwdJp.slnx'), '-c', 'Release', '-nologo') 'テスト' -Encoding $utf8 -WorkingDirectory $RepoRoot
  ($out -split "`n" | Where-Object { $_ -match '合格|成功|失敗' }) | ForEach-Object { Write-Host "   $($_.Trim())" }
}

# 2. フォント
Write-Host '== 2. フォント'
$fontsDir = Join-Path $buildDir 'fonts'
$plan = Get-Content -LiteralPath (Join-Path $RepoRoot 'data\fonts.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$faces = @($plan.faces.PSObject.Properties | ForEach-Object { $_.Value })
# フォントと OFL のライセンス文（LICENSE-OFL.txt。再配布の条件で、手順 4 で写す）のどれかが無ければ build-fonts.ps1 で作り直す
# （scripts_config-05）。以前はフォントだけを見ていたため、build-fonts.ps1 がライセンス文の手前で止まった後（フォントだけある状態）
# では作り直さず、時間のかかる手順 3 の発行の後に、手順 4 の Copy-Item で原因の分かりにくいエラーになっていた。
# 元フォントやサブセットの指定・文字集合を変えたときは、build\fonts を消してから流す（ここではファイルがあるかしか見ない）。
$fontFiles = @($faces) + 'LICENSE-OFL.txt'
if (@($fontFiles | Where-Object { -not (Test-Path -LiteralPath (Join-Path $fontsDir $_)) }).Count -gt 0) {
  # 呼び出し演算子（&）はスクリプトのパスの「[ ]」もワイルドカードとして解き、名前の合う隣のフォルダのスクリプトを流すので、逃がしてから呼ぶ
  # （敵対的検証 scripts_rules-05）
  & ([Management.Automation.WildcardPattern]::Escape((Join-Path $PSScriptRoot 'build-fonts.ps1'))) -RepoRoot $RepoRoot
}
foreach ($f in $fontFiles) {
  if (-not (Test-Path -LiteralPath (Join-Path $fontsDir $f))) { throw "build\fonts に必要なファイルがありません: $f" }
}

# 3. GUI の発行（単一 exe・ランタイム同梱）
Write-Host '== 3. GUI の発行'
if (Test-Path -LiteralPath $publishDir) { Remove-Item -LiteralPath $publishDir -Recurse -Force }
Invoke-Native 'dotnet' @('publish', $appProj, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
  '-p:PublishSingleFile=true', '-o', $publishDir, '-nologo') 'GUI の発行' -Encoding $utf8 -WorkingDirectory $RepoRoot | Out-Null
$exe = Join-Path $publishDir 'TWDDS_JP.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "発行結果に TWDDS_JP.exe がありません: $publishDir" }
# 束に、起動のたびに一時フォルダへ取り出すファイル（WPF のネイティブ DLL など）が無いことを確かめる（ローカル環境の全テスト L1・F1）
Assert-NoBundleExtraction $exe
Write-Host '   起動のたびに一時フォルダへ取り出すファイル: なし'
# 同梱した .NET ランタイムの版を表示する（敵対的検証 scripts_rules-07）。単一 exe に束ねた依存の表は、発行の中間フォルダ
# （obj\Release\<対象のフレームワーク>\win-x64\<アセンブリ名>.deps.json）にある。対象のフレームワークとアセンブリ名は GUI の計画から読む。
$targetFramework = $csproj.SelectSingleNode('/Project/PropertyGroup/TargetFramework[normalize-space(.) != ""]')
$assemblyName = $csproj.SelectSingleNode('/Project/PropertyGroup/AssemblyName[normalize-space(.) != ""]')
if ($null -eq $targetFramework -or $null -eq $assemblyName) {
  throw "src\TwdJp.App\TwdJp.App.csproj に TargetFramework か AssemblyName がないため、同梱した .NET ランタイムの版を確かめられません"
}
$depsJson = Join-Path ([IO.Path]::GetDirectoryName($appProj)) ("obj\Release\{0}\win-x64\{1}.deps.json" -f $targetFramework.InnerText.Trim(), $assemblyName.InnerText.Trim())
Write-Host ("   同梱する .NET ランタイム: {0}" -f ((Get-BundledRuntimeVersions $depsJson) -join ', '))

# 4. 配布フォルダの組み立て
Write-Host '== 4. 配布フォルダ'
if (Test-Path -LiteralPath $packageDir) { Remove-Item -LiteralPath $packageDir -Recurse -Force }
$dataDir = Join-Path $packageDir 'data'
New-Item -ItemType Directory -Force -Path (Join-Path $dataDir 'fonts') | Out-Null
Copy-Item -LiteralPath $exe -Destination $packageDir
Copy-Item -LiteralPath (Join-Path $RepoRoot 'data\setmap.json') -Destination $dataDir
Copy-Item -LiteralPath (Join-Path $RepoRoot 'data\fonts.json') -Destination $dataDir
foreach ($f in $faces) { Copy-Item -LiteralPath (Join-Path $fontsDir $f) -Destination (Join-Path $dataDir 'fonts') }
Copy-Item -LiteralPath (Join-Path $fontsDir 'LICENSE-OFL.txt') -Destination (Join-Path $dataDir 'fonts')
# 訳文は、利用者の PC で読むものだけを写す（用語集・人物設定は翻訳作業用なので写さず、translation の下に訳文でないファイルがあれば止める。
# scripts_rules-02）
Copy-TranslationForPackage (Join-Path $RepoRoot 'translation') (Join-Path $dataDir 'translation')
foreach ($doc in (Get-PackageDocNames)) {
  $src = Join-Path $RepoRoot $doc
  if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination $packageDir }
}
foreach ($required in @('README.md', 'LICENSE', 'THIRD_PARTY_NOTICES.txt')) {
  if (-not (Test-Path -LiteralPath (Join-Path $packageDir $required))) { Write-Warning "$required がありません（公開前に用意してください）" }
}
# 配布フォルダの中身を許可の一覧で確かめる（scripts_rules-02・M11）
Assert-PackageContents $packageDir

# 5. Zip
Write-Host '== 5. Zip'
New-Item -ItemType Directory -Force -Path $distDir | Out-Null
# 同じ名前の Zip と前の回の書きかけは最初（手順 1 の前）に消してある（scripts_config-03・scripts_rules-06）
New-ReleaseZip $packageDir $zip
Get-ChildItem -LiteralPath $packageDir -Recurse -File | Measure-Object Length -Sum | ForEach-Object {
  Write-Host ("   展開後 {0} ファイル / {1:N1} MB" -f $_.Count, ($_.Sum / 1MB))
}
Write-Host ("完了: {0} ({1:N1} MB)" -f $zip, ((Get-Item -LiteralPath $zip).Length / 1MB))
