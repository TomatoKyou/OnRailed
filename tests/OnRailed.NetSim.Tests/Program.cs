using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.Api.Config;
using OnRailed.Api.Content;
using OnRailed.Api.Events;
using OnRailed.Api.LowLevel;
using OnRailed.Api.Network;
using OnRailed.Api.Registries;
using OnRailed.Dev.LoopbackMp;
using OnRailed.GameBridge.Entities;
using OnRailed.GameBridge.LowLevel;
using OnRailed.GameBridge.Modifiers;
using OnRailed.GameBridge.Network;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;
using OnRailed.Runtime.Config;
using OnRailed.Runtime.Loader;
using OnRailed.Runtime.Logging;
using OnRailed.Runtime.Manifest;
using OnRailed.Runtime.Network;
using OnRailed.Runtime.Persistence;
using OnRailed.Runtime.Versioning;

namespace OnRailed.NetSim.Tests
{
    internal static class Program
    {
        private const string GameDir = @"C:\Program Files (x86)\Steam\steamapps\common\Unrailed";
        private static int _passed;
        private static int _failed;

        private static int Main()
        {
            Run("Photon 180->181->182/183 Host/Client handshake, custom ID sync, HostEnforced config & channels", TestPhotonFullSyncAndChannels);
            Run("Photon 180 handshake rejection on GameplaySchemaHash / mod list mismatch & unverified channel drop", TestPhotonHandshakeMismatchRejection);
            Run("Reflection.Emit OnRailed.DynamicEntities + live UnrailedPC j.jc 1-to-1 bidirectional dictionary injection", TestDynamicEntityEmissionAndLiveEntityCreator);
            Run("Event 181/182 vanilla wagon extension sync, spoof drop & disconnect clear", TestEvent181And182WagonExtensionSync);
            Run("Live DynamicEntityTypeGenerator M5 behavior, CollectSynced (17+2<=32) & LP<T> slots", TestLiveDynamicEntityBehaviorAndSyncedSlotCollection);
            Run("M5.5 LowLevelNetworkService routing, unverified drop & payload cap", TestLowLevelRawNetworkRouting);
            Run("M5.5 LowLevelSymbolService custom anchor resolution & cache round-trip on live UnrailedPC", TestLowLevelCustomAnchorOnLiveBinary);
            Run("M5.5 LowLevelPatchManager scoping, conflict audit & fail-closed isolation guard", TestLowLevelPatchManagerGuard);
            Run("Photon room-polling handshake & Lobby config sync without native 255/254 callbacks", TestPhotonRoomPollingHandshakeWithout255Callback);
            Run("Live UnrailedPC m.mF::a(Io) null-SimContext transpiler & ar() null-carriage guard", TestTrainNullSimContextRepositionGuardOnLiveBinary);
            Run("Dev 1-PC LocalLoopbackPhotonBridge live a.aP/k.kq hooks & a.an/a.aO struct integrity", TestLocalLoopbackPhotonBridgeOnLiveBinary);
            Run("High-level World & Combat live anchor symbols (CreatureBase/Enemy/Animal/Npc) & remote player-kill relay", TestCombatSymbolsAndRemotePlayerKillRelay);

            Console.WriteLine();
            Console.WriteLine("NetSim Results: " + _passed + " passed, " + _failed + " failed.");
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + ": " + ex);
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static RuntimeSession CreateSimulatedSession(
            string rootDir,
            Action<RuntimeSession, JsonModConfig> setupMod,
            string modVersion = "1.0.0",
            bool includeExtraClientOnlyMod = false)
        {
            Directory.CreateDirectory(rootDir);
            CoreConfig coreCfg = CoreConfig.LoadOrCreate(rootDir);
            LogManager logMgr = LogManager.Initialize(rootDir, LogLevel.Warn, 2, null);

            string modDir = Path.Combine(rootDir, "mods", "industrial_rails");
            Directory.CreateDirectory(Path.Combine(modDir, "assets", "data"));
            File.WriteAllText(Path.Combine(modDir, "assets", "data", "wagons.json"), "{\n  \"power\": 10\n}\n");

            var mods = new List<DiscoveredMod>
            {
                new DiscoveredMod(
                    modDir,
                    Path.Combine(modDir, "onrailed.mod.json"),
                    new ModManifest { SchemaVersion = 1, Id = "industrial_rails", Version = modVersion, Name = "Ind", Environment = "both" },
                    SemVersion.Parse(modVersion),
                    ModEnvironment.Both)
            };

            var initMeta = new List<ModMetadata> { mods[0].Metadata };

            if (includeExtraClientOnlyMod)
            {
                string clientDir = Path.Combine(rootDir, "mods", "hud_theme");
                Directory.CreateDirectory(clientDir);
                var cm = new DiscoveredMod(
                    clientDir,
                    Path.Combine(clientDir, "onrailed.mod.json"),
                    new ModManifest { SchemaVersion = 1, Id = "hud_theme", Version = "2.0.0", Name = "HUD", Environment = "client" },
                    SemVersion.Parse("2.0.0"),
                    ModEnvironment.Client);
                mods.Add(cm);
                initMeta.Add(cm.Metadata);
            }

            ModResolutionResult res = ModDependencyResolver.Resolve(
                mods,
                new SemVersion(0, 1, 0),
                new SemVersion(13338815, 0, 0));

            var session = new RuntimeSession(rootDir, new SemVersion(0, 1, 0), "13338815", coreCfg, logMgr, res);
            var cfg = new JsonModConfig(Path.Combine(rootDir, "mods", "config", "industrial_rails.json"));
            session.RegisterModConfig("industrial_rails", cfg);
            session.SetInitializedMods(initMeta);

            setupMod?.Invoke(session, cfg);
            session.FreezeRegistriesAndComputeSchema();
            return session;
        }

        private static void TestPhotonFullSyncAndChannels()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_netsim_ok_" + Guid.NewGuid().ToString("N"));
            RuntimeSession hostSession = null;
            RuntimeSession clientSession = null;

