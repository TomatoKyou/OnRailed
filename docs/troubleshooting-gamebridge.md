# OnRailed GameBridge / HybridTrain トラブルシューティング記録

`HybridTrain`（`hybrid_train:omni_wagon`）を使った `OnRailed.GameBridge` 実機デバッグ開始以降の不具合・原因・対応策を時系列で記録する。

対象ビルド: Unrailed! Steam AppID `1016920` / BuildID `13338815`

---

## 1. 初期列車に `omni_wagon` が連結されない（ガード条件の不一致）
- **日付 / コミット**: 2026-12-25 / `8eb0a87`, `05c561e`
- **症状**: ゲーム開始時に `InitialTrainTailPatch` が `omni_wagon` を初期列車末尾へ追加しない。
- **原因**:
  1. エンドレス開始時に保存車両リスト（`savedCarriages`）が `null` のケースをスキップしていた。
  2. `SetupStandard` / `SetupEndless` 実行時点で列車の親（`DCW`）がまだ `null`（未アタッチ）または `TrainSystem` 直付けのケースがあり、親参照チェックで弾かれていた。
- **対応策 (`examples/OnRailed.Examples.HybridTrain/InitialTrainTailPatch.cs`)**:
  - `savedCarriages == null` を新規ラン扱いに変更。
  - `DCW == null` の未アタッチ段階も許可しつつ、コールスタックでチュートリアルモード（`Tutorial`）を除外するよう変更。
  - ガード通過・スキップ理由をログ出力するよう追加。

## 2. 動的トランポリンから `VanillaModifierAndUpgradeHooks` へアクセスできない
- **日付 / コミット**: 2026-12-25 / `1bdb3ef`
- **症状**: `P.PL::B(H.HH)` 用の動的トランポリン（`OnRailed.HarmonyTrampolines`）から `ResolveOrCreateVirtualWagon` を呼ぶ際にアクセス違反（`MethodAccessException`）が発生しカスタムワゴンが生成できない。
- **原因**: `VanillaModifierAndUpgradeHooks` が `internal` クラスだったため、動的アセンブリ `OnRailed.HarmonyTrampolines` から参照できなかった。
- **対応策 (`src/OnRailed.GameBridge/Modifiers/VanillaModifierAndUpgradeHooks.cs`)**:
  - `VanillaModifierAndUpgradeHooks` を `public` に変更。

## 3. 遠くでアイテムを拾うと `omni_wagon` に吸い込まれ、手持ち品も奪われる
- **日付 / コミット**: 2026-12-25 / `5464c98`, `843afae`
- **症状**: プレイヤーがワゴンから離れた場所でアイテムを拾っても `omni_wagon` 側へ吸引される。
- **原因**:
  1. `GameWorldContextWrapper.QueryEntitiesFiltered` 内で半径（`radius`）の実距離チェックを行っていなかった。
  2. プレイヤー所持中や他ワゴン収納中のアイテムを除外していなかった。
- **対応策 (`src/OnRailed.GameBridge/Entities/GameWorldContextWrapper.cs`, `GamePlayerWrapper.cs`)**:
  - `QueryEntitiesFiltered` に XY 距離チェック（`dx*dx + dy*dy <= rSq`）を追加。
  - `CollectHeldOrStoredNativeItems()` で全プレイヤーの手持ち・子孫および全車両の収納アイテムを収集して除外対象にした。
  - 切り分けのため `HybridTrainMod.cs` から一部自動処理を一時退避（`5464c98`）。

## 4. `omni_wagon` にアイテムを入れるとハング／フリーズする
- **日付 / コミット**: 2026-12-25 / `2c65635`, `783092d`
- **症状**: `omni_wagon` にアイテムを入れようとするとゲームがフリーズ・クラッシュする。
- **原因**:
  - バニラ `P.PL::A(nn item, bool isProbe)` の第2引数 `bool` は「`true` なら格納可否のプローブ（ドライラン）、`false` なら実際に格納」だが、`ModdedEntityRuntimeBridge.OnWagonTryInsertItem` が `isProbe` を無視して毎フレームのプローブ呼び出しで `SetParent` を実行していた。
  - また `GameWagonWrapper` 側から呼ぶ際も `isProbe` に誤った値を渡していた。
