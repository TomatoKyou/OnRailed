# OnRailed High-Level World & Combat API 調査・実装案（適用前ドラフト）

- **対象プロジェクト**: `TomatoKyou/OnRailed` (`C:\Users\TomatoKurui\Documents\Unrailed-modding`)
- **検証済みゲームビルド**: Steam AppID `1016920` / BuildID `13338815` (`SHA256: 59250B54F4D95C6276C6FD2A73A3107121C252F163FBE4C7E83470B128DB8571`)
- **参照デコンパイル基盤**: `C:\Users\TomatoKurui\Documents\Unrailed-decompiled\13338815\`（[`INDEX.md`](file:///C:/Users/TomatoKurui/Documents/Unrailed-decompiled/13338815/INDEX.md) / `symbol-map.json`）
- **ステータス**: **実装前レビュー案（`src/` 未変更）**

---

## 1. 背景と目的

レーザー車両（および今後の戦闘・採掘・環境操作系MOD）を安全かつマルチプレイ対応で実装するため、**タイル破壊・積雪除去・生物（動物/敵）ダメージ＆撃破・プレイヤー撃破・レイ/線分クエリ・水バケツ消費演出**を `OnRailed.Api` の高レベルAPIとして整備する。

本ドキュメントでは以下をまとめる：
1. BuildID `13338815` のIL解析で確定した内部仕様とMP同期・権限ルール
2. 既存 `OnRailed.GameBridge` に潜んでいたバグ・不足箇所の監査結果
3. `OnRailed.Api` / `OnRailed.GameBridge` / `SymbolMapper` の具体的な実装設計案
4. レーザー車両MODにおける「高レベルAPIで完結する部分」と「低レベル拡張が必要な部分」の境界

---

## 2. IL解析で確定したゲーム内部仕様（BuildID 13338815）

### 2.1 資源タイル（木 `P.PS` / 岩 `P.PO`）
- どちらも `o.oi`（`PhysicsActorBase`）を継承。
- **`P.PS` (`TreeEntity`)**:
  - `cpz` (`int`): 現在の被弾回数（`Lq cpX` でMP同期）。`DDE => cpz > hj.aTY[hj.Type.Mine]` で枯渇判定。
  - `c(int)`: ヒット数更新 + `LD` 破片生成 + `"sfx_axe_wood"` / `"sfx_wood_debris"` 再生 + `cpX.A(this)` で同期。
  - `Bi()`: 1ヒット加算（最終ヒットで `BI()` を呼ぶ）。
  - `BI()`: 即時破壊。木材ドロップ `new oN(oN.A.cPM, cQA)` 生成、`(DCW as Is).a(null)` でタイル占有解除、`c(max + 1)`、`F(false)`。
  - `B(NV)`: `!DDE` なら `BI()` を実行。
- **`P.PO` (`RockEntity`)**:
  - `cPy` (`int`): 現在の被弾回数（`Lq cPx` でMP同期）。`DDc` で枯渇判定。
  - `Bi()`: 1ヒット加算。
  - `D(bool spawnDrop = true)`: 即時破壊。`spawnDrop` が `true` なら鉄ドロップ `new oN(oN.A.cPm)` 生成、`(DCW as Is).a(null)` でタイル占有解除、`F(false)`。
  - `B(NV)`: `!DDc` なら `D(true)` を実行。

### 2.2 積雪・宇宙塵（`N.NW` / `N.Nv`）
- **`N.NW` (`TileCellBase`)**:
  - `CPR = 4`（最大積雪レイヤー数）、`CPr = 0.14f`、`CPS`（現在レイヤー数 `0..4`）、`DCY => CPS * 0.14f`。
  - `aJ()` が `CPS` を返し、`aV()` が1層減算。
- **`N.Nv` (`TileBreakEffect : jF, lx, jg`)**:
  - MP同期される1ショットエフェクト。コンストラクタ `Nv(KF coord, bool clearAll)`。
  - `clearAll == false`: 1層だけ `nW.aV()` を呼び `LD` パーティクル生成。
  - `clearAll == true`: `Lg.Bsh[6]` でティントしつつループで全残存レイヤーを `nW.aV()` で一掃。

### 2.3 生物・敵・NPC（`P.Pk` / `m.mE` / `HF` / `Hf`）
- **`P.Pk` (`CreatureBase : oi, HG, lZ, jg, JX`)**:
  - **動物と敵の両方の共通基底クラス**（※ `13338815.json` で `ItemPropBase` と誤ラベルされていたクラス）。
  - `cOu` (`int` HP、デフォルト8、`p.pE` Creepは3、MP同期は `Lq cOo`)、`DDb => cOu <= 0`。
  - `c(int)`: HP設定 + `LD` 破片 + `"sfx_enemy_debris"`（HP 0時）または `"sfx_tool_hit_enemy"`（HP > 0時）+ `cOo.A(this)`。
  - `aZ()`: `c(cOu - 1)`（1ダメージ）。
  - `B(NV)` -> `virtual c(NV)`: `F(false)` による即時消滅（撃破）。
- **`m.mE` (`CreatureHitEffect : jF, lx, jg`)**:
  - MP同期1ショットエフェクト `mE(Pk target, nn attacker)`。`CgT.aZ()` を実行し、撃破時に `StatisticsType.KilledAnimals`（`HF`実装時）および `StatisticsType.KilledSnowmans`（`Hf`実装かつ `.a()` 真）を記録。
- **全 `P.Pk` サブクラス（17種）＋ `o.oH` の完全分類（IL検証済み）**:
  - **Animal（11種）**:
    - `HF` 実装: `p.pd` (フグ), `p.pI` (ラクダ), `p.pi` (ウシ), `Q.Ql` (セイウチ), `p.pJ` (アヒル/雪だるま), `p.pj` (フラミンゴ/雪だるま), `p.pk` (ペンギン/雪だるま), `o.oH` (鳥/UFO/魚・`nn`直継承)
    - `HF` 非実装: `p.pL` (ヤギ/ヒツジ), `p.pl` (ヒツジ), `p.pN` (リス)
  - **Enemy（6種）**:
    - `p.pE` (Creep, HP=3), `p.pe` (Ghost), `p.pK` (Ghost変種), `p.pG` (Bandit), `p.ph` (Blob), `p.pt` (Yeti)
  - **Friendly NPC / Special（3種・攻撃対象外）**:
    - `p.pM` (Sheriff), `p.pm` (Shop/Music Robot), `p.pf` (Supply Plane)

### 2.4 プレイヤー撃破とMP権限の注意点（`P.PK` / `m.mU`）
- **`P.PK.B(NV)` (`p/PK.cs#L4311`)**:
  ```csharp
  public override bool B(NV P_0)
  {
      if (!BP() && DCP)
      {
          a(P_0);
          return true;
      }
      return false;
  }
  ```
  - `BP()` は `!Dcq`（すでに死亡/リスポーン待機中なら `true`）。
  - **`DCP` ガード（最重要）**: `P.PK.B(NV)` は**そのプレイヤーの所有ピア（ローカルプレイヤーまたはホスト管理ボット）でしか実行されない**。
  - ホストが別クライアントの `P.PK` に対して直接 `B(NV)` を呼んでも `DCP == false` で無視される。
  - バニラ爆発 `m.mU` が全員に効くのは、`m.mU` 自体が `jF, lx, jg` として全ピアに同期され、各ピア上で自分の `DCP == true` なプレイヤーに `B(NV)` を叩いているため。
