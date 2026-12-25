using System;
using System.Collections.Generic;
using OnRailed.Api;
using OnRailed.Api.Content;
using OnRailed.Api.Events;
using OnRailed.Api.LowLevel;
using OnRailed.Api.Modifiers;

namespace OnRailed.Examples.HybridTrain
{
    /// <summary>
    /// Milestone 5 reference mod demonstrating all 7 OnRailed.Api gameplay families
    /// using purely OnRailed.Api (no LowLevel API, no UnrailedPC/FNA references, no reflection).
    /// </summary>
    public sealed class HybridTrainMod : IModEntrypoint
    {
        public const string ModId = "hybrid_train";

        public static readonly ResourceId OmniWagonId = new ResourceId(ModId, "omni_wagon");
        public static readonly ResourceId OmniModelId = new ResourceId("unrailed", "box_wagon_1");
        public static readonly ResourceId AutoCoolerModuleId = new ResourceId(ModId, "auto_cooler");
        public static readonly ResourceId CoolerModelId = new ResourceId("unrailed", "tank_wagon_1");
        public static readonly ResourceId PingSoundId = new ResourceId(ModId, "omni_ping");

        public void OnInitialize(IModContext context)
        {
            // 1. Register custom hybrid wagon exercising Families 1-7
            WagonDefinition omniDef = new WagonDefinition.Builder(OmniModelId, () => new HybridOmniWagonBehavior())
                .WithFootprint(1.6f, 0.9f)
                .WithMaxLevel(5)
                .WithStorageCapacity(6)
                .WithItemStackOffset(new Float3(0f, 0f, 0.72f))
                .WithOverheatThreshold(25f)
                .WithLightRadius(4.5f)
                .WithBotArchetype(BotInteractionArchetype.Storage)
                .WithShopRule(new WagonShopRule.Builder(4)
                    .WithSelectionWeight(1.5f)
                    .WithMinStationIndex(0)
                    .WithUniquePerTrain(false)
                    .Build())
                .WithDisplayNameKey("hybrid_train.omni_wagon.name")
                .WithDescriptionKey("hybrid_train.omni_wagon.desc")
                .Build();
            context.Registries.Wagons.Register(OmniWagonId, omniDef);

            // 2. Register attachable cooling module (Family 6 + synced property + visuals)
            WagonModuleDefinition coolerDef = new WagonModuleDefinition.Builder(CoolerModelId, () => new AutoCoolerModuleBehavior())
                .WithBoltPrice(3)
                .WithShopWeight(1.0f)
                .WithMaxPerWagon(1)
                .WithAttachmentOffset(new Float3(0f, 0f, 1.15f))
                .WithAttachmentScale(new Float3(0.4f, 0.4f, 0.4f))
                .WithCompatibleWagon(VanillaContentIds.CraftingWagon)
                .WithCompatibleWagon(VanillaContentIds.StorageWagon)
                .WithCompatibleWagon(OmniWagonId)
                .WithStatModifier(WagonStat.OverheatThreshold, ModifierOp.FlatAdd, 8f)
                .WithStatModifier(WagonStat.CraftSpeed, ModifierOp.PercentAdd, 0.15f)
                .WithDisplayNameKey("hybrid_train.auto_cooler.name")
                .WithDescriptionKey("hybrid_train.auto_cooler.desc")
                .Build();
            context.Registries.WagonModules.Register(AutoCoolerModuleId, coolerDef);

            // 3. Static vanilla locomotive & wagon modifiers (Family 6)
            context.Modifiers.RegisterLocomotiveModifier(
                VanillaContentIds.SteamEngine,
                LocomotiveStat.CoolingEfficiency,
                ModifierOp.PercentAdd,
                0.20f,
                EventPriority.Normal);
            context.Modifiers.RegisterLocomotiveModifier(
                VanillaContentIds.AnyLocomotive,
                LocomotiveStat.MaxCarriageCount,
                ModifierOp.FlatAdd,
                1f,
                EventPriority.Normal);
            context.Modifiers.RegisterWagonModifier(
                VanillaContentIds.BoxWagon,
                WagonStat.StorageCapacity,
                ModifierOp.FlatAdd,
                2f,
                EventPriority.Normal);
            context.Modifiers.RegisterWagonModifierAtLevel(
                VanillaContentIds.CraftingWagon,
                3,
                WagonStat.CraftSpeed,
                ModifierOp.PercentAdd,
                0.25f,
                EventPriority.Normal);

            // 4. Extended Lv.4 & Lv.5 upgrade tiers (Family 6)
            context.Upgrades.RegisterTier(
                VanillaContentIds.CraftingWagon,
                4,
                new UpgradeTierDefinition.Builder(5)
                    .WithDescriptionKey("hybrid_train.crafting_lv4.desc")
                    .WithStatModifier(WagonStat.CraftSpeed, ModifierOp.Multiply, 1.35f)
                    .WithStatModifier(WagonStat.StorageCapacity, ModifierOp.FlatAdd, 2f)
                    .WithSubmeshAttachment(CoolerModelId, new Float3(0f, 0f, 1.05f), Float3.Zero, new Float3(0.35f, 0.35f, 0.35f))
                    .Build());
            context.Upgrades.RegisterTier(
                VanillaContentIds.CraftingWagon,
                5,
                new UpgradeTierDefinition.Builder(8)
                    .WithDescriptionKey("hybrid_train.crafting_lv5.desc")
                    .WithStatModifier(WagonStat.CraftSpeed, ModifierOp.Multiply, 1.25f)
                    .WithStatModifier(WagonStat.EffectiveLevelBonus, ModifierOp.FlatAdd, 1f)
                    .Build());
            context.Upgrades.RegisterTier(
                VanillaContentIds.StorageWagon,
                4,
                new UpgradeTierDefinition.Builder(4)
                    .WithDescriptionKey("hybrid_train.storage_lv4.desc")
                    .WithStatModifier(WagonStat.StorageCapacity, ModifierOp.FlatAdd, 4f)
                    .Build());

            // 5. Shop offer modifier (Family 6)
            context.Upgrades.RegisterShopOfferModifier(new HybridShopModifier(), EventPriority.Normal);

            // 6. Register Low-Level custom anchor for initial train tail injection (opt-in usesLowLevelApi: true)
            if (context.TryGetLowLevel(out ILowLevelModContext lowLevel))
            {
                InitialTrainTailPatch.RegisterAnchors(lowLevel, context.Logger);
            }

            context.Logger.Info("HybridTrain initialized (omni_wagon, auto_cooler, static modifiers, Lv.4/Lv.5 tiers, shop modifier).");
        }

