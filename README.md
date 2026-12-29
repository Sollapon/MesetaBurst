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

通常計測の本体コードでは、ゲーム画面をファイルに保存する処理、ゲームのプロセスメモリーを読み書きする処理、計測データを外部に送信する処理を確認していません。OS やランタイムの動作、通信の実測はこの確認に含みません。

## 自己ビルド

製品のNuGetロックは [Meter](source/Meter/packages.lock.json) と [Storage](source/Storage/packages.lock.json) の2点です。Core に直接のパッケージ参照やロックはありません。[global.json](source/global.json) は SDK 10.0.404 の指定です。

Windows 11 x64、通常権限、[.NET SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 10.0.404 を使用します。書込み可能な新しい場所に展開し、直下から PowerShell で実行します。初回の依存取得には [NuGet.org](https://www.nuget.org/) への接続が必要です。

```powershell
Set-Location .\source
dotnet --version
dotnet restore .\Meter\Meter.csproj --locked-mode --source https://api.nuget.org/v3/index.json --no-http-cache -p:NuGetAudit=true
if ($LASTEXITCODE -ne 0) { throw '依存の復元に失敗しました' }
dotnet msbuild .\Build.proj -m:1 -p:UseSharedCompilation=false
if ($LASTEXITCODE -ne 0) { throw '発行に失敗しました' }
```

[ビルド処理](source/Build.proj)は Release、win-x64、自己完結型で発行し、毎回 `artifacts` 内に新しいフォルダーを作ります。成功時に表示される `MesetaBurst` フォルダーの `MesetaBurst.exe` を起動します。同じ場所の `bin` と空の `data` も必要です。通常版の `bin/CHANGELOG.txt` は梱包時に追加する更新履歴です。自己ビルドでは生成されません。

## 利用条件と開発方法

ソースコード公開の対象と利用条件は同梱の文書に従います。

[独自ライセンス](LICENSE)により閲覧・検証、本人用のビルド・改変・使用、不具合や脆弱性の報告を認めます。

収益化の有無にかかわらず、動画の制作や配信にMesetaBurstを使用できます。ただし、動画・配信の映像にMesetaBurstの画面（オーバーレイを含む）の全部または一部を映すことは禁止します。

無断転載・再配布・他製品への流用・販売その他の商用利用には制限があります。法令、GitHub の機能上認められる利用と[第三者の権利](licenses/Components.txt)を妨げません。ゲームの利用条件は別途適用されます。

本ソフトウェアの開発には ChatGPT および Codex を使用しています。仕様の決定、動作検証、公開判断は開発者が行っています。
