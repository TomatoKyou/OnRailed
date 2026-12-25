using System;
using System.Reflection;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.GameBridge.Assets;
using OnRailed.GameBridge.Audio;
using OnRailed.GameBridge.Entities;
using OnRailed.GameBridge.Events;
using OnRailed.GameBridge.Isolation;
using OnRailed.GameBridge.Localization;
using OnRailed.GameBridge.LowLevel;
using OnRailed.GameBridge.Modifiers;
using OnRailed.GameBridge.Network;
using OnRailed.GameBridge.Persistence;
using OnRailed.GameBridge.Symbols;
using OnRailed.GameBridge.Ui;
using OnRailed.Runtime;

namespace OnRailed.GameBridge
{
    public static class OnRailedGameBridge
    {
        public const string GameBridgeHarmonyId = "onrailed.gamebridge";

        private static Harmony _harmony;
        private static RuntimeSession _session;
        private static SymbolBindingManager _symbols;
        private static DynamicEntityTypeGenerator _entityGenerator;
        private static Assembly _unrailedPcAssembly;
        private static byte[] _rawUnrailedPcBytes;
        private static IModLogger _logger;
        private static Action _onDeferredBootReady;
        private static bool _deferredInstalled;

        public static SymbolBindingManager Symbols => _symbols;
        public static DynamicEntityTypeGenerator EntityGenerator => _entityGenerator;

        public static void Initialize(
            RuntimeSession session,
            Assembly unrailedPcAssembly,
            byte[] rawUnrailedPcBytes = null,
            Action onDeferredBootReady = null)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (unrailedPcAssembly == null) throw new ArgumentNullException(nameof(unrailedPcAssembly));

            _session = session;
            _unrailedPcAssembly = unrailedPcAssembly;
            _rawUnrailedPcBytes = rawUnrailedPcBytes;
            _onDeferredBootReady = onDeferredBootReady;
            _logger = session.CreateLogger("GameBridge");
            _harmony = new Harmony(GameBridgeHarmonyId);
            _deferredInstalled = false;

            // Resolve or load BuildID-keyed symbol bindings without triggering any UnrailedPC .cctor
            _symbols = SymbolBindingManager.LoadOrGenerate(session, unrailedPcAssembly, rawUnrailedPcBytes, _logger);

            // Phase 1 (immediate): CrashGuard, TelemetryGuard, and SaveIsolation
            // (none of these trigger StorageService..cctor() / FNAPlatform..cctor()).
            int earlyCount = CrashAndTelemetryIsolation.Install(_harmony, session, _symbols, _logger, out bool crashGuardOk);
            if (!crashGuardOk)
            {
                throw new InvalidOperationException("Essential CrashAndTelemetryIsolation (UnrailedCrashDumper block) failed to install.");
            }

            if (session.ShouldIsolateSaves)
            {
                int saveCount = SaveStorageIsolation.Install(_harmony, _logger);
                if (saveCount == 0)
                {
                    throw new InvalidOperationException("Essential SaveStorageIsolation failed to install.");
                }
                earlyCount += saveCount;
            }
            else
            {
                _logger.Info("SaveIsolation: Inactive (no active mods and forceSaveIsolation=false).");
            }

            // Phase 2 (deferred): Run at GameBoot.Main Prefix, AFTER EntryPoint configures
            // FNA env vars, SetDllDirectory("<GameRoot>\\windows"), Steam, and version init,
            // and BEFORE Photon transport / Game.Run().
            MethodInfo gameBootMethod = _symbols.ResolveMethod(SymbolKeys.Methods.GameBootMain);

            if (gameBootMethod == null ||
                !MethodLookup.TryPatch(
                    _harmony,
                    gameBootMethod,
                    prefix: new HarmonyMethod(typeof(OnRailedGameBridge), nameof(InstallDeferredIsolationPrefix)),
                    postfix: null,
                    _logger,
                    _symbols.DescribeMethod(SymbolKeys.Methods.GameBootMain) + " [Phase 2 deferred trigger]"))
            {
                throw new InvalidOperationException(
                    "Essential Phase 2 deferred hook (GameBoot.Main) could not be installed; aborting startup (fail-closed) to avoid Phase 1 .cctor poisoning.");
            }

