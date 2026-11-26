# The Walking Dead: The Telltale Definitive Series 日本語化ツール

Steam 版「The Walking Dead: The Telltale Definitive Series」の文字を日本語で表示するための、**非公式**の日本語化ツールです。

- 会話の字幕・選択肢・メニュー・キャラクタービューアなどを日本語にします。
- 収録されている全シーズン（シーズン 1・400 Days・シーズン 2・ミショーン・A New Frontier・The Final Season）に対応しています。
- ゲームの元のファイルは書き換えません。ゲームの `Archives` フォルダに日本語化のファイルを追加するだけなので、「元に戻す」でいつでも元の状態に戻せます。
- 日本語化のデータは、お使いの PC にあるゲームのファイルと、このツールに含まれる訳文・フォントから、その場で作ります。ゲームのファイルは配布物に含まれていません。

## 動作環境

- Windows 10 / 11（64 ビット）
- Steam 版 The Walking Dead: The Telltale Definitive Series（動作を確認したビルド: 5952618）
- 空き容量:
  - 日本語化の間は、一時フォルダ（`%TEMP%`）のドライブに約 600 MB が要ります（終わると消えます）。
  - ゲームのドライブには約 250 MB が要り、日本語化のファイル約 200 MB が残ります（「元に戻す」で消えます）。
  - 両方が同じドライブ（ふつうは C:）のときは、約 600 MB の空きがあれば足ります。
- .NET を別にインストールする必要はありません（ツールに含まれています）。

## 使い方