- **`P.PK.a(NV P_0, bool silent = false)` (`p/PK.cs#L4345`)**:
  - `StatisticsType.Deaths` 加算、安全なリスポーン座標への退避、`"sfx_enemy_debris"` 再生、手持ちアイテムドロップを実行。

### 2.5 水バケツ（`P.Pr`）
- `Bg()` が `cpM`（満水フラグ）を返し、`D(bool filled)` がモデル切替（`BucketWater` ⇔ `Bucket`）＋ `Lq cpI` によるMP同期を行う。
- `BH()` が `"sfx_bucket_use"` を再生。
- 既存の `IItemStack` に `IsWaterBucket`, `IsWaterBucketFilled`, `TrySetWaterBucketFilled(bool)` は実装済みだが、使用効果音再生と「水消費」の1アクション化が未整備。

---

## 3. 既存 `OnRailed.GameBridge` の監査で発覚したバグ・不足点

1. **`GameWorldContextWrapper.ClassifyEntityKind` の誤分類バグ**:
   - 現行は `tn == "pJ" || tn == "Pj" || tn == "pK"` / `tn == "pE" || tn == "pe" || tn == "pF"` を文字列ハードコードしている。
   - 致命的バグ:
     - `p.pF` は **`DynamiteWagonFast`（車両）** であり敵ではない。
     - `p.pK` は **Ghost変種（敵）** なのに動物扱いされている。
     - `Bandit (pG)`, `Blob (ph)`, `Yeti (pt)`, `Camel (pI)`, `Cow (pi)`, `Walrus (Ql)`, `Goat/Sheep (pL/pl)`, `Squirrel (pN)`, `Pufferfish (pd)`, `Flamingo (pj)`, `Penguin (pk)` がすべて取りこぼされている。
