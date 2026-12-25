# OnRailed

**Unrailed!**（Windows / Steam 版、`.NET Framework 4.5.2 x64`）向けの非公式 Mod ローダー＆Modding フレームワークです。

> **English README:** [README.md](README.md)

> [!WARNING]
> **開発中・不完全なソフトウェアです:** OnRailed は現在も開発途上で、**まだ不完全な状態**です。
> Mod が正常に動作しない・クラッシュするといった問題が発生した場合、**Mod 側ではなく OnRailed 本体の不具合・制限が原因である確率の方が大きい**点をご理解のうえご利用ください。

---

## ゲーム開発陣・権利者様へ（DMCA・削除対応について）

OnRailed は非公式のファンメイドプロジェクトであり、**Indoor Astronaut および Daedalic Entertainment とは一切関係ありません**。

- 本リポジトリには *Unrailed!* の著作権で保護されたバイナリ・コード・アセットは**一切含まれていません**。
- 公式サーバーやバニラ環境へ影響を与えないよう、以下の安全隔離を標準で組み込んでいます。
  - **公式クラッシュダンパー／テレメトリ送信の遮断**（クラッシュログは `onrailed/logs/` にローカル保存）
  - **公式リーダーボード・スコア送信のブロック**（Mod 有効時）
  - **セーブデータの完全分離**（Mod 環境のセーブは `%LOCALAPPDATA%\Daedalic Entertainment GmbH\Unrailed\GameState\Modded\AllPlayers\` へ隔離し、バニラセーブを汚染しません）
  - **マルチプレイロビーの分離**（ゲームプレイ変更 Mod 有効時はバニラマッチメイキング・クロスプレイから隔離）
- **即時削除対応:** ゲーム開発陣・パブリッシャー・権利者様より **DMCA 通告または削除のご連絡をいただいた場合は、本リポジトリおよび配布物を即刻削除いたします**。

**開発陣・権利者様向け連絡先:**
- **Discord:** `tomato_kurui`
- **Email:** `tomatokurui.dev@gmail.com`

---

## 開発体制についての注記（人間による設計・AI による実装）

透明性のため、本プロジェクトの開発体制を明記します。

- 全体の**アーキテクチャや安全隔離モデルを含む設計の大部分は人間**によって行われています。
- 一方で、本フレームワークの実装には難読化されたデコンパイルコードの読解と詳細な解析が不可欠であったため、**実装コードの大部分は AI が担当しています**。
- そのため、バニラ挙動との細かな差異やエッジケースの不具合が潜んでいる可能性が高い点をご了承ください。

---

## 主な機能

- **安全な単体インストーラー (`OnRailed.Installer.exe`):** Steam 版 *Unrailed!* の自動検出、`UnrailedGame.exe.config` のバックアップと冪等な適用、整合性検証、バニラ状態への完全復元に対応。
- **標準の安全隔離基盤:** クラッシュ送信遮断、リーダーボード送信遮断、セーブ分離（`%LOCALAPPDATA%\Daedalic Entertainment GmbH\Unrailed\GameState\Modded\AllPlayers\`）、マルチプレイロビー隔離。
- **マルチプレイ同期＆整合性チェック:** ホスト・クライアント間で導入 Mod とスキーマハッシュを照合し、カスタム ID や Mod 設定を自動同期します。
- **ワールド／セーブごとの Mod 設定＆ロビー UI:**
  - メインメニューの **Mod設定** は新しいワールドのデフォルト設定として保存されます。
  - ロビー地面の **MOD設定** パネルやワールド内ポーズメニューから開く設定は**ワールド／セーブごと**（`*.sav.onrailed.json`）に保持され、デフォルト設定を上書きしません。マルチプレイ時はホスト以外の参加者はホスト設定に追従し閲覧専用になります。
- **アセット・音声・コンテンツ拡張パイプライン:** `.vox`/`.obj` モデル、`.png` スプライト、`.ogg`/`.wav` 音声＆バス制御、多言語ローカライズ、カスタムワゴン・バニラ列車改変・アップグレード拡張、およびオプトイン式の低レベル API（`OnRailed.Api.LowLevel`）。

---

## プレイヤー向けクイックスタート

### 動作環境
- **Windows 10 / 11 (x64)**
- **Steam 版 *Unrailed!***（Steam BuildID `13338815` で動作確認済み）

### インストール手順
1. 最新のリリース ZIP（`OnRailed-v0.1.0-win-x64.zip` や Mod 同梱のマルチプレイパックなど）を任意のフォルダへ解凍します。
2. **`OnRailed.Installer.exe`** を起動します。
3. **`[1] Install / Update OnRailed`** を選択（そのまま Enter）します。Steam の *Unrailed!* フォルダを自動検出し、`UnrailedGame.exe.config` のバックアップ作成と DLL のブロック解除まで自動で完了します。
4. 通常どおり Steam から *Unrailed!* を起動します。メインメニューのビルド番号の横に `OnRailed v0.1.0` が表示されれば導入完了です。

### Mod の導入とマルチプレイ確認
- 解凍した Mod フォルダ（`onrailed.mod.json` を含むフォルダ）を `<Unrailed>/mods/<mod_folder>/` へ配置します。
- マルチプレイで遊ぶ場合は、ホストと参加者全員で `OnRailed.Installer.exe --verify` に表示される **`Core Build Check`** と **`Multiplayer Mod Check`** のコードが一致していることを確認してください。

### アンインストール（バニラへ戻す）
- **`OnRailed.Installer.exe`** を起動し、**`[3] Uninstall OnRailed`** を選択します。
- `UnrailedGame.exe.config` がバニラの状態へバイト単位で復元されます（`%LOCALAPPDATA%\Daedalic Entertainment GmbH\Unrailed\GameState\Modded\AllPlayers\` 内の Mod セーブは保護されます）。

---

## Mod 開発者向け

> [!NOTE]
> **開発者向けの完全なドキュメントは Coming Soon です！**
> 詳細な API リファレンス・チュートリアルは準備中です。それまでは XML ドキュメント付きの [`src/OnRailed.Api`](src/OnRailed.Api)、[`examples/`](examples/)・[`mods/`](mods/) の実装例、および下記の `dotnet new` テンプレートをご参照ください。

### プロジェクトテンプレート (`dotnet new onrailed-mod`)

ソースからパッケージをビルドしたあと、以下の手順ですぐに新規 Mod プロジェクトを作成できます。

```powershell
# 1. 生成された NuGet パッケージからテンプレートをインストール
dotnet new install dist\nuget\OnRailed.Templates.0.1.0.nupkg