- **対応策 (`src/OnRailed.GameBridge/Entities/ModdedEntityRuntimeBridge.cs`, `GameWagonWrapper.cs`)**:
  - `OnWagonTryInsertItem` で `if (isProbe) return true;` とし、プローブ時は親子関係を変更しないよう修正。
  - `GameWagonWrapper` からの実格納呼び出しは `isProbe: false` を明示。

## 5. `omni_wagon` にアイテムを入れると画面左下の空中にテレポートする
- **日付 / コミット**: 2026-12-25 / ローカル反映済み（未push）
- **症状**: 木などを `omni_wagon` に入れると、左下原点付近 `(0, 0, 0.72)` の空中にアイテムが飛ぶ。
- **原因**:
  - バニラ `n.nn::c(Vector3 worldPos)`（`p.pQ::c` など）は毎フレームのホバー／ターゲット判定で呼ばれる **読み取り専用の peek** であり、取り出し時の親子付け替え（`item.DCW = player`）は呼び出し元の `P.PK` 側が行う。
  - `ModdedEntityRuntimeBridge.OnWagonExtractItemAt` が `c(Vector3)` 内で `SetParent(null, c)` を呼んで親を外してしまっていたため、アイテムがワールド原点 `(0, 0, z)` へ飛ばされていた。
- **対応策 (`src/OnRailed.GameBridge/Entities/ModdedEntityRuntimeBridge.cs`)**:
  - `OnWagonExtractItemAt` から `SetParent(null, c)`・`OnWagonLayoutChildren`・抽出通知を削除し、バニラと同じ読み取り専用 peek に変更。

## 6. 通常ワゴン（収納ワゴン）にアイテムを入れると CLR `0x80131506` で即クラッシュ
- **日付 / コミット**: 2026-12-25 / ローカル反映済み（未push）
- **症状**: 通常ワゴン（`p.pQ` BoxWagon）にアイテムを入れると `clr.dll` で `0x80131506`（`System.ExecutionEngineException`）が出て即終了。
- **原因（ダンプ解析 `UnrailedGame.exe.34832.dmp`）**:
  1. **一次原因（バニラ Bot AI のソート比較関数バグ）**: `j.jk::A(m.mv<float, P.PL>, m.mv<float, P.PL>)` が同率時に `0` を返さず常に `-1` / `1` を返すため厳密弱順序を満たさない。素材を受け取れるワゴンが 3 両以上（収納 + クラフト + `omni_wagon`）ある状態で通常ワゴンに素材を入れると、`ArraySortHelper<T>.DepthLimitedQuickSort` が配列外アクセス（`IndexOutOfRangeException`）を起こす。
  2. **二次原因（CLR 巻き込み）**: 例外を受けた Unrailed の `FirstChanceException` ハンドラ（`K.KI::A` → `K.Ki::A`）が `T[]` 型のスタックフレーム整形で例外を出し、`0x80131506` に発展して即死していた。
- **対応策**:
  - `src/OnRailed.GameBridge/Modifiers/VanillaModifierAndUpgradeHooks.cs`: `j.jk::A(mv<float, PL>, mv<float, PL>)` に Prefix を当て、バニラ優先順位を維持しつつ厳密弱順序を満たす比較に差し替え。
  - `src/OnRailed.GameBridge/Isolation/CrashAndTelemetryIsolation.cs`: `K.KI::A(object, FirstChanceExceptionEventArgs)` に Finalizer を追加し、ログ整形側の例外が CLR を落とさないようガード。

