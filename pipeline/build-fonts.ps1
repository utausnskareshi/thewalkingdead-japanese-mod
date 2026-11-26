<#
.SYNOPSIS
  配布用の日本語フォント（Noto Sans CJK JP の JIS 第 1・第 2 水準サブセット）を build\fonts に作る。

.DESCRIPTION
  - 元フォントは work\fonts_src\noto-cjk に置く（git 管理外）。SHA-256 で版を固定し、異なる場合は中止する。
    入手元: https://github.com/notofonts/noto-cjk のタグ Sans2.004（Noto Sans CJK 2.004）の
    Sans/OTF/Japanese/NotoSansCJKjp-{Regular,Bold}.otf
  - 同じフォルダに、noto-cjk の OFL 1.1 のライセンス文（同じタグのリポジトリ直下の LICENSE）を LICENSE.txt の名前で置く。
    出力の LICENSE-OFL.txt の元になる。無ければ、出力先に触れる前に中止する。
  - 文字集合は TwdJp.Pipeline の jis-charset（Charsets.JapaneseDisplaySet。ASCII・Latin-1・Windows-1252 の記号・一般句読点と、
    CP932 で表せる文字から、配布するフォントに字形が無い文字（CP932 の外字＝私用領域と、Charsets.cs の NotInFont の 55 字）を除いたもの）。
    同じ集合を translation-check などの「フォントで表示できる文字」の検査にも使う。
  - サブセット化は fontTools（pyftsubset 相当）。name テーブルはライセンス表記を含めてすべて残す。
  - OFL 1.1 のライセンス文を LICENSE-OFL.txt として同じフォルダに置く（再配布の条件）。
  - 出力先（-OutDir）では、このスクリプトが作るファイル（*-JIS.otf・LICENSE-OFL.txt・jis-charset.txt）だけを消して作り直す。
    ほかのファイルとフォルダそのものは消さない。
  - Noto Sans CJK JP には予約フォント名（RFN）がないため、サブセット後も同じ名前を使える。
#>
param(
  # リポジトリのフォルダ（既定はこのスクリプトの 1 つ上）。ワイルドカードを解さない .NET の関数で求める（敵対的検証 scripts_rules-05。
  # 以前の Resolve-Path はパスの「[ ]」をワイルドカードとして読み、名前の合う隣のフォルダを選ぶか、何も返さなかった）。
  [string]$RepoRoot = [IO.Path]::GetFullPath([IO.Path]::Combine($PSScriptRoot, '..')),
  [string]$Python = (Join-Path $env:LOCALAPPDATA 'Programs\Python\Python312\python.exe'),
  [string]$SourceDir = '',
  [string]$OutDir = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not $SourceDir) { $SourceDir = Join-Path $RepoRoot 'work\fonts_src\noto-cjk' }
if (-not $OutDir) { $OutDir = Join-Path $RepoRoot 'build\fonts' }

# 元フォントの版（noto-cjk の Sans 2.004）。更新するときはここを書き換える
$Sources = [ordered]@{
  'NotoSansCJKjp-Regular.otf' = '68A3FC98800B2A27B371F2FB79991DAF3633BD89309D4FFAA6946FD587F375B5'
  'NotoSansCJKjp-Bold.otf'    = 'E53DCB0DCB2922E45D01AAE1EBD2F382BB81D4229B18B6B883BD170678AF1F76'
}

# 外部コマンドを実行し、終了コードが 0 以外なら、終了コードと全出力（標準出力・標準エラー）付きの例外にする。
# Windows PowerShell 5.1 では、$ErrorActionPreference = 'Stop' のまま 2>&1 で標準エラーを受けると、コマンドが標準エラーに
# 1 行書いた時点で NativeCommandError（RemoteException）が投げられ、終了コードの判定に届かず、メッセージも標準エラーの
# 最初の 1 行だけになる（終了コード 0 で警告を書くコマンドでも止まる）。
# そのため、この関数の中だけ 'Continue' にして出力を最後まで集め、成否は終了コードだけで決める（scripts_config-04）。
# 'Continue' にする前に、コマンドがあるかを確かめる（無いときに、前に流したコマンドの $LASTEXITCODE で素通りしないように）。
# 関数の中で代入した $ErrorActionPreference はこの関数の中だけに効き、呼び出し元は 'Stop' のまま。
# -Encoding: コマンドの出力（標準出力・標準エラー）を読む文字コード（敵対的検証 scripts_rules-04）。Windows PowerShell 5.1 は外部コマンドの
#   出力を [Console]::OutputEncoding（日本語の Windows では CP932）で読むが、dotnet は英語以外の表示言語では UTF-8 で書くので、以前は
#   dotnet の失敗のメッセージが文字化けした。渡したときだけ、コマンドを流す間だけコンソールの文字コードを替え、終わったら（失敗しても）元に戻す。
#   開発用 CLI（jis-charset）は CP932 で書くので渡さない。コンソールの無いホストで流したときは替えられないので、警告を出してそのまま読む。
# コマンドのパスは、「[ ]」をワイルドカードとして読まないよう逃がしてから探し・流す（Get-Command と & はパスのワイルドカードを解き、
# 名前の合う隣のフォルダのものを選ぶ。リポジトリの中の開発用 CLI もここで流す。敵対的検証 scripts_rules-05）。
function Invoke-Native([string]$Exe, [string[]]$Arguments, [string]$What, [Text.Encoding]$Encoding = $null) {
  $command = [Management.Automation.WildcardPattern]::Escape($Exe)
  $null = Get-Command $command -CommandType Application -ErrorAction Stop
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
  }
  if ($exitCode -ne 0) { throw "$What に失敗しました (終了コード $exitCode)`n$output" }
  return $output
}

