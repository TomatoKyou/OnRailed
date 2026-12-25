# OnRailed — Unrailed! 包括的モッディングフレームワーク 技術調査・アーキテクチャ設計書（確定版 v2.2）

> [!IMPORTANT]
> 本設計書（v2.2）は、ローカルの **Unrailed!（初代 / Steam BuildID `13338815`, AppID `1016920`）** 実バイナリの逆コンパイル検証、実機 `CLR 4.0.30319.42000 (x64)` での Milestone 0〜3 実装・動作実証、および全レビュー指摘事項を反映し、さらに Milestone 5（バニラ列車・貨車改変およびアップグレード拡張 API）と Milestone 5.5（Low-Level Escape Hatch: `OnRailed.Api.LowLevel`）仕様を統合した確定版ブループリントです。

---

## 0. 命名規則統一表および PoC（Milestone 0）確定チェックリスト

### 0.1 `OnRailed` 統一命名規約

| 対象 | 統一名称・規約 | 具体例 |
| :--- | :--- | :--- |
| **フレームワーク正式名称** | **`OnRailed`**（PascalCase） | ドキュメント表記、UI表示、ソリューション名 `OnRailed.sln` |
| **C# ルート名前空間 / DLL名** | **`OnRailed.*`** | `OnRailed.Bootstrap.dll`, `OnRailed.Api.dll`, `OnRailed.Runtime.dll`, `OnRailed.GameBridge.dll`, `OnRailed.Diagnostics.dll` |
| **公開 SDK 名前空間階層** | **`OnRailed.Api`**（互換保証） / **`OnRailed.Api.LowLevel`**（Escape Hatch） | 高レベル API と自己責任・内部構造依存の低レベル API を名前空間とマニフェストフラグで明確分離 |
| **動的生成アセンブリ / 型名** | **`OnRailed.DynamicEntities`** / `OnRailed.Dynamic.*` | `OnRailed.Dynamic.Wagon__industrial_rails__laser_miner` |
| **予約名前空間（`ResourceId`）** | **`onrailed`**（フレームワーク用）/ **`unrailed`**（バニラ用） | `onrailed:missing_model`, `unrailed:box_wagon` |
| **ランタイムディレクトリ** | **`<GameRoot>\onrailed\`** および **`<GameRoot>\mods\`** | `onrailed\core\`, `onrailed\bindings\`, `onrailed\config\`, `onrailed\logs\` |
| **Modマニフェストファイル名** | **`onrailed.mod.json`** | `mods/<mod_id>/onrailed.mod.json`（依存キー `"onrailed": ">=0.1.0"`） |
| **セーブ/リプレイ サイドカー** | **`*.sav.onrailed.json`** / **`*.rep.onrailed.json`** | `slot1.sav.onrailed.json` |
| **Harmony インスタンス ID** | **`onrailed.bootstrap`** / **`onrailed.gamebridge`** / **`onrailed.mod.<mod_id>`** | `new Harmony("onrailed.bootstrap")`, Scoped Patch API 管理下の `onrailed.mod.<mod_id>` |

### 0.2 PoC（Milestone 0）着手前チェックリスト確定結果

| チェック項目 | 確定した設計仕様 |
| :--- | :--- |
| **1. `<probing>` 設定とDLL配置** | `UnrailedGame.exe.config` に `<probing privatePath="onrailed\core" />` を明記し、`OnRailed.Bootstrap.dll` を含む全コアDLLを `<GameRoot>\onrailed\core\` に集約する。`<GameRoot>` 直下への追加は `UnrailedGame.exe.config` 1ファイルのみ。 |
| **2. `"UnrailedPC"` 先行解決と `add_AssemblyResolve` 完全遮断** | `Assembly.Load(byte[])` Postfix で `UnrailedPC` の `Assembly` インスタンスを捕捉した**直後（`OnRailed.Runtime` / `GameBridge` / `mods/` を起動する前）**に、`Bootstrap` 側の `AssemblyResolve` ハンドラへ `"UnrailedPC" -> unrailedPcAssembly` を先行登録する（※`Load(byte[])` は `LoadNeither` コンテキストのため、`Load` コンテキストからの型解決に不可欠）。これにより、直後に `UnrailedObfuscator` が呼ぶ `AppDomain.add_AssemblyResolve` は Prefix で **`return false;`（登録自体を完全破棄）** しても100%安全に動作する。 |
| **3. `Assembly.Load(byte[])` 再入防止とワンショット解除** | `[ThreadStatic] bool _inLoadHook` と `volatile bool _unrailedCaptured` で再入・多重発火を厳密に防御し、`UnrailedPC` を1回捕捉した直後（`OnRailed.Runtime` 起動前）に **`_bootstrapHarmony.Unpatch(loadBytesMethod, HarmonyPatchType.All, "onrailed.bootstrap")` で `Assembly.Load(byte[])` のフック自体を完全に解除**する。 |
| **4. 外部ローダー非依存** | BepInEx 6 ランタイムへの依存は完全に持たず、`0Harmony.dll`（HarmonyX `2.10.2`）＋ `MonoMod` ＋ `Mono.Cecil`（`0.11.x`）直載せの軽量 `OnRailed` ローダーに一本化する。 |

---

## 1. 実機ゲームアーキテクチャの検証済み解析

### 1.1 インストール環境とプロセスの実態（検証済み）

| 項目 | 検証結果 | 根拠・確認手段 |
| :--- | :--- | :--- |
| **インストールパス** | `C:\Program Files (x86)\Steam\steamapps\common\Unrailed` | `appmanifest_1016920.acf` |
| **メイン実行ファイル** | `UnrailedGame.exe`（12,275,672 bytes / PE32+ `Amd64`, `ILOnly`） | PE/CLRヘッダ解析・稼働PID検査 |
| **.NET ランタイム** | **Microsoft .NET Framework 4.x Desktop CLR（x64）**（`v4.0.30319.42000`） | プロセス内 `MSCOREE.DLL`, `clr.dll`, `clrjit.dll`, `mscorlib.ni.dll` |
| **ターゲット TFM** | `.NETFramework,Version=v4.5.2`（`FNA.dll` は `v4.0`、`UnrailedCrashDumper.exe` は `v4.5` x86） | `TargetFrameworkAttribute` メタデータ |
| **実行環境（Mono有無）** | Windows版は **Mono不使用**（OS標準の64bit Desktop CLRで直接実行） | ロードモジュール一覧に `mono*.dll` 不在 |
| **ゲームエンジン** | **FNA `v20.1.0.0`**（XNA 4.0 互換フレームワーク、`FNA.dll` + `FNA.pdb` 同梱） | アセンブリ参照および `SDL2.dll`, `MojoShader.dll`, `FAudio.dll` |
| **グラフィックスバックエンド** | 既定は **OpenGL ES 3.0（ANGLE `libEGL.dll` / `libGLESv2.dll` → D3D11）**（`--force-opengl`, `--force-vulkan` 対応） | エントリポイント `k.kL.A` の環境変数設定およびロードDLL |
| **オーディオエンジン** | **FMOD Studio**（`windows/fmod.dll`, `libfmod.dll`, `libfmodstudio.dll`, `Content/sounds/Master Bank.bank`） | P/Invoke 定義（`B.Bt`, `c.cS`）およびロードDLL |
| **フォント描画** | FNA `SpriteFont`（`.xnb`）＋ ネイティブ **FreeType 6**（`windows/freetype6.dll` + `.otf`/`.ttf` 動的グリフ生成） | `k.kN` P/Invoke 定義および `L.Lg` |
| **ユーザーデータ保存先** | `%LOCALAPPDATA%\Daedalic Entertainment GmbH\Unrailed\GameState\AllPlayers\` | `k.kL` 逆コンパイルおよび実ディレクトリ確認 |

### 1.2 二層パッカー・難読化構造（検証済み）

ディスク上の `UnrailedGame.exe` はゲーム本体ではなく、**外殻パッカー（`UnrailedObfuscator`）と暗号化された内部本体アセンブリ（`UnrailedPC`）の二層構造**です。

```mermaid
flowchart LR
    Disk["UnrailedGame.exe (12.2 MB)<br/>Assembly: UnrailedObfuscator v1.0.0.0<br/>わずか4型 (A.A, A.a)"]
    Decrypt["A.a.A(string[] args)<br/>Base64デコード + 3パスPCG32復号<br/>(Seed = 13337)"]
    MemLoad["Assembly.Load(byte[] rawAssembly)<br/>4,572,160 bytes インメモリ展開<br/>(LoadNeither コンテキスト)"]
    Trap["AppDomain.AssemblyResolve += (s,e) => A<br/>※全未解決参照に無条件でAを返す罠"]
    Inner["Assembly: UnrailedPC v1.0.0.0<br/>EntryPoint: k.kL.A(string[])<br/>全2,900型 (識別子難読化済)"]

    Disk --> Decrypt --> MemLoad --> Trap --> Inner