1. [Releases](https://github.com/utausnskareshi/thewalkingdead-japanese-mod/releases) から最新の版の Zip（例: `TWDDS_JP_v1.0.0.zip`）をダウンロードし、好きな場所に展開します。
   `TWDDS_JP.exe` と `data` フォルダは、同じ場所に置いたまま使ってください（Zip の中から直接起動しないでください）。
2. ゲームを終了した状態で、展開したフォルダの `TWDDS_JP.exe` を起動します。
   Windows の SmartScreen の警告が出たときは、「詳細情報」→「実行」で起動できます。
3. ゲームの場所と状態が表示されたら、「日本語化する」を押します。完了のメッセージが出たら終わりです。
4. ゲームを起動し、ゲームの設定を次のようにします。
   - 言語（Language）は **English** のままにします（英語の表示を日本語に置き換えます）。
   - 会話を日本語で表示するには、**字幕（Subtitles）をオン**にします。

### 元に戻す

`TWDDS_JP.exe` を起動して「元に戻す」を押すと、追加したファイルを削除して、日本語化する前の状態に戻します。セーブデータには影響しません。

- 日本語化した後に内容が変わったファイルは削除せず、その名前を知らせます（必要なら手で削除してください）。
- Steam の「ゲームファイルの整合性を確認」では、日本語化のファイルは消えません。日本語化をやめるときは「元に戻す」を使ってください。
- 日本語化の途中で PC が止まったときなどに「日本語化のファイルが記録なしで残っています」と表示されたら、「残ったファイルを削除する」を押すと片付けられます。

### 注意

- 日本語化・元に戻すは、ゲームを終了してから行ってください。
- 画像に描かれた文字（タイトルロゴなど）と、スタッフクレジットなどの一部は英語のままです。
- ゲームのビルドが動作を確認したもの（5952618）と違うときは、日本語化の前に確認のメッセージが出ます。そのまま続けると、一部が日本語にならない、または正しく表示されないことがあります（ゲームのビルドの番号は、ツールの画面の「ゲームのビルド」に表示されます）。
- Steam でゲームが更新されたときや、このツールの新しい版に入れ替えたときは、（新しい版の）`TWDDS_JP.exe` を起動してください。作り直しが必要なときは、状態の下に橙色の案内が出ます。案内に従って「元に戻す」を押してから、もう一度「日本語化する」を押してください。
- ゲームのフォルダへの書き込みに管理者の権限が必要なときは、管理者として起動し直すかを尋ねます。
- 「更新を確認」を押すと、このツールの新しい版があるかを GitHub に問い合わせます（押したときだけ通信します）。
- ツールのログは `%LOCALAPPDATA%\TWDDS_JP\log.txt` に書かれます（「ログを開く」で、このフォルダを開けます）。ログにはゲームや一時フォルダの場所（Windows のユーザー名を含むことがあります）が書かれるので、ほかの人に見せるときは注意してください。

## 削除のしかた

1. 「元に戻す」で日本語化を解除します。
2. 展開したフォルダを削除します。ログも消したいときは、`%LOCALAPPDATA%\TWDDS_JP` のフォルダも削除してください。

## しくみ

このゲームは、`Archives` フォルダにあるリソースセットの定義を読み込んで、追加のアーカイブを使う作りになっています。
本ツールは、次のファイルを `Archives` フォルダに追加します。

- `_resdesc_50_Mod_Japanese_*.lua`（日本語化のセットの定義）
- `WDC_pc_Mod_Japanese_*.ttarch2`（日本語の文字列とフォントのデータ）
- `ModJapanese_manifest.json`（追加したファイルの記録）

「元に戻す」は、この記録をもとに、追加したファイルを削除します。

## リポジトリの構成

| 場所 | 中身 |
| --- | --- |
| `src/TwdJp.App` | 日本語化ツールの画面（`TWDDS_JP.exe`） |
| `pipeline/TwdJp.Core` | 日本語化の処理の本体（ゲームの検出・日本語化のデータの生成・配置と元に戻す） |
| `pipeline/TwdJp.Formats` | ゲームのファイル形式の読み書き |
| `pipeline/TwdJp.Pipeline` | 開発用のコマンドラインツール（訳文の作業や、フォントの文字集合の生成に使います） |
| `pipeline/build-release.ps1`・`pipeline/build-fonts.ps1` | 配布物と、日本語フォントのサブセットを作るスクリプト |
| `translation` | 訳文（ゲームの文字列の ID ごとの日本語） |
| `data` | 構成表（`setmap.json`）とフォントの設定（`fonts.json`） |

## ソースからのビルド

必要なもの:

- Windows 10 / 11（64 ビット）と Windows PowerShell 5.1（Windows に標準で入っているもの）
- .NET SDK 10（10.0.400 で確認）
- Python 3.11 以降と fontTools。ビルドに使う Python に入れてください（例: `<python.exe のパス> -m pip install fonttools`）。日本語フォントのサブセットを作るのに使います。
- Noto Sans CJK JP 2.004 のフォント 2 本と、そのライセンス文（SIL Open Font License 1.1）。どれも [notofonts/noto-cjk](https://github.com/notofonts/noto-cjk) のタグ `Sans2.004` から入手します。
  フォントは `Sans/OTF/Japanese/NotoSansCJKjp-Regular.otf`・`NotoSansCJKjp-Bold.otf`、ライセンス文は noto-cjk のリポジトリの直下の `LICENSE` です（このリポジトリの `LICENSE` ではありません）。
  このリポジトリのフォルダの中に `work\fonts_src\noto-cjk\` を作って 3 つを置き、ライセンス文は `LICENSE.txt` の名前にします（`work\` は Git の管理外です）。

手順（このリポジトリのフォルダ（`README.md` のある場所）で実行します。初回は NuGet のパッケージと .NET のランタイムを取るため、インターネットに接続している必要があります）:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File pipeline\build-release.ps1 -SkipTests
```

`dist\TWDDS_JP_v<版>.zip` ができます（このリポジトリには自動テストを含めていないため、`-SkipTests` を付けます）。
フォントのサブセット（`build\fonts`）が無いときは、先に `pipeline\build-fonts.ps1` が実行されます。
Python が既定の場所（`%LOCALAPPDATA%\Programs\Python\Python312\python.exe`）に無いときは、先に次のようにフォントを作ってください。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File pipeline\build-fonts.ps1 -Python <python.exe のパス>
```

## ライセンス

- 本ツール（ソースコードと訳文のデータ）: [MIT License](LICENSE)（Copyright (c) 2026 歌うＬＩＮＥ彼氏）
  このライセンスが及ぶのは、本プロジェクトで作成した部分だけです。ゲームの内容（原文・名称・画像など）の権利には及びません。
- 配布物に含まれる第三者のソフトウェアとフォント: [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt)

## 免責事項

- 本ツールは非公式のものです。ゲームの開発元・販売元、その他の権利者とは関係がなく、これらの権利者が承認・保証したものではありません。
- The Walking Dead、Telltale などの名称・商標、およびゲームの内容（原文を含む）の権利は、それぞれの権利者に帰属します。
- 訳文は本プロジェクトで独自に作成したものです。
- 本ツールの使用によって生じたいかなる損害についても、作者は責任を負いません。ご自身の判断と責任でお使いください。