# 1. 前提確認（元フォントの存在と版、ライセンス文、Python と fontTools）
# 入手元は版を固定したタグ（Sans2.004）で示す（scripts_config-06）。main を示すと、上流が版を上げたときに、
# 案内どおりに入手したファイルが下のハッシュの確認で必ず止まってしまうため。版を上げるときは $Sources と一緒に書き換える。
$upstream = 'https://github.com/notofonts/noto-cjk/raw/Sans2.004'
# パスを扱うコマンドレットは -LiteralPath で渡す（パスの「[ ]」をワイルドカードとして読まない。敵対的検証 scripts_rules-05）
foreach ($name in $Sources.Keys) {
  $path = Join-Path $SourceDir $name
  if (-not (Test-Path -LiteralPath $path)) {
    throw "元フォントがありません: $path`n$upstream/Sans/OTF/Japanese/$name から入手してください。"
  }
  $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash
  if ($hash -ne $Sources[$name]) { throw "元フォントの版が想定と異なります: $name ($hash)" }
}
# ライセンス文（OFL 1.1。再配布の条件）も、ビルドや出力先の片付けより前に確かめる（scripts_config-06）。
# 以前は最後の Copy-Item で初めて気づき、出力先を消して文字集合とサブセットを作った後に、ライセンス文の無い出力を残して止まっていた。
$license = Join-Path $SourceDir 'LICENSE.txt'
if (-not (Test-Path -LiteralPath $license)) {
  throw "フォントのライセンス文がありません: $license`nnoto-cjk の OFL 1.1 のライセンス文（$upstream/LICENSE）を、LICENSE.txt の名前で $SourceDir に置いてください（配布物の LICENSE-OFL.txt になります）。"
}
if (-not (Test-Path -LiteralPath $Python)) { throw "Python が見つかりません: $Python" }
Invoke-Native $Python @('-E', '-P', '-c', 'import fontTools') 'fontTools の確認' | Out-Null

# 2. 文字集合の生成
$pipelineProj = Join-Path $RepoRoot 'pipeline\TwdJp.Pipeline\TwdJp.Pipeline.csproj'
$pipelineExe = Join-Path $RepoRoot 'pipeline\TwdJp.Pipeline\bin\Release\net8.0\TwdJp.Pipeline.exe'
# dotnet の出力は UTF-8 として読む（scripts_rules-04）
Invoke-Native 'dotnet' @('build', $pipelineProj, '-c', 'Release', '-v', 'q', '-nologo') 'パイプラインのビルド' -Encoding (New-Object Text.UTF8Encoding($false)) | Out-Null
# 出力先は、このスクリプトが作るファイルだけを消して作り直す（scripts_config-15）。
# 以前はフォルダごと消していたため、-OutDir に既存のフォルダ（. や data など）を誤って渡すと、中身を確かめずに丸ごと消していた。
# 既定の build\fonts にはこのスクリプトの出力しか無いので、作り直した結果は今までと同じ。
New-Item -ItemType Directory -Force $OutDir | Out-Null
$charset = Join-Path $OutDir 'jis-charset.txt'
$outputs = @($Sources.Keys | ForEach-Object { $_ -replace '\.otf$', '-JIS.otf' }) + @('LICENSE-OFL.txt', 'jis-charset.txt')
foreach ($file in $outputs) {
  $old = Join-Path $OutDir $file
  if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Force }
}
Invoke-Native $pipelineExe @('jis-charset', '--out', $charset) '文字集合の生成' | Write-Host

# 3. サブセット化（-E -P: 環境変数とスクリプト位置の sys.path 追加を無効にする。ユーザー site-packages の fontTools は使う）
foreach ($name in $Sources.Keys) {
  $out = Join-Path $OutDir ($name -replace '\.otf$', '-JIS.otf')
  Invoke-Native $Python @('-E', '-P', '-m', 'fontTools.subset', (Join-Path $SourceDir $name),
    "--text-file=$charset", "--output-file=$out", '--name-IDs=*', '--name-languages=*', '--notdef-outline') "$name のサブセット化" | Out-Null
  # -LiteralPath: 以前の Get-Item $out は、-OutDir に「[ ]」があると何も返さず、1 本目のフォントの後に PropertyNotFoundStrict で止まった（scripts_rules-05）
  Write-Host ("  {0} ({1:N0} バイト)" -f (Split-Path $out -Leaf), (Get-Item -LiteralPath $out).Length)
}

# 4. ライセンス文（1. で有ることを確かめたもの）
Copy-Item -LiteralPath $license -Destination (Join-Path $OutDir 'LICENSE-OFL.txt')
Remove-Item -LiteralPath $charset
Write-Host "完了: $OutDir"