# 2. 新規 OnRailed Mod プロジェクトを作成
dotnet new onrailed-mod -n MyAwesomeMod --mod-id my_awesome_mod --mod-author YourName

# 3. ローカルの OnRailed.Api NuGet パッケージを使ってビルド
dotnet build MyAwesomeMod\MyAwesomeMod.csproj -c Release --source .\dist\nuget
```

ビルド出力（`MyAwesomeMod.dll`、`onrailed.mod.json`、`assets/`）を `<Unrailed>\mods\my_awesome_mod\` へ配置すれば読み込まれます。

### 1台PCマルチプレイ検証ツール (`OnRailed.Dev.LoopbackMp`)

Photon Cloud を使わず 1 台の PC 上で Host / Client を並べてマルチプレイ同期を検証するための開発者専用クライアント Mod を [`tools/OnRailed.Dev.LoopbackMp/`](tools/OnRailed.Dev.LoopbackMp/README.md) に同梱しています。コア本体や個別 Mod にループバック処理を残さず、必要なときだけ導入して使えます。

### ソースからのビルド＆パッケージ生成

**.NET SDK** が必要です（`Microsoft.NETFramework.ReferenceAssemblies` により `net452` をターゲットにビルドされます）。

```powershell
# 全プロジェクトの Release ビルド・テスト実行・dist/ への配布パッケージ生成
powershell -ExecutionPolicy Bypass -File scripts/package-release.ps1
```

`dist/` に生成される成果物:
- `dist/OnRailed-v0.1.0-win-x64.zip` — OnRailed 本体＋単体インストーラー
- `dist/OnRailed-v0.1.0-TimeRewindWagon-MP-Pack.zip` — マルチプレイテスト用 Mod 同梱パック
- `dist/mods/time_rewind_wagon-v0.1.0.zip` — サンプルカスタムワゴン Mod 単体
- `dist/nuget/OnRailed.Api.0.1.0.nupkg` — Mod 開発用 SDK NuGet パッケージ
- `dist/nuget/OnRailed.Templates.0.1.0.nupkg` — `dotnet new onrailed-mod` テンプレートパッケージ
- `dist/SHA256SUMS.txt` — 全成果物の SHA-256 チェックサム

---

## リポジトリ構成

```text
src/
  OnRailed.Api/           公開 Modding SDK（net452・XML ドキュメント付き）
  OnRailed.Bootstrap/     AppDomainManager ブートストラップ＆インメモリ捕捉
  OnRailed.Runtime/       Mod ローダー、SemVer 依存解決、EventBus、レジストリ、設定、同期
  OnRailed.GameBridge/    Harmony フック、FNA/FMOD/UI/ロビー/セーブ橋渡し、安全隔離
tools/
  OnRailed.Dev.LoopbackMp/  開発者向け 1台PC TCPループバック・マルチプレイ検証用 Mod＆ランチャー
  OnRailed.Installer/     外部 DLL 不要の単体 Windows インストーラー／検証ツール
  OnRailed.SymbolMapper/  アンカー駆動の難読化シンボルマッピング生成ツール
templates/
  OnRailed.Templates/     dotnet new onrailed-mod テンプレートパッケージ
mods/
  OnRailed.Mods.TimeRewindWagon/  マルチプレイ対応カスタムワゴン Mod 実装例
examples/                 最小 PoC および検証用サンプル Mod
tests/                    ランタイム単体テスト＆マルチプレイ NetSim 統合テスト
scripts/                  リリースビルド＆パッケージ生成スクリプト
docs/                     内部設計書・トラブルシューティングメモ
```

---

## ライセンス

- **OnRailed 本体・ツール（`src/`・`tools/`・`scripts/`）:** [GNU Lesser General Public License v2.1 以降（LGPL-2.1-or-later）](LICENSE) の下で公開されています。`OnRailed.Api.dll` を動的参照して制作する外部 Mod 側は任意のライセンスを選択できます。
- **サンプル・テンプレート（`examples/`・`templates/`・`mods/`）:** [MIT License](examples/LICENSE) の下で公開されています。