2. **`HarvestResourceTileImmediate` の木（`spawnDrop: false`）不完全破壊バグ**:
   - `TreeEntity` で `spawnDrop == false` の場合、直接 `DestroyEntity` を呼ぶだけで `(DCW as Is).a(null)` によるタイル占有解除・`cpz`更新・破片/SFX再生を行わないため、見えない当たり判定が残るリスクがある。
3. **`ClearSnowAt` が1層しか消せない**:
   - `new Nv(kf, false)` 固定のため、積雪最大4層を一掃したい場合（レーザー等）に4回呼ぶ必要があり、`ITileInfo` にも現在層数 `SnowLayers` がない。
4. **`TriggerExplosion` が動物を無視する**:
   - `WorldEntityKind.Enemy` と `CustomEntity` しか `Destroy()` せず動物を飛ばす一方、`new mU(...)` でプレイヤーは巻き込む非対称な実装になっている。

---

## 4. 提案する高レベルAPI設計（`OnRailed.Api`）

既存のバイナリ互換性を保ちつつ（破壊的変更なし・メンバー追加中心）、以下を追加する。

### 4.1 `ITileInfo`（`src/OnRailed.Api/Content/RuntimeEntities.cs`）
```csharp
public interface ITileInfo
{
    // 既存プロパティ維持 ...
    /// <summary>Gets the current snow/dust layer count (0..4).</summary>
    int SnowLayers { get; }
}
```

### 4.2 `IWorldEntity`（`src/OnRailed.Api/Content/RuntimeEntities.cs`）
```csharp
public interface IWorldEntity
{
    // 既存プロパティ維持 ...
    /// <summary>Gets the current hit points for creature entities, or -1 if not applicable.</summary>
    int HitPoints { get; }

    /// <summary>Gets whether this entity is dead or depleted.</summary>
    bool IsDead { get; }

    /// <summary>
    /// Applies damage to a creature entity (animal or enemy) with native debris, SFX, and MP sync.
    /// Returns false if the entity is not damageable or already dead.
    /// </summary>
    bool TryDamage(int amount = 1);

    /// <summary>
    /// Kills/destroys a creature entity immediately with native debris/SFX and MP sync.
    /// </summary>
    bool TryKill();
}
```
※ 既存の `WorldEntityKind` に `Npc` を追加する案も検討（Sheriff / ShopRobot / SupplyPlane を `Other` と分離し、誤爆防止）。

### 4.3 `IPlayer`（`src/OnRailed.Api/Content/RuntimeEntities.cs`）
```csharp
public interface IPlayer
{
    // 既存プロパティ維持 ...
    /// <summary>Gets whether the player is currently dead or waiting to respawn.</summary>
    bool IsDead { get; }

    /// <summary>
    /// Kills this player using the native death/respawn routine.
    /// In multiplayer, automatically relays the kill request to the owning peer if called from the host/another peer.
    /// </summary>
    bool TryKill();
}
```

### 4.4 `IItemStack`（`src/OnRailed.Api/Content/RuntimeEntities.cs`）
```csharp
public interface IItemStack
{
    // 既存プロパティ維持 ...
    /// <summary>
    /// Consumes water from a filled water bucket (sets empty, syncs in MP, optionally plays bucket SFX).
    /// Returns false if this item is not a filled water bucket.
    /// </summary>
    bool TryConsumeWater(bool playSound = true);
}
```

