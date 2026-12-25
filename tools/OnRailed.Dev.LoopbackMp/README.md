# OnRailed Dev: 1-PC Loopback Multiplayer (`onrailed_dev_loopback_mp`)

1台のPC上で *Unrailed!* を2ウィンドウ以上（Host + Client）起動し、任意の OnRailed MOD のマルチプレイ動作をローカル TCP (`127.0.0.1`) 経由で検証できる**開発者向け独立補助MOD**です。

- **本番環境への影響ゼロ**: `OnRailed.GameBridge` 本体から完全に分離されており、通常ユーザー向け配布物には含まれません。
- **スキーマハッシュ非干渉**: `"environment": "client"` として登録されるため、テスト対象MODの `GameplaySchemaHash` やロビー検証へ影響しません。
- **環境変数オプトイン**: `ONRAILED_LOOPBACK` が設定されていない通常起動時は完全に休止します。

## セットアップ

1. プロジェクトをビルドします:
   ```powershell
   dotnet build tools/OnRailed.Dev.LoopbackMp/OnRailed.Dev.LoopbackMp.csproj -c Release
   ```
2. 出力された `OnRailed.Dev.LoopbackMp.dll` と `onrailed.mod.json` を、ゲームの `mods\onrailed_dev_loopback_mp\` フォルダへコピーします。
3. テストしたいMODを通常どおり `mods\` へ配置します。

## 起動方法

`launch-loopback-mp.bat` をダブルクリックするか、PowerShell から実行します:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/OnRailed.Dev.LoopbackMp/launch-loopback-mp.ps1
```

オプション:
- `-Clients 2` — クライアントウィンドウ数（1〜3、既定 `1`）
- `-Port 29456` — ローカルTCPポート（既定 `29456`）
- `-GameDir "D:\SteamLibrary\steamapps\common\Unrailed"` — Steamインストール先を手動指定

## 接続手順

1. `[LOOPBACK HOST]` ウィンドウで **オンライン → ホスト / ルーム作成** を開く。
2. `[LOOPBACK CLIENT]` ウィンドウで **オンライン → 参加**（任意のルームコードまたはクイック参加）を選ぶ。
3. ログは `onrailed\logs\latest-host.log` と `latest-client.log` に自動分離されます。
4. テストが終わったら `mods\onrailed_dev_loopback_mp\` を削除すれば通常環境に戻ります。