```

1. **外殻（`UnrailedObfuscator v1.0.0.0`）**:
   - `A.A.A`（Base64文字列）をデコードし、`A.a.A(byte[])` にて3パスPCG32ストリーム暗号（定数 `6364136223846793005L`, シード `13337`）で復号して 4.57 MB のPEバイト列を取り出し、`Assembly.Load(rawAssembly)` でインメモリ展開後に `A.EntryPoint`（`k.kL.A`）を呼び出します。
   - **汚染された `AssemblyResolve`**: `Assembly.Load(byte[])` で読まれたアセンブリは CLR の `LoadNeither` コンテキストに配置されるため、外殻が `AppDomain.CurrentDomain.AssemblyResolve += (s, e) => A;` を登録していますが、要求アセンブリ名を判定せず無条件に `A`（`UnrailedPC`）を返すバグがあり、サテライトリソース（`*.resources`）や外部DLLプローブ時に `FileLoadException` を引き起こします。
2. **内部本体（`UnrailedPC v1.0.0.0`）**:
   - 全 **2,900 TypeDefinitions** を含む純粋なx64マネージドアセンブリ（`ILOnly`）です。
   - 名前空間・型名・メンバ名の連番リネーム（`A`〜`Q`, `a`〜`p`）のみで、**制御フロー難読化や文字列暗号化は一切なく**、平文のデバッグメニュー（`I.IF`）やJSON/UI列挙体（`GameEngine.GameMode`, `PropertyType`, `WoodType`, `NetworkPlayerState` 等）が不変アンカーとして残存しています。
   - `Unrailed.sym` / `Unrailed.sdb` はクラッシュ時に `UnrailedCrashDumper.exe` が `https://unrailed-online.com:8443/uploadCrashReport` へアップロードする開発元用シンボルファイルです。

### 1.3 アセット管理パイプラインの内部構造（検証済み）

1. **`Content/files.xnb`**: プレーンなUTF-8テキストファイル（改行区切りのファイル一覧）であり、`L.Lg.q()` が `StreamReader.ReadLine()` で読み込みます。
2. **`Content/meshes/models.xnb`**: XNA XNBではなく、`L.Lg.A(Action<hM>)` が `BinaryReader` で直接読む**独自バイナリアーカイブ**です。頂点構造体 `h.hU : IVertexType` は **`(Vector3 Position, Vector3 Normal, Color PackedRGBA)` の頂点カラー方式（UVテクスチャ不要）** であり、全モデルが `L.Lg` 内の辞書に `h.hM` として格納されます。
3. **`Content/sprites/info` + `tex_0..2.xnb`**: `tex_0..2.xnb` は標準 FNA `Texture2D` アトラス、`sprites/info` は独自バイナリ矩形索引であり、`L.Lg.Bsl`（`Dictionary<string, K.KH>`）に登録されます。
4. **`Content/Ui/*.ui.json`**: スタイルシート・マクロ・フォームイベントを備えた独自 JSON UI DSL です。

### 1.4 ECS・貨車・バイオーム・ネットワーク・セーブ内部実装（検証済み）

- **メインループとECS**: `I.In : Microsoft.Xna.Framework.Game`（60 FPS固定）とシングルトン `H.HR` の下で、ECSワールド `j.jh` がエンティティ基底 `j.jF`（空間オブジェクト `M.Mc` → 動的オブジェクト `n.nn` → 物理アクタ `o.oi` → 貨車 `P.PL` / 機関車 `p.ps : P.PL` / プレイヤー `P.PK` / 動物・敵・プロップアイテム `P.Pk`［コライダ `L.Ld`］、および静的タイル `n.nq`）とシステム `j.jH` を管理します。
- **トランスポート（`k.kq : i.iQ` / `PhotonBridge.dll`）**:
  - マルチプレイ通信は Photon Realtime（`PhotonBridge.dll` ラッパー `a.aP`）上に統一されています（`k.kq::J()` がルーム内 PeerId、`k.kq::c()` がホスト判定、`k.kq::L()` がルームピア一覧 `i.in` を返却）。
  - バニラが使用する Photon イベントコード（`i.iO : byte`）は **`100..102` および `120..126` の10個のみ**（`>= 210` は `255` JOIN / `254` LEAVE 等の内部ステータスイベント）であり、コード `126` は200,000 bytes超の自動分割・再結合チャネルです。
- **状態レプリケーション（`N.NB` / `i.iJ`）・リプレイ（`N.Nb`）・セーブ（`N.NA`）と `j.jc`**:
  - ネットワーク同期はロックステップではなく、**ホストワールド生成 ＋ 分散エンティティ所有権（`jF.DCT = counter * 50 + peerId % 50`）による状態タイムライン差分同期（`N.NB` / `i.iJ`）** です。
  - `j.jc` はインスタンスフィールドとして `BEb` (`Dictionary<ushort, Type>`)、`BEC` (`Dictionary<Type, ushort>`)、`BEc` (`Dictionary<Type, Func<jF>>`) の**厳密な1対1双方向辞書**を持ちます（バニラ246種・最大 `ushort` ID = `1214` のため `4096..65535` が完全空き領域）。`N.No`（マルチ `new NB(new jc())` / リプレイ `new Nb(new jc())`）および `N.NA.A(Stream, bool)`（セーブ読込 `new iJ(new jc(), false)`）が各自 `new jc()` を生成し、コンストラクタ内で `protected virtual void A()` → `private void B()` を順に呼び出します。
  - `i.iF.A<T>(ic)` はエンティティインスタンスごとの `LP<T>` / `Lq` スロットを生成し、`jF.F()` で初期化・`jF.A(ref iG)` で宣言順収集されます。

---

## 2. Modローダー設計と起動シーケンス

### 2.1 アーキテクチャ決定：`OnRailed` 専用軽量ローダー（`AppDomainManager` + `HarmonyX` + `Mono.Cecil`）

Unity向けの BepInEx 5（`mono.dll` 前提のため Desktop CLR で動作不能）および BepInEx 6 `NET.Framework`（公式が x86 固定ビルドかつディスク上の展開済みEXE前提の `NetPreloader` と外部ランチャー前提の `AssemblyFixes` を持つため構造不整合）は採用せず、**`UnrailedGame.exe.config` の `<appDomainManagerType>` から `0Harmony.dll`（HarmonyX `2.10.2`）・`MonoMod`・`Mono.Cecil` を直接駆動する `OnRailed.Bootstrap`** を採用します。

### 2.2 `UnrailedGame.exe.config` 仕様と厳密なブートシーケンス

`<GameRoot>\UnrailedGame.exe.config`（ゲームルート直下に新規追加する唯一のファイル）：

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <startup>
    <supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.5.2" />
  </startup>
  <runtime>
    <appDomainManagerAssembly value="OnRailed.Bootstrap, Version=0.1.0.0, Culture=neutral, PublicKeyToken=null" />
    <appDomainManagerType value="OnRailed.Bootstrap.OnRailedAppDomainManager" />
    <assemblyBinding xmlns="urn:schemas-microsoft-com:asm.v1">
      <probing privatePath="onrailed\core" />
    </assemblyBinding>
  </runtime>