            _logger.Info(
                "OnRailed.GameBridge phase 1 ready (" + earlyCount +
                " patch(es)); deferred leaderboard/lobby isolation, EventBus hooks, and mod initialization to GameBoot.Main Prefix.");
        }

        private static void InstallDeferredIsolationPrefix()
        {
            if (_deferredInstalled)
            {
                return;
            }
            _deferredInstalled = true;

            InstallDeferredIsolationAndMods();
        }

        private static void InstallDeferredIsolationAndMods()
        {
            int total = 0;

            try
            {
                if (_session.HasAnyActiveMods)
                {
                    total += LeaderboardIsolation.Install(_harmony, _symbols, _logger, out bool leaderboardOk);
                    if (!leaderboardOk)
                    {
                        throw new InvalidOperationException("Essential LeaderboardIsolation failed to install.");
                    }
                }
                else
                {
                    _logger.Info("LeaderboardGuard: Inactive (no active mods).");
                }

                if (_session.RequiresMultiplayerIsolation)
                {
                    total += MultiplayerLobbyIsolation.Install(_harmony, _symbols, _logger, out bool lobbyOk);
                    if (!lobbyOk)
                    {
                        throw new InvalidOperationException("Essential MultiplayerLobbyIsolation failed to install.");
                    }
                }
                else
                {
                    _logger.Info("LobbyGuard: Inactive (all active mods are client-only or none loaded).");
                }

                int eventHookCount = GameEventHooks.Install(_harmony, _session, _symbols, _logger);

                _entityGenerator = new DynamicEntityTypeGenerator(_symbols, _logger);
                _entityGenerator.SetIdMapping(_session.IdMapping);
                ModdedEntityRuntimeBridge.Initialize(_session, _symbols, _entityGenerator, _logger);
                if (!EntityCreatorInjectionHook.Install(_harmony, _session, _symbols, _entityGenerator, _logger))
                {
                    throw new InvalidOperationException("Essential EntityCreatorInjectionHook (j.jc::A() Postfix) failed to install.");
                }

                int m5HookCount = VanillaModifierAndUpgradeHooks.Install(_harmony, _session, _symbols, _entityGenerator, _logger, out bool m5Ok);
                if (!m5Ok)
                {
                    throw new InvalidOperationException("Essential VanillaModifierAndUpgradeHooks (M5 modifiers/upgrades/shop/modules) failed to install.");
                }
                m5HookCount += StartingTrainHooks.Install(_harmony, _session, _symbols, _logger);

                int photonSyncCount = GamePhotonTransportBridge.Install(_harmony, _session, _symbols, _logger, out bool photonSyncOk);
                if (!photonSyncOk)
                {
                    throw new InvalidOperationException("Essential GamePhotonTransportBridge (EventCodes 180..183) failed to install.");
                }

                // Opt-in developer 1-PC localhost TCP loopback transport (only active when ONRAILED_LOOPBACK is set)
                if (LocalLoopbackPhotonBridge.IsEnabled)
                {
                    photonSyncCount += LocalLoopbackPhotonBridge.Install(_harmony, _symbols, _logger);
                }

                int sidecarCount = SaveSidecarHooks.Install(_harmony, _session, _symbols, _logger, out bool sidecarOk);
                if (!sidecarOk)
                {
                    throw new InvalidOperationException("Essential SaveSidecarHooks (*.sav.onrailed.json) failed to install.");
                }

                int assetHookCount = ModelAndSpriteInjectionHooks.Install(_harmony, _session, _symbols, _logger, out bool assetHooksOk);
                if (!assetHooksOk)
                {
                    throw new InvalidOperationException("Essential ModelAndSpriteInjectionHooks (L.Lg models/sprites) failed to install.");
                }

                int audioHookCount = FmodAudioBackend.Install(_harmony, _session, _symbols, _logger, out bool audioHooksOk);
                if (!audioHooksOk)
                {
                    throw new InvalidOperationException("Essential FmodAudioBackend (h.hX / libfmod) failed to install.");
                }

                int locHookCount = LocalizationHooks.Install(_harmony, _session, _symbols, _logger, out bool locHooksOk);
                if (!locHooksOk)
                {
                    throw new InvalidOperationException("Essential LocalizationHooks (H.HU / H.HA) failed to install.");
                }

                int uiHookCount = UiDslAndConfigScreenHooks.Install(_harmony, _session, _symbols, _logger, out bool uiHooksOk);
                if (!uiHooksOk)
                {
                    throw new InvalidOperationException("Essential UiDslAndConfigScreenHooks (L.Lg::D / H.Ha) failed to install.");
                }
                uiHookCount += LobbyAndMenuUiHooks.Install(_harmony, _session, _symbols, _logger);

                var llSymbolService = new LowLevelSymbolService(_session, _symbols, _unrailedPcAssembly, _rawUnrailedPcBytes, _logger);
                var llPatchManager = new LowLevelPatchManager(_symbols, _logger);
                var llRenderInput = new LowLevelRenderInputHooks();
                int llHookCount = LowLevelRenderInputHooks.Install(_harmony, _symbols, _logger);
                _session.LowLevelBackend = new GameBridgeLowLevelBackend(llSymbolService, llPatchManager, llRenderInput);

                _logger.Info(
                    "OnRailed.GameBridge phase 2 complete (" + total +
                    " deferred safety isolation patch(es), " + eventHookCount + " EventBus hook(s), " +
                    photonSyncCount + " Photon sync hook(s), " + sidecarCount + " save sidecar hook(s), " +
                    (assetHookCount + audioHookCount + locHookCount + uiHookCount) + " M4 asset/audio/loc/UI hook(s), " +
                    m5HookCount + " M5 modifier/upgrade/shop/module hook(s), " +
                    llHookCount + " M5.5 low-level render/input hook(s) applied).");
            }
            catch (Exception ex)
            {
                _logger?.Fatal("Essential deferred GameBridge safety isolation failed; aborting startup (fail-closed).", ex);
                _session?.WriteCrashReport("GameBridge.InstallDeferredIsolation", ex);
                _session?.LogManager.FlushAndClose();
                Environment.Exit(1);
            }

            if (_onDeferredBootReady != null)
            {
                try
                {
                    _onDeferredBootReady();
                }
                catch (StrictModLoadException)
                {
                    _session?.LogManager.FlushAndClose();
                    Environment.Exit(1);
                }
                catch (Exception ex)
                {
                    _logger?.Fatal("Fatal error during deferred mod initialization / registry freeze / dynamic entity emission; aborting startup (fail-closed).", ex);
                    _session?.WriteCrashReport("GameBridge.DeferredModInit", ex);
                    _session?.LogManager.FlushAndClose();
                    Environment.Exit(1);
                }
            }
        }

        public static void OnRegistriesFrozen(RuntimeSession session)
        {
            if (session == null || _entityGenerator == null)
            {
                return;
            }

            _entityGenerator.GenerateAll(session.IdMapping.CanonicalEntities);

            // Verify every mapped replicable entity has a concrete dynamic proxy binding before entering Game.Run()
            foreach (var kvp in session.IdMapping.SnapshotEntityIdToResource())
            {
                if (!_entityGenerator.TryGetBinding(kvp.Value, out _))
                {
                    throw new InvalidOperationException(
                        "DynamicEntities: Missing emitted CLR proxy binding for registered entity '" + kvp.Value + "' (netId=" + kvp.Key + ").");
                }
            }
        }
    }
}