        public void OnPostInitialize(IModPostContext context)
        {
            if (context.TryGetLowLevel(out ILowLevelModContext lowLevel))
            {
                InitialTrainTailPatch.ApplyPatches(lowLevel, context.Logger);
            }
            context.Logger.Info("HybridTrain post-init complete (loaded mods=" + context.LoadedMods.Count + ").");
        }

        public void OnShutdown()
        {
        }
    }

    public sealed class HybridOmniWagonBehavior : WagonBehavior
    {
        private readonly ISyncedProperty<int> _charge;
        private readonly ISyncedProperty<float> _tank;
        private float _cycleTimer;
        private float _spinAngle;

        public HybridOmniWagonBehavior()
        {
            _charge = DefineSynced<int>("charge", 0);
            _tank = DefineSynced<float>("tank", 1.0f);
        }

        public override void OnAttached(IWagonInstance self, ITrain train)
        {
            self.LightRadius = 4.5f;
            self.LightIntensity = 1.0f;
            self.SetParticleEmitter(ParticlePreset.Steam, true, new Float3(0f, 0f, 1.1f), new Float3(0.35f, 0.35f, 0.35f));
            self.SetProgressIndicator(0f);
            if (train != null && train.Locomotive != null)
            {
                train.Locomotive.CoolDown(1.0f);
            }
        }