## 7. カスタムワゴンの収納位置が通常ワゴンと一致しない
- **日付 / コミット**: 2026-12-25 / ローカル反映済み（未push）
- **症状**: `omni_wagon` に入れた木・鉄の位置と積み上がり方がバニラ収納ワゴン（`p.pQ`）と合わない。
- **原因**: `OnWagonLayoutChildren` が中央 `(0, 0, 0.72)` に固定 `+0.18f` 間隔で 1 列積みにしていたのに対し、バニラ `p.pQ::H()` は木を `(-0.27, 0, 0.55)`、鉄を `(+0.27, 0, 0.55)` に左右分けし、各モデルの高さ `DcJ.d()` で積み上げ＋`DcJ.A(hj.Type.Idle)` で姿勢を戻している。
- **対応策**:
  - `src/OnRailed.GameBridge/Entities/ModdedEntityRuntimeBridge.cs`: 木・鉄をバニラと同一座標・モデル実高さ積みに変更し、`Idle` アニメーション切替を追加。
  - `examples/OnRailed.Examples.HybridTrain/HybridTrainMod.cs`: `WithItemStackOffset` の Z を `0.55f` に統一。

## 8. Mod 製ワゴン・アイテムの Bot AI 非対応化（当たり判定のみ残す）
- **日付 / コミット**: 2026-12-25 / ローカル反映済み（未push）
- **背景**: Mod 製ワゴンが Bot の運搬・消火等のターゲットになると予期せぬ挙動やスタックの原因になるため、Bot からは当たり判定以外存在しない扱いにする方針へ変更。
- **対応策 (`src/OnRailed.GameBridge/Modifiers/VanillaModifierAndUpgradeHooks.cs`)**:
  - Bot AI（`j.jk`）が全ワゴンを走査する唯一の入り口 `M.Me::A(NV, PK, PL, int)` に Prefix を追加し、`IModdedEntityProxy` なら即 `false` を返すようにした（物理・経路探索の当たり判定はそのまま維持）。
  - Mod 製アイテム側はバニラ Bot が具象型（`oN` / `or` / `Pq` / `PR` 等）のみ拾うため元々対象外。

## 9. `omni_wagon` の自動収集（ドロップ吸引）が全く反応しない
- **日付 / コミット**: 2026-12-25 / ローカル反映済み（未push）
- **症状**: 自動採掘は動くが、地面に落ちている木・鉄・線路が 1 つも吸引されない。
- **原因（2段階）**:
  1. Unrailed の地面ドロップは親（`DCW`）が `null` ではなく地面コンテナ `N.NW` である（バニラ `Q.Qe` コレクターワゴンも `nn3.DCW is NW` で判定）。`QueryDroppedItemsInRadius` が `!HasParent(native)` でフィルタしていたため全件弾かれていた。
  2. `QueryEntitiesFiltered` が呼んでいた `N.NV::A(Vector3, Func<nn, bool>, float)` は `l.ly`（物理アクター：プレイヤー・ワゴン・動物・敵）専用探索であり、`l.ly` を実装していない地面アイテム（`o.oN` / `o.or` 等）は一切返らない。地面アイテムはタイルグリッド探索 `N.NV::A(Vector3, int, Func<nn, bool>)` で取得する必要がある。
- **対応策 (`src/OnRailed.GameBridge/Entities/GameWorldContextWrapper.cs`)**:
  - `IsDroppedOnGround(native)` を追加し、`parent == null || parent is N.NW` を地面ドロップとして許可（`IsHeldOrStored` も連動）。
  - `QueryEntitiesFiltered` に `scanPhysicsActors` / `scanTileObjects` を分離し、`QueryDroppedItemsInRadius` はタイルグリッド探索 `N.NV::A(Vector3, int, Func<nn, bool>)` のみ実行、動物・敵系は物理アクター探索のみ実行するよう整理。