</configuration>
```

```mermaid
sequenceDiagram
    participant Steam as Steam / OS Loader
    participant CLR as Desktop CLR x64 (clr.dll)
    participant Boot as OnRailedAppDomainManager<br/>(onrailed\core\OnRailed.Bootstrap.dll)
    participant Obf as UnrailedObfuscator<br/>(A.a.A)
    participant Core as OnRailed.Runtime & GameBridge
    participant Game as UnrailedPC (k.kL.A -> I.In)

    Steam->>CLR: UnrailedGame.exe 起動
    CLR->>CLR: UnrailedGame.exe.config 読込 (<probing privatePath="onrailed\core" />)
    CLR->>Boot: InitializeNewDomain() 実行 (A.a.A のJIT前)
    Boot->>Boot: 1. Bootstrap リゾルバ登録 (onrailed\core\*.dll + 後の "UnrailedPC" スロット)
    Boot->>Boot: 2. AppDomain.add_AssemblyResolve に HarmonyX Prefix 設置
    Boot->>Boot: 3. Assembly.Load(byte[]) に再入防止ガード付 Prefix + Postfix 設置
    CLR->>Obf: A.a.A(args) 実行開始
    Obf->>Obf: Base64 + PCG32 復号 -> byte[] rawAssembly
    Obf->>Boot: Assembly.Load(byte[]) Prefix 発火 (_inLoadHook = true で再入遮断)
    Boot->>Boot: Mono.Cecil でアセンブリ名 == "UnrailedPC" を確認 (必要に応じIL前処理)
    Boot-->>Obf: Assembly unrailedPc インメモリロード完了
    Obf->>Boot: Assembly.Load(byte[]) Postfix 発火
    Boot->>Boot: A. _unrailedCaptured = true & Harmony.Unpatch で Load(byte[]) フック即座解除
    Boot->>Boot: B. Bootstrap リゾルバに "UnrailedPC" -> unrailedPc を先行登録 (最優先!)
    Boot->>Core: C. OnRailed.Runtime & GameBridge 起動 -> mods/ 走査・依存解決<br/>-> 各Mod OnInitialize() -> Registry.Freeze() & Reflection.Emit 型生成<br/>-> GameBridge 集中パッチ適用 (CrashDumper送信遮断・j.jc.A() Postfix等)
    Obf->>Boot: AppDomain.CurrentDomain.AssemblyResolve += (s,e) => A 呼び出し
    Boot->>Boot: add_AssemblyResolve Prefix が "UnrailedObfuscator" 由来を検知し<br/>return false で登録自体を完全無視・破棄
    Obf->>Game: k.kL.A(args) -> new I.In().Run() 本編開始
```

#### ブートストラップ実装上の3つの重要不変条件（Invariants）

1. **`"UnrailedPC"` リゾルバ先行登録と `UnrailedObfuscator` ハンドラ完全破棄**:
   - `.NET Framework` では `Assembly.Load(byte[])` でロードされた `UnrailedPC` は `LoadNeither` コンテキストに属するため、そのままでは `OnRailed.GameBridge` や Mod が `UnrailedPC` の型を参照した瞬間に `FileNotFoundException` が発生します。
   - そのため、`Assembly.Load(byte[])` Postfix の**先頭（`OnRailed.Runtime` や `GameBridge` をロード・呼び出すより前）**で `Bootstrap` の `AssemblyResolve` ハンドラに `"UnrailedPC" -> __result` を登録します。これにより、`OnRailed` 起動中およびゲーム実行中の `"UnrailedPC"` 解決はすべて `Bootstrap` リゾルバが安全に担うため、その後に `A.a.A` が実行する `AppDomain.CurrentDomain.AssemblyResolve += (s, e) => A;` は `add_AssemblyResolve` Prefix で **`return false;`（登録を丸ごとキャンセル）** できます。
2. **`Assembly.Load(byte[])` フックの再入防止とワンショット `Unpatch`**:
   - `[ThreadStatic] private static bool _inLoadHook;` と `private static volatile bool _unrailedCaptured;` を設け、`Prefix` 内で `_unrailedCaptured || _inLoadHook` なら即スルーします。
   - `"UnrailedPC"` を1回捕捉した直後に `_unrailedCaptured = true;` を立てると同時に、**`_bootstrapHarmony.Unpatch(loadBytesMethod, HarmonyPatchType.All, "onrailed.bootstrap")`** を実行して `mscorlib` メソッドからパッチを完全撤去します。これにより、`OnRailed.Runtime` や Mod、シリアライザが内部で `Assembly.Load(byte[])` を呼んでも一切の誤爆や再入が起きません。
3. **`GameBridge` の2フェーズ遅延初期化とフェイルクローズ（M1〜M3 確定仕様）**:
   - `k.kL::A` によるネイティブDLL探索パスや FNA 環境変数の初期化より前に `UnrailedPC` の静的コンストラクタ（`.cctor`）が暴発するのを防ぐため、`Assembly.Load(byte[])` Postfix 時点（Phase 1）では `Mono.Cecil` 生PE解析に基づくシンボルバインドと必須安全隔離（CrashGuard / TelemetryGuard / SaveIsolation）および `k.kM::A`（GameBoot）Prefix のみを適用し、`k.kM::A` 突入時（Phase 2）に残りのフック設置と全 Mod の `OnInitialize` → `Registries.Freeze()` → `DynamicEntities` 生成 → `OnPostInitialize` を一括実行します。安全隔離や凍結・型生成に失敗した場合は無防備起動を許さず即座にプロセスを終了（Fail-Closed）します。

---

## 3. `OnRailed` 全体アーキテクチャ

### 3.1 4層クリーンアーキテクチャ

```mermaid
flowchart TD
    subgraph Tier3["Tier 3: サードパーティ Mod 群 (mods/<mod_id>/*.dll)"]
        ModA["IndustrialRails.dll<br/>(OnRailed.Api.dll のみ参照)"]
        ModB["CrystalBiome.dll<br/>(OnRailed.Api.dll のみ参照)"]
    end

    subgraph Tier2["Tier 2: 公開モッディング SDK (OnRailed.Api.dll / net452)"]
        API["OnRailed.Api (互換保証 高レベルSDK)<br/>IModEntrypoint / EventBus / Registry / Content / Modifiers / Config"]
        LowAPI["OnRailed.Api.LowLevel (オプトイン Escape Hatch)<br/>SymbolResolver / ScopedPatch / RawNet / RawSave / RenderInput"]
    end

    subgraph Tier1["Tier 1: OnRailed ランタイム & ゲーム統合層 (onrailed\core\)"]
        Runtime["OnRailed.Runtime.dll<br/>onrailed.mod.json解決・SemVer・Registry凍結・Config・Logger"]
        EmitGen["DynamicEntityTypeGenerator (System.Reflection.Emit)<br/>ResourceId ごとに一意な CLR 型を動的生成"]
        Bridge["OnRailed.GameBridge.dll<br/>SymbolResolver・集中HarmonyXフック・ModdedWagonProxyBase : P.PL"]
    end

    subgraph Tier0["Tier 0: ブートストラップ & パッチ基盤 (onrailed\core\)"]
        Boot["OnRailed.Bootstrap.dll<br/>(OnRailedAppDomainManager)"]
        LowLib["0Harmony.dll (2.10.2) + MonoMod.* + Mono.Cecil.dll (0.11.x)"]
    end

    subgraph Vanilla["バニラゲーム層 (インメモリ UnrailedPC)"]
        Game["UnrailedPC (I.In, H.HR, L.Lg, j.jc, N.NB, N.NA) + FNA.dll"]
    end

    ModA --> Tier2
    ModB --> Tier2
    Runtime --> Tier2
    Bridge --> Runtime
    Bridge --> EmitGen
    Bridge --> LowLib
    Bridge --> Game
    Boot --> LowLib
    Boot --> Runtime
    Boot --> Bridge