        public override void OnTick(IWagonInstance self, IWorldContext world, GameTick tick)
        {
            _spinAngle += tick.DeltaSeconds * 2.0f;
            _cycleTimer += tick.DeltaSeconds;

            // Family 1: Train/locomotive control & cooling
            ITrain train = self.Train;
            if (train != null && train.TotalOverheatRatio > 0.6f && _tank.Value >= 0.25f)
            {
                train.CoolAll(2.5f);
                _tank.Value = Math.Max(0f, _tank.Value - 0.25f);
                self.EmitSteamBurst();
                self.PlayVanillaSound("sfx_train_cool");
            }

            if (_cycleTimer < 1.0f) return;
            _cycleTimer = 0f;

            // Family 3: Progress/tank/charge synced state & 3D HUD feedback
            int nextCharge = Math.Min(100, _charge.Value + 5);
            _charge.Value = nextCharge;
            self.SetProgressIndicator(nextCharge / 100f);
            self.SetFloatingText("CHG " + nextCharge + "%", new Float3(0f, 0f, 2.2f), ColorRgba.White);

            // Family 4: Tile query, resource mining, snow clearing & rail placement
            IReadOnlyList<ITileInfo> tiles = world.QueryTilesAroundWagon(self, 2.5f);
            for (int i = 0; i < tiles.Count; i++)
            {
                ITileInfo tile = tiles[i];
                if (tile.SnowDepth > 0f)
                {
                    world.ClearSnowAt(tile.Coord);
                }
                if (tile.Kind == TileKind.Tree || tile.Kind == TileKind.Rock)
                {
                    world.DamageResourceTile(tile.Coord, 1);
                    break;
                }
            }

            // Family 5: Query drops, vacuum into storage & pull entities
            world.AttractDroppedItemsToWagon(self.WorldPosition, 3.5f, self, 2);
            IReadOnlyList<IWorldEntity> nearbyAnimals = world.QueryAnimalsInRadius(self.WorldPosition, 4.0f);
            if (nearbyAnimals.Count > 0)
            {
                _tank.Value = Math.Min(1.0f, _tank.Value + 0.05f);
            }

            // Family 2: Auto-transfer wood/iron to adjacent wagons
            if (self.GetStoredItemCount(VanillaContentIds.Wood) > 0)
            {
                self.TryPushItemToNeighbors(VanillaContentIds.Wood, 1, 1);
            }
            if (self.GetStoredItemCount(VanillaContentIds.Iron) > 0)
            {
                self.TryPushItemToNeighbors(VanillaContentIds.Iron, 1, 1);
            }

            // Family 6: Temporary neighbor synergy modifier (CraftSpeed +20% for 2s)
            IReadOnlyList<IWagonInstance> neighbors = self.GetNeighborsWithinDistance(1);
            for (int i = 0; i < neighbors.Count; i++)
            {
                neighbors[i].ApplyTemporaryModifier(WagonStat.CraftSpeed, ModifierOp.PercentAdd, 0.20f, 2.0f);
            }

            // Family 4 + 5: When fully charged, discharge arc-ejected track & mini blast
            if (nextCharge >= 100)
            {
                _charge.Value = 0;
                if (train != null)
                {
                    TileCoord ahead = world.WorldToTile(new Float3(self.WorldPosition.X + 2f, self.WorldPosition.Y, 0f));
                    world.TryPlaceRail(ahead, train);
                }
                world.EjectItemArc(VanillaContentIds.Track, self.WorldPosition, new Float3(self.WorldPosition.X, self.WorldPosition.Y + 2f, 0f));
                world.TriggerExplosion(self.WorldPosition, 1.5f, breakResources: false, damageEntities: false);
                self.PlayModSound(HybridTrainMod.PingSoundId, 0.6f);
            }
        }

        public override bool CanPlayerInteract(IWagonInstance self, IPlayer player, IItemStack handItem)
        {
            return player != null && (!handItem.IsEmpty || _charge.Value >= 20);
        }