### 4.5 `IWorldContext`（`src/OnRailed.Api/Content/RuntimeEntities.cs`）
```csharp
public interface IWorldContext
{
    // 既存メソッド維持 ...

    /// <summary>Clears snow at a tile (1 layer or all layers via native replicated TileBreakEffect).</summary>
    bool ClearSnowAt(TileCoord coord, bool clearAllLayers);

    /// <summary>
    /// Returns tiles intersected by a 2D/3D line segment (DDA / grid traversal), ordered from start to end.
    /// </summary>
    IReadOnlyList<ITileInfo> QueryTilesAlongSegment(Float3 start, Float3 end, float width = 0f);

    /// <summary>
    /// Returns dynamic world entities whose horizontal position lies within <paramref name="halfWidth"/> of the segment.
    /// </summary>
    IReadOnlyList<IWorldEntity> QueryEntitiesAlongSegment(
        Float3 start, Float3 end, float halfWidth, WorldEntityKind? kindFilter = null);

    /// <summary>
    /// Returns players whose horizontal position lies within <paramref name="halfWidth"/> of the segment.
    /// </summary>
    IReadOnlyList<IPlayer> QueryPlayersAlongSegment(Float3 start, Float3 end, float halfWidth);
}
```

---

## 5. `OnRailed.GameBridge` & `SymbolMapper` 実装計画

### 5.1 `SymbolMapper` アンカー化（ハードコード文字列の撤廃）
`SymbolKeys.Types` / `SymbolKeys.Methods` / `SymbolKeys.Fields` に以下を追加し、すべてIL内文字列・型構造アンカーで自動解決する（BuildIDが変わっても壊れにくい設計）：
- `CreatureBase` (`P.Pk`): `"sfx_enemy_debris"` & `"sfx_tool_hit_enemy"` を持つ `PhysicsActorBase` サブクラス
  - Field: `CreatureBase.Hp` (`cOu`), `CreatureBase.HpSyncSlot` (`cOo`)
  - Method: `CreatureBase.SetHp` (`c(int)`), `CreatureBase.HitOnce` (`aZ()`), `CreatureBase.Kill` (`B(NV)`), `CreatureBase.IsDead` (`DDb`)
- `AnimalMarkerInterface` (`HF`): `CreatureHitEffect` (`m.mE`) 内で `StatisticsType.KilledAnimals` 記録前に `is` 判定されるインターフェース
- `CreatureHitEffect` (`m.mE`): `StatisticsType.KilledAnimals` & `StatisticsType.KilledSnowmans` を持つ `jF, lx, jg` クラス
- **種別分類キャッシュ（起動時1回だけスキャン）**:
  - `CreatureBase` の全サブクラス＋`HF`実装クラスをリフレクション＆IL文字列アンカーで分類し、`Dictionary<Type, WorldEntityKind>` にキャッシュ：
    - Enemy: `"Bandit_1"`, `"Ghost_1"`, `"Yeti_1"`, `"Blob_1"`, `"Creep"`
    - Npc: `"Sheriff_1"`, `"Worker_44"`, `"Plane_1"`
    - Animal: `HF` 実装クラス、または `"Goat_1"`, `"Sheep_1"`, `"Squirrel_1"`
- `PlayerEntity` (`P.PK`):
  - Method: `PlayerEntity.IsDead` (`BP()`), `PlayerEntity.Kill` (`B(NV)`), `PlayerEntity.ExecuteDeath` (`a(NV, bool)`)
- `TileCellBase` (`N.NW`):
  - Method: `TileCellBase.GetSnowLayers` (`aJ()`)
- `BucketEntity` (`P.Pr`):
  - Method: `BucketEntity.PlayUseSound` (`BH()`)

### 5.2 マルチプレイ同期戦略
| 操作 | 同期方式 | 詳細 |
|---|---|---|
| 資源タイルへのダメージ / 即時破壊 | **ネイティブ同期** | `P.PS.Bi()/BI()`・`P.PO.Bi()/D(bool)` が `Lq` と `DCW.a(null)` を内部同期。`TreeEntity` の `spawnDrop: false` 時も `(DCW as Is).a(null)` + `c(max+1)` + `F(false)` を行うよう修正 |
| 積雪除去（1層 / 全層） | **ネイティブ同期** | `new N.Nv(coord, clearAllLayers)` をワールドに登録（`jF, lx, jg` により全クライアントへ自動複製） |
| 生物へのダメージ / 撃破 | **ネイティブ同期** | 1ダメージは `new m.mE(pk, null)` または `pk.c(hp - amount)`（`Lq cOo` 同期）。即死は `pk.c(0)` + `pk.B(nv)` |
| プレイヤー撃破 (`IPlayer.TryKill()`) | **ローカル直接 + OnRailed Wireリレー** | `DCP == true`（自プレイヤー/ホストボット）なら即 `PK.B(nv)` 実行。リモートプレイヤーの場合は OnRailed 内部ネットワークメッセージ（`CombatPlayerKill`、対象 `PlayerId` 指定）を送信し、所有ピア側で `PK.B(nv)` を実行させる |
| 水バケツ消費 | **ネイティブ同期** | `P.Pr.D(false)` が `Lq cpI` 経由で同期。`playSound == true` なら `P.Pr.BH()` を呼ぶ |