            try
            {
                IConfigEntry<double> hostMult = null;
                IConfigEntry<double> clientMult = null;

                void ConfigureSharedContent(RuntimeSession s)
                {
                    IModRegistries r = s.Registries.CreateScopedRegistries("industrial_rails", ModEnvironment.Both);
                    r.Wagons.Register(
                        new ResourceId("industrial_rails", "laser_miner"),
                        new WagonDefinition.Builder(new ResourceId("industrial_rails", "m_laser"))
                            .WithFootprint(1.7f, 0.9f)
                            .WithSyncedProperty<int>("energy")
                            .Build());
                    r.Items.Register(
                        new ResourceId("industrial_rails", "uranium_cell"),
                        new ItemDefinition.Builder(new ResourceId("industrial_rails", "m_cell")).Build());
                    r.Biomes.Register(
                        new ResourceId("industrial_rails", "volcanic_ridge"),
                        new BiomeDefinition("biome.volcanic"));
                }

                hostSession = CreateSimulatedSession(
                    Path.Combine(tempDir, "host"),
                    (s, cfg) =>
                    {
                        ConfigureSharedContent(s);
                        hostMult = cfg.Bind("Gameplay", "MiningSpeed", 3.5, "", SyncPolicy.HostEnforced);
                    });

                clientSession = CreateSimulatedSession(
                    Path.Combine(tempDir, "client"),
                    (s, cfg) =>
                    {
                        ConfigureSharedContent(s);
                        clientMult = cfg.Bind("Gameplay", "MiningSpeed", 1.0, "", SyncPolicy.HostEnforced);
                    },
                    includeExtraClientOnlyMod: true);

                // Simulate Host having loaded a saved game where IDs were rebound to 4500 / 4501 / biome 120!
                var hostLoadedSave = new SaveSidecarMetadata
                {
                    OnRailedVersion = "0.1.0",
                    GameBuildId = "13338815"
                };
                hostLoadedSave.Mods.Add(new SaveSidecarModEntry { Id = "industrial_rails", Version = "1.0.0" });
                hostLoadedSave.EntityTypeMap["4500"] = "industrial_rails:laser_miner";
                hostLoadedSave.EntityTypeMap["4501"] = "industrial_rails:uranium_cell";
                hostLoadedSave.BiomeIdMap["120"] = "industrial_rails:volcanic_ridge";
                Assert(hostSession.IdMapping.ApplySaveSidecar(hostLoadedSave, hostSession.InitializedModMetadata, out string saveErr, out _),
                    "Host save sidecar apply failed: " + saveErr);

                // Before joining room, client has default IDs (4096, 4097) and MiningSpeed = 1.0
                Assert(clientSession.IdMapping.TryGetEntityNetId(new ResourceId("industrial_rails", "laser_miner"), out ushort preId) && preId == 4096,
                    "Expected default ID 4096 before room sync.");
                Assert(Math.Abs(clientMult.Value - 1.0) < 1e-9, "Expected local config 1.0 before room sync.");

                var room = new SimulatedPhotonRoom();
                SimulatedPeerTransport hostTransport = room.AddPeer(peerId: 1, isHost: true, hostSession);
                SimulatedPeerTransport clientTransport = room.AddPeer(peerId: 2, isHost: false, clientSession);

                INetworkService hostNet = hostSession.Multiplayer.CreateScopedNetworkService("industrial_rails");
                INetworkService clientNet = clientSession.Multiplayer.CreateScopedNetworkService("industrial_rails");

                string hostReceived = null;
                string clientReceived = null;
                NetworkDelivery clientDelivery = NetworkDelivery.Reliable;
                bool clientSawFromHost = false;

                var chId = new ResourceId("industrial_rails", "reactor_state");
                hostNet.RegisterChannel(chId, (ctx, bytes) =>
                {
                    hostReceived = ctx.SenderPeerId + ":" + Encoding.UTF8.GetString(bytes);
                });
                clientNet.RegisterChannel(chId, (ctx, bytes) =>
                {
                    clientReceived = Encoding.UTF8.GetString(bytes);
                    clientDelivery = ctx.Delivery;
                    clientSawFromHost = ctx.IsFromHost;
                });

                // Trigger peer 2 room join -> executes 180 HostRequestHello -> 180 ClientHello -> 181 ONRAILED_REGISTRY_SYNC
                room.NotifyPeerJoined(2);
                room.PumpAll();

                Assert(hostSession.Multiplayer.IsPeerVerified(2), "Host did not mark peer 2 verified.");
                Assert(clientSession.Multiplayer.IsClientSyncCompleted, "Client did not complete Event 181 sync.");

                // Client MUST now have Host's exact entity IDs (4500, 4501), biome ID (120), and HostEnforced MiningSpeed (3.5)!
                Assert(clientSession.IdMapping.TryGetEntityNetId(new ResourceId("industrial_rails", "laser_miner"), out ushort syncedLaser) && syncedLaser == 4500,
                    "Client laser_miner ID did not sync to Host's 4500, got " + syncedLaser);
                Assert(clientSession.IdMapping.TryGetEntityNetId(new ResourceId("industrial_rails", "uranium_cell"), out ushort syncedCell) && syncedCell == 4501,
                    "Client uranium_cell ID did not sync to Host's 4501, got " + syncedCell);
                Assert(clientSession.IdMapping.TryGetBiomeId(new ResourceId("industrial_rails", "volcanic_ridge"), out int syncedBiome) && syncedBiome == 120,
                    "Client volcanic_ridge biome ID did not sync to Host's 120, got " + syncedBiome);
                Assert(Math.Abs(clientMult.Value - 3.5) < 1e-9,
                    "Client HostEnforced config did not sync to 3.5, got " + clientMult.Value);

                // Test Event 182 (Reliable) Client -> Host and Event 183 (Unreliable) Host -> Client
                clientNet.SendToHost(chId, Encoding.UTF8.GetBytes("hello_host"), NetworkDelivery.Reliable);
                hostNet.Broadcast(chId, Encoding.UTF8.GetBytes("pulse_tick_42"), NetworkDelivery.Unreliable);
                room.PumpAll();

                Assert(hostReceived == "2:hello_host", "Host did not receive Event 182 channel message: " + hostReceived);
                Assert(clientReceived == "pulse_tick_42" && clientDelivery == NetworkDelivery.Unreliable && clientSawFromHost,
                    "Client did not receive Event 183 unreliable broadcast from host.");

                // Spoofed HostReject from a non-host peer (peerId=99) MUST be ignored (no kick DoS!)
                byte[] spoofedKick = OnRailedWireProtocol.EncodeHandshakeReject(new HandshakeRejectFrame { Reason = "spoofed" });
                clientSession.Multiplayer.HandleIncomingPhotonEvent(99, OnRailedEventCodes.Handshake, spoofedKick, spoofedKick.Length);
                Assert(clientTransport.IsConnected, "Client must ignore spoofed HostReject from non-host peer!");

                // Disconnect client -> IDs and HostEnforced config MUST revert cleanly to local defaults!
                clientTransport.Disconnect();
                Assert(clientSession.IdMapping.TryGetEntityNetId(new ResourceId("industrial_rails", "laser_miner"), out ushort postId) && postId == 4096,
                    "Client ID did not reset to 4096 on disconnect.");
                Assert(Math.Abs(clientMult.Value - 1.0) < 1e-9,
                    "Client HostEnforced config did not revert to local 1.0 on disconnect.");
            }
            finally
            {
                hostSession?.LogManager.FlushAndClose();
                clientSession?.LogManager.FlushAndClose();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static void TestPhotonHandshakeMismatchRejection()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_netsim_rej_" + Guid.NewGuid().ToString("N"));
            RuntimeSession hostSession = null;
            RuntimeSession badClientSession = null;

            try
            {
                hostSession = CreateSimulatedSession(
                    Path.Combine(tempDir, "host"),
                    (s, _) =>
                    {
                        var r = s.Registries.CreateScopedRegistries("industrial_rails", ModEnvironment.Both);
                        r.Wagons.Register(
                            new ResourceId("industrial_rails", "laser_miner"),
                            new WagonDefinition.Builder(new ResourceId("industrial_rails", "m")).WithFootprint(1.6f, 0.9f).Build());
                    });

                // Client has same mod ID & version 1.0.0, but different wagon footprint -> different GameplaySchemaHash!
                badClientSession = CreateSimulatedSession(
                    Path.Combine(tempDir, "bad_client"),
                    (s, _) =>
                    {
                        var r = s.Registries.CreateScopedRegistries("industrial_rails", ModEnvironment.Both);
                        r.Wagons.Register(
                            new ResourceId("industrial_rails", "laser_miner"),
                            new WagonDefinition.Builder(new ResourceId("industrial_rails", "m")).WithFootprint(2.5f, 1.2f).Build());
                    });

                var room = new SimulatedPhotonRoom();
                SimulatedPeerTransport hostTransport = room.AddPeer(1, isHost: true, hostSession);
                SimulatedPeerTransport clientTransport = room.AddPeer(2, isHost: false, badClientSession);

                bool hostReceivedRoguePacket = false;
                var chId = new ResourceId("industrial_rails", "rogue");
                hostSession.Multiplayer.CreateScopedNetworkService("industrial_rails")
                    .RegisterChannel(chId, (_, __) => hostReceivedRoguePacket = true);

                MultiplayerHandshakeRejectedEvent clientRejection = null;
                badClientSession.EventBus.CreateScopedBus("industrial_rails")
                    .Subscribe<MultiplayerHandshakeRejectedEvent>(e => clientRejection = e);

                // Before handshake, rogue client tries sending an Event 182 packet -> Host MUST drop it!
                badClientSession.Multiplayer.CreateScopedNetworkService("industrial_rails")
                    .SendToPeer(1, chId, new byte[] { 9, 9, 9 });
                room.PumpAll();
                Assert(!hostReceivedRoguePacket, "Host must drop channel packets from unverified peers!");

                // Trigger handshake -> Host detects GameplaySchemaHash mismatch, sends 180 HostReject, Client disconnects!
                room.NotifyPeerJoined(2);
                room.PumpAll();

                Assert(!hostSession.Multiplayer.IsPeerVerified(2), "Mismatched client must NOT be marked verified.");
                Assert(!clientTransport.IsConnected, "Rejected client must automatically disconnect.");
                Assert(clientRejection != null && clientRejection.Reason.IndexOf("GameplaySchemaHash", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Client did not receive MultiplayerHandshakeRejectedEvent with GameplaySchemaHash reason.");
            }
            finally
            {
                hostSession?.LogManager.FlushAndClose();
                badClientSession?.LogManager.FlushAndClose();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static void TestDynamicEntityEmissionAndLiveEntityCreator()
        {
            string exePath = Path.Combine(GameDir, "UnrailedGame.exe");
            if (!File.Exists(exePath))
            {
                Console.WriteLine("  (Skipped live UnrailedPC j.jc check: UnrailedGame.exe not present)");
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_dyn_" + Guid.NewGuid().ToString("N"));
            RuntimeSession session = null;
            var harmony = new Harmony("onrailed.netsim.test." + Guid.NewGuid().ToString("N"));

            try
            {
                byte[] pcBytes = UnrailedPackerDecryptor.ExtractUnrailedPcBytes(exePath);
                Assembly unrailedPc = Assembly.Load(pcBytes);

                ResolveEventHandler resolver = (s, e) =>
                    new AssemblyName(e.Name).Name == "UnrailedPC" ? unrailedPc : null;
                AppDomain.CurrentDomain.AssemblyResolve += resolver;

                try
                {
                    session = CreateSimulatedSession(
                        Path.Combine(tempDir, "clean"),
                        (s, _) =>
                        {
                            IModRegistries r = s.Registries.CreateScopedRegistries("industrial_rails", ModEnvironment.Both);
                            r.Wagons.Register(
                                new ResourceId("industrial_rails", "wagons/laser_miner"),
                                new WagonDefinition.Builder(new ResourceId("industrial_rails", "m1")).WithFootprint(1.6f, 0.9f).Build());
                            r.Locomotives.Register(
                                new ResourceId("industrial_rails", "locos/fusion_engine"),
                                new LocomotiveDefinition.Builder(new ResourceId("industrial_rails", "m2")).Build());
                            r.Items.Register(
                                new ResourceId("industrial_rails", "items/plasma_core"),
                                new ItemDefinition.Builder(new ResourceId("industrial_rails", "m3")).WithCollisionRadius(0.2f).Build());
                            r.Entities.Register(
                                new ResourceId("industrial_rails", "npcs/drone_bot"),
                                new EntityDefinition.Builder(new ResourceId("industrial_rails", "m4")).WithSize(0.8f, 0.8f).Build());
                            r.Tiles.Register(
                                new ResourceId("industrial_rails", "tiles/reinforced_rock"),
                                new TileDefinition.Builder(new ResourceId("industrial_rails", "m5")).Build());
                        });

                    SymbolBindingManager symbols = SymbolBindingManager.LoadOrGenerate(session, unrailedPc, pcBytes, logger: null);
                    var generator = new DynamicEntityTypeGenerator(symbols, logger: null);
                    generator.SetIdMapping(session.IdMapping);
                    int emittedCount = generator.GenerateAll(session.IdMapping.CanonicalEntities);
                    Assert(emittedCount == 5, "Expected 5 emitted dynamic entity types, got " + emittedCount);

                    Assert(EntityCreatorInjectionHook.Install(harmony, session, symbols, generator, logger: null),
                        "EntityCreatorInjectionHook.Install failed.");

                    Type jcType = symbols.ResolveType(SymbolKeys.Types.EntityCreator);
                    FieldInfo idToTypeField = jcType.GetField("BEb", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    FieldInfo typeToIdField = jcType.GetField("BEC", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    FieldInfo typeToFactoryField = jcType.GetField("BEc", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

                    // 1. Construct live j.jc() -> triggers j.jc::A() -> our Postfix -> j.jc::B() (reverse BEC dictionary!)
                    object jc1 = Activator.CreateInstance(jcType);
                    var beb1 = (Dictionary<ushort, Type>)idToTypeField.GetValue(jc1);
                    var bec1 = (Dictionary<Type, ushort>)typeToIdField.GetValue(jc1);
                    var factories1 = (System.Collections.IDictionary)typeToFactoryField.GetValue(jc1);

                    Assert(beb1.Count == 246 + 5 && bec1.Count == 246 + 5,
                        "Expected 251 bidirectional entries in j.jc, got BEb=" + beb1.Count + ", BEC=" + bec1.Count);

                    for (ushort netId = 4096; netId < 4096 + 5; netId++)
                    {
                        Assert(beb1.TryGetValue(netId, out Type dynType), "Missing ushort " + netId + " in j.jc.BEb.");
                        Assert(bec1.TryGetValue(dynType, out ushort reverseId) && reverseId == netId,
                            "Reverse j.jc.BEC mismatch for " + dynType.FullName);
                        Assert(typeof(IModdedEntityProxy).IsAssignableFrom(dynType),
                            "Emitted type must implement IModdedEntityProxy: " + dynType.FullName);
                        Assert(factories1.Contains(dynType), "Factory dictionary j.jc.BEc missing " + dynType.FullName);
                    }

                    // Verify emitted parameterless constructor IL, IModdedEntityProxy getters, & exact Func<j.jF> factory delegates
                    // across all 5 replicable entity categories (without invoking vanilla UnrailedPC graphics/UI singletons in headless runner)
                    Type entityBaseType = symbols.ResolveType(SymbolKeys.Types.EntityBase);
                    Type expectedFuncType = typeof(Func<>).MakeGenericType(entityBaseType);
                    GeneratedEntityBinding itemBinding = null;
                    foreach (GeneratedEntityBinding b in generator.Bindings.Values)
                    {
                        Assert(entityBaseType.IsAssignableFrom(b.EmittedType), "Emitted type must inherit j.jF: " + b.EmittedType.FullName);
                        ConstructorInfo ctor = b.EmittedType.GetConstructor(Type.EmptyTypes);
                        Assert(ctor != null && ctor.IsPublic, "Emitted type missing public parameterless .ctor: " + b.EmittedType.FullName);
                        Assert(b.FactoryDelegate != null && b.FactoryDelegate.GetType() == expectedFuncType,
                            "Factory delegate must be exact Func<j.jF>.");
                        var uninit = (IModdedEntityProxy)FormatterServices.GetUninitializedObject(b.EmittedType);
                        Assert(uninit.DefinitionId.Equals(b.Id) && uninit.Category == b.Category,
                            "Emitted IModdedEntityProxy getters mismatch on " + b.EmittedType.FullName);
                        if (b.Id.Path == "items/plasma_core") itemBinding = b;
                    }
                    Assert(itemBinding != null, "Missing plasma_core binding.");

                    // 2. Rebind IDs (simulating Host Event 181 or Save Sidecar load with custom IDs 5000..5004) and construct a SECOND j.jc()!
                    var customHostMap = new Dictionary<ResourceId, ushort>
                    {
                        [new ResourceId("industrial_rails", "wagons/laser_miner")] = 5000,
                        [new ResourceId("industrial_rails", "locos/fusion_engine")] = 5001,
                        [new ResourceId("industrial_rails", "items/plasma_core")] = 5002,
                        [new ResourceId("industrial_rails", "npcs/drone_bot")] = 5003,
                        [new ResourceId("industrial_rails", "tiles/reinforced_rock")] = 5004
                    };
                    Assert(session.IdMapping.ApplyHostSync(customHostMap, new Dictionary<ResourceId, int>(), out string syncErr),
                        "ApplyHostSync failed: " + syncErr);

                    object jc2 = Activator.CreateInstance(jcType);
                    var beb2 = (Dictionary<ushort, Type>)idToTypeField.GetValue(jc2);
                    var bec2 = (Dictionary<Type, ushort>)typeToIdField.GetValue(jc2);
                    Assert(beb2[5002] == itemBinding.EmittedType && bec2[itemBinding.EmittedType] == 5002,
                        "Second j.jc instance did not pick up rebound Host ID 5002!");

                    // Live in-place resync: first j.jc (jc1) MUST ALSO have been automatically resynchronized to 5002!
                    Assert(beb1.ContainsKey(5002) && beb1[5002] == itemBinding.EmittedType && bec1[itemBinding.EmittedType] == 5002 && !beb1.ContainsKey(4096),
                        "Existing live j.jc (jc1) was not auto-resynchronized after ApplyHostSync!");
                }
                finally
                {
                    AppDomain.CurrentDomain.AssemblyResolve -= resolver;
                }
            }
            finally
            {
                harmony.UnpatchSelf();
                session?.LogManager.FlushAndClose();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private sealed class NetSimWagonBehavior : WagonBehavior
        {
            public readonly ISyncedProperty<int> Charge;
            public readonly ISyncedProperty<float> Tank;
            public NetSimWagonBehavior()
            {
                Charge = DefineSynced<int>("charge", 7);
                Tank = DefineSynced<float>("tank", 2.5f);
            }
        }

        private static void TestEvent181And182WagonExtensionSync()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_netsim_ext_" + Guid.NewGuid().ToString("N"));
            RuntimeSession hostSession = null;
            RuntimeSession clientSession = null;
            try
            {
                hostSession = CreateSimulatedSession(Path.Combine(tempDir, "host"), null);
                clientSession = CreateSimulatedSession(Path.Combine(tempDir, "client"), null);

                var hostSnapshot = new List<VanillaCarriageExtensionWireEntry>
                {
                    new VanillaCarriageExtensionWireEntry
                    {
                        TrainId = 0,
                        CarriageIndex = 1,
                        EntityNetId = 101,
                        WagonTypeId = "unrailed:storage_wagon",
                        ExtendedLevel = 4,
                        AttachedModules = new List<string> { "industrial_rails:cooler" },
                        SyncedProperties = new Dictionary<string, SyncedWireValue>
                        {
                            ["0:industrial_rails:cooler:coolant"] = SyncedWireValue.FromSingle(42.5f)
                        }
                    }
                };
                hostSession.VanillaExtensionWireExporter = () => hostSnapshot;

                var clientApplied = new List<IReadOnlyList<VanillaCarriageExtensionWireEntry>>();
                int clientCleared = 0;
                clientSession.VanillaExtensionWireApplier = entries => clientApplied.Add(entries);
                clientSession.VanillaExtensionClearHandler = () => clientCleared++;

                int hostAppliedCount = 0;
                hostSession.VanillaExtensionWireApplier = _ => hostAppliedCount++;

                bool leakedToModChannel = false;
                INetworkService clientNet = clientSession.Multiplayer.CreateScopedNetworkService("industrial_rails");
                clientNet.RegisterChannel(new ResourceId("industrial_rails", "reactor_state"), (_, __) => leakedToModChannel = true);

                var room = new SimulatedPhotonRoom();
                room.AddPeer(1, isHost: true, hostSession);
                SimulatedPeerTransport clientTransport = room.AddPeer(2, isHost: false, clientSession);
                room.NotifyPeerJoined(2);
                room.PumpAll();

                Assert(clientApplied.Count >= 1 && clientApplied[0].Count == 1 && clientApplied[0][0].ExtendedLevel == 4,
                    "Event 181 did not deliver initial VanillaTrainExtensions snapshot to client.");

                // Host sends Event 182 internal delta
                hostSnapshot[0].SyncedProperties["0:industrial_rails:cooler:coolant"] = SyncedWireValue.FromSingle(17.25f);
                hostSession.Multiplayer.BroadcastWagonExtensionDelta(hostSnapshot);
                room.PumpAll();
                Assert(clientApplied.Count >= 2 && Math.Abs(clientApplied[clientApplied.Count - 1][0].SyncedProperties["0:industrial_rails:cooler:coolant"].AsSingle() - 17.25f) < 0.001f,
                    "Event 182 delta did not reach client.");
                Assert(!leakedToModChannel, "Internal onrailed:wagon_ext_sync channel must NEVER leak to mod handlers.");

                // Client spoofs Event 182 toward Host -> MUST be dropped
                byte[] spoofPayload = OnRailedWireProtocol.EncodeWagonExtensionDelta(hostSnapshot);
                byte[] spoofFrame = OnRailedWireProtocol.EncodeChannelMessage(
                    OnRailedEventCodes.ChannelReliable,
                    OnRailedEventCodes.WagonExtensionSyncChannel,
                    spoofPayload);
                clientTransport.SendToPeer(OnRailedEventCodes.ChannelReliable, spoofFrame, reliable: true, targetPeerId: 1);
                room.PumpAll();
                Assert(hostAppliedCount == 0, "Host must drop spoofed Event 182 wagon extension delta from non-host peer.");

                // Disconnect clears remote extensions
                clientTransport.Disconnect();
                Assert(clientCleared >= 1, "Client disconnect must clear remote vanilla wagon extensions.");
            }
            finally
            {
                hostSession?.LogManager.FlushAndClose();
                clientSession?.LogManager.FlushAndClose();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static void TestLiveDynamicEntityBehaviorAndSyncedSlotCollection()
        {
            string exePath = Path.Combine(GameDir, "UnrailedGame.exe");
            if (!File.Exists(exePath))
            {
                Console.WriteLine("  [SKIP] UnrailedGame.exe not found.");
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_m5_dyn_" + Guid.NewGuid().ToString("N"));
            RuntimeSession session = null;
            try
            {
                byte[] pcBytes = UnrailedPackerDecryptor.ExtractUnrailedPcBytes(exePath);
                ResolveEventHandler resolver = (s, e) =>
                {
                    string shortName = new AssemblyName(e.Name).Name;
                    string candidate = Path.Combine(GameDir, shortName + ".dll");
                    return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
                };
                AppDomain.CurrentDomain.AssemblyResolve += resolver;
                try
                {
                    Assembly pcAsm = Assembly.Load(pcBytes);
                    NetSimWagonBehavior lastBehavior = null;
                    session = CreateSimulatedSession(tempDir, (s, _) =>
                    {
                        IModRegistries r = s.Registries.CreateScopedRegistries("industrial_rails", ModEnvironment.Both);
                        r.Wagons.Register(
                            new ResourceId("industrial_rails", "hybrid_probe"),
                            new WagonDefinition.Builder(new ResourceId("industrial_rails", "m_hybrid"), () => lastBehavior = new NetSimWagonBehavior())
                                .WithMaxLevel(5)
                                .Build());
                        r.Locomotives.Register(new ResourceId("industrial_rails", "proto_loco"), new LocomotiveDefinition.Builder(new ResourceId("industrial_rails", "m_loco")).Build());
                        r.Items.Register(new ResourceId("industrial_rails", "cell"), new ItemDefinition.Builder(new ResourceId("industrial_rails", "m_cell")).Build());
                        r.Entities.Register(new ResourceId("industrial_rails", "bot"), new EntityDefinition.Builder(new ResourceId("industrial_rails", "m_bot")).Build());
                        r.Tiles.Register(new ResourceId("industrial_rails", "ore"), new TileDefinition.Builder(new ResourceId("industrial_rails", "m_ore")).Build());
                    });

                    SymbolBindingManager symbols = SymbolBindingManager.LoadOrGenerate(session, pcAsm, pcBytes, session.CreateLogger("SymTest"));
                    var gen = new DynamicEntityTypeGenerator(symbols, session.CreateLogger("DynGen"));
                    gen.SetIdMapping(session.IdMapping);
                    ModdedEntityRuntimeBridge.Initialize(session, symbols, gen, session.CreateLogger("BridgeTest"));
                    int count = gen.GenerateAll(session.IdMapping.CanonicalEntities);
                    Assert(count == 5, "Expected 5 emitted dynamic types, got " + count);

                    Assert(gen.TryGetBinding(new ResourceId("industrial_rails", "hybrid_probe"), out GeneratedEntityBinding wagonBinding),
                        "Missing wagon binding.");

                    // Allocate uninitialized instance, initialize base Mc synced flag (byt = true as Mc..ctor sets), & test virtual ax(), F(), A(ref iG), slot count == 17+2 <= 32, and m()!
                    object wagon = FormatterServices.GetUninitializedObject(wagonBinding.EmittedType);
                    Type spatialType = symbols.ResolveType(SymbolKeys.Types.SpatialBase);
                    FieldInfo bytField = spatialType?.GetField("byt", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    bytField?.SetValue(wagon, true);
                    FieldInfo byUField = spatialType?.GetField("byU", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    Type rateEnum = symbols.ResolveType(SymbolKeys.Types.SyncedRateEnum);
                    if (byUField != null && rateEnum != null) byUField.SetValue(wagon, Enum.ToObject(rateEnum, 1));
                    // Ensure DCw list isn't null if Dispose iterates children
                    MethodInfo getTypeEnum = symbols.ResolveMethod(SymbolKeys.Methods.WagonBaseGetTypeEnum);
                    byte virtualByte = Convert.ToByte(getTypeEnum.Invoke(wagon, null));
                    Assert(virtualByte >= 32 && virtualByte <= 191, "Expected virtual HH byte in [32,191], got " + virtualByte);

                    MethodInfo initSynced = symbols.ResolveMethod(SymbolKeys.Methods.EntityBaseInitSynced);
                    initSynced.Invoke(wagon, null);

                    // Verify 2 custom synced slots were bound and populated
                    Array slots = ((IModdedEntityProxy)wagon).GetModdedSyncSlots();
                    Assert(slots != null && slots.Length == 2, "Expected 2 custom synced slots in __onrailedSyncSlots, got " + (slots == null ? 0 : slots.Length));

                    // Verify real native LP<int> and LP<float> read/write round-trip on live bound instance
                    Assert(lastBehavior != null && lastBehavior.Charge.Value == 7 && Math.Abs(lastBehavior.Tank.Value - 2.5f) < 0.001f,
                        "Initial native LP<T> synced property values mismatch.");
                    lastBehavior.Charge.Value = 42;
                    lastBehavior.Tank.Value = 9.75f;
                    Assert(lastBehavior.Charge.Value == 42 && Math.Abs(lastBehavior.Tank.Value - 9.75f) < 0.001f,
                        "Native LP<T> synced property write/read round-trip failed.");

                    // Run real CollectSynced A(ref iG) on emitted wagon AND compare with vanilla StorageWagon (p.pQ)
                    // (PL declares 17 slots; PL.F() calls .f() on 5 unused position/velocity slots: byQ, byq, cHt, cHU, byR -> 12 active base + 2 custom = 14 <= 32).
                    Type collectorType = symbols.ResolveType(SymbolKeys.Types.SyncedPropCollector);
                    MethodInfo collectMethod = symbols.ResolveMethod(SymbolKeys.Methods.EntityBaseCollectSynced);
                    FieldInfo countField = collectorType.GetField("ayo", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

                    object boxedCollector = Activator.CreateInstance(collectorType);
                    object[] collectArgs = { boxedCollector };
                    collectMethod.Invoke(wagon, collectArgs);
                    int collectedCount = countField != null ? Convert.ToInt32(countField.GetValue(collectArgs[0])) : -1;

                    // Verify native PL.A hierarchy has 12 active base slots + 2 custom slots = 14 (and <= 32 hard ceiling)
                    Assert(collectedCount == 14, "Expected CollectSynced slot count 14 (12 active base [17 declared - 5 disabled by PL.F()] + 2 custom <= 32), got " + collectedCount);
                    Assert(collectedCount <= 32, "Native i.iG 32-slot limit exceeded!");

                    // Verify virtual override ax() and Dispose frees custom slots safely
                    ModdedEntityRuntimeBridge.OnEntityDisposed(wagon);
                }
                finally
                {
                    AppDomain.CurrentDomain.AssemblyResolve -= resolver;
                }
            }
            finally
            {
                session?.LogManager.FlushAndClose();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private sealed class QueuedPacket
        {
            public int SenderPeerId;
            public int? TargetPeerId;
            public byte EventCode;
            public byte[] Data;
        }

        private sealed class SimulatedPhotonRoom
        {
            private readonly Dictionary<int, SimulatedPeerTransport> _peers = new Dictionary<int, SimulatedPeerTransport>();
            private readonly Queue<QueuedPacket> _wireQueue = new Queue<QueuedPacket>();

            public SimulatedPeerTransport AddPeer(int peerId, bool isHost, RuntimeSession session)
            {
                var t = new SimulatedPeerTransport(this, peerId, isHost, session);
                _peers[peerId] = t;
                session.Multiplayer.AttachTransport(t);
                return t;
            }

            public void RemovePeer(int peerId)
            {
                _peers.Remove(peerId);
                foreach (SimulatedPeerTransport p in _peers.Values)
                {
                    p.Session.Multiplayer.OnPeerLeft(peerId);
                }
            }

            public void NotifyPeerJoined(int joinedPeerId)
            {
                var snapshot = new List<SimulatedPeerTransport>(_peers.Values);
                for (int i = 0; i < snapshot.Count; i++)
                {
                    snapshot[i].Session.Multiplayer.OnPeerJoined(joinedPeerId);
                }
            }

            public void Enqueue(int senderPeerId, int? targetPeerId, byte eventCode, byte[] data)
            {
                _wireQueue.Enqueue(new QueuedPacket
                {
                    SenderPeerId = senderPeerId,
                    TargetPeerId = targetPeerId,
                    EventCode = eventCode,
                    Data = (byte[])data.Clone()
                });
            }

            public int GetHostPeerId()
            {
                foreach (SimulatedPeerTransport p in _peers.Values)
                {
                    if (p.IsConnected && p.IsHost) return p.LocalPeerId;
                }
                return -1;
            }

            public void PumpAll()
            {
                int guard = 0;
                while (_wireQueue.Count > 0 && guard++ < 1000)
                {
                    QueuedPacket pkt = _wireQueue.Dequeue();
                    if (pkt.TargetPeerId.HasValue)
                    {
                        if (_peers.TryGetValue(pkt.TargetPeerId.Value, out SimulatedPeerTransport dest) && dest.IsConnected)
                        {
                            dest.Session.Multiplayer.EnqueueIncomingPhotonEvent(pkt.SenderPeerId, pkt.EventCode, pkt.Data, pkt.Data.Length);
                            dest.Session.Multiplayer.PumpPendingEvents();
                        }
                    }
                    else
                    {
                        var snapshot = new List<SimulatedPeerTransport>(_peers.Values);
                        for (int i = 0; i < snapshot.Count; i++)
                        {
                            SimulatedPeerTransport dest = snapshot[i];
                            if (dest.IsConnected && dest.LocalPeerId != pkt.SenderPeerId)
                            {
                                dest.Session.Multiplayer.EnqueueIncomingPhotonEvent(pkt.SenderPeerId, pkt.EventCode, pkt.Data, pkt.Data.Length);
                                dest.Session.Multiplayer.PumpPendingEvents();
                            }
                        }
                    }
                }
            }
        }

        private sealed class SimulatedPeerTransport : IPhotonTransportAdapter
        {
            private readonly SimulatedPhotonRoom _room;
            public RuntimeSession Session { get; }
            public bool IsConnected { get; private set; } = true;
            public bool IsHost { get; }
            public int LocalPeerId { get; }
            public int HostPeerId => _room.GetHostPeerId();

            public SimulatedPeerTransport(SimulatedPhotonRoom room, int peerId, bool isHost, RuntimeSession session)
            {
                _room = room;
                LocalPeerId = peerId;
                IsHost = isHost;
                Session = session;
            }

            public void SendToPeer(byte eventCode, byte[] data, bool reliable, int targetPeerId)
            {
                if (!IsConnected) return;
                _room.Enqueue(LocalPeerId, targetPeerId, eventCode, data);
            }

            public void Broadcast(byte eventCode, byte[] data, bool reliable)
            {
                if (!IsConnected) return;
                _room.Enqueue(LocalPeerId, null, eventCode, data);
            }

            public void Disconnect()
            {
                if (!IsConnected) return;
                IsConnected = false;
                _room.RemovePeer(LocalPeerId);
                Session.Multiplayer.OnDisconnected();
            }
        }

        private static void TestLowLevelRawNetworkRouting()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_netsim_llnet_" + Guid.NewGuid().ToString("N"));
            RuntimeSession hostSession = null;
            RuntimeSession clientSession = null;
            try
            {
                hostSession = CreateSimulatedSession(Path.Combine(tempDir, "host"), null);
                clientSession = CreateSimulatedSession(Path.Combine(tempDir, "client"), null);

                var room = new SimulatedPhotonRoom();
                room.AddPeer(1, true, hostSession);
                room.AddPeer(2, false, clientSession);

                ILowLevelNetworkService hostRaw = hostSession.Multiplayer.CreateScopedLowLevelNetworkService("industrial_rails");
                ILowLevelNetworkService clientRaw = clientSession.Multiplayer.CreateScopedLowLevelNetworkService("industrial_rails");

                byte[] receivedRel = null;
                byte[] receivedUnrel = null;
                ushort relSub = 0;
                bool relFromHost = false;

                clientRaw.RegisterHandler(7, (ctx, seg) =>
                {
                    relSub = ctx.SubChannelId;
                    relFromHost = ctx.IsFromHost;
                    receivedRel = new byte[seg.Count];
                    Buffer.BlockCopy(seg.Array, seg.Offset, receivedRel, 0, seg.Count);
                });
                hostRaw.RegisterHandler(9, (ctx, seg) =>
                {
                    receivedUnrel = new byte[seg.Count];
                    Buffer.BlockCopy(seg.Array, seg.Offset, receivedUnrel, 0, seg.Count);
                });

                // Unverified client -> host packet must be dropped
                hostSession.Multiplayer.EnqueueIncomingPhotonEvent(
                    99,
                    OnRailedEventCodes.ChannelUnreliable,
                    OnRailedWireProtocol.EncodeChannelMessage(OnRailedEventCodes.ChannelUnreliable, new ResourceId("industrial_rails", "ll_raw/9"), new byte[] { 1, 2, 3 }),
                    OnRailedWireProtocol.EncodeChannelMessage(OnRailedEventCodes.ChannelUnreliable, new ResourceId("industrial_rails", "ll_raw/9"), new byte[] { 1, 2, 3 }).Length);
                hostSession.Multiplayer.PumpPendingEvents();
                Assert(receivedUnrel == null, "Unverified peer packet must be dropped.");

                // Handshake & Event 181 sync
                hostSession.Multiplayer.OnPeerJoined(2);
                room.PumpAll();
                Assert(clientSession.Multiplayer.IsClientSyncCompleted, "Client handshake must complete.");

                // Sliced ArraySegment reliable send host -> client
                byte[] bigBuf = { 0xAA, 0x11, 0x22, 0x33, 0xBB };
                hostRaw.Broadcast(7, new ArraySegment<byte>(bigBuf, 1, 3), NetworkDelivery.Reliable);
                room.PumpAll();
                Assert(relSub == 7 && relFromHost && receivedRel != null && receivedRel.Length == 3 &&
                       receivedRel[0] == 0x11 && receivedRel[1] == 0x22 && receivedRel[2] == 0x33,
                    "Reliable ArraySegment delivery mismatch.");

                // Unreliable send client -> host
                clientRaw.SendToHost(9, new ArraySegment<byte>(new byte[] { 0x7F, 0x80 }), NetworkDelivery.Unreliable);
                room.PumpAll();
                Assert(receivedUnrel != null && receivedUnrel.Length == 2 && receivedUnrel[0] == 0x7F && receivedUnrel[1] == 0x80,
                    "Unreliable SendToHost mismatch.");

                // Payload cap enforcement
                bool threwCap = false;
                try
                {
                    hostRaw.Broadcast(7, new ArraySegment<byte>(new byte[hostRaw.MaxPayloadBytes + 1]), NetworkDelivery.Reliable);
                }
                catch (ArgumentOutOfRangeException)
                {
                    threwCap = true;
                }
                Assert(threwCap, "Oversized raw payload must throw ArgumentOutOfRangeException.");
            }
            finally
            {
                hostSession?.LogManager.FlushAndClose();
                clientSession?.LogManager.FlushAndClose();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static void TestLowLevelCustomAnchorOnLiveBinary()
        {
            string exePath = Path.Combine(GameDir, "UnrailedGame.exe");
            if (!File.Exists(exePath))
            {
                Console.WriteLine("  (Skipped live custom anchor test: UnrailedGame.exe not present)");
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_llsym_" + Guid.NewGuid().ToString("N"));
            RuntimeSession session = null;
            try
            {
                byte[] pcBytes = UnrailedPackerDecryptor.ExtractUnrailedPcBytes(exePath);
                Assembly unrailedPc = Assembly.Load(pcBytes);
                ResolveEventHandler resolver = (s, e) => new AssemblyName(e.Name).Name == "UnrailedPC" ? unrailedPc : null;
                AppDomain.CurrentDomain.AssemblyResolve += resolver;
                try
                {
                    session = CreateSimulatedSession(tempDir, null);
                    SymbolBindingManager coreSymbols = SymbolBindingManager.LoadOrGenerate(session, unrailedPc, pcBytes, logger: null);
                    var llSymbols = new LowLevelSymbolService(session, coreSymbols, unrailedPc, pcBytes, logger: null);
                    ILowLevelSymbolResolver modResolver = llSymbols.CreateScopedResolver("anchor_probe");

                    modResolver.RegisterAnchor(new TestTutorialSymbolAnchor());

                    Assert(modResolver.TryResolveType(TestTutorialSymbolAnchor.KeyTutorialType, out Type tutT) &&
                           tutT.FullName == "n.nO",
                        "Expected n.nO, got " + (tutT != null ? tutT.FullName : "<null>"));
                    Assert(modResolver.TryResolveMethod(TestTutorialSymbolAnchor.KeySetupStandard, out MethodBase setupM) &&
                           setupM.DeclaringType.FullName == "m.mF" && setupM.Name == "ao",
                        "Expected m.mF::ao(), got " + (setupM != null ? setupM.DeclaringType.FullName + "::" + setupM.Name : "<null>"));

                    string cacheFile = Path.Combine(tempDir, "onrailed", "bindings", session.GameBuildId + ".mod.anchor_probe.json");
                    Assert(File.Exists(cacheFile), "Mod anchor cache file must be written: " + cacheFile);

                    // Reload from cache without raw bytes
                    var llSymbolsCached = new LowLevelSymbolService(session, coreSymbols, unrailedPc, rawUnrailedPcBytes: null, logger: null);
                    ILowLevelSymbolResolver cachedResolver = llSymbolsCached.CreateScopedResolver("anchor_probe");
                    cachedResolver.RegisterAnchor(new TestTutorialSymbolAnchor());
                    Assert(cachedResolver.TryResolveMethod(TestTutorialSymbolAnchor.KeySetupStandard, out MethodBase cachedSetup) && cachedSetup.Name == "ao",
                        "Cached custom anchor reload failed.");
                }
                finally
                {
                    AppDomain.CurrentDomain.AssemblyResolve -= resolver;
                }
            }
            finally
            {
                session?.LogManager.FlushAndClose();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static class SamplePatchTarget
        {
            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
            public static int Compute(int x) { return x + 1; }
        }

        private static void SamplePostfixDouble(ref int __result) { __result *= 2; }
        private static void SamplePrefixAddTen(ref int __0) { __0 += 10; }

        private static void TestLowLevelPatchManagerGuard()
        {
            string exePath = Path.Combine(GameDir, "UnrailedGame.exe");
            if (!File.Exists(exePath))
            {
                Console.WriteLine("  (Skipped live patch manager guard test: UnrailedGame.exe not present)");
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_llpatch_" + Guid.NewGuid().ToString("N"));
            RuntimeSession session = null;
            try
            {
                byte[] pcBytes = UnrailedPackerDecryptor.ExtractUnrailedPcBytes(exePath);
                Assembly unrailedPc = Assembly.Load(pcBytes);
                ResolveEventHandler resolver = (s, e) => new AssemblyName(e.Name).Name == "UnrailedPC" ? unrailedPc : null;
                AppDomain.CurrentDomain.AssemblyResolve += resolver;
                try
                {
                    session = CreateSimulatedSession(tempDir, null);
                    SymbolBindingManager coreSymbols = SymbolBindingManager.LoadOrGenerate(session, unrailedPc, pcBytes, logger: null);
                    var mgr = new LowLevelPatchManager(coreSymbols, logger: null);
                    ILowLevelPatchService svcA = mgr.CreateScopedService("mod_a");
                    ILowLevelPatchService svcB = mgr.CreateScopedService("mod_b");

                    var dummyPostfix = typeof(Program).GetMethod(nameof(SamplePostfixDouble), BindingFlags.Static | BindingFlags.NonPublic);
                    var dummyPrefix = typeof(Program).GetMethod(nameof(SamplePrefixAddTen), BindingFlags.Static | BindingFlags.NonPublic);

                    // Protected isolation targets must throw UnauthorizedAccessException (fail-closed)
                    MethodInfo crashDumper = coreSymbols.ResolveMethod(SymbolKeys.Methods.CrashLaunchDumper);
                    MethodInfo joinCreate = coreSymbols.ResolveMethod(SymbolKeys.Methods.PhotonJoinOrCreateRoom);
                    MethodInfo onEvent = coreSymbols.ResolveMethod(SymbolKeys.Methods.PhotonOnEventCallback);
                    MethodInfo saveWrite = coreSymbols.ResolveMethod(SymbolKeys.Methods.SaveWriteEncrypted);
                    MethodInfo beginOpen = typeof(Microsoft.Xna.Framework.Storage.StorageDevice).GetMethod(
                        "BeginOpenContainer",
                        BindingFlags.Public | BindingFlags.Instance,
                        null,
                        new[] { typeof(string), typeof(AsyncCallback), typeof(object) },
                        null);
                    MethodInfo onRailedApiMethod = typeof(ResourceId).GetMethod("TryParse", new[] { typeof(string), typeof(ResourceId).MakeByRefType() });

                    foreach (MethodBase protectedTarget in new MethodBase[] { crashDumper, joinCreate, onEvent, saveWrite, beginOpen, onRailedApiMethod })
                    {
                        bool denied = false;
                        try
                        {
                            svcA.Patch(protectedTarget, new LowLevelPatchSpec.Builder().WithPostfix(dummyPostfix).Build());
                        }
                        catch (UnauthorizedAccessException)
                        {
                            denied = true;
                        }
                        Assert(denied, "Protected target must be denied: " + protectedTarget);
                    }

                    // Normal target patching + multi-mod chaining + Unpatch + UnpatchAll
                    MethodInfo target = typeof(SamplePatchTarget).GetMethod(nameof(SamplePatchTarget.Compute), BindingFlags.Public | BindingFlags.Static);
                    LowLevelPatchHandle hA = svcA.Patch(target, new LowLevelPatchSpec.Builder().WithPostfix(dummyPostfix).Build());
                    Assert(SamplePatchTarget.Compute(4) == 10, "Expected (4+1)*2=10 after mod_a postfix.");

                    LowLevelPatchHandle hB = svcB.Patch(target, new LowLevelPatchSpec.Builder().WithPrefix(dummyPrefix).Build());
                    Assert(SamplePatchTarget.Compute(4) == 30, "Expected ((4+10)+1)*2=30 after mod_b prefix + mod_a postfix.");
                    Assert(mgr.FormatActivePatchesReport().Count == 2, "Expected 2 active scoped patches reported.");

                    Assert(svcA.Unpatch(hA), "mod_a Unpatch must succeed.");
                    Assert(SamplePatchTarget.Compute(4) == 15, "Expected (4+10)+1=15 after mod_a unpatch.");
                    Assert(svcB.UnpatchAll() == 1 && !svcB.Unpatch(hB), "mod_b UnpatchAll must clear remaining patch.");
                    Assert(SamplePatchTarget.Compute(4) == 5, "Expected restored 4+1=5.");
                }
                finally
                {
                    AppDomain.CurrentDomain.AssemblyResolve -= resolver;
                }
            }
            finally
            {
                session?.LogManager.FlushAndClose();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static void TestPhotonRoomPollingHandshakeWithout255Callback()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_poll_mp_" + Guid.NewGuid().ToString("N"));
            RuntimeSession hostSession = null;
            RuntimeSession clientSession = null;
            try
            {
                IConfigEntry<bool> hostAddStarting = null;
                IConfigEntry<bool> clientAddStarting = null;

                void RegisterWagon(RuntimeSession s)
                {
                    IModRegistries r = s.Registries.CreateScopedRegistries("industrial_rails", ModEnvironment.Both);
                    r.Wagons.Register(
                        new ResourceId("industrial_rails", "rubiks_wagon"),
                        new WagonDefinition.Builder(new ResourceId("industrial_rails", "m_rubiks")).Build());
                }

                hostSession = CreateSimulatedSession(Path.Combine(tempDir, "host"), (s, cfg) =>
                {
                    RegisterWagon(s);
                    hostAddStarting = cfg.Bind("Gameplay", "add_to_starting_train", false, "", SyncPolicy.HostEnforced);
                });
                clientSession = CreateSimulatedSession(Path.Combine(tempDir, "client"), (s, cfg) =>
                {
                    RegisterWagon(s);
                    clientAddStarting = cfg.Bind("Gameplay", "add_to_starting_train", false, "", SyncPolicy.HostEnforced);
                });

                var room = new SimulatedPhotonRoom();
                room.AddPeer(1, isHost: true, hostSession);
                room.AddPeer(2, isHost: false, clientSession);

                // 1. Before BMJ populates (empty peer list), SyncRoomMembership must wait without sending Event 180
                hostSession.Multiplayer.SyncRoomMembership(true, 1, false, -1, new int[0], 0.016);
                clientSession.Multiplayer.SyncRoomMembership(true, 2, false, -1, new int[0], 0.016);
                room.PumpAll();
                Assert(!clientSession.Multiplayer.IsClientSyncCompleted, "Must not complete sync before BMJ includes localPeerId.");

                // 2. Host enters room alone (peers=[1]), then Client joins (peers=[1, 2]) — NO 255 callback fired!
                hostSession.Multiplayer.SyncRoomMembership(true, 1, true, 1, new[] { 1 }, 0.016);
                room.PumpAll();
                Assert(!hostSession.Multiplayer.IsPeerVerified(2), "Peer 2 has not joined yet.");

                hostSession.Multiplayer.SyncRoomMembership(true, 1, true, 1, new[] { 1, 2 }, 0.08);
                clientSession.Multiplayer.SyncRoomMembership(true, 2, false, 1, new[] { 1, 2 }, 0.08);
                room.PumpAll();

                Assert(hostSession.Multiplayer.IsPeerVerified(2), "Host must verify peer 2 via room-polling handshake.");
                Assert(clientSession.Multiplayer.IsClientSyncCompleted, "Client must complete Event 181 sync via room-polling handshake.");
                Assert(clientAddStarting.Value == false, "Initial HostEnforced value should be false.");

                // 3. Host edits Lobby MOD settings and re-broadcasts Event 181
                hostAddStarting.Value = true;
                hostSession.Multiplayer.BroadcastUpdatedRegistrySync();
                room.PumpAll();
                Assert(clientAddStarting.Value == true,
                    "Client must receive updated HostEnforced config after Host Lobby edit.");

                // 4. Client leaves room via opLeaveRoom (no explicit Disconnect() hook) -> both sides reset cleanly
                hostSession.Multiplayer.SyncRoomMembership(true, 1, true, 1, new[] { 1 }, 0.08);
                clientSession.Multiplayer.SyncRoomMembership(false, -1, false, -1, new int[0], 0.08);
                hostSession.Multiplayer.PumpPendingEvents();
                clientSession.Multiplayer.PumpPendingEvents();
                room.PumpAll();

                Assert(!hostSession.Multiplayer.IsPeerVerified(2), "Host must clear departed peer 2 from verified set.");
                Assert(!clientSession.Multiplayer.IsClientSyncCompleted, "Client must clear sync state after leaving room.");
                Assert(clientAddStarting.Value == false,
                    "Client must restore local config default after leaving room.");
            }
            finally
            {
                hostSession?.LogManager.FlushAndClose();
                clientSession?.LogManager.FlushAndClose();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static void TestTrainNullSimContextRepositionGuardOnLiveBinary()
        {
            string exePath = Path.Combine(GameDir, "UnrailedGame.exe");
            if (!File.Exists(exePath))
            {
                Console.WriteLine("  (Skipped live train guard test: UnrailedGame.exe not present)");
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_trainguard_" + Guid.NewGuid().ToString("N"));
            RuntimeSession session = null;
            var harmony = new Harmony("onrailed.test.trainguard." + Guid.NewGuid().ToString("N"));
            try
            {
                byte[] pcBytes = UnrailedPackerDecryptor.ExtractUnrailedPcBytes(exePath);
                Assembly unrailedPc = Assembly.Load(pcBytes);
                ResolveEventHandler resolver = (s, e) => new AssemblyName(e.Name).Name == "UnrailedPC" ? unrailedPc : null;
                AppDomain.CurrentDomain.AssemblyResolve += resolver;
                try
                {
                    session = CreateSimulatedSession(tempDir, null);
                    SymbolBindingManager symbols = SymbolBindingManager.LoadOrGenerate(session, unrailedPc, pcBytes, logger: null);

                    int count = StartingTrainHooks.Install(harmony, session, symbols, logger: null);
                    Assert(count >= 7, "Expected >= 7 StartingTrain + TrainGuard + Client CHD rear-overhang patches installed, got " + count);
                    Assert(StartingTrainHooks.LastRepositionGuardSiteCount == 3,
                        "Expected 3 null-SimContext rail-traversal sites guarded in m.mF::a(Io), got " + StartingTrainHooks.LastRepositionGuardSiteCount);
                }
                finally
                {
                    harmony.UnpatchSelf();
                    AppDomain.CurrentDomain.AssemblyResolve -= resolver;
                }
            }
            finally
            {
                session?.LogManager.FlushAndClose();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static void TestLocalLoopbackPhotonBridgeOnLiveBinary()
        {
            string exePath = Path.Combine(GameDir, "UnrailedGame.exe");
            if (!File.Exists(exePath))
            {
                Console.WriteLine("  (Skipped live loopback test: UnrailedGame.exe not present)");
                return;
            }

            string prevRole = Environment.GetEnvironmentVariable(LocalLoopbackPhotonBridge.EnvModeVar);
            string prevPort = Environment.GetEnvironmentVariable(LocalLoopbackPhotonBridge.EnvPortVar);
            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_loopback_" + Guid.NewGuid().ToString("N"));
            RuntimeSession session = null;
            var harmony = new Harmony("onrailed.test.loopback." + Guid.NewGuid().ToString("N"));
            try
            {
                Environment.SetEnvironmentVariable(LocalLoopbackPhotonBridge.EnvModeVar, "host");
                Environment.SetEnvironmentVariable(LocalLoopbackPhotonBridge.EnvPortVar, "29499");

                byte[] pcBytes = UnrailedPackerDecryptor.ExtractUnrailedPcBytes(exePath);
                Assembly unrailedPc = Assembly.Load(pcBytes);
                ResolveEventHandler resolver = (s, e) => new AssemblyName(e.Name).Name == "UnrailedPC" ? unrailedPc : null;
                AppDomain.CurrentDomain.AssemblyResolve += resolver;
                try
                {
                    session = CreateSimulatedSession(tempDir, null);
                    SymbolBindingManager symbols = SymbolBindingManager.LoadOrGenerate(session, unrailedPc, pcBytes, logger: null);
                    var llSymbols = new LowLevelSymbolService(session, symbols, unrailedPc, pcBytes, logger: null);
                    ILowLevelSymbolResolver scopedSymbols = llSymbols.CreateScopedResolver("onrailed_dev_loopback_mp");

                    int patched = LocalLoopbackPhotonBridge.Install(harmony, scopedSymbols, logger: null);
                    Assert(patched >= 22, "Expected >= 22 LocalLoopbackPhotonBridge patches on a.aP & k.kq, got " + patched);

                    // Exercise a.aP singleton through patched methods: create room, inspect a.aO and a.an, then leave
                    Type apType = symbols.ResolveType(SymbolKeys.Types.PhotonBridge);
                    object apSingleton = apType.GetField("Ew", BindingFlags.Static | BindingFlags.Public).GetValue(null);
                    MethodInfo joinCreate = symbols.ResolveMethod(SymbolKeys.Methods.PhotonJoinOrCreateRoom);
                    MethodInfo getLocalId = apType.GetMethod("F", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                    MethodInfo getRoom = apType.GetMethod("g", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                    MethodInfo getPlayers = apType.GetMethod("G", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                    MethodInfo leaveRoom = apType.GetMethod("e", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);

                    bool created = (bool)joinCreate.Invoke(apSingleton, new object[] { "_onrailed_roomTEST", true, 4, 14, 0, 0 });
                    Assert(created, "Loopback Host opJoinOrCreateRoom must succeed.");
                    Assert((int)getLocalId.Invoke(apSingleton, null) == 1, "Loopback Host peerId must be 1.");

                    object roomStruct = getRoom.Invoke(apSingleton, null);
                    Type aoType = symbols.ResolveType(SymbolKeys.Types.PhotonRoomInfo);
                    string roomName = (string)aoType.GetMethod("A", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null).Invoke(roomStruct, null);
                    int masterId = (int)aoType.GetField("EQ", BindingFlags.Instance | BindingFlags.Public).GetValue(roomStruct);
                    Assert(roomName == "_onrailed_roomTEST", "Room name mismatch: " + roomName);
                    Assert(masterId == 1, "Room MasterPeerId (EQ) must be 1 (not clobbered by Ep off-by-one), got " + masterId);

                    var peers = getPlayers.Invoke(apSingleton, null) as System.Collections.ICollection;
                    Assert(peers != null && peers.Count == 1, "Expected 1 peer (Host) in loopback room.");

                    Assert((bool)leaveRoom.Invoke(apSingleton, null), "Loopback opLeaveRoom must succeed.");
                    Assert((int)getLocalId.Invoke(apSingleton, null) == -1, "LocalPeerId must revert to -1 after leave.");
                }
                finally
                {
                    LocalLoopbackPhotonBridge.ShutdownNetworking();
                    harmony.UnpatchSelf();
                    AppDomain.CurrentDomain.AssemblyResolve -= resolver;
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable(LocalLoopbackPhotonBridge.EnvModeVar, prevRole);
                Environment.SetEnvironmentVariable(LocalLoopbackPhotonBridge.EnvPortVar, prevPort);
                session?.LogManager.FlushAndClose();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static void TestCombatSymbolsAndRemotePlayerKillRelay()
        {
            string exePath = Path.Combine(GameDir, "UnrailedGame.exe");
            Assert(File.Exists(exePath), "UnrailedGame.exe not found at " + exePath);

            string tempDir = Path.Combine(Path.GetTempPath(), "onrailed_netsim_combat_" + Guid.NewGuid().ToString("N"));
            RuntimeSession hostSession = null;
            RuntimeSession clientSession = null;
            try
            {
                // Part A: Live UnrailedPC anchor verification for CreatureBase / CreatureHitEffect / AnimalMarkerInterface / subclasses
                byte[] pcBytes = UnrailedPackerDecryptor.ExtractUnrailedPcBytes(exePath);
                Assembly unrailedPc = Assembly.Load(pcBytes);
                ResolveEventHandler resolver = (s, e) => new AssemblyName(e.Name).Name == "UnrailedPC" ? unrailedPc : null;
                AppDomain.CurrentDomain.AssemblyResolve += resolver;
                try
                {
                    hostSession = CreateSimulatedSession(Path.Combine(tempDir, "host"), null);
                    SymbolBindingManager symbols = SymbolBindingManager.LoadOrGenerate(hostSession, unrailedPc, pcBytes, logger: null);

                    Type creatureBase = symbols.ResolveType(SymbolKeys.Types.CreatureBase);
                    Type creatureHitEffect = symbols.ResolveType(SymbolKeys.Types.CreatureHitEffect);
                    Type animalMarker = symbols.ResolveType(SymbolKeys.Types.AnimalMarkerInterface);
                    Type wagonBase = symbols.ResolveType(SymbolKeys.Types.WagonBase);
                    ConstructorInfo hitCtor = symbols.ResolveConstructor(SymbolKeys.Methods.CreatureHitEffectCtor);

                    Assert(creatureBase != null, "CreatureBase (P.Pk) failed to resolve.");
                    Assert(creatureHitEffect != null && hitCtor != null, "CreatureHitEffect (m.mE) failed to resolve.");
                    Assert(animalMarker != null && animalMarker.IsInterface, "AnimalMarkerInterface (HF) failed to resolve.");

                    string[] enemyKeys =
                    {
                        SymbolKeys.Types.CreatureEnemyCreep,
                        SymbolKeys.Types.CreatureEnemyGhost1,
                        SymbolKeys.Types.CreatureEnemyGhost2,
                        SymbolKeys.Types.CreatureEnemyBandit,
                        SymbolKeys.Types.CreatureEnemyBlob,
                        SymbolKeys.Types.CreatureEnemyYeti
                    };
                    var seen = new HashSet<Type>();
                    for (int i = 0; i < enemyKeys.Length; i++)
                    {
                        Type et = symbols.ResolveType(enemyKeys[i]);
                        Assert(et != null, "Enemy anchor failed: " + enemyKeys[i]);
                        Assert(creatureBase.IsAssignableFrom(et), enemyKeys[i] + " must derive from CreatureBase.");
                        Assert(wagonBase == null || !wagonBase.IsAssignableFrom(et), enemyKeys[i] + " must NEVER be a WagonBase (fixes p.pF bug).");
                        Assert(seen.Add(et), "Duplicate enemy type resolved for " + enemyKeys[i]);
                    }

                    string[] npcKeys =
                    {
                        SymbolKeys.Types.CreatureNpcSheriff,
                        SymbolKeys.Types.CreatureNpcShopRobot,
                        SymbolKeys.Types.CreatureNpcSupplyPlane
                    };
                    for (int i = 0; i < npcKeys.Length; i++)
                    {
                        Type nt = symbols.ResolveType(npcKeys[i]);
                        Assert(nt != null && creatureBase.IsAssignableFrom(nt), "NPC anchor failed: " + npcKeys[i]);
                        Assert(seen.Add(nt), "NPC collided with enemy type: " + npcKeys[i]);
                    }

                    string[] nonHfAnimalKeys =
                    {
                        SymbolKeys.Types.CreatureAnimalGoatSheep,
                        SymbolKeys.Types.CreatureAnimalSheep,
                        SymbolKeys.Types.CreatureAnimalSquirrel
                    };
                    for (int i = 0; i < nonHfAnimalKeys.Length; i++)
                    {
                        Type at = symbols.ResolveType(nonHfAnimalKeys[i]);
                        Assert(at != null && creatureBase.IsAssignableFrom(at), "Non-HF animal anchor failed: " + nonHfAnimalKeys[i]);
                        Assert(seen.Add(at), "Non-HF animal collided with enemy/NPC: " + nonHfAnimalKeys[i]);
                    }
                }
                finally
                {
                    AppDomain.CurrentDomain.AssemblyResolve -= resolver;
                }

                // Part B: Host -> Client Event 182 CombatAction player-kill relay + spoof protection
                clientSession = CreateSimulatedSession(Path.Combine(tempDir, "client"), null);
                var clientReceivedKills = new List<int>();
                var hostReceivedKills = new List<int>();
                clientSession.Multiplayer.RemotePlayerKillRequested += id => clientReceivedKills.Add(id);
                hostSession.Multiplayer.RemotePlayerKillRequested += id => hostReceivedKills.Add(id);

                var room = new SimulatedPhotonRoom();
                room.AddPeer(1, isHost: true, hostSession);
                SimulatedPeerTransport clientTransport = room.AddPeer(2, isHost: false, clientSession);
                room.NotifyPeerJoined(2);
                room.PumpAll();

                bool sent = hostSession.Multiplayer.BroadcastPlayerKillRequest(777);
                Assert(sent, "Host BroadcastPlayerKillRequest should succeed with verified client peer.");
                room.PumpAll();
                Assert(clientReceivedKills.Count == 1 && clientReceivedKills[0] == 777,
                    "Client did not receive host-authoritative player-kill relay.");

                // Spoof from client -> host must be dropped
                byte[] spoofPayload = OnRailedWireProtocol.EncodePlayerKillRequest(999);
                byte[] spoofFrame = OnRailedWireProtocol.EncodeChannelMessage(
                    OnRailedEventCodes.ChannelReliable,
                    OnRailedEventCodes.CombatActionChannel,
                    spoofPayload);
                clientTransport.SendToPeer(OnRailedEventCodes.ChannelReliable, spoofFrame, reliable: true, targetPeerId: 1);
                room.PumpAll();
                Assert(hostReceivedKills.Count == 0, "Host must drop spoofed onrailed:combat_action packet from client.");
            }
            finally
            {
                hostSession?.LogManager.FlushAndClose();
                clientSession?.LogManager.FlushAndClose();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private sealed class TestTutorialSymbolAnchor : CustomSymbolAnchor
        {
            public const string KeyTutorialType = "anchor_probe.TutorialGameMode";
            public const string KeySetupStandard = "anchor_probe.Train.SetupStandard";

            public override string AnchorId => "anchor_probe.tutorial_train";
            public override int SchemaVersion => 1;

            public override void Analyze(ISymbolInspectionContext context, ISymbolAnchorOutput output)
            {
                IReadOnlyList<IInspectedMethod> tutHits = context.FindMethodsContainingString("there should be at least 5 initial tracks");
                if (tutHits.Count == 0)
                {
                    throw new InvalidOperationException("Could not locate Tutorial mode anchor string.");
                }

                IInspectedMethod tutorialMethod = tutHits[0];
                output.RecordType(KeyTutorialType, tutorialMethod.DeclaringTypeFullName);

                for (int i = 0; i < tutorialMethod.OutgoingCalls.Count; i++)
                {
                    InspectedCallTarget call = tutorialMethod.OutgoingCalls[i];
                    if (call.ParameterTypeFullNames.Count != 0 || call.ReturnTypeFullName != "System.Void") continue;
                    if (!context.TryGetType(call.DeclaringTypeFullName, out IInspectedType candType)) continue;

                    IInspectedMethod candMethod = null;
                    for (int m = 0; m < candType.Methods.Count; m++)
                    {
                        IInspectedMethod candidate = candType.Methods[m];
                        if (candidate.Name == call.MethodName && candidate.ParameterTypeFullNames.Count == 0 && candidate.ReturnTypeFullName == "System.Void")
                        {
                            candMethod = candidate;
                            break;
                        }
                    }
                    if (candMethod == null) continue;

                    var ctors = new HashSet<string>(StringComparer.Ordinal);
                    for (int c = 0; c < candMethod.OutgoingCalls.Count; c++)
                    {
                        InspectedCallTarget inner = candMethod.OutgoingCalls[c];
                        if (inner.MethodName == ".ctor" && inner.ParameterTypeFullNames.Count == 0)
                        {
                            ctors.Add(inner.DeclaringTypeFullName);
                        }
                    }

                    if (ctors.Count == 4)
                    {
                        output.RecordMethod(KeySetupStandard, candMethod);
                        return;
                    }
                }

                throw new InvalidOperationException("Could not locate Train.SetupStandard anchor method.");
            }
        }
    }
}
