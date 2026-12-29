# MesetaBurst 0.9.0 β

Copyright © 2026 ねむりねこ　｜　Windows 11 x64　｜　製品版番号 0.9.0.1

MesetaBurst は PSO2 ニュージェネシスの PSE バーストごとの収入を記録する Windows 向けツールです。処理内容を確認し、本人の環境でビルドするためのソースです。[使い方](https://meseta-burst-nemu.bluishgate.chatgpt.site/guide/)

## データの流れ

| 場面 | 処理と確認箇所 |
|---|---|
| 起動・待機 | [ウィンドウ列挙](source/WgcCheck/NativeWindow.cs)でタイトルを調べ、候補プロセスの実行ファイル名と開始時刻を限定照会し、[対象を選択](source/WgcCheck/NgsWindowSelection.cs)します。待機中も画面取得を行い、[ログフォルダーの一覧](source/Meter/LogPrefetch.cs)を先読みします。 |
| 計測 | [Windows Graphics Capture](source/WgcCheck/WgcReadback.cs)でゲームウィンドウを取得し、[左上のゲージと中央上部の通知領域](source/Core/CaptureGeometry.cs)を読み戻します。[判定の呼出し](source/Meter/Capture.cs)と[通知の照合](source/Core/NoticeReader.cs)はメモリー上で行います。[通知文字列の配置](source/Core/RefinedNotice.cs)と[ゲージの枠や明暗](source/Core/RefinedGauge.cs)を使います。判定画像の登録や外部 ZIP は不要です。 |
| 収入・報酬 | ドキュメント内の `SEGA/PHANTASYSTARONLINE2/log_ngs` にある [ActionLog](source/WindowsInput/ActionLogTail.cs) と [RewardLog](source/WindowsInput/RewardTail.cs) を読み、[計測に反映](source/Meter/Controller.cs)します。 |
| 自動保存 | [EXE と同じ場所の data](source/Meter/PortablePaths.cs) に [設定](source/Meter/Program.cs)（settings.json）、[履歴](source/Storage/SessionStore.cs)（sessions.sqlite3）、[日別診断](source/Meter/SupportLog.cs)（Support 内の TXT、[残差・報酬](source/WindowsInput/LargeResidualLog.cs)と[ブースト](source/Meter/BoostLog.cs)の TSV）を保存します。[定期バックアップ](source/Storage/Periodic.cs)は Backups 内です。 |
| 明示操作 | [バックアップ・復元・履歴出力](source/Meter/DataControls.cs)、[共有用 JSON](source/Meter/SessionExport.cs)、[診断 TXT](source/Meter/SupportLog.cs)の保存先を指定できます。共有前に備考などの内容を確認してください。[設定の公式サイトボタン](source/Meter/Program.cs)をクリックまたはキーボードで実行したときだけ、既定のブラウザーで[公式トップ](https://meseta-burst-nemu.bluishgate.chatgpt.site/)を開きます。 |

**MesetaBurstは以下の処理を行いません。**

- ゲーム画面の録画・画像ファイルへの保存
- ゲーム本体のプロセスメモリの読み書き
- ゲーム画面・計測結果・設定の外部送信

これらは、本ツールのソースコードに基づく説明です。

## 自己ビルド

通常版を使うだけなら、SDK のインストールもビルドも不要です。

| 目的 | Windows x64 用 .NET SDK |
|---|---|
| 自分でビルドして使う | 10.0.404 以降の同じ 10.0.4xx 系の正式版。10.0.405 だけでもビルドできます。 |
| 配布版との一致を検証する | 10.0.404 固定。ほかの版で発行したファイルは完全一致の判定に使いません。 |

[global.json](source/global.json) は 10.0.404 を優先し、見つからない場合は同じ 10.0.4xx 系の新しい正式版のうち、インストール済みの最新版を選びます。404 と 405 が両方あれば 404 です。10.0.403 以前、別の機能帯、プレビュー版は対象外です。

### 準備

1. Windows 11 x64 で [Microsoft の .NET 10 ダウンロードページ](https://dotnet.microsoft.com/ja-jp/download/dotnet/10.0) を開き、上表の **SDK** の Windows x64 インストーラーを実行します。ランタイムだけではビルドできません。
2. このリリースの添付ファイル `MesetaBurst_0.9.0-beta_source.zip` を取得し、`SHA256_0.9.0-beta.txt` の同名の行と SHA-256 を照合します。GitHub が自動生成する「Source code (zip)」にはこの照合値を使えません。
3. ZIP を書き込み可能な新しいフォルダーにすべて展開します。`README.md` と `source` が並ぶフォルダーを開き、アドレスバーに `powershell.exe -NoProfile` と入力して Enter を押します。Windows 標準の PowerShell で実行できます。管理者起動や実行ポリシーの変更は不要です。
4. 以下の **どちらか一方** のコードをまとめて貼り付けます。初回の依存関係の復元には [NuGet.org](https://www.nuget.org/) への接続が必要です。

### 自分でビルドして使う

```powershell
& {
    $ErrorActionPreference = 'Stop'
    Set-Location -LiteralPath .\source
    $sdk = dotnet --version
    if ($LASTEXITCODE -ne 0 -or !$sdk) { throw '対応する .NET SDK を確認してください。' }
    "使用する SDK  $sdk"
    dotnet restore .\Meter\Meter.csproj --locked-mode --source https://api.nuget.org/v3/index.json --no-http-cache -p:NuGetAudit=true
    if ($LASTEXITCODE -ne 0) { throw '依存関係の復元に失敗しました。' }
    dotnet msbuild .\Build.proj -m:1 -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) { throw 'ビルドに失敗しました。' }
}
```

成功時に表示される「起動先」の `MesetaBurst.exe` を開きます。同じ場所の `bin` と `data` も必要です。[ビルド処理](source/Build.proj) は Release、win-x64、自己完結型で発行し、毎回 `artifacts` 内に新しいフォルダーを作ります。

### 配布版との一致を検証する

10.0.404 を追加でインストールできます。準備手順の新しい展開先で、次のコードを使います。選択された SDK が 10.0.404 以外なら、依存関係を復元する前に停止します。

```powershell
& {
    $ErrorActionPreference = 'Stop'
    Set-Location -LiteralPath .\source
    $sdk = dotnet --version
    if ($LASTEXITCODE -ne 0 -or $sdk -cne '10.0.404') { throw '配布版の照合には .NET SDK 10.0.404 が必要です。' }
    "照合用 SDK  $sdk"
    $previous = $env:NUGET_PACKAGES
    try {
        $env:NUGET_PACKAGES = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
        dotnet restore .\Meter\Meter.csproj --locked-mode --source https://api.nuget.org/v3/index.json --no-http-cache -p:NuGetAudit=true
        if ($LASTEXITCODE -ne 0) { throw '依存関係の復元に失敗しました。' }
        dotnet msbuild .\Build.proj -m:1 -p:UseSharedCompilation=false
        if ($LASTEXITCODE -ne 0) { throw 'ビルドに失敗しました。' }
    } finally {
        $env:NUGET_PACKAGES = $previous
    }
}
```

[公式サイトの通常版](https://meseta-burst-nemu.bluishgate.chatgpt.site/download/) も ZIP の SHA-256 を照合し、別の新しいフォルダーに展開します。**どちらも起動する前に**、各 `MesetaBurst.exe` のあるフォルダーを基準に比較します。

- 両方に空の `data` があることを確認します。通常版だけに梱包される更新履歴 `bin/CHANGELOG.txt` を区別し、残りの全 414 ファイルについて相対パスと SHA-256 を照合します。
- SDK が同じでも、ビルド環境によって生成ファイルに差が出る場合があります。相違があれば個別に確認し、差のあるファイルを一律に除外しないでください。
- 依存関係のロックは [Meter](source/Meter/packages.lock.json) と [Storage](source/Storage/packages.lock.json) の 2 点です。Core に直接のパッケージ参照やロックファイルはありません。どちらの手順でもロックの更新は行いません。

## 利用条件と開発方法

ソースコード公開の対象と利用条件は同梱の文書に従います。

[独自ライセンス](LICENSE)により閲覧・検証、本人用のビルド・改変・使用、不具合や脆弱性の報告を認めます。

収益化の有無にかかわらず、動画の制作や配信にMesetaBurstを使用できます。ただし、動画・配信の映像にMesetaBurstの画面（オーバーレイを含む）の全部または一部を映すことは禁止します。

無断転載・再配布・他製品への流用・販売その他の商用利用には制限があります。法令、GitHub の機能上認められる利用と[第三者の権利](licenses/Components.txt)を妨げません。ゲームの利用条件は別途適用されます。

本ソフトウェアの開発には ChatGPT および Codex を使用しています。仕様の決定、動作検証、公開判断は開発者が行っています。