        public override void OnPlayerInteract(IWagonInstance self, IPlayer player, IItemStack handItem)
        {
            if (player == null) return;
            if (handItem.IsWaterBucket && handItem.IsWaterBucketFilled)
            {
                handItem.TrySetWaterBucketFilled(false);
                _tank.Value = 1.0f;
                self.Extinguish();
                player.ShowSpeechIcon("Bucket", 1.5f);
            }
            else if (!handItem.IsEmpty)
            {
                player.TryTransferHeldToWagon(self, 1);
            }
            else if (_charge.Value >= 20)
            {
                _charge.Value -= 20;
                self.TryStoreNewItem(VanillaContentIds.Track, 1);
                player.TryTransferFromWagonToHand(self, VanillaContentIds.Track, 1);
            }
        }

        public override bool CanAcceptItem(IWagonInstance self, ResourceId itemId)
        {
            return itemId == VanillaContentIds.Wood || itemId == VanillaContentIds.Iron || itemId == VanillaContentIds.Track;
        }

        public override void OnRenderParts(IWagonInstance self, IModelRenderer renderer)
        {
            // Family 7: Dynamic tinted rotating submesh
            ColorRgba tint = _tank.Value < 0.3f ? new ColorRgba(255, 115, 76, 255) : new ColorRgba(102, 230, 255, 255);
            renderer.DrawModelTinted(
                HybridTrainMod.OmniModelId,
                new Float3(0f, 0f, 0.95f),
                new Float3(0f, 0f, _spinAngle),
                new Float3(0.45f, 0.45f, 0.25f),
                tint);
        }

        public override void OnRemoved(IWagonInstance self)
        {
            self.SetParticleEmitter(ParticlePreset.Steam, false, Float3.Zero, Float3.One);
            self.ClearProgressIndicator();
            self.ClearFloatingText();
        }
    }

    public sealed class AutoCoolerModuleBehavior : WagonModuleBehavior
    {
        private readonly ISyncedProperty<float> _coolant;
        private float _timer;

        public AutoCoolerModuleBehavior()
        {
            _coolant = DefineSynced<float>("coolant", 100f);
        }

        public override void OnAttached(IWagonInstance hostWagon)
        {
            hostWagon.SetStatusIcon("Bucket");
        }

        public override void OnTick(IWagonInstance hostWagon, IWorldContext world, GameTick tick)
        {
            _timer += tick.DeltaSeconds;
            if (_timer < 0.5f) return;
            _timer = 0f;

            if (hostWagon.Overheat > 1.0f && _coolant.Value > 0f)
            {
                hostWagon.CoolDown(0.75f);
                _coolant.Value = Math.Max(0f, _coolant.Value - 1.0f);
                hostWagon.EmitSteamBurst();
            }
            else if (_coolant.Value < 100f)
            {
                _coolant.Value = Math.Min(100f, _coolant.Value + 0.5f);
            }
        }

        public override void OnRenderAttachment(IWagonInstance hostWagon, IModelRenderer renderer)
        {
            float pulse = 0.22f + 0.03f * (_coolant.Value / 100f);
            renderer.DrawModelTinted(
                HybridTrainMod.CoolerModelId,
                new Float3(0f, 0f, 1.25f),
                Float3.Zero,
                new Float3(pulse, pulse, pulse),
                new ColorRgba(90, 204, 255, 255));
        }
    }

    public sealed class HybridShopModifier : ShopOfferModifier
    {
        public override void OnCollectCandidates(IShopCandidateContext context)
        {
            context.SetWagonWeight(HybridTrainMod.OmniWagonId, 2.0f);
            context.SetModuleWeight(HybridTrainMod.AutoCoolerModuleId, 1.5f);
        }

        public override void OnOffersGenerated(IShopGeneratedContext context)
        {
            for (int i = 0; i < context.Offers.Count; i++)
            {
                IShopOfferSlot slot = context.Offers[i];
                if (slot.Kind == ShopOfferKind.WagonModule && slot.BoltPrice > 2)
                {
                    slot.BoltPrice = slot.BoltPrice - 1;
                }
            }
        }
    }
}