## 10. スタート直後に `omni_wagon` が描画されず、列車が進んでから出現する件（バニラ仕様）
- **日付**: 2026-12-25
- **症状**: マップ開始直後は 4 両（機関車＋バニラ 3 両）しか見えず、`omni_wagon` が出ていないように見えたが、列車が前進したタイミングで後から出現した。
- **原因**:
  - バニラの列車配置ループ `m.mF::a(Io)` は先頭進捗 `CHo` から各車両の長さ `item2.C()` を引きながらレール配列 `CHp` に乗せるが、計算したレールインデックス `num2 = (int)num - (CHQ - CHp.Bfu)` が `< 0`（スタート駅の初期レール始端より後ろにはみ出す）になった時点で `flag2 = true; break;` で打ち切る仕様になっている。
  - スタート直後は初期編成 4 両分しかレールに乗らず、末尾に追加した 5 両目（`omni_wagon`）はレール始端より後ろに溢れて未配置扱いになる。列車が 1〜2 マス前進して `num2 >= 0` になった瞬間に初めてレール上へ配置・描画される。
  - 補足: 調査中に `m.mF::A(int, PL)` が `P_1.Bc()`（`OnWagonAttached`）を `A((jF)P_1)`（`OnEntityInitSynced`）より**先**に呼ぶことも判明。`ModdedEntityRuntimeBridge.OnWagonAttached` は `EntityStates` 登録済み前提になっているため、初期生成時の `WagonBehavior.OnAttached` コールバックがスキップされる既知の順序差がある。
- **対応方針**: バニラ仕様によるもののため必須修正なし（必要なら初期生成時の `OnWagonAttached` 遅延呼び出しだけ別途 `ModdedEntityRuntimeBridge` 側で対応）。

## 11. `omni_wagon` 出現直後にクラフトワゴンごと左上へ吹っ飛ぶ
- **日付 / コミット**: 2026-12-25 / ローカル反映済み（未push）
- **症状**: #9 の自動収集修正後、`omni_wagon` がレール上に出現した瞬間に隣のクラフトワゴンを巻き込んで左上の画面外へ飛んでいった。
- **原因**:
  - 敷設済みの線路（`o.or`）や駅レール（`P.PQ : o.or`）も地面コンテナ `N.NW` の子であり、`GameItemStackWrapper.ClassifyItemId` が `o.or` 系をすべて `vanilla:track`（`DroppedItem`）と判定していた。
  - そのため `AttractDroppedItemsToWagon` が列車の下に敷かれている線路そのものを `omni_wagon` へ収納（`SetParent`）してしまい、移動するワゴンに紐づいた線路の上へ `m.mF::a(Io)` が車両を再配置し続ける正のフィードバックループが発生した。
- **対応策 (`src/OnRailed.GameBridge/Entities/GameWorldContextWrapper.cs`)**:
  - `IsDroppedOnGround` で `o.or` に対して以下を除外するよう厳格化:
    - サブクラス（駅レール `P.PQ` 等：`native.GetType() != _railType`）
    - 列車に接続済み（`DcW != null`）
    - 敷設・固定済み（`Dcx == true`）
    - 列車通過ロック済み（`DDa == true`）
  - あわせて `n.nn::DcY`（`CanPickUp`）も確認し、拾えない状態のアイテム（敷設済みレールや点火済みダイナマイト等）をすべて除外。

## 12. 列車が壊れたときカスタムワゴンに入っていたアイテムが残る
- **日付 / コミット**: 2026-12-25 / ローカル反映済み（未push）
- **症状**: 列車が脱線・爆発した際、バニラ収納ワゴンの中身は消えるが、カスタムワゴンに収納されていたアイテムが空中に残る。
- **原因**: バニラ `P.PL::D(bool)` が爆発時に呼ぶ `protected virtual void Ba()` の基底実装は爆発パーティクルと効果音のみで子エンティティ（`DCw`）を破棄せず、バニラ収納ワゴン `p.pQ::Ba()` がオーバーライドで `foreach (jF item in new List<jb>(DCw)) item.F(false);` を行っている。カスタムワゴンの動的プロキシは `Ba()` をオーバーライドしていなかった。
- **対応策**:
  - `src/OnRailed.GameBridge/Entities/DynamicEntityTypeGenerator.cs`: `P.PL::Ba()` を `EmitVoidHookAfterBase` でオーバーライドし、`ModdedEntityRuntimeBridge.OnWagonExploded` を呼ぶようにした。
  - `src/OnRailed.GameBridge/Entities/ModdedEntityRuntimeBridge.cs`: `OnWagonExploded` で `ClearStatusIcons` と子エンティティ全員の `DestroyEntity(child, false)` を実行。また `CheckCustomWagonAcceptsItem` / `OnWagonExtractItemAt` でも `IsBurning || IsDestroyed` 時は拒否するようバニラに揃えた。