```

### 3.2 `j.jc` の 1対1 型辞書制約を解決する `System.Reflection.Emit` 動的サブクラス設計

1. **バニラ基底継承 ＋ プロキシインターフェース（`OnRailed.GameBridge` 内部）**:
   - バニラのエンティティ階層（貨車 `P.PL`、機関車 `p.ps`、アイテム/エンティティ `P.Pk`、静的タイル `n.nq`）はいずれも `public` かつ非 `sealed` で抽象メソッドを持たない（M3 実機検証済み）ため、動的型は各バニラ基底クラスを直接継承しつつ `IModdedEntityProxy` を実装し、仮想メソッド群を公開APIの `WagonBehavior` 等へ委譲します。
2. **`ResourceId` ごとの一意な動的 `sealed` サブクラスおよび厳密型ファクトリ生成（`Registry.Freeze()` 時）**:
   - `AssemblyBuilder.DefineDynamicAssembly("OnRailed.DynamicEntities", AssemblyBuilderAccess.Run)` にて、各複製可能コンテンツごとに `OnRailed.Dynamic.<Kind>__<ns>__<path>` 型を `TypeBuilder` で生成し、`DynamicMethod` で `BEc` 辞書が要求する厳密な `Func<j.jF>` デリゲートを構築します。
3. **`j.jc.A()` Postfix による一括注入とライブインスタンスのインプレース再同期**:
   - `j.jc` コンストラクタ内の `this.A()`（`this.B()` による逆引き辞書 `BEC` 構築の直前）に Harmony Postfix を1箇所当て、アクティブセッションの `(ushort netId, Type emittedType, Func<jF> factory)` を `4096..65535` 範囲で登録します。さらに生成済み `j.jc` インスタンスを弱参照（`WeakReference`）で追跡し、Photon Event `181` 受信時やセーブサイドカー読込時に `SessionIdMapping` が更新された際は既存 `j.jc` の `BEb`/`BEC`/`BEc` も即座にインプレース再同期します。

---

## 4. コンポーネント責務と依存関係

| アセンブリ（配置先） | 公開範囲 | 主な責務 | 依存先（単方向DAG） |
| :--- | :--- | :--- | :--- |
| **`OnRailed.Bootstrap.dll`**<br/>(`onrailed\core\`) | 内部専用 | `OnRailedAppDomainManager`、`onrailed\core` & `"UnrailedPC"` アセンブリ解決、`add_AssemblyResolve` 遮断、`Assembly.Load(byte[])` ワンショット捕捉＋即時 `Unpatch`、`OnRailed.Runtime` 起動 | `.NET 4.5.2 BCL`, `0Harmony`, `Mono.Cecil` |
| **`OnRailed.Api.dll`**<br/>(`onrailed\core\` & NuGet) | **公開SDK** | Modエントリポイント、イベントバス契約、`ResourceId`・Registry抽象、Content定義Builder、同期変数・通信チャネル契約、Config・Mod間連携契約。**ポリフィル不要・内部型依存ゼロ** | `.NET 4.5.2 BCL` のみ |
| **`OnRailed.Runtime.dll`**<br/>(`onrailed\core\`) | 内部コア | `mods/` 走査、`onrailed.mod.json` 解析、SemVer依存解決・トポロジカルソート、サーキットブレーカー付 EventBus、Registry凍結、JSON設定管理、構造化ロガー（`onrailed/logs/`） | `OnRailed.Api`, `Newtonsoft.Json` |
| **`OnRailed.GameBridge.dll`**<br/>(`onrailed\core\`) | 内部統合層 | アンカー駆動シンボル解決、集中 HarmonyX パッチ群、`Reflection.Emit` 動的エンティティ型生成器、`L.Lg` アセット注入、`j.jc` / Photon (`180..183`) 同期、`*.sav.onrailed.json` 管理、テレメトリ・ランキング隔離 | `OnRailed.Api`, `OnRailed.Runtime`, `0Harmony`, `UnrailedPC`, `FNA` |
| **`OnRailed.Diagnostics.dll`**<br/>(`onrailed\core\`) | 開発支援 | インゲームMod一覧UI、通信パケット・同期タイムラインインスペクタ、アセット/レジストリダンプ | `OnRailed.Api`, `OnRailed.Runtime` |

---

## 5. 公開モッディング API 設計（`OnRailed.Api` / `net452` ポリフィル不要設計）

> [!NOTE]
> `.NET Framework 4.5.2` 標準BCLに存在しない `IsExternalInit` や `RequiredMemberAttribute` 等のポリフィル型衝突（`CS0436`）を根絶するため、**`OnRailed.Api.dll` では `record`・`init`・`required` を一切使用せず**、標準 `readonly struct`・コンストラクタ必須引数・イミュータブル `Builder` パターンで統一します。

### 5.1 識別子とライフサイクル（`OnRailed.Api`）

```csharp
using System;

namespace OnRailed.Api
{
    public readonly struct ResourceId : IEquatable<ResourceId>, IComparable<ResourceId>
    {
        public string Namespace { get; }
        public string Path { get; }

        public ResourceId(string @namespace, string path)
        {
            Namespace = ValidateNamespace(@namespace);
            Path = ValidatePath(path);
        }

        public static ResourceId Parse(string fullId);
        public bool Equals(ResourceId other) =>
            string.Equals(Namespace, other.Namespace, StringComparison.Ordinal) &&
            string.Equals(Path, other.Path, StringComparison.Ordinal);
        public int CompareTo(ResourceId other)
        {
            int ns = string.CompareOrdinal(Namespace, other.Namespace);
            return ns != 0 ? ns : string.CompareOrdinal(Path, other.Path);
        }
        public override string ToString() => Namespace + ":" + Path;
    }

    public interface IModEntrypoint
    {
        void OnInitialize(IModContext context);
        void OnPostInitialize(IModPostContext context);
        void OnShutdown();
    }
}
```

### 5.2 コンテンツ定義・同期プロパティ API（`OnRailed.Api.Content`）

```csharp
using System;

namespace OnRailed.Api.Content
{
    public sealed class WagonDefinition
    {
        public ResourceId BaseModel { get; }
        public Float2 Footprint { get; }
        public int MaxLevel { get; }
        public WagonShopRule ShopRule { get; }
        public BotInteractionArchetype BotHint { get; }
        public Func<WagonBehavior> BehaviorFactory { get; }

        private WagonDefinition(Builder builder) { /* 不変コピー */ }

        public sealed class Builder
        {
            public Builder(ResourceId baseModel, Func<WagonBehavior> behaviorFactory) { /* 必須引数 */ }
            public Builder WithFootprint(float length, float width) { /* ... */ return this; }
            public Builder WithMaxLevel(int maxLevel) { /* ... */ return this; }
            public Builder WithShopRule(WagonShopRule rule) { /* ... */ return this; }
            public Builder WithBotArchetype(BotInteractionArchetype hint) { /* ... */ return this; }
            public WagonDefinition Build() => new WagonDefinition(this);
        }
    }

    public abstract class WagonBehavior
    {
        // バニラの i.iF / L.LP<T> に直結される同期変数
        protected ISyncedProperty<T> DefineSynced<T>(string key, T defaultValue) where T : struct;

        public virtual void OnAttached(IWagonInstance self, ITrain train) { }
        public virtual void OnTick(IWagonInstance self, IWorldContext world, GameTick tick) { }
        public virtual void OnPlayerInteract(IWagonInstance self, IPlayer player, IItemStack handItem) { }
        public virtual void OnLevelChanged(IWagonInstance self, int newLevel) { }
        public virtual void OnRenderParts(IWagonInstance self, IModelRenderer renderer) { }
    }
}
```

### 5.3 イベントバス・レジストリ・設定・Mod間API

- **EventBus（`OnRailed.Api.Events` / `context.Events`）**: `Subscribe<TEvent>(Action<TEvent> handler, EventPriority priority = EventPriority.Normal)`。列車速度計算、駅到達、ショップ生成、バイオーム選出、チャンク生成、ゲームオーバー判定（`ICancellableEvent`）、UI構築の各フックを提供し、Mod単位の例外隔離サーキットブレーカーで保護します。
- **Registries（`OnRailed.Api.Registries` / `context.Registries`）**: `Items`, `Wagons`, `Locomotives`, `Biomes`, `Entities`, `Tiles`, `GameModes`, `Weather`, `UiScreens`。全Modの `OnInitialize` 完了直後に `Freeze()` し、`Reflection.Emit` 動的型生成と `GameplaySchemaHash` 計算を完了します。
- **Configuration（`OnRailed.Api.Config` / `context.Config`）**: `Bind<T>(section, key, defaultValue, description, SyncPolicy.LocalOnly | SyncPolicy.HostEnforced)` により `mods/config/<mod_id>.json` へ保存し、リモート接続中の `HostEnforced` 上書き値はローカルディスク設定を汚染しないインメモリオーバーレイとして適用します。M4 で JSON UI DSL 経由のインゲーム設定画面を自動生成します。
- **Inter-Mod API（`context.Services`）**: `Publish<TApi>(TApi instance)` / `TryGet<TApi>(out TApi api)` による疎結合サービス連携を提供します。

### 5.4 バニラ列車・貨車の改変およびアップグレード拡張 API（M5 / `OnRailed.Api.Modifiers`）

カスタム貨車の追加だけでなく、既存のバニラ機関車・貨車（`unrailed:locomotive_*`, `unrailed:crafting_wagon`, `unrailed:storage_wagon`, `unrailed:dynamite_wagon` 等）の性能調整・上限解放・モジュール後付けを複数Mod間で衝突なく共存させる高レベルAPIを提供します。

#### 5.4.1 パラメータ改変（Modifier API）と決定論的競合解決

- **対象パラメータ**:
  - **機関車（Locomotive）**: 基本速度カーブ（距離・バイオーム進行度スケーリング）、編成重量減衰係数、過熱上昇速度・冷却効率、ブレーキ応答等。
  - **貨車（Wagon）**: クラフト/精錬/採掘速度、入力・出力ストレージ容量、水タンク/チャージ容量、効果半径、消費資源効率等。
- **ロード順に依存しない5段階の競合解決パイプライン**:
  複数Modが同一パラメータを改変した場合、以下の固定ステージ順で決定論的に合成し、ゼロ除算や負値・`NaN` を防ぐ安全クランプを強制適用します。
  1. **`BaseOverride`**: 基本値の置換（明示 `EventPriority` 順、同一優先度時は `ModId` の Ordinal 順で決定し競合警告をログ出力）。
  2. **`FlatAdd`**: 固定値の加算合算（$\text{val}_1 = \text{base} + \sum \Delta_{\text{flat}}$）。
  3. **`PercentAdd`**: 加算倍率の合算（$\text{val}_2 = \text{val}_1 \times (1 + \sum r_{\text{add}})$）。
  4. **`Multiply`**: 独立乗算の合算（$\text{val}_3 = \text{val}_2 \times \prod m_i$）。
  5. **`Clamp`**: パラメータ定義ごとの安全上下限ガード（`[MinAllowed, MaxAllowed]`）による最終サニタイズ。

```csharp
namespace OnRailed.Api.Modifiers
{
    public enum ModifierOp { BaseOverride = 0, FlatAdd = 1, PercentAdd = 2, Multiply = 3, Clamp = 4 }