### 5.3 セグメント（レイ）クエリの実装
- `QueryTilesAlongSegment(start, end, width)`:
  - XY平面上で2DグリッドDDA（または `width > 0` の場合は線分からの距離が `width * 0.5f + 0.5f` 以内のバウンディングボックス内タイルを投影距離順にソート）で `ITileInfo` を返す。
  - **純粋な数値計算**のため、単体テスト（`OnRailed.Runtime.Tests`）で完全にユニットテスト可能。
- `QueryEntitiesAlongSegment` / `QueryPlayersAlongSegment`:
  - 線分 `start -> end` への射影係数 `t ∈ [0, 1]` と点-線分距離 `<= halfWidth` でフィルタし、射影距離 `t` 昇順で返す。

---

## 6. レーザー車両MODでの役割分担（検証）

本API実装後、レーザー車両MODの要件がどこまで高レベルAPIで完結するかを確認：

| レーザー車両の機能 | 担当レイヤー | 使用するAPI |
|---|---|---|
| 資材インタラクトで出力増加 | **高レベルAPI** | `OnInteract` + `IItemStack` + `IWagonContext` |
| 水バケツ所持インタラクトで放熱+0.2倍（誤爆防止） | **高レベルAPI** | `IItemStack.IsWaterBucketFilled` + `TryConsumeWater()` |
| ショップ強化で最大出力解禁 | **高レベルAPI** | `WagonDefinition` + `IWagonContext.Level` |
| 発射後の熱管理・放熱速度 | **高レベルAPI** | `IWagonContext.Overheat` / `MaxOverheat` / `OnTick` |
| レーザー照射範囲の資源破壊・積雪全層消去 | **高レベルAPI** | `QueryTilesAlongSegment` + `HarvestResourceTileImmediate` / `DamageResourceTile` + `ClearSnowAt(coord, true)` |
| レーザー照射範囲の動物・敵・プレイヤーへのダメージ/即死 | **高レベルAPI** | `QueryEntitiesAlongSegment` + `TryDamage`/`TryKill` + `QueryPlayersAlongSegment` + `IPlayer.TryKill()` |
| 照準モード中の移動ロック＆A–D角度操作（Space再押しで発射） | **低レベル / 追加入力API** | プレイヤー入力フック（将来的に高レベル入力ロックAPIへ昇格も可） |
| 照準予測線＆レーザービーム本体の3D描画 | **低レベル / 描画フック** | `RenderModel` / 3Dプリミティブまたはカスタムメッシュ描画 |

---

## 7. 実装ステップとテスト計画（承認後）

1. **Step 1 (`OnRailed.Api`)**: `ITileInfo`, `IWorldEntity`, `IPlayer`, `IItemStack`, `IWorldContext`, `WorldEntityKind.Npc` に新メンバー追加（破壊的変更ゼロ）。
2. **Step 2 (`SymbolMapper` & `SymbolKeys`)**: `CreatureBase`, `AnimalMarkerInterface`, `CreatureHitEffect`, `PlayerEntity` 死亡関連, `TileCellBase.GetSnowLayers`, `BucketEntity.PlayUseSound` のアンカー解決を実装。
3. **Step 3 (`OnRailed.GameBridge`)**:
   - `ClassifyEntityKind` のバグ修正（アンカーベース種別キャッシュへ置換）
   - `HarvestResourceTileImmediate` の木 `spawnDrop: false` バグ修正
   - `ClearSnowAt(coord, clearAll)`, `TryDamage`/`TryKill`, `TryConsumeWater`, セグメントクエリ実装
   - `IPlayer.TryKill()` のリモートピア向け OnRailed Wire リレー実装
4. **Step 4 (テスト & ビルド検証)**:
   - `OnRailed.Runtime.Tests` にセグメントクエリ・分類ロジックの単体テスト追加
   - `OnRailed.NetSim.Tests` にリモートプレイヤー撃破リレーの同期テスト追加
   - `Release` ビルド → ローカル実機（1-PC Loopback MP含む）で木/岩/積雪/動物/敵/プレイヤー/水バケツを実測確認