## 13. 木と鉄を同時収納しているとき片側しかフォーカスを移せず取り出せない
- **日付 / コミット**: 2026-12-25 / ローカル反映済み（未push）
- **症状**: カスタムワゴンに木と鉄の両方が積まれているとき、プレイヤーの位置を変えても片側のスタックしかフォーカスが合わず取り出せない。
- **原因**: `ModdedEntityRuntimeBridge.OnWagonExtractItemAt(object instance, Vector3 worldPos)` が `worldPos` を無視して `children` の末尾要素（最後に積まれた側）だけを返していた。バニラ `p.pQ::c(Vector3)` は各子アイテムのワールド座標 `DCV` と `worldPos` の XY 距離の 2 乗が最小のものを選んでいる。
- **対応策 (`src/OnRailed.GameBridge/Entities/ModdedEntityRuntimeBridge.cs`)**:
  - `OnWagonExtractItemAt` を `children` の末尾から先頭へ走査し、`GetEntityWorldPosition(c)` と `worldPos` の XY 距離 2 乗が厳密に最小（`distSq < bestDistSq`）のアイテムを返すように変更（最も近いスタックの最上段が自然に選ばれる）。

## 14. 高レベル API のバニラ忠実度監査・一括修正
- **日付 / コミット**: 2026-12-25 / commit & push 対象
- **監査で特定・修正したバニラとの乖離**:
  1. **カスタムワゴンへのアップグレード適用漏れ (`DynamicEntityTypeGenerator.cs`)**: `WagonBaseTryInsertItem`（`P.PL::A(nn, bool)`）のオーバーライドが `base.A(P_0, P_1)` を呼ばずに `OnWagonTryInsertItem` へ直行していたため、バニラ基底のボルト／アップグレード（`It`）適用が通らなかった。バニラ `p.pQ::A(nn, bool)` と同じく `base.A` を先呼びし、`true` なら即返すように修正。
  2. **`WagonBehavior.OnAttached` の初回発火漏れ (`ModdedEntityRuntimeBridge.cs`)**: `m.mF::A(int, PL)` が `Bc()` を `F()`（`OnEntityInitSynced`）より先に呼ぶため、初期生成時に `OnAttached` がスキップされていた。`PendingAttached` フラグで保留し、`OnEntityInitSynced` 完了直後に確実に発火するよう修正。
  3. **`PullEntitiesToward` の固定物引き寄せ (`GameWorldContextWrapper.cs`)**: `WorldEntityKind.Other`（木・岩・駅・橋等）や敷設済みレール（`!IsDroppedOnGround`）を除外するよう厳格化。
  4. **`DamageResourceTile` / `HarvestResourceTileImmediate` の枯渇済みチェック漏れ (`GameWorldContextWrapper.cs`)**: バニラ `P.PS::DDE` / `P.PO::DDc` を確認し、枯渇済みの木・岩には `false` を返し、複数ヒット中に枯渇したら即中断するよう修正。
  5. **`TryPlaceBridge` の水タイル限定チェック漏れ (`GameWorldContextWrapper.cs`)**: `TileKind.Water`（かつ橋・レール未設置）以外への設置を拒否するよう修正。
  6. **炎上・破壊中ワゴンへのアイテム出し入れ (`GameWagonWrapper.cs`)**: `TryInsertExistingNativeItem` / `TryExtractExistingNativeItem` にバニラ同様の `IsBurning || IsDestroyed` ガードを追加。