    public interface IVanillaTrainModifierRegistry
    {
        // 静的ルール登録（OnInitialize 中に登録 -> Freeze 時に確定し GameplaySchemaHash に算入）
        void RegisterLocomotiveModifier(
            ResourceId targetLocomotiveId, // 例: ResourceId.Parse("unrailed:steam_engine") またはワイルドカード対象
            LocomotiveStat stat,           // SpeedCurveBase, OverheatRate, WeightPenaltyFactor 等
            ModifierOp operation,
            float value,
            EventPriority priority = EventPriority.Normal);

        void RegisterWagonModifier(
            ResourceId targetWagonId,      // 例: ResourceId.Parse("unrailed:crafting_wagon")
            WagonStat stat,                // CraftSpeed, StorageCapacity, TankCapacity, EffectRadius 等
            ModifierOp operation,
            float value,
            int? onlyAtLevel = null,
            EventPriority priority = EventPriority.Normal);
    }
}
```

#### 5.4.2 バニラ貨車のアップグレード拡張（Lv.4+ 上限解放・ショップ抽選・特殊モジュール後付け）

1. **レベル上限解放（Lv.4 以降）**:
   - バニラの Lv.1〜Lv.3 固定テーブルを超え、`IVanillaWagonUpgradeRegistry.RegisterTier(targetWagonId, level, UpgradeTierDefinition)` により Lv.4 以降の各レベルにおけるボルト価格式、パラメータ Modifier 群、外観追加パーツ/エフェクト定義を登録できます。
   - バニラコード内のレベル上限チェックや配列インデックス境界（`level > 3` で発生する `IndexOutOfRangeException` や `switch` フォールバック漏れ）は、`OnRailed.GameBridge` 側の集中パッチで一括保護・委譲します。
2. **ショップ抽選・陳列フック（`ShopGeneratingEvent` 拡張 / `IShopOfferModifier`）**:
   - 駅到達時のショップ生成処理において、Lv.4+ アップグレード枠の抽選重み・出現バイオーム条件・ボルト価格補正、および後述の「特殊モジュール」販売枠の注入を宣言的ルールまたはイベントハンドラから制御できます。
3. **特殊モジュール後付け機能（Wagon Attachment / Module Slot）**:
   - バニラ貨車およびカスタム貨車のインスタンスに対し、`ResourceId` で識別される拡張モジュール（例: `industrial_rails:auto_cooler_unit`, `industrial_rails:magnet_arm`）を後付け装着できるスロット機構を提供します。
   - 各モジュールは `WagonModuleDefinition` と `WagonModuleBehavior`（`OnAttached`, `OnTick`, `OnPlayerInteract`, `OnRenderAttachment`）および付随する `WagonStat` Modifier を持ち、バニラ貨車の既存ロジックを破壊せずに機能と見た目（サブメッシュ）を合成します。

#### 5.4.3 バニラ貨車インスタンスへの拡張データ紐づけ（M3 サイドカー & Photon 同期連携）

- バニラ貨車（`P.PL` 派生クラス）自体はバニラの `.sav` や `N.NB` ストリーム内に Mod 用の拡張フィールドを持たないため、フレームワーク側で **バニラ貨車インスタンス単位の拡張状態コンテナ（`IAttachedWagonState`）** を管理します。
- **個体識別キー**: 列車編成スロット番号（機関車 = `0`、連結順 `1..N`）および実行時エンティティ識別子（`DCT` / ショップ未連結貨車用の個体スロットキー）の二段マッピングで追跡し、貨車の並び替え・取り外し・破棄に追従します。
- **Photon 同期 & セーブ永続化**: バニラ貨車に適用された **Lv.4+ 拡張レベル・装着済みモジュール一覧（`ResourceId[]`）・モジュールごとの `DefineSynced<T>` 同期値** は、M3 の Photon Event `181..183` チャネルでホスト権威レプリケーションされ、セーブ/リプレイ時は `*.sav.onrailed.json` / `*.rep.onrailed.json` の `"vanillaTrainExtensions"` セクション（第10.1節参照）へ自動永続化されます。また、登録された Modifier・Lv.4+ ティア・モジュール定義スキーマはすべて `GameplaySchemaHash` の算出対象に含まれます。

---

### 5.5 Low-Level API（Escape Hatch / `OnRailed.Api.LowLevel`）（M5.5）

高レベル API（`OnRailed.Api.*`）の抽象化枠を超える高度なシステム改変・独自レンダリング・特殊通信を行う上級 Mod 向けに、M2〜M3 で構築した内部基盤を安全管理ゲート付きで開放する Escape Hatch 層を `OnRailed.Api.LowLevel` 名前空間に設けます。

#### 5.5.1 安全管理・互換性ポリシーとクラッシュログ切り分け

1. **名前空間分離と純粋 BCL 契約の維持**:
   - **`OnRailed.Api`（標準層）**: SemVer 2.0 に基づく後方互換性と、ゲーム本体更新時のバイナリ互換維持をフレームワークが保証します。
   - **`OnRailed.Api.LowLevel`（低レベル層）**: ゲーム内部の難読化構造や FNA 描画パイプラインの都合に依存するため、**Mod 作者の自己責任（ゲームアップデート時に Mod 側の追従が必要になる場合あり）** と位置づけます。なお `OnRailed.Api.dll` 自体の「`.NET Framework 4.5.2 BCL` のみ参照」原則は維持し、`System.Reflection`・`byte[]`・標準デリゲートを介して `OnRailed.GameBridge` の実体へ橋渡しします。
2. **`onrailed.mod.json` の `"usesLowLevelApi": true` オプトインゲート**:
   - マニフェストで `"usesLowLevelApi": true`（既定 `false`）を明示宣言した Mod のみが `context.TryGetLowLevel(out ILowLevelModContext lowLevel)` からインスタンスを取得できます（未宣言 Mod には `false` を返しアクセスを拒否）。
3. **クラッシュログ・診断バナーによる即座の切り分け**:
   - `"usesLowLevelApi": true` の Mod が1つでも有効なセッションでは、`latest.log` 起動ヘッダおよび未処理例外時の `crash-*.log` 冒頭に **`[LOW-LEVEL MODS ACTIVE: <mod_id@version, ...>]`** と「Scoped Patch API 経由で適用中の全ターゲットメソッド・パッチ種別一覧」「例外スタックトレース上の該当 Mod アセンブリ名」を自動出力し、フレームワーク起因か Low-Level Mod 起因かを一目で判別可能にします。

#### 5.5.2 開放する 6 つの Low-Level コンポーネント仕様

| コンポーネント | インターフェース | 主な機能と安全ガード |
| :--- | :--- | :--- |
| **1. SymbolResolver API** | `ILowLevelSymbolResolver` | M2 `SymbolMapper` が解決済みの論理キーから `Type` / `MethodBase` / `FieldInfo` を取得する参照口、および Mod 独自の文字列/ILシグネチャ条件から難読化シンボルを解決する **`ICustomSymbolAnchor` 登録口**（`.cctor` を発火させない読み取り専用メタデータ検査ビューを提供し、解決結果は `onrailed/bindings/<build_id>.mod.<mod_id>.json` にキャッシュ）。 |
| **2. Scoped Harmony / Patch API** | `ILowLevelPatchService` | Mod ごとに `onrailed.mod.<mod_id>` でスコープ管理される Prefix / Postfix / Transpiler / Finalizer 適用および一括解除口。同一メソッドへの競合パッチ順序を自動ログ記録し、**`OnRailed` の安全隔離フック（Crash / Telemetry / Save / Leaderboard / Lobby 隔離）に対する改変・無効化パッチは Fail-Closed で拒否**。 |
| **3. Raw Network Channel API** | `ILowLevelNetworkService` | M3 の Photon Event `182`（Reliable）/ `183`（Unreliable）基盤上で `ModId` 別に自動ルーティングされる低オーバーヘッドな任意 `byte[]` / `ArraySegment<byte>` 送受信口（ハンドシェイク検証済みピア限定、メインスレッド安全ディスパッチ、ペイロード上限ガード継承）。 |
| **4. Arbitrary Save / Sidecar API** | `ILowLevelSaveDataService` | 貨車やエンティティに紐づかない**ワールド（セーブスロット）／リプレイ単位の Mod 独自永続データ**（JSON またはバイナリチャンク）の読み書きフック。サイドカー内の `"modCustomData": { "<mod_id>": ... }` 名前空間に隔離保存され、アトミック書き込みとスロット削除連動を保証。 |
| **5. Raw FNA Render & Input Hooks** | `ILowLevelRenderInputService` | ワールド3D描画後・UI描画前・ポストプロセス段階での独自描画/シェーダーフック（`GraphicsDevice` ステート退避ガード付き）、およびフレーム入力ポーリング時のキーボード/マウス/ゲームパッド検査・`Consume()` 横取りフック。 |
| **6. Mod-to-Mod Interop API** | `ILowLevelInteropRegistry` | M2 の型付き `context.Services`（共有DLL参照方式）を補完し、共有アセンブリを持たない Mod 間でも `ResourceId` キーと標準デリゲート/辞書契約（または動的ダックタイピングプロキシ）で API を公開・参照できる疎結合サービスロケータ。 |

```csharp
namespace OnRailed.Api.LowLevel
{
    public interface ILowLevelModContext
    {
        ILowLevelSymbolResolver Symbols { get; }
        ILowLevelPatchService Patches { get; }
        ILowLevelNetworkService RawNetwork { get; }
        ILowLevelSaveDataService RawSaveData { get; }
        ILowLevelRenderInputService RenderInput { get; }
        ILowLevelInteropRegistry Interop { get; }
    }
}
```

---

## 6. マルチプレイヤー同期アーキテクチャ

### 6.1 Photon トランスポート拡張（予約 EventCode `180..183`）

バニラの `k.kq : i.iQ`（`PhotonBridge.dll`、バニラ使用コード `100..102`, `120..126`）と衝突しない `180..183` を `OnRailed` 専用チャネルとして予約します。

| EventCode | チャネル名 | 信頼性 | 用途 |
| :--- | :--- | :--- | :--- |
| **`180`** | `ONRAILED_HANDSHAKE` | Reliable | 入室時（`"both"` Mod一覧・SemVer・GameBuildId・`GameplaySchemaHash`）照合および不一致拒否 |
| **`181`** | `ONRAILED_REGISTRY_SYNC` | Reliable | ホスト権威の `ResourceId -> ushort` (`4096..65535`) マッピング表、`HostEnforced` 設定値、およびバニラ貨車拡張状態（M5）初期スナップショット配布 |
| **`182`** | `ONRAILED_CHANNEL_REL` | Reliable | `OnRailed.Api.Network` / `LowLevel.RawNetwork` の名前付き高信頼チャネルおよびバニラ貨車拡張状態の差分同期 |
| **`183`** | `ONRAILED_CHANNEL_UNREL` | Unreliable | `OnRailed.Api.Network` / `LowLevel.RawNetwork` の名前付き非信頼・低遅延メッセージチャネル |

### 6.2 ハッシュ検証の粒度分離（誤切断防止設計）

1. **切断強制対象：`GameplaySchemaHash`（`xxHash64`）**:
   - 有効な `environment: "both"` Mod のみを対象として、①凍結済みゲームプレイレジストリの正規化スキーマ（Ordinalソート済み `ResourceId` 一覧、基底カテゴリ、当たり判定サイズ、`DefineSynced<T>` の型と宣言順序、および M5 バニラ Modifier / Lv.4+ ティア / 後付けモジュール定義）、ならびに ②`assets/data/**/*.json`（レシピ・スポーン定義等のゲームプレイデータのみ。パス `/` 統一、BOM除去、LF正規化、Ordinalソート。Modルート自体のジャンクション配置は許容しつつ配下のリパースポイントは除外）から算出します。不一致時は理由と対象Mod一覧を通知して安全に切断します。
2. **切断対象外：表現アセット（`models/`, `textures/`, `sounds/`, `ui/`, `lang/`）および `client` 専用Mod**:
   - 個人の日本語翻訳改善（`lang/ja.json`）やテクスチャ・効果音の微調整、`UiScreens` のみを使う `environment: "client"` Mod ではマルチプレイから切断しません。
   - `.DS_Store`, `Thumbs.db`, `desktop.ini`, 先頭 `.` の隠しファイル, `*.tmp`, `*.bak`, `*.swp` はスキャナが常時除外します。

### 6.3 ロビー隔離・ハンドシェイク・動的 `j.jc` 同期

- `environment: "both"` または `"host"` のModが有効な場合のみ、Photonルーム識別子に `onrailed_modded` タグを付与してバニラ野良部屋・コンソールクロスプレイから隔離し、公式リーダーボード送信を自動遮断します（有効Modがすべて `"client"` のみの場合は Event `180` を含む独自通信フック自体を非アクティブ化し、バニラ部屋トラフィックに一切干渉しません）。
- 入室時の Event `180` ハンドシェイク（`HostPeerId` による送信元検証付き）通過後、ホストが Event `181` で `ResourceId -> ushort`（`4096..65535`）表およびバニラ列車拡張状態を配信し、全クライアントの `j.jc`（新規生成および既存ライブインスタンス）が同一IDで `OnRailed.Dynamic.*` 型をバインドすることで、`N.NB` のスナップショット・デルタ同期が透過的に動作します。拒否済みピアからの `< 210` ゲームプレイパケットは即座に破棄されます。

---

## 7. アセット読み込み・管理設計（`OnRailed.Api.Assets` / `OnRailed.GameBridge`）

ディスク上のバニラ `.xnb` ファイルを一切書き換えず、Modフォルダ内の標準ファイルをインメモリ変換して `L.Lg` に注入します（`.DS_Store`, `Thumbs.db`, `desktop.ini`, 隠しファイル等は常時除外）。

| アセット種別 | 配置ディレクトリ・形式 | `OnRailed.GameBridge` 内部変換・注入メカニズム | マルチハッシュ対象 |
| :--- | :--- | :--- | :---: |
| **ゲームプレイデータ定義** | `assets/data/*.json` | レシピ・スポーン重み等を正規化読込しレジストリへ反映 | **対象** (`GameplaySchemaHash`) |
| **3Dメッシュ・アニメ** | `assets/models/*.vox`, `*.obj`, `*.model.json` | 頂点 `(Position, Normal, Color)` を `h.hU` → `h.Kc` → `h.hl` → **`h.hM` に変換し `L.Lg` モデル辞書へ直接登録** | 対象外（ローカル存在検証のみ） |
| **2Dスプライト・UI画像** | `assets/textures/*.png`, `*.sprite.json` | `Texture2D.FromStream` で読み込み、小画像を**動的ランタイムアトラス**にパッキングして **`K.KH` を `L.Lg.Bsl` 辞書へ登録** | 対象外（ローカル存在検証のみ） |
| **オーディオ** | `assets/sounds/*.ogg`, `*.wav` (上級: `*.bank`) | `libfmod` Core API（`FMOD5_System_CreateSound`）経由でロードし、バニラの音量バス（`Music`/`Effects`/`Atmosphere`）に連動再生 | 対象外 |
| **UI DSL・多言語翻訳** | `assets/ui/*.ui.json`, `assets/lang/<locale>.json` | JSON UI パーサおよび文字列管理 `H.HU` のルックアップにフォールバック辞書としてマウント | 対象外（個人翻訳差替を許容） |

---

## 8. Modマニフェスト仕様（`onrailed.mod.json`）

```json
{
  "schemaVersion": 1,
  "id": "industrial_rails",
  "version": "1.2.0",
  "name": "Industrial Rails Expansion",
  "description": "レーザー採掘貨車、火山地帯サブバイオーム、新規資源チェーンを追加します。",
  "authors": ["AuthorName"],
  "license": "MIT",
  "environment": "both",
  "usesLowLevelApi": false,
  "entrypoints": {
    "main": [
      "IndustrialRails.IndustrialRailsMod, IndustrialRails.dll"
    ]
  },
  "depends": {
    "onrailed": ">=0.1.0 <1.0.0",
    "unrailed": ">=13338815"
  },
  "suggests": {
    "shared_energy_lib": "^2.0.0"
  },
  "breaks": {
    "legacy_wagon_hack": "*"
  },
  "assets": {
    "root": "assets",
    "overridesVanilla": false
  }
}
```

- **`id`**: `^[a-z][a-z0-9_]{1,62}$`（`onrailed` および `unrailed` は予約語）。
- **`environment`**: `"both"`（ホスト・クライアント双方必須、ゲームプレイレジストリ登録可、`GameplaySchemaHash`・Event `180`・サイドカー記録対象）、`"client"`（表現・`UiScreens` 専用、ゲームプレイレジストリ登録禁止でマルチ切断・ロビー隔離対象外）、`"host"`（バニラエンティティ/スキーマ範囲内のホスト権威ルール変更のみ。ロビー隔離対象だが新規ゲームプレイレジストリ登録は不可）。
- **`usesLowLevelApi`**（既定: `false`）: `true` を宣言した Mod にのみ `OnRailed.Api.LowLevel`（`ILowLevelModContext`）へのアクセスを許可し、起動ログおよびクラッシュレポートに Low-Level Mod 稼働バナーと適用パッチ監査情報を記録します（第5.5節参照）。

---

## 9. 推奨プロジェクト・リポジトリ構成と実行時ディレクトリ構造

### 9.1 `OnRailed` フレームワーク開発リポジトリ構成

```text
Unrailed-modding/
├── OnRailed.sln
├── Directory.Build.props                  # x64 設定一元管理 (OnRailed.Api は厳格な net452 / ポリフィル禁止)
├── docs/
│   └── unrailed_modding_framework_design.md # 本アーキテクチャ設計書 (v2.2)
├── src/
│   ├── OnRailed.Bootstrap/                # [Tier 0] OnRailedAppDomainManager, UnrailedPC先行解決 & ワンショット捕捉
│   ├── OnRailed.Api/                      # [Tier 2] 公開SDK (net452, record/required/init 不使用)
│   ├── OnRailed.Runtime/                  # [Tier 1] onrailed.mod.json解決, EventBus, Registry, Config, Logger
│   ├── OnRailed.GameBridge/               # [Tier 1] SymbolResolver, Reflection.Emit型生成, L.Lg/j.jc/Photon統合
│   └── OnRailed.Diagnostics/              # 組み込み開発支援・インスペクタ
├── tools/
│   ├── OnRailed.SymbolMapper/             # UnrailedPC アンカー駆動シンボルマップ生成CLI
│   └── OnRailed.Installer/                # UnrailedGame.exe.config & onrailed\core\ 導入・解除ツール
├── templates/
│   └── OnRailed.ModTemplate/              # `dotnet new onrailed-mod` テンプレート
├── examples/
│   ├── OnRailed.Examples.HelloWorld/
│   └── OnRailed.Examples.LaserMinerWagon/
└── tests/
    ├── OnRailed.Runtime.Tests/
    └── OnRailed.NetSim.Tests/
```

### 9.2 ゲームインストール先における実行時ディレクトリ構成

```text
<Steam>/steamapps/common/Unrailed/
├── UnrailedGame.exe                       # 【無改変】バニラ実行ファイル
├── UnrailedGame.exe.config                # 【OnRailed追加】<probing privatePath="onrailed\core" /> (削除で即バニラ復帰)
├── onrailed/
│   ├── core/                              # OnRailed.Bootstrap.dll, OnRailed.Api.dll, OnRailed.Runtime.dll,
│   │                                      # OnRailed.GameBridge.dll, OnRailed.Diagnostics.dll,
│   │                                      # 0Harmony.dll (2.10.2), MonoMod.RuntimeDetour.dll, MonoMod.Utils.dll, Mono.Cecil.dll
│   ├── bindings/                          # ゲームBuildID別の自動解決シンボルキャッシュ (13338815.json 等)
│   ├── config/                            # onrailed.core.json (フレームワーク自体・デバッグログ等の設定)
│   └── logs/                              # latest.log およびローテーション済みログ・ローカルクラッシュダンプ
└── mods/                                  # 【Mod配置ディレクトリ】
    ├── industrial_rails/
    │   ├── onrailed.mod.json
    │   ├── IndustrialRails.dll
    │   └── assets/
    │       ├── data/                      # ゲームプレイ定義JSON (GameplaySchemaHash 対象)
    │       ├── models/                    # 表現アセット (以下すべてハッシュ切断対象外)
    │       ├── textures/
    │       ├── sounds/
    │       ├── ui/
    │       └── lang/
    └── config/                            # 各Modのユーザー設定 (<mod_id>.json)
```

---

## 10. セーブデータ・リプレイ互換性とバージョニング戦略

### 10.1 セーブ（`N.NA`）・リプレイ（`N.Nb`）のサイドカーメタデータ方式（`*.sav.onrailed.json`）

1. **保存先の完全分離**: Mod有効時は保存ディレクトリを `%LOCALAPPDATA%\Daedalic Entertainment GmbH\Unrailed\GameState\Modded\AllPlayers\` にリダイレクトし、バニラのセーブスロット破損を防止します。
2. **サイドカーファイル（`<slot>.sav.onrailed.json` / `<replay>.rep.onrailed.json`）**:
   - バニラの `.sav` / `.rep` 本体には1バイトも手を加えず、`environment: "both"` の Mod が有効なセッションでのみ同名の `.onrailed.json` をアトミック書き込みで併設します（`"both"` Mod を外して同一スロットを上書き保存した場合は古いサイドカーを自動削除し、残留による誤ブロックを防止します）。
   - カスタムエンティティ/バイオームの動的ID表に加え、**バニラ貨車インスタンスへの拡張データ紐づけ（M5: Lv.4+ 拡張レベル・後付けモジュール・同期変数）** および **ワールド単位の Mod 独自永続データ（M5.5: `ILowLevelSaveDataService`）** を同一サイドカー内で後方互換（v1 読込互換維持）を保って格納します。
   ```json
   {
     "schemaVersion": 2,
     "onRailedVersion": "0.1.0",
     "gameBuildId": "13338815",
     "mods": [
       { "id": "industrial_rails", "version": "1.2.0" }
     ],
     "entityTypeMap": {
       "4096": "industrial_rails:laser_miner_wagon",
       "4097": "industrial_rails:drill_wagon"
     },
     "biomeIdMap": {
       "100": "industrial_rails:volcanic_ridge"
     },
     "vanillaTrainExtensions": {
       "carriages": [
         {
           "carriageIndex": 1,
           "vanillaType": "unrailed:crafting_wagon",
           "extendedLevel": 5,
           "attachedModules": [
             "industrial_rails:auto_cooler_unit"
           ],
           "syncedProperties": {
             "industrial_rails:overclock_charge": 0.85
           }
         }
       ]
     },
     "modCustomData": {
       "industrial_rails": {
         "globalResearchTier": 3
       }
     }
   }
   ```
3. **ロード時のID再バインドと安全中断**:
   - ワールドセーブ（`.sav`）は `SessionLoader` のワールド構築直前（`N.No::c()`、`new j.jc()` 生成前）に一本化して検証し、不足Modや破損サイドカーがあれば `SessionLoader` ステートマシンを安全停止してメインメニュー復帰＋「Save Incompatible」ポップアップを表示（`SaveLoadAbortedEvent` 発火）します。リプレイ（`.rep`）はストリームオープン時（`N.NA::A(string)`）に検証・再バインドします。
   - 必要Modが揃っていれば当時の `ushort` ID マッピングとバニラ貨車拡張状態・Mod独自データを復元し、新規追加Modには `maxSavedUshort + 1` 以降を採番してから `j.jc` 辞書（および接続中クライアントへの Event `181` 再配信）へ反映します。

### 10.2 ゲーム本体アップデートへの追従（アンカー駆動シンボル解決）

- `Microsoft.Xna.Framework.Game` 派生型（`I.In`）、`"Content/meshes/models.xnb"` 参照型（`L.Lg`）、`"Add Box wagon"` デバッグメニュー（`I.IF` → 全貨車型・`P.PL`・`m.mF`・`N.NV`）、`"NetworkReplication: Disposed stateTimeline"`（`N.NB` → `j.jc`）、`[DllImport("PhotonBridge")]`（`a.aP` → `k.kq`）等の不変アンカーから難読化シンボルを自動解決し、`onrailed/bindings/<build_id>.json` に出力します。
- `OnRailed.Api.dll` は SemVer 2.0 で厳格管理され、ゲーム更新時も `OnRailed.GameBridge` / `bindings` の更新のみで既存Modのバイナリ互換性を維持します。

---

## 11. 主要な技術リスクと緩和策

| リスク項目 | 深刻度 | 緩和・解決策 |
| :--- | :---: | :--- |
| **1. バニラマッチメイキング・公式ランキング・クラッシュサーバー汚染** | **最高** | Tier 0/1 で ①`UnrailedCrashDumper` 起動・送信の完全遮断（`onrailed/logs/` ローカル出力化）、②Photonルーム識別子の `onrailed_modded` 分離とクロスプレイ無効化、③公式リーダーボード送信API遮断を強制適用する。 |
| **2. `H.HH`（貨車種別enum）や `h.hc`（バイオームenum）の `switch` 分岐箇所** | **高** | 静的ILスキャンで `H.HH` / `h.hc` / `WoodType` を参照する全メソッドを洗い出し、未知の拡張ID値に対してカスタム定義へフォールバックする集中 Harmony パッチを `OnRailed.GameBridge` に集約する。 |
| **3. 相棒Bot AI のカスタム貨車に対する行動破綻** | **中** | `WagonDefinition.Builder.WithBotArchetype(...)` により、既存のBot行動類型へのマッピングを提供する。 |
| **4. FMOD Studio サウンドバンク競合** | **低** | 一般Mod向けには `libfmod` Core API による単体 `.ogg`/`.wav` 直接再生を標準提供する。 |

---

## 12. 開発ロードマップとマイルストーン

1. **Milestone 0 — `OnRailed.Bootstrap` & 最小 PoC 実機検証［完了］**: `UnrailedGame.exe.config` + `onrailed\core\OnRailed.Bootstrap.dll` によるインメモリ `UnrailedPC` ワンショット捕捉・先行リゾルバ登録・`add_AssemblyResolve` 完全遮断・最小テストMod読込と実ゲームフックの検証。
2. **Milestone 1 — `OnRailed.Runtime` & 安全隔離基盤［完了］**: `onrailed.mod.json` ローダー、SemVer依存解決、構造化ロガー、Config管理、2フェーズ Fail-Closed 初期化、クラッシュ送信遮断・セーブ保存先分離・ロビー/ランキング隔離。
3. **Milestone 2 — `OnRailed.SymbolMapper` & Lifecycle / EventBus［完了］**: アンカー駆動シンボル解決ツールと実行時バインダ、ライフサイクル、ロックフリー・サーキットブレーカー付きイベントバス、`context.Services` 連携基盤。
4. **Milestone 3 — Registry・`Reflection.Emit` 動的型生成・Photonマルチ同期［完了］**: `ResourceId` レジストリ凍結、`OnRailed.DynamicEntities` 型生成と `j.jc.A()` Postfix（ライブ再同期対応）、Photon Event `180..183` ハンドシェイク（`GameplaySchemaHash`・メインスレッドディスパッチ）、`*.sav.onrailed.json` / `*.rep.onrailed.json` サイドカー永続化。
5. **Milestone 4 — アセット & UI パイプライン［完了］**: `.vox`/`.obj` → `h.hM` 注入、`.png` 動的アトラス → `L.Lg.Bsl` 注入、`libfmod` 音声再生、多言語 `H.HU` 統合、JSON UI DSL フックとMod設定UI自動生成。
6. **Milestone 5 — Content API 群およびバニラ列車・貨車改変／アップグレード拡張 API［完了］**: カスタム貨車・アイテム・エンティティ・バイオーム・ゲームモード振る舞いAPIに加え、バニラ機関車・貨車パラメータの競合解決付き Modifier API、Lv.4+ レベル上限解放・ショップ抽選フック・特殊モジュール後付け機能、およびバニラ貨車インスタンス拡張データの Photon/サイドカー同期（第5.4節）とサンプルMod群。
7. **Milestone 5.5（M5 併設） — Low-Level API（Escape Hatch / `OnRailed.Api.LowLevel`）［完了］**: `"usesLowLevelApi": true` オプトイン管理・クラッシュログ切り分け機構の下での SymbolResolver（独自アンカー登録）、Scoped Harmony Patch、Raw Network Channel、Arbitrary Save Sidecar、Raw FNA Render & Input Hooks、および疎結合 Mod-to-Mod Interop API（第5.5節）。
8. **Milestone 6 — SDK・テンプレート・インストーラ整備［完了］**: `OnRailed.Api` NuGetパッケージ、`dotnet new onrailed-mod` テンプレート、`OnRailed.Installer`、README・配布パッケージ公開。

---

## 13. 最小 Proof-of-Concept（Milestone 0）確定実装・検証仕様

### 13.1 `OnRailed.Bootstrap` コアフック実装仕様（不変条件組込済み）

```csharp
// OnRailed.Bootstrap における捕捉・解決・ワンショット解除の基準構造
internal static class BootstrapHooks
{
    [ThreadStatic] private static bool _inLoadHook;
    [ThreadStatic] private static bool _currentCallIsUnrailedPc;
    private static volatile bool _unrailedCaptured;
    private static volatile Assembly _unrailedPcAssembly;
    private static Harmony _harmony;
    private static MethodInfo _loadBytesMethod;

    internal static Assembly ResolveCoreOrGame(object sender, ResolveEventArgs args)
    {
        string simpleName = new AssemblyName(args.Name).Name;
        // 1. UnrailedPC の先行解決（LoadNeither コンテキスト対策）
        if (string.Equals(simpleName, "UnrailedPC", StringComparison.Ordinal))
            return _unrailedPcAssembly;

        // 2. onrailed\core\ 配下アセンブリの解決
        string candidate = Path.Combine(CoreDir, simpleName + ".dll");
        return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
    }

    // AppDomain.add_AssemblyResolve Prefix
    private static bool OnAddAssemblyResolvePrefix(ResolveEventHandler value)
    {
        string declAsm = value?.Method.DeclaringType?.Assembly.GetName().Name;
        if (string.Equals(declAsm, "UnrailedObfuscator", StringComparison.Ordinal))
        {
            // Bootstrap リゾルバ側で "UnrailedPC" を既に解決可能なため丸ごと無視・破棄
            BootstrapLog.Info("Suppressed poisoned AssemblyResolve from UnrailedObfuscator.");
            return false;
        }
        return true;
    }

    // Assembly.Load(byte[]) Prefix
    private static void OnAssemblyLoadBytesPrefix(ref byte[] rawAssembly)
    {
        _currentCallIsUnrailedPc = false;
        if (_unrailedCaptured || _inLoadHook || rawAssembly == null) return;

        _inLoadHook = true;
        try
        {
            using (var ms = new MemoryStream(rawAssembly, writable: false))
            using (var asmDef = Mono.Cecil.AssemblyDefinition.ReadAssembly(ms))
            {
                if (string.Equals(asmDef.Name.Name, "UnrailedPC", StringComparison.Ordinal))
                {
                    _currentCallIsUnrailedPc = true;
                    BootstrapLog.Info("Detected in-memory UnrailedPC (" + asmDef.MainModule.Types.Count + " types).");
                }
            }
        }
        finally
        {
            _inLoadHook = false;
        }
    }

    // Assembly.Load(byte[]) Postfix
    private static void OnAssemblyLoadBytesPostfix(Assembly __result)
    {
        if (!_currentCallIsUnrailedPc || _unrailedCaptured || __result == null) return;
        _currentCallIsUnrailedPc = false;
        _unrailedCaptured = true;

        // Step A: Bootstrap リゾルバへ "UnrailedPC" を最優先で先行登録
        _unrailedPcAssembly = __result;

        // Step B: Assembly.Load(byte[]) のフック自体を即座に完全解除（以後の再入・誤爆ゼロ）
        _harmony.Unpatch(_loadBytesMethod, HarmonyPatchType.All, "onrailed.bootstrap");

        // Step C: UnrailedPC が解決可能になった状態で OnRailed Runtime / PoC Mod を起動
        OnRailedKernel.Boot(__result);
    }
}
```

### 13.2 PoC 完了判定基準（Acceptance Criteria）

- [ ] `<GameRoot>\UnrailedGame.exe.config` と `<GameRoot>\onrailed\core\`・`<GameRoot>\mods\poc_hello\` の配置のみで、Steam / `UnrailedGame.exe` からエラーなく起動すること。
- [ ] `onrailed\logs\poc.log` に ①`InitializeNewDomain` 発火、②`Mono.Cecil` によるインメモリ `UnrailedPC`（2,900型）検出、③`UnrailedPC` リゾルバ先行登録と `Assembly.Load(byte[])` の `Unpatch` 完了、④`UnrailedObfuscator` の `add_AssemblyResolve` 完全遮断（`return false`）、⑤テストModからの `g.gS.E()` バージョン文字列取得および `I.In.LoadContent` Postfix 発火がすべて記録されること。
- [ ] ゲームウィンドウのタイトルが `"Unrailed! [OnRailed PoC Verified]"` となり、通常通りメインメニューが描画・操作できること。
- [ ] `UnrailedGame.exe.config` を削除（またはリネーム）するだけで100%純粋なバニラ起動に戻ること。
