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
using OnRailed.Api.Network;
using OnRailed.Api.Registries;
using OnRailed.GameBridge.Entities;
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
    }
}
