using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using OnRailed.Api;
using OnRailed.Api.Audio;
using OnRailed.Api.Content;
using OnRailed.Api.LowLevel;

namespace OnRailed.Mods.TimeRewindWagon
{
    /// <summary>
    /// Central host-authoritative coordinator for the Time Rewind Wagon:
    /// manages phase state machine, dash-arming, interact activation, 10s input lock,
    /// Bot AI freeze, post-derailment grace window & derailment undo,
    /// 15s ring-buffer + item/tile diff rollback, SE playback, multiplayer stream sync, and post-processing.
    /// </summary>
    internal sealed class TimeRewindController : IDisposable
    {
        public static TimeRewindController Instance { get; private set; }

        private const float DerailmentGraceSeconds = 10.0f;
        private const float MinRewindableHistorySeconds = 0.5f;

        private readonly IAudioService _audio;
        private readonly IModLogger _logger;
        private readonly GameReflectionBridge _bridge;
        private readonly LqRuntimeBridge _lqBridge;
        private readonly LqTimelineRecorder _recorder;
        private readonly RewindNetworkSync _network;
        private readonly PostProcessRenderer _postProcess;
        private readonly RubiksCubeAnimator _animator;

        private readonly Func<bool> _getPauseDuringSolving;
        private readonly Func<float> _getRewindHistorySeconds;
        private readonly Func<float> _getArmedWindowSeconds;
        private readonly Func<float> _getCooldownSeconds;
        private readonly Func<float> _getCooldownBoostSecondsPerMaterial;
        private readonly Func<float> _getCooldownBoostMultiplier;
        private readonly Func<float> _getSeVolume;

        private readonly List<LowLevelPatchHandle> _patchHandles = new List<LowLevelPatchHandle>();
        private readonly List<IDisposable> _hookTokens = new List<IDisposable>();
        private readonly ILowLevelPatchService _patchService;

        // Active wagon tracking
        private IWagonInstance _activeWagon;
        private object _activeNativeWagon;
        private int _activeWagonEntityId;
        private bool _hasCubeTransform;
        private Matrix _cachedWagonWorldMatrix = Matrix.Identity;
        private Vector3 _cachedCubeLocalCenter = new Vector3(0f, 0f, RubiksCubeAnimator.RestCenterZ);
        private readonly CubieRenderTransform[] _cachedCubies = new CubieRenderTransform[27];
        private readonly CubieRenderTransform[] _shopPreviewCubies = new CubieRenderTransform[27];

        // Sequence state (synchronized across host & clients)
        private int _sequenceId;
        private RewindPhase _phase = RewindPhase.Idle;
        private float _phaseElapsed;
        private float _armedRemaining;
        private float _cooldownRemaining;
        private float _cooldownBoostRemaining;
        private float _cooldownSyncAccum;
        private float _boostVisualBlend;
        private float _boostSpinAngle;
        private int _boostFeedSoundIndex;
        private float _globalTime;
        private float _derailedGraceRemaining;
        private bool _wasTrainCrashed;
        private int _scrambleSeed;
        private int _nextScrambleSeed;
        private int _lastPlayedSolveStep = -1;
        private IDisposable _bgmPauseLease;
        private float _streamSendAccum;
        private readonly List<PlayerStateSnapshot> _scratchStreamPlayers = new List<PlayerStateSnapshot>(8);

        // Deferred post-N.ND host tick (avoids modifying N.ND's HashSet<lZ> while N.ND is enumerating it!)
        private bool _hasPendingHostTick;
        private float _pendingHostTickDt;
        private IWagonInstance _pendingHostWagon;
        private IWorldContext _pendingHostWorld;

        // Client-side rewind interpolation targets (prevents local warp-back fighting)
        private readonly Dictionary<int, StreamedPlayerPose> _clientTargetPlayers = new Dictionary<int, StreamedPlayerPose>();
        private readonly Dictionary<int, StreamedPlayerPose> _clientFinalPlayers = new Dictionary<int, StreamedPlayerPose>();
        private readonly LqSlotKey[] _syncScratchKeys = new LqSlotKey[32];
        private readonly MemoryStream _syncScratchStream = new MemoryStream(256);
        private float _clientTargetTrainProgress;
        private bool _hasClientRewindTarget;

        public RewindPhase Phase => _phase;
        public float ArmedRemaining => _armedRemaining;
        public float CooldownRemaining => _cooldownRemaining;
        public float CooldownBoostRemaining => _cooldownBoostRemaining;
        public float PhaseElapsed => _phaseElapsed;
        public bool IsInputLocked => _phase == RewindPhase.Solving || _phase == RewindPhase.Rewinding || _phase == RewindPhase.Finishing;
        public bool IsPostProcessActive => _phase == RewindPhase.Solving || _phase == RewindPhase.Rewinding || _phase == RewindPhase.Finishing;
        public bool ShouldPauseSimulation =>
            _phase == RewindPhase.Rewinding ||
            (_phase == RewindPhase.Solving && _getPauseDuringSolving());

        public bool ShouldSuppressGameOver =>
            _activeWagon != null &&
            (_derailedGraceRemaining > 0f || _phase != RewindPhase.Idle);

        public TimeRewindController(
            ILowLevelModContext lowLevel,
            IAudioService audio,
            string modRootDirectory,
            Func<bool> getPauseDuringSolving,
            Func<float> getRewindHistorySeconds,
            Func<float> getArmedWindowSeconds,
            Func<float> getCooldownSeconds,
            Func<float> getCooldownBoostSecondsPerMaterial,
            Func<float> getCooldownBoostMultiplier,
            Func<float> getSeVolume,
            IModLogger logger)
        {
            _audio = audio;
            _logger = logger;
            _patchService = lowLevel.Patches;
            _getPauseDuringSolving = getPauseDuringSolving;
            _getRewindHistorySeconds = getRewindHistorySeconds;
            _getArmedWindowSeconds = getArmedWindowSeconds;
            _getCooldownSeconds = getCooldownSeconds;
            _getCooldownBoostSecondsPerMaterial = getCooldownBoostSecondsPerMaterial;
            _getCooldownBoostMultiplier = getCooldownBoostMultiplier;
            _getSeVolume = getSeVolume;

            _scrambleSeed = Environment.TickCount ^ 0x5A3C19;
            _nextScrambleSeed = NextSeed(_scrambleSeed);
            _animator = new RubiksCubeAnimator(_scrambleSeed);

            _bridge = new GameReflectionBridge(lowLevel.Symbols, logger);
            _lqBridge = new LqRuntimeBridge(lowLevel.Symbols, _bridge, logger);
            _recorder = new LqTimelineRecorder(_bridge, _lqBridge, logger);
            _network = new RewindNetworkSync(lowLevel.RawNetwork, logger);
            _postProcess = new PostProcessRenderer(_bridge, modRootDirectory, logger);

            _network.OnPhaseReceived += HandleRemotePhasePacket;
            _network.OnRewindStreamReceived += HandleRemoteRewindStream;
            _network.OnClientActionReceived += HandleClientActionOnHost;
            _network.OnFinalPlayerSyncReceived += HandleRemoteFinalPlayerSync;

            Instance = this;

            InstallPatches(lowLevel);
            _hookTokens.Add(lowLevel.RenderInput.RegisterRenderHook(LowLevelRenderStage.PostProcess, OnPostProcessRender));
            _hookTokens.Add(lowLevel.RenderInput.RegisterInputHook(OnInputFrame));
        }

        private void InstallPatches(ILowLevelModContext lowLevel)
        {
            // 1. Pure-GPU full-frame capture, 3D HUD prompt, & station shop preview/pricing hooks
            ApplyPatch(_bridge.GameDrawMethod, prefix: nameof(OnGameDrawPrefix));
            ApplyPatch(_bridge.SetRenderTargetMethod, prefix: nameof(OnSetRenderTargetPrefix));
            ApplyPatch(_bridge.WorldRenderHudOverlayMethod, postfix: nameof(OnWorldHudOverlayDrawPostfix));
            ApplyPatch(_bridge.ShopOfferBaseDrawMethod, postfix: nameof(OnShopOfferDrawPostfix));
            ApplyPatch(_bridge.ShopUpgradeOfferRefreshMethod, postfix: nameof(OnShopUpgradeRefreshPostfix));

            // 2. Dash-into-wagon detection, MainAction interact fallback, & Rubik's Wagon derailment survival
            ApplyPatch(_bridge.WagonDashBumpMethod, prefix: nameof(OnWagonDashBumpPrefix));
            ApplyPatch(_bridge.PlayerMainActionMethod, prefix: nameof(OnPlayerMainActionPrefix));
            ApplyPatch(_bridge.WagonSetDestroyedMethod, prefix: nameof(OnWagonSetDestroyedPrefix));

            // 3. GameOver suppression during derailment grace window / active rewind
            for (int i = 0; i < _bridge.GameModeGameOverMethods.Count; i++)
            {
                ApplyPatch(_bridge.GameModeGameOverMethods[i], prefix: nameof(OnGameModeCheckGameOverPrefix));
            }

            // 4. Simulation & Bot/Enemy/Animal AI pause hooks
            ApplyPatch(_bridge.TrainAdvanceTickMethod, prefix: nameof(OnTrainAdvancePrefix));
            ApplyPatch(_bridge.TrainRepositionMethod, prefix: nameof(OnTrainRepositionPrefix));
            ApplyPatch(_bridge.TrainClientProgressSyncSetter, prefix: nameof(OnClientTrainProgressSyncPrefix));
            ApplyPatch(_bridge.WagonTickMethod, prefix: nameof(OnPauseableTickPrefix));
            ApplyPatch(_bridge.LocoTickMethod, prefix: nameof(OnPauseableTickPrefix));
            ApplyPatch(_bridge.CraftWagonTickMethod, prefix: nameof(OnPauseableTickPrefix));
            ApplyPatch(_bridge.ParticleEmitterTickMethod, prefix: nameof(OnDebrisEmitterTickPrefix));
            ApplyPatch(_bridge.PlayerTickMethod, prefix: nameof(OnPlayerTickPrefix));
            ApplyPatch(_bridge.PlayerBotUpdateMethod, prefix: nameof(OnPlayerBotUpdatePrefix));
            for (int i = 0; i < _bridge.AiUpdateMethods.Count; i++)
            {
                ApplyPatch(_bridge.AiUpdateMethods[i], prefix: nameof(OnPauseableTickPrefix));
            }
            for (int i = 0; i < _bridge.AiBoolUpdateMethods.Count; i++)
            {
                ApplyPatch(_bridge.AiBoolUpdateMethods[i], prefix: nameof(OnPauseableBoolTickPrefix));
            }

            // 5. Native L.Lq / EntityManager lifecycle, dirty tracking, physics/rail/net-sync guards & post-N.ND safe flush hook
            ApplyPatch(_lqBridge.EntityManagerAddMethod, postfix: nameof(OnEntityManagerAddPostfix));
            ApplyPatch(_lqBridge.EntityManagerRemoveMethod, prefix: nameof(OnEntityManagerRemovePrefix));
            ApplyPatch(_lqBridge.EntityTimelineDirtyMethod, postfix: nameof(OnEntityTimelineDirtyPostfix));
            ApplyPatch(_lqBridge.UpdateSystemTickMethod, postfix: nameof(OnUpdateSystemTickPostfix));
            ApplyPatch(_lqBridge.PhysicsSystemTickMethod, prefix: nameof(OnPhysicsSystemTickPrefix));
            ApplyPatch(_lqBridge.RailSystemTickMethod, prefix: nameof(OnRailSystemTickPrefix));
            ApplyPatch(_lqBridge.NetReplSendMethod, prefix: nameof(OnNetReplSendPrefix));
            ApplyPatch(_lqBridge.NetReplReceiveUpdateMethod, prefix: nameof(OnNetReplReceiveUpdatePrefix));

            _logger?.Info("TimeRewindController: Installed " + _patchHandles.Count + " scoped Low-Level Harmony patch(es).");
        }

        private void ApplyPatch(MethodBase target, string prefix = null, string postfix = null)
        {
            if (target == null || _patchService == null) return;
            try
            {
                var builder = new LowLevelPatchSpec.Builder().WithPriority(600);
                if (!string.IsNullOrEmpty(prefix))
                {
                    builder.WithPrefix(typeof(TimeRewindController).GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic));
                }
                if (!string.IsNullOrEmpty(postfix))
                {
                    builder.WithPostfix(typeof(TimeRewindController).GetMethod(postfix, BindingFlags.Static | BindingFlags.NonPublic));
                }
                _patchHandles.Add(_patchService.Patch(target, builder.Build()));
            }
            catch (Exception ex)
            {
                _logger?.Warn("TimeRewindController: Failed patching " + target.DeclaringType?.FullName + "::" + target.Name + ": " + ex.Message);
            }
        }

        // ---- Wagon Lifecycle ----

        public void RegisterWagon(IWagonInstance wagon)
        {
            _activeWagon = wagon;
            _activeWagonEntityId = wagon != null ? wagon.EntityId : 0;
            _activeNativeWagon = FindNativeWagonById(_activeWagonEntityId);
            _hasCubeTransform = false;
            ResetToIdle(clearHistory: true);
        }

        /// <summary>
        /// Ensures Client instances keep a valid <see cref="IWagonInstance"/> reference even though
        /// vanilla N.ND skips WagonBase.OnTick (P.PL::A(Io)) on remote entities (DCs == true).
        /// </summary>
        public void EnsureWagonReference(IWagonInstance wagon)
        {
            if (wagon == null || wagon.Train == null) return;
            if (_activeWagon == null || _activeWagonEntityId != wagon.EntityId)
            {
                _activeWagon = wagon;
                _activeWagonEntityId = wagon.EntityId;
                _activeNativeWagon = FindNativeWagonById(_activeWagonEntityId);
                UpdateWagonFeedback(wagon);
            }
            else if (_activeNativeWagon == null || _bridge.IsEntityDisposed(_activeNativeWagon))
            {
                _activeNativeWagon = FindNativeWagonById(_activeWagonEntityId);
            }
        }

        public void UnregisterWagon(IWagonInstance wagon)
        {
            if (wagon == null || _activeWagon == null || wagon.EntityId == _activeWagonEntityId)
            {
                _activeWagon = null;
                _activeNativeWagon = null;
                _activeWagonEntityId = 0;
                _hasCubeTransform = false;
                ResetToIdle(clearHistory: true);
            }
        }

        private void ResetToIdle(bool clearHistory)
        {
            _phase = RewindPhase.Idle;
            _phaseElapsed = 0f;
            _armedRemaining = 0f;
            _cooldownRemaining = 0f;
            _cooldownBoostRemaining = 0f;
            _cooldownSyncAccum = 0f;
            _boostVisualBlend = 0f;
            _boostSpinAngle = 0f;
            _derailedGraceRemaining = 0f;
            _wasTrainCrashed = false;
            _hasClientRewindTarget = false;
            _clientTargetPlayers.Clear();
            _clientFinalPlayers.Clear();
            _hasPendingHostTick = false;
            _pendingHostTickDt = 0f;
            _pendingHostWagon = null;
            _pendingHostWorld = null;
            _lastPlayedSolveStep = -1;
            SetBgmPaused(false);
            if (clearHistory) _recorder.Clear();
        }

        // ---- Per-Tick Update ----

        public void OnWagonTick(IWagonInstance self, IWorldContext world, GameTick tick)
        {
            if (!_network.IsHostOrSingleplayer)
            {
                EnsureWagonReference(self);
                return;
            }

            float dt = Math.Max(0f, tick.DeltaSeconds);
            _globalTime += dt;
            _activeWagon = self;
            _activeWagonEntityId = self.EntityId;
            if (_activeNativeWagon == null || _bridge.IsEntityDisposed(_activeNativeWagon))
            {
                _activeNativeWagon = FindNativeWagonById(_activeWagonEntityId);
            }

            // Freeze any Companion Bots immediately during Solving/Rewinding so residual movement stops completely
            if (ShouldPauseSimulation)
            {
                FreezeAllBots();
            }

            UpdateBoostVisualState(dt);

            if (_lqBridge.UpdateSystemTickMethod != null)
            {
                // Defer TickHost until N.ND::A(GameTime, GameTime) Postfix so EntityManager.Update (n.na::A)
                // NEVER mutates N.ND's HashSet<lZ> while N.ND is iterating it!
                _pendingHostWagon = self;
                _pendingHostWorld = world;
                _pendingHostTickDt += dt;
                _hasPendingHostTick = true;
            }
            else
            {
                TickHost(self, world, dt);
            }

            UpdateWagonFeedback(self);
        }

        private void UpdateBoostVisualState(float dt)
        {
            // Smooth horizontal float + horizontal Z-spin state during 3x cooldown boost
            bool boostVisualActive = _phase == RewindPhase.Idle &&
                                     _cooldownRemaining > 0f &&
                                     _cooldownBoostRemaining > 0f &&
                                     !IsStationBlocked(_bridge.GetPrimaryTrain());
            if (boostVisualActive)
            {
                _boostVisualBlend = Math.Min(1f, _boostVisualBlend + dt * 4.5f);
                _boostSpinAngle += dt * 5.0f;
                if (_boostSpinAngle > (float)(Math.PI * 2.0))
                {
                    _boostSpinAngle -= (float)(Math.PI * 2.0);
                }
            }
            else if (_boostVisualBlend > 0f)
            {
                _boostVisualBlend = Math.Max(0f, _boostVisualBlend - dt * 4.5f);
                float target = (float)(Math.Round(_boostSpinAngle / (Math.PI * 0.5)) * (Math.PI * 0.5));
                _boostSpinAngle = RubiksCubeAnimator.Lerp(_boostSpinAngle, target, Math.Min(1f, dt * 10f));
                if (_boostVisualBlend <= 0.001f)
                {
                    _boostVisualBlend = 0f;
                    _boostSpinAngle = 0f;
                }
            }
        }

        private void TickClientFrame(float dt)
        {
            if (dt <= 0f) return;
            if (dt > 0.1f) dt = 0.1f;

            _globalTime += dt;
            if ((_activeNativeWagon == null || _bridge.IsEntityDisposed(_activeNativeWagon)) && _activeWagonEntityId != 0)
            {
                _activeNativeWagon = FindNativeWagonById(_activeWagonEntityId);
            }

            UpdateBoostVisualState(dt);
            TickClient(dt);
            if (_activeWagon != null)
            {
                UpdateWagonFeedback(_activeWagon);
            }
        }

        private void ExecuteDeferredHostTick()
        {
            if (!_hasPendingHostTick) return;
            _hasPendingHostTick = false;
            float dt = _pendingHostTickDt;
            _pendingHostTickDt = 0f;
            IWagonInstance wagon = _pendingHostWagon ?? _activeWagon;
            IWorldContext world = _pendingHostWorld;
            if (wagon != null)
            {
                TickHost(wagon, world, dt);
                UpdateWagonFeedback(wagon);
            }
        }

        private void FreezeAllBots()
        {
            IList players = _bridge.GetWorldPlayers();
            if (players == null) return;
            for (int i = 0; i < players.Count; i++)
            {
                object np = players[i];
                if (np != null && _bridge.IsPlayerBot(np))
                {
                    _bridge.StopPhysicsMotion(np);
                }
            }
        }

        private void TickHost(IWagonInstance self, IWorldContext world, float dt)
        {
            ITrain train = self.Train;
            object nativeTrain = _bridge.GetPrimaryTrain();
            bool crashedNow = _bridge.IsTrainCrashed(nativeTrain);

            // Detect train derailment -> open 10s grace window so the player can dash & undo the crash!
            if (crashedNow && !_wasTrainCrashed)
            {
                _wasTrainCrashed = true;
                if ((_phase == RewindPhase.Idle || _phase == RewindPhase.Armed) && _cooldownRemaining <= 0f)
                {
                    _derailedGraceRemaining = DerailmentGraceSeconds;
                    _logger?.Info("TimeRewind: Train derailed! Opened " + DerailmentGraceSeconds.ToString("F0") + "s grace window to rewind and undo derailment.");
                }
            }
            else if (!crashedNow && _wasTrainCrashed)
            {
                _wasTrainCrashed = false;
                _derailedGraceRemaining = 0f;
            }

            if (_phase == RewindPhase.Idle || _phase == RewindPhase.Armed)
            {
                bool inStation = IsStationBlocked(nativeTrain);
                if (inStation)
                {
                    // Never record station/shop state or allow rewinding back across a station boundary.
                    if (_phase == RewindPhase.Armed)
                    {
                        _armedRemaining = 0f;
                        TransitionHostPhase(RewindPhase.Idle);
                    }
                    if (_recorder.HasHistory || _recorder.CurrentClock > 0f)
                    {
                        _recorder.Clear();
                    }
                }
                else
                {
                    // Keep recording naturally even after derailment so sequential wagon explosions,
                    // flying debris trajectories, and the player's run to the wagon all rewind smoothly!
                    _recorder.IsFrozen = false;
                    _recorder.TickRecord(dt, Math.Max(60f, _getRewindHistorySeconds()), _activeNativeWagon, train);
                    if (crashedNow && _derailedGraceRemaining > 0f)
                    {
                        _derailedGraceRemaining = Math.Max(0f, _derailedGraceRemaining - dt);
                    }

                    // Safety sweep: ensure no fed Wood/Iron remains visually stuck on the wagon
                    if (self != null && self.GetStoredItemCount() > 0)
                    {
                        int strayWood = self.TryConsumeItem(VanillaContentIds.Wood, 8);
                        int strayIron = self.TryConsumeItem(VanillaContentIds.Iron, 8);
                        int strayTotal = strayWood + strayIron;
                        if (strayTotal > 0 && _phase == RewindPhase.Idle && _cooldownRemaining > 0f)
                        {
                            ApplyMaterialBoostOnHost(self, strayTotal);
                        }
                    }

                    // Tick 600s cooldown (accelerated to 3x while Wood/Iron boost is active)
                    if (_phase == RewindPhase.Idle && _cooldownRemaining > 0f)
                    {
                        bool hadBoost = _cooldownBoostRemaining > 0f;
                        if (hadBoost)
                        {
                            float boostedDt = Math.Min(dt, _cooldownBoostRemaining);
                            float normalDt = dt - boostedDt;
                            float mult = Math.Max(1f, _getCooldownBoostMultiplier());
                            _cooldownBoostRemaining = Math.Max(0f, _cooldownBoostRemaining - boostedDt);
                            _cooldownRemaining = Math.Max(0f, _cooldownRemaining - (boostedDt * mult + normalDt));
                        }
                        else
                        {
                            _cooldownRemaining = Math.Max(0f, _cooldownRemaining - dt);
                        }

                        if (_cooldownRemaining <= 0f)
                        {
                            _cooldownRemaining = 0f;
                            _cooldownBoostRemaining = 0f;
                            _cooldownSyncAccum = 0f;
                            BroadcastPhaseState();
                        }
                        else if (hadBoost && _cooldownBoostRemaining <= 0f)
                        {
                            _cooldownSyncAccum = 0f;
                            BroadcastPhaseState();
                        }
                        else
                        {
                            _cooldownSyncAccum += dt;
                            if (_cooldownSyncAccum >= 2.0f)
                            {
                                _cooldownSyncAccum = 0f;
                                BroadcastPhaseState();
                            }
                        }
                    }

                    if (_phase == RewindPhase.Armed)
                    {
                        _armedRemaining -= dt;
                        if (_armedRemaining <= 0f)
                        {
                            _armedRemaining = 0f;
                            TransitionHostPhase(RewindPhase.Idle);
                        }
                    }
                }
            }
            else if (_phase == RewindPhase.Solving)
            {
                _recorder.IsFrozen = true;
                _phaseElapsed += dt;
                TickSolveClickAudio();
                if (_phaseElapsed >= RubiksCubeAnimator.SolveDurationSeconds)
                {
                    GetRewindSpansForLevel(self != null ? self.Level : 1, out float worldSec, out float trainSec);
                    _recorder.BeginRewind(worldSec, trainSec);
                    _streamSendAccum = 1f;
                    TransitionHostPhase(RewindPhase.Rewinding);
                }
            }
            else if (_phase == RewindPhase.Rewinding)
            {
                _phaseElapsed += dt;
                float rewindProgress01 = RubiksCubeAnimator.Clamp01(_phaseElapsed / RubiksCubeAnimator.RewindDurationSeconds);
                _recorder.ApplyRewindStep(rewindProgress01, _activeNativeWagon, out float trainProg, _scratchStreamPlayers);

                _streamSendAccum += dt;
                if (_streamSendAccum >= (1f / 15f) || rewindProgress01 >= 0.999f)
                {
                    _streamSendAccum = 0f;
                    _network.BroadcastRewindFrame(_sequenceId, _phaseElapsed, trainProg, _scratchStreamPlayers);
                }

                if (_phaseElapsed >= RubiksCubeAnimator.RewindDurationSeconds)
                {
                    _recorder.EndRewind();
                    BroadcastAuthoritativeFinalPlayerStates(nativeTrain);
                    _derailedGraceRemaining = 0f;
                    _wasTrainCrashed = _bridge.IsTrainCrashed(nativeTrain);
                    _scrambleSeed = _nextScrambleSeed;
                    _nextScrambleSeed = NextSeed(_scrambleSeed);
                    _animator.SetScrambleSeed(_scrambleSeed);
                    _cooldownRemaining = Math.Max(0f, _getCooldownSeconds());
                    _cooldownBoostRemaining = 0f;
                    _cooldownSyncAccum = 0f;
                    TransitionHostPhase(RewindPhase.Finishing);
                }
            }
            else if (_phase == RewindPhase.Finishing)
            {
                _phaseElapsed += dt;
                if (IsStationBlocked(nativeTrain))
                {
                    if (_recorder.HasHistory || _recorder.CurrentClock > 0f) _recorder.Clear();
                }
                else
                {
                    _recorder.IsFrozen = false;
                    _recorder.TickRecord(dt, Math.Max(60f, _getRewindHistorySeconds()), _activeNativeWagon, train);
                }
                if (_phaseElapsed >= RubiksCubeAnimator.FinishDurationSeconds)
                {
                    TransitionHostPhase(RewindPhase.Idle);
                }
            }
        }

        private void TickClient(float dt)
        {
            object nativeTrain = _bridge.GetPrimaryTrain();
            bool crashedNow = _bridge.IsTrainCrashed(nativeTrain);
            if (crashedNow && !_wasTrainCrashed)
            {
                _wasTrainCrashed = true;
                if (_cooldownRemaining <= 0f)
                {
                    _derailedGraceRemaining = DerailmentGraceSeconds;
                }
            }
            else if (!crashedNow)
            {
                _wasTrainCrashed = false;
                _derailedGraceRemaining = 0f;
            }
            else if (_derailedGraceRemaining > 0f && (_phase == RewindPhase.Idle || _phase == RewindPhase.Armed))
            {
                _derailedGraceRemaining = Math.Max(0f, _derailedGraceRemaining - dt);
            }

            if (_phase == RewindPhase.Idle && _cooldownRemaining > 0f && !IsStationBlocked(nativeTrain))
            {
                if (_cooldownBoostRemaining > 0f)
                {
                    float boostedDt = Math.Min(dt, _cooldownBoostRemaining);
                    float normalDt = dt - boostedDt;
                    float mult = Math.Max(1f, _getCooldownBoostMultiplier());
                    _cooldownBoostRemaining = Math.Max(0f, _cooldownBoostRemaining - boostedDt);
                    _cooldownRemaining = Math.Max(0f, _cooldownRemaining - (boostedDt * mult + normalDt));
                }
                else
                {
                    _cooldownRemaining = Math.Max(0f, _cooldownRemaining - dt);
                }
                if (_cooldownRemaining <= 0f)
                {
                    _cooldownRemaining = 0f;
                    _cooldownBoostRemaining = 0f;
                }
            }

            if (_phase == RewindPhase.Armed)
            {
                _armedRemaining = Math.Max(0f, _armedRemaining - dt);
            }
            else if (_phase == RewindPhase.Solving || _phase == RewindPhase.Rewinding || _phase == RewindPhase.Finishing)
            {
                _phaseElapsed += dt;
                if (_phase == RewindPhase.Solving)
                {
                    TickSolveClickAudio();
                }
                if (_phase == RewindPhase.Finishing && _phaseElapsed >= RubiksCubeAnimator.FinishDurationSeconds)
                {
                    _phase = RewindPhase.Idle;
                    _phaseElapsed = 0f;
                    SetBgmPaused(false);
                }
            }

            if (_phase == RewindPhase.Rewinding && _hasClientRewindTarget)
            {
                if (nativeTrain != null)
                {
                    // Clean up debris only after host's L.Lq sync naturally rewinds each wagon's coO back to false
                    IList carriages = _bridge.GetTrainCarriages(nativeTrain);
                    if (carriages != null)
                    {
                        for (int c = 0; c < carriages.Count; c++)
                        {
                            if (carriages[c] != null && !_bridge.IsWagonDestroyed(carriages[c]))
                            {
                                _bridge.ClearWagonDebrisAndRestoreCollision(carriages[c]);
                            }
                        }
                    }

                    float curProg = _bridge.GetTrainProgress(nativeTrain);
                    float nextProg = RubiksCubeAnimator.Lerp(curProg, _clientTargetTrainProgress, Math.Min(1f, dt * 18f));
                    _bridge.SetTrainProgress(nativeTrain, nextProg, markNetworkDirty: false);
                }

                IList players = _bridge.GetWorldPlayers();
                if (players != null && _clientTargetPlayers.Count > 0)
                {
                    float blend = Math.Min(1f, dt * 18f);
                    for (int i = 0; i < players.Count; i++)
                    {
                        object np = players[i];
                        if (np == null) continue;
                        int eid = _bridge.GetEntityId(np);
                        if (_clientTargetPlayers.TryGetValue(eid, out StreamedPlayerPose target))
                        {
                            Vector3 curPos = _bridge.GetLocalPos(np);
                            Vector3 nextPos = Vector3.Lerp(curPos, target.Position, blend);
                            Vector3 curRot = _bridge.GetRotation(np);
                            float nextRotZ = LqTimelineRecorder.LerpAngle(curRot.Z, target.RotZ, blend);
                            _bridge.StopPhysicsMotion(np);
                            _bridge.SetLocalPos(np, nextPos);
                            _bridge.SetRotation(np, new Vector3(0f, 0f, nextRotZ));
                        }
                    }
                }
            }
            else if (_phase == RewindPhase.Finishing && _clientFinalPlayers.Count > 0)
            {
                // Hold snapped authoritative post-rewind pose throughout the Finishing circle contraction
                // so Client-owned P.PK cannot drift or rubber-band before inputs unlock.
                IList players = _bridge.GetWorldPlayers();
                if (players != null)
                {
                    for (int i = 0; i < players.Count; i++)
                    {
                        object np = players[i];
                        if (np == null) continue;
                        int eid = _bridge.GetEntityId(np);
                        if (_clientFinalPlayers.TryGetValue(eid, out StreamedPlayerPose snapped))
                        {
                            _bridge.StopPhysicsMotion(np);
                            _bridge.SetLocalPos(np, snapped.Position);
                            _bridge.SetRotation(np, new Vector3(0f, 0f, snapped.RotZ));
                        }
                    }
                }
            }
        }

        private void TransitionHostPhase(RewindPhase newPhase)
        {
            RewindPhase oldPhase = _phase;
            _phase = newPhase;
            _phaseElapsed = 0f;

            if (newPhase == RewindPhase.Armed)
            {
                _armedRemaining = Math.Max(1f, _getArmedWindowSeconds());
            }
            else if (newPhase == RewindPhase.Solving)
            {
                _sequenceId++;
                _armedRemaining = 0f;
                _lastPlayedSolveStep = -1;
                SetBgmPaused(true);
            }
            else if (newPhase == RewindPhase.Rewinding)
            {
                _lastPlayedSolveStep = -1;
                SetBgmPaused(true);
                PlayRewindStartSe();
            }
            else if (newPhase == RewindPhase.Finishing)
            {
                // Keep BGM paused during the 1.045s time-resume SE & circle contraction; unpause when Idle resumes
                PlayRewindEndSe();
            }
            else if (newPhase == RewindPhase.Idle)
            {
                SetBgmPaused(false);
            }

            if (oldPhase != newPhase)
            {
                _logger?.Info("TimeRewind: Host phase " + oldPhase + " -> " + newPhase + " (seq=" + _sequenceId + ").");
            }

            BroadcastPhaseState();
        }

        private void BroadcastPhaseState()
        {
            _network.BroadcastPhase(new SyncedPhasePacket
            {
                SequenceId = _sequenceId,
                Phase = _phase,
                WagonEntityId = _activeWagonEntityId,
                ScrambleSeed = _scrambleSeed,
                NextScrambleSeed = _nextScrambleSeed,
                PhaseElapsed = _phaseElapsed,
                ArmedRemaining = _armedRemaining,
                CooldownRemaining = _cooldownRemaining,
                CooldownBoostRemaining = _cooldownBoostRemaining
            });
        }

        private void HandleRemotePhasePacket(SyncedPhasePacket pkt)
        {
            if (_network.IsHostOrSingleplayer) return;

            RewindPhase prev = _phase;
            _sequenceId = pkt.SequenceId;
            _phase = pkt.Phase;
            _phaseElapsed = pkt.PhaseElapsed;
            _armedRemaining = pkt.ArmedRemaining;
            _cooldownRemaining = Math.Max(0f, pkt.CooldownRemaining);
            _cooldownBoostRemaining = _cooldownRemaining > 0f ? Math.Max(0f, pkt.CooldownBoostRemaining) : 0f;
            if (pkt.WagonEntityId != 0) _activeWagonEntityId = pkt.WagonEntityId;

            if (_scrambleSeed != pkt.ScrambleSeed)
            {
                _scrambleSeed = pkt.ScrambleSeed;
                _animator.SetScrambleSeed(_scrambleSeed);
            }
            _nextScrambleSeed = pkt.NextScrambleSeed;

            if (prev != RewindPhase.Solving && _phase == RewindPhase.Solving)
            {
                _lastPlayedSolveStep = -1;
                _clientFinalPlayers.Clear();
                SetBgmPaused(true);
            }
            else if (prev != RewindPhase.Rewinding && _phase == RewindPhase.Rewinding)
            {
                _lastPlayedSolveStep = -1;
                _clientFinalPlayers.Clear();
                _lqBridge.ClearNetReplDirty();
                SetBgmPaused(true);
                PlayRewindStartSe();
                _logger?.Info("TimeRewind[Client]: Phase -> Rewinding (seq=" + _sequenceId + ").");
            }
            else if (prev != RewindPhase.Finishing && _phase == RewindPhase.Finishing)
            {
                _hasClientRewindTarget = false;
                _clientTargetPlayers.Clear();
                PlayRewindEndSe();
                _logger?.Info("TimeRewind[Client]: Phase -> Finishing (seq=" + _sequenceId + ", finalSnaps=" + _clientFinalPlayers.Count + ").");
            }
            else if (_phase == RewindPhase.Idle)
            {
                _hasClientRewindTarget = false;
                _clientTargetPlayers.Clear();
                _clientFinalPlayers.Clear();
                SetBgmPaused(false);
            }

            if (_activeWagon != null)
            {
                UpdateWagonFeedback(_activeWagon);
            }
        }

        private void BroadcastAuthoritativeFinalPlayerStates(object nativeTrain)
        {
            if (!_network.IsConnected || !_network.IsHostOrSingleplayer) return;

            IList players = _bridge.GetWorldPlayers();
            if (players == null || players.Count == 0) return;

            var records = new List<FinalPlayerStateRecord>(players.Count);
            using (var bw = new BinaryWriter(_syncScratchStream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                for (int i = 0; i < players.Count; i++)
                {
                    object np = players[i];
                    if (np == null) continue;
                    _bridge.StopPhysicsMotion(np);

                    int eid = _bridge.GetEntityId(np);
                    Vector3 pos = _bridge.GetLocalPos(np);
                    float rotZ = _bridge.GetRotationZ(np);
                    var slotList = new List<FinalPlayerSlotBytes>();

                    if (_lqBridge.IsReady)
                    {
                        int count = _lqBridge.CollectSlots(np, _syncScratchKeys);
                        LqSlotKey ownerSlot = _lqBridge.GetEntityOwnerSlot(np);
                        for (int s = 0; s < count && s < 32; s++)
                        {
                            LqSlotKey key = _syncScratchKeys[s];
                            if (!key.IsValid || (ownerSlot.IsValid && key.Equals(ownerSlot))) continue;
                            if (!_lqBridge.SlotHasValue(key)) continue;

                            try
                            {
                                _syncScratchStream.SetLength(0);
                                _syncScratchStream.Position = 0;
                                _lqBridge.WriteSlot(key, np, bw);
                                bw.Flush();
                                slotList.Add(new FinalPlayerSlotBytes
                                {
                                    SlotIndex = (byte)s,
                                    Bytes = _syncScratchStream.ToArray()
                                });
                            }
                            catch
                            {
                            }
                        }
                    }

                    records.Add(new FinalPlayerStateRecord
                    {
                        EntityId = eid,
                        Position = pos,
                        RotZ = rotZ,
                        Slots = slotList
                    });
                }
            }

            float trainProg = nativeTrain != null ? _bridge.GetTrainProgress(nativeTrain) : 0f;
            _network.BroadcastFinalPlayerStates(_sequenceId, trainProg, records);
        }

        private void HandleRemoteFinalPlayerSync(FinalPlayerSyncPacket pkt)
        {
            if (_network.IsHostOrSingleplayer) return;
            if (pkt.SequenceId != _sequenceId) return;

            object nativeTrain = _bridge.GetPrimaryTrain();
            if (nativeTrain != null && pkt.TrainProgress > 0f)
            {
                _bridge.SetTrainProgress(nativeTrain, pkt.TrainProgress, markNetworkDirty: false);
                _bridge.RepositionTrainCarriages(nativeTrain);
            }

            _clientFinalPlayers.Clear();
            IList players = _bridge.GetWorldPlayers();
            if (players == null || pkt.Players == null)
            {
                _logger?.Warn("TimeRewind[Client]: HandleRemoteFinalPlayerSync skipped (worldPlayers=" + (players != null ? players.Count.ToString() : "null") + ").");
                return;
            }

            // Drop any stale pre-rewind dirty flags on Client's N.NB before applying Host's authoritative final state
            _lqBridge.ClearNetReplDirty();

            const double ApplyTimeMs = 0.0;
            int appliedCount = 0;
            for (int r = 0; r < pkt.Players.Count; r++)
            {
                FinalPlayerStateRecord rec = pkt.Players[r];
                object np = null;
                for (int i = 0; i < players.Count; i++)
                {
                    if (players[i] != null && _bridge.GetEntityId(players[i]) == rec.EntityId)
                    {
                        np = players[i];
                        break;
                    }
                }
                if (np == null) continue;

                _bridge.StopPhysicsMotion(np);

                if (_lqBridge.IsReady && rec.Slots != null && rec.Slots.Count > 0)
                {
                    int count = _lqBridge.CollectSlots(np, _syncScratchKeys);
                    LqSlotKey ownerSlot = _lqBridge.GetEntityOwnerSlot(np);
                    LqSlotKey parentSlot = _lqBridge.GetSpatialParentSlot(np);
                    int deferredSlotEntry = -1;

                    bool prevBef = _lqBridge.GetShadowFlag(np);
                    _lqBridge.SetShadowFlag(np, true);
                    try
                    {
                        for (int s = 0; s < rec.Slots.Count; s++)
                        {
                            FinalPlayerSlotBytes sb = rec.Slots[s];
                            if (sb.SlotIndex >= count || sb.Bytes == null || sb.Bytes.Length == 0) continue;
                            LqSlotKey key = _syncScratchKeys[sb.SlotIndex];
                            if (!key.IsValid || (ownerSlot.IsValid && key.Equals(ownerSlot))) continue;

                            if (parentSlot.IsValid && key.Equals(parentSlot))
                            {
                                deferredSlotEntry = s;
                                continue;
                            }

                            ApplySingleSlotAndMarkDirty(key, np, sb.Bytes, ApplyTimeMs);
                        }

                        if (deferredSlotEntry >= 0)
                        {
                            FinalPlayerSlotBytes sb = rec.Slots[deferredSlotEntry];
                            LqSlotKey key = _syncScratchKeys[sb.SlotIndex];
                            ApplySingleSlotAndMarkDirty(key, np, sb.Bytes, ApplyTimeMs);
                        }
                    }
                    finally
                    {
                        _lqBridge.SetShadowFlag(np, prevBef);
                    }
                }

                // Always snap exact local position & rotation and clear velocity after L.Lq restoration
                _bridge.StopPhysicsMotion(np);
                _bridge.SetLocalPos(np, rec.Position);
                _bridge.SetRotation(np, new Vector3(0f, 0f, rec.RotZ));

                // Re-mark all spatial/state slots dirty on Client-owned P.PK so vanilla N.NB immediately
                // broadcasts the exact rewound pose/item back to Host once Finishing resumes outbound sync.
                if (_lqBridge.IsReady)
                {
                    int count = _lqBridge.CollectSlots(np, _syncScratchKeys);
                    LqSlotKey ownerSlot = _lqBridge.GetEntityOwnerSlot(np);
                    for (int s = 0; s < count; s++)
                    {
                        LqSlotKey key = _syncScratchKeys[s];
                        if (!key.IsValid || (ownerSlot.IsValid && key.Equals(ownerSlot))) continue;
                        try { _lqBridge.MarkSlotDirty(key, np); } catch { }
                    }
                }

                _clientFinalPlayers[rec.EntityId] = new StreamedPlayerPose
                {
                    EntityId = rec.EntityId,
                    Position = rec.Position,
                    RotZ = rec.RotZ
                };
                appliedCount++;
            }

            _logger?.Info("TimeRewind[Client]: Applied authoritative final player sync for " + appliedCount + "/" + pkt.Players.Count + " player(s) (trainProg=" + pkt.TrainProgress.ToString("F2") + ").");
        }

        private void ApplySingleSlotAndMarkDirty(LqSlotKey key, object entity, byte[] bytes, double timeMs)
        {
            try
            {
                using (var ms = new MemoryStream(bytes, writable: false))
                using (var br = new BinaryReader(ms))
                {
                    _lqBridge.RestoreSlotSingle(key, entity, br, timeMs);
                }
                _lqBridge.MarkSlotDirty(key, entity);
            }
            catch
            {
            }
        }

        private void HandleRemoteRewindStream(RewindStreamPacket pkt)
        {
            if (_network.IsHostOrSingleplayer) return;
            if (_phase != RewindPhase.Rewinding || pkt.SequenceId != _sequenceId) return;

            if (Math.Abs(pkt.PhaseElapsed - _phaseElapsed) > 0.15f)
            {
                _phaseElapsed = pkt.PhaseElapsed;
            }
            _clientTargetTrainProgress = pkt.TrainProgress;
            _hasClientRewindTarget = true;

            _clientTargetPlayers.Clear();
            if (pkt.Players != null)
            {
                for (int i = 0; i < pkt.Players.Count; i++)
                {
                    _clientTargetPlayers[pkt.Players[i].EntityId] = pkt.Players[i];
                }
            }
        }

        private void HandleClientActionOnHost(int senderPeerId, ClientActionKind kind, int wagonEntityId)
        {
            if (!_network.IsHostOrSingleplayer) return;
            if (_activeWagon == null || (wagonEntityId != 0 && wagonEntityId != _activeWagonEntityId)) return;

            _logger?.Info("TimeRewind: Received client action " + kind + " from peer " + senderPeerId + " (wagonEid=" + wagonEntityId + ").");
            if (kind == ClientActionKind.RequestArm) TryArmFromDash();
            else if (kind == ClientActionKind.RequestActivate) TryActivateRewind();
        }

        // ---- Trigger Entry Points ----

        private bool IsStationBlocked(object nativeTrain)
        {
            return _bridge.IsTrainInStationOrStopped(nativeTrain);
        }

        private bool CanTriggerOnHost(object nativeTrain)
        {
            if (_cooldownRemaining > 0f) return false;
            if (IsStationBlocked(nativeTrain)) return false;
            return _recorder.HasHistory && _recorder.RecordedSpanSeconds >= MinRewindableHistorySeconds;
        }

        public bool CanAcceptCooldownMaterial(ResourceId itemId)
        {
            if (itemId != VanillaContentIds.Wood && itemId != VanillaContentIds.Iron) return false;
            if (_phase != RewindPhase.Idle || _cooldownRemaining <= 0f) return false;
            if (IsStationBlocked(_bridge.GetPrimaryTrain())) return false;
            return true;
        }

        public void OnCooldownMaterialStored(IWagonInstance wagon, ResourceId itemId)
        {
            if (wagon == null || wagon.EntityId != _activeWagonEntityId) return;
            if (!_network.IsHostOrSingleplayer) return;

            int consumed = wagon.TryConsumeItem(itemId, 1);
            if (consumed <= 0) return;

            if (_phase == RewindPhase.Idle && _cooldownRemaining > 0f && !IsStationBlocked(_bridge.GetPrimaryTrain()))
            {
                ApplyMaterialBoostOnHost(wagon, consumed);
            }
        }

        private void ApplyMaterialBoostOnHost(IWagonInstance wagon, int count)
        {
            float addSeconds = Math.Max(0.5f, _getCooldownBoostSecondsPerMaterial()) * count;
            _cooldownBoostRemaining += addSeconds;
            _cooldownSyncAccum = 0f;
            wagon?.EmitSteamBurst();
            PlayBoostFeedSe();
            BroadcastPhaseState();
        }

        private void PlayBoostFeedSe()
        {
            try
            {
                float vol = RubiksCubeAnimator.Clamp(_getSeVolume(), 0f, 2f);
                ResourceId seId = TimeRewindWagonMod.CubeTurnSeIds[_boostFeedSoundIndex++ % TimeRewindWagonMod.CubeTurnSeIds.Length];
                _audio?.Play(seId, AudioBus.Effects, vol * 0.75f, loop: false);
            }
            catch
            {
            }
        }

        public void OnDashBumpDetected(object nativeWagon)
        {
            if (nativeWagon == null) return;
            int eid = _bridge.GetEntityId(nativeWagon);
            if (_activeWagonEntityId == 0 || eid != _activeWagonEntityId) return;
            if (_cooldownRemaining > 0f) return;

            object nativeTrain = _bridge.GetPrimaryTrain();
            if (IsStationBlocked(nativeTrain)) return;
            if (_network.IsHostOrSingleplayer && !CanTriggerOnHost(nativeTrain)) return;

            _bridge.TriggerWagonWobble(nativeWagon);
            if (_network.IsHostOrSingleplayer)
            {
                TryArmFromDash();
            }
            else if (_phase == RewindPhase.Idle || _phase == RewindPhase.Armed)
            {
                _network.SendClientActionToHost(ClientActionKind.RequestArm, eid);
            }
        }

        private void TryArmFromDash()
        {
            if (_phase != RewindPhase.Idle && _phase != RewindPhase.Armed) return;
            if (!CanTriggerOnHost(_bridge.GetPrimaryTrain())) return;
            TransitionHostPhase(RewindPhase.Armed);
            _activeWagon?.EmitSteamBurst();
        }

        public void OnInteractRequested(IWagonInstance wagon)
        {
            if (wagon == null || wagon.EntityId != _activeWagonEntityId) return;
            if (_phase != RewindPhase.Armed) return;
            if (IsStationBlocked(_bridge.GetPrimaryTrain())) return;

            if (_network.IsHostOrSingleplayer)
            {
                TryActivateRewind();
            }
            else
            {
                _network.SendClientActionToHost(ClientActionKind.RequestActivate, wagon.EntityId);
            }
        }

        private void TryActivateRewind()
        {
            if (_phase != RewindPhase.Armed) return;
            if (!CanTriggerOnHost(_bridge.GetPrimaryTrain())) return;
            TransitionHostPhase(RewindPhase.Solving);
        }

        // ---- Rendering, Audio & Input Lock ----

        private static void GetRewindSpansForLevel(int level, out float worldSeconds, out float trainSeconds)
        {
            if (level >= 3)
            {
                worldSeconds = 45f;
                trainSeconds = 60f;
            }
            else if (level == 2)
            {
                worldSeconds = 30f;
                trainSeconds = 40f;
            }
            else
            {
                worldSeconds = 20f;
                trainSeconds = 20f;
            }
        }

        public void OnRenderWagonParts(IWagonInstance self, IModelRenderer renderer)
        {
            if (self.Train != null)
            {
                _activeWagon = self;
                _activeWagonEntityId = self.EntityId;
                if (_activeNativeWagon == null || _bridge.IsEntityDisposed(_activeNativeWagon))
                {
                    _activeNativeWagon = FindNativeWagonById(_activeWagonEntityId);
                }
            }

            if (self.Level == 2)
            {
                renderer.DrawModel(TimeRewindWagonMod.WagonUpgradeLv2ModelId, Float3.Zero, Float3.Zero, Float3.One);
            }
            else if (self.Level >= 3)
            {
                renderer.DrawModel(TimeRewindWagonMod.WagonUpgradeLv3ModelId, Float3.Zero, Float3.Zero, Float3.One);
            }

            _animator.Evaluate(_phase, _phaseElapsed, _globalTime, _boostVisualBlend, _boostSpinAngle, _cachedCubies, out _cachedCubeLocalCenter);

            if (self.Train != null && _activeNativeWagon != null)
            {
                _cachedWagonWorldMatrix = _bridge.GetWorldMatrix(_activeNativeWagon);
                _hasCubeTransform = true;
            }

            ResourceId[] cubieModels = TimeRewindWagonMod.CubieModelIds;
            for (int i = 0; i < 27; i++)
            {
                CubieRenderTransform ct = _cachedCubies[i];
                renderer.DrawModel(
                    cubieModels[ct.ModelIndex],
                    new Float3(ct.LocalOffset.X, ct.LocalOffset.Y, ct.LocalOffset.Z),
                    ct.EulerPitchYawRoll,
                    Float3.One);
            }
        }

        private void OnPostProcessRender(LowLevelRenderContext ctx)
        {
            _postProcess.OnPostProcess(
                ctx,
                _phase,
                _phaseElapsed,
                _hasCubeTransform,
                _cachedWagonWorldMatrix,
                _cachedCubeLocalCenter,
                _cachedCubies);
        }

        private void OnInputFrame(LowLevelInputFrameContext ctx)
        {
            if (IsInputLocked)
            {
                ctx.ConsumeAll();
            }
        }

        private void UpdateWagonFeedback(IWagonInstance self)
        {
            // Avoid harsh white wagon lighting that washes out the Rubik's Cube voxel colors in Idle/Armed!
            // Keep floating text strictly to the vanilla Dynamite Wagon countdown; Armed shows the native interact button icon via HUD overlay.
            if (_phase == RewindPhase.Armed)
            {
                self.LightRadius = 2.2f;
                self.LightIntensity = 0.25f;
                self.ClearFloatingText();
                self.SetParticleEmitter(ParticlePreset.Sparks, true, new Float3(0f, 0f, 1.0f), new Float3(0f, 0f, 0.8f));
            }
            else if (_phase == RewindPhase.Solving)
            {
                self.LightRadius = 2.0f;
                self.LightIntensity = 0.20f;
                self.ClearFloatingText();
                self.SetParticleEmitter(ParticlePreset.Sparks, true, new Float3(0f, 0f, 1.2f), new Float3(0f, 0f, 1.2f));
            }
            else if (_phase == RewindPhase.Rewinding)
            {
                self.LightRadius = 3.0f;
                self.LightIntensity = 0.40f;
                self.ClearFloatingText();
                self.SetParticleEmitter(ParticlePreset.Steam, true, new Float3(0f, 0f, 2.0f), new Float3(0f, 0f, 1.5f));
            }
            else if (_derailedGraceRemaining > 0f)
            {
                self.LightRadius = 3.2f;
                self.LightIntensity = 0.45f;
                self.ClearFloatingText();
                self.SetParticleEmitter(ParticlePreset.Sparks, true, new Float3(0f, 0f, 1.1f), new Float3(0f, 0f, 1.0f));
            }
            else if (_cooldownRemaining > 0f)
            {
                // Match vanilla Dynamite Wagon (p.pS::B) countdown: 3-digit zero-padded white timer at (0.16, 0.15, 0.31)
                int displaySeconds = Math.Max(1, (int)Math.Ceiling(_cooldownRemaining));
                self.SetFloatingText(displaySeconds.ToString("000"), new Float3(0.16f, 0.15f, 0.31f), ColorRgba.White);
                if (_cooldownBoostRemaining > 0f && !IsStationBlocked(_bridge.GetPrimaryTrain()))
                {
                    self.LightRadius = 1.6f;
                    self.LightIntensity = 0.18f;
                    self.SetParticleEmitter(ParticlePreset.Sparks, true, new Float3(0f, 0f, 1.15f), new Float3(0f, 0f, 0.7f));
                }
                else
                {
                    self.LightRadius = 0f;
                    self.LightIntensity = 0f;
                    self.SetParticleEmitter(ParticlePreset.Sparks, false, Float3.Zero, Float3.Zero);
                }
            }
            else
            {
                self.LightRadius = 0f;
                self.LightIntensity = 0f;
                self.ClearFloatingText();
                self.SetParticleEmitter(ParticlePreset.Sparks, false, Float3.Zero, Float3.Zero);
            }
        }

        private void SetBgmPaused(bool paused)
        {
            if (paused)
            {
                if (_bgmPauseLease == null && _audio != null)
                {
                    _bgmPauseLease = _audio.PauseBus(AudioBus.Music);
                }
            }
            else
            {
                if (_bgmPauseLease != null)
                {
                    try { _bgmPauseLease.Dispose(); } catch { }
                    _bgmPauseLease = null;
                }
            }
        }

        private void TickSolveClickAudio()
        {
            int step = _animator.GetActiveSolveStepIndex(_phaseElapsed);
            if (step < 0 || step <= _lastPlayedSolveStep) return;
            _lastPlayedSolveStep = step;

            try
            {
                float vol = RubiksCubeAnimator.Clamp(_getSeVolume(), 0f, 2f);
                bool isFinal = step >= _animator.TotalSolveMoves - 1;
                ResourceId seId = isFinal
                    ? TimeRewindWagonMod.CubeSolveLockSeId
                    : TimeRewindWagonMod.CubeTurnSeIds[step % TimeRewindWagonMod.CubeTurnSeIds.Length];
                float gain = isFinal ? vol * 0.95f : vol * 0.80f;
                _audio?.Play(seId, AudioBus.Effects, gain, loop: false);
            }
            catch
            {
            }
        }

        private void PlayRewindStartSe()
        {
            try
            {
                float vol = RubiksCubeAnimator.Clamp(_getSeVolume(), 0f, 2f);
                _audio?.Play(TimeRewindWagonMod.RewindStartSeId, AudioBus.Effects, vol, loop: false);
            }
            catch (Exception ex)
            {
                _logger?.Warn("TimeRewind: Failed playing start SE: " + ex.Message);
            }
        }

        private void PlayRewindEndSe()
        {
            try
            {
                float vol = RubiksCubeAnimator.Clamp(_getSeVolume(), 0f, 2f);
                _audio?.Play(TimeRewindWagonMod.RewindEndSeId, AudioBus.Effects, vol, loop: false);
            }
            catch (Exception ex)
            {
                _logger?.Warn("TimeRewind: Failed playing end SE: " + ex.Message);
            }
        }

        private object FindNativeWagonById(int entityId)
        {
            if (entityId == 0) return null;
            object train = _bridge.GetPrimaryTrain();
            IList carriages = _bridge.GetTrainCarriages(train);
            if (carriages == null) return null;
            for (int i = 0; i < carriages.Count; i++)
            {
                if (carriages[i] != null && _bridge.GetEntityId(carriages[i]) == entityId)
                {
                    return carriages[i];
                }
            }
            return null;
        }

        private static int NextSeed(int prev)
        {
            unchecked
            {
                int s = prev * 1103515245 + 12345;
                return s == prev ? s + 7919 : s;
            }
        }

        // ---- Harmony Hook Callbacks ----

        private static void OnShopUpgradeRefreshPostfix(object __instance)
        {
            Instance?._bridge.ApplyRubiksWagonUpgradePrice(__instance);
        }

        private static void OnShopOfferDrawPostfix(object __instance, object __0)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl == null || __instance == null || __0 == null) return;
            if (!ctrl._bridge.IsRubiksWagonShopOffer(__instance)) return;

            float shopTime = (Environment.TickCount & 0x0FFFFFFF) * 0.001f;
            ctrl._animator.Evaluate(RewindPhase.Idle, 0f, shopTime, 0f, 0f, ctrl._shopPreviewCubies, out _);

            Matrix offerWorld = ctrl._bridge.GetWorldMatrix(__instance);
            int targetLevel = ctrl._bridge.GetShopOfferTargetLevel(__instance);
            if (targetLevel == 2)
            {
                ctrl._bridge.DrawCustomModelInPass(__0, offerWorld, TimeRewindWagonMod.WagonUpgradeLv2ModelId, Float3.Zero, Float3.Zero, Float3.One);
            }
            else if (targetLevel >= 3)
            {
                ctrl._bridge.DrawCustomModelInPass(__0, offerWorld, TimeRewindWagonMod.WagonUpgradeLv3ModelId, Float3.Zero, Float3.Zero, Float3.One);
            }

            ResourceId[] cubieModels = TimeRewindWagonMod.CubieModelIds;
            for (int i = 0; i < 27; i++)
            {
                CubieRenderTransform ct = ctrl._shopPreviewCubies[i];
                ctrl._bridge.DrawCustomModelInPass(
                    __0,
                    offerWorld,
                    cubieModels[ct.ModelIndex],
                    new Float3(ct.LocalOffset.X, ct.LocalOffset.Y, ct.LocalOffset.Z),
                    ct.EulerPitchYawRoll,
                    Float3.One);
            }
        }

        private static void OnWorldHudOverlayDrawPostfix(object __0)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl == null || __0 == null) return;
            if (ctrl._phase != RewindPhase.Armed || ctrl._activeNativeWagon == null) return;
            ctrl._bridge.DrawMainActionButtonPromptOnHud(__0, ctrl._activeNativeWagon, ctrl._globalTime);
        }

        private static void OnGameDrawPrefix(object __instance)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl == null) return;
            if (__instance is Game g)
            {
                ctrl._postProcess.OnBeginFrame(g.GraphicsDevice, ctrl.IsPostProcessActive);
            }
        }

        private static void OnSetRenderTargetPrefix(ref RenderTarget2D __0)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl != null && ctrl._postProcess.IsCapturingBackbuffer && __0 == null)
            {
                RenderTarget2D rt = ctrl._postProcess.CaptureTarget;
                if (rt != null && !rt.IsDisposed)
                {
                    __0 = rt;
                }
            }
        }

        private static bool OnWagonDashBumpPrefix(object __instance, bool __0, bool __1, ref bool __result)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl == null || __instance == null) return true;
            if (ctrl._activeWagonEntityId != 0 && ctrl._bridge.GetEntityId(__instance) == ctrl._activeWagonEntityId)
            {
                if (!__1)
                {
                    if (!__0)
                    {
                        ctrl.OnDashBumpDetected(__instance);
                    }
                    __result = false;
                    return false;
                }
            }
            return true;
        }

        private static bool OnPlayerMainActionPrefix(object __instance)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl == null || __instance == null || ctrl._phase != RewindPhase.Armed || ctrl._activeWagon == null || ctrl._activeNativeWagon == null)
            {
                return true;
            }
            Vector3 playerPos = ctrl._bridge.GetWorldPos(__instance);
            Vector3 wagonPos = ctrl._bridge.GetWorldPos(ctrl._activeNativeWagon);
            float dx = playerPos.X - wagonPos.X;
            float dy = playerPos.Y - wagonPos.Y;
            if (dx * dx + dy * dy <= 2.25f)
            {
                ctrl.OnInteractRequested(ctrl._activeWagon);
                return false;
            }
            return true;
        }

        private static bool OnWagonSetDestroyedPrefix(object __instance, bool __0)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl == null || __instance == null || !__0) return true;
            // Keep the Time Rewind Wagon itself intact during derailment so the player can dash & undo the crash (when not on cooldown)!
            if (ctrl._activeWagonEntityId != 0 && ctrl._bridge.GetEntityId(__instance) == ctrl._activeWagonEntityId)
            {
                if (ctrl._derailedGraceRemaining > 0f || ctrl._phase != RewindPhase.Idle || (!ctrl._wasTrainCrashed && ctrl._cooldownRemaining <= 0f))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool OnGameModeCheckGameOverPrefix(ref bool __result)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl != null && ctrl.ShouldSuppressGameOver)
            {
                __result = false;
                return false;
            }
            return true;
        }

        private static bool OnTrainAdvancePrefix(object __instance, object __0)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl == null) return true;
            ctrl._bridge.CaptureActiveContext(__instance, __0);
            if (ctrl.ShouldPauseSimulation) return false;
            return true;
        }

        private static void OnTrainRepositionPrefix(object __instance, object __0)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl != null && __instance != null)
            {
                ctrl._bridge.CaptureActiveContext(__instance, __0);
            }
        }

        private static bool OnClientTrainProgressSyncPrefix(object __0, float __1)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl != null && ctrl._phase == RewindPhase.Rewinding && __0 != null)
            {
                ctrl._bridge.SetTrainProgress(__0, __1, markNetworkDirty: false);
                return false;
            }
            return true;
        }

        private static bool OnPlayerTickPrefix(object __instance, object __0)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl == null) return true;
            if (__0 != null)
            {
                ctrl._bridge.CaptureActiveContext(null, __0);
            }
            if (ctrl.ShouldPauseSimulation || ctrl._phase == RewindPhase.Finishing)
            {
                if (__instance != null)
                {
                    ctrl._bridge.StopPhysicsMotion(__instance);
                }
                return false;
            }
            return true;
        }

        private static bool OnPhysicsSystemTickPrefix()
        {
            TimeRewindController ctrl = Instance;
            // Pause N.Nd (physics integration & collision impulses) during Rewinding/Solving/Finishing
            // so rewound velocity slots and collision pushes never fight L.Lq position rollback on Host or Client!
            if (ctrl != null && (ctrl.ShouldPauseSimulation || ctrl._phase == RewindPhase.Finishing))
            {
                return false;
            }
            return true;
        }

        private static bool OnRailSystemTickPrefix()
        {
            TimeRewindController ctrl = Instance;
            // Pause N.Nc (rail path connectivity graph) during Rewinding/Solving so rails being un-placed
            // aren't immediately re-linked onto the train mid-rewind; N.Nc resumes cleanly in Finishing.
            if (ctrl != null && ctrl.ShouldPauseSimulation)
            {
                return false;
            }
            return true;
        }

        private static bool OnNetReplSendPrefix(object __instance)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl == null) return true;
            ctrl._lqBridge.CaptureNetReplInstance(__instance);
            // On Clients, pause outbound N.NB delta broadcasts during Solving/Rewinding so stale Client-owned
            // player positions / ic.ayh edits never fight Host's authoritative rewind; resumes in Finishing after FinalPlayerSync.
            if (!ctrl._network.IsHostOrSingleplayer &&
                (ctrl._phase == RewindPhase.Solving || ctrl._phase == RewindPhase.Rewinding))
            {
                return false;
            }
            return true;
        }

        private static bool OnNetReplReceiveUpdatePrefix(object __instance)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl == null) return true;
            ctrl._lqBridge.CaptureNetReplInstance(__instance);
            // On Host, ignore late/in-flight Client CLR entity state updates during Rewinding so Clients
            // cannot overwrite Host's rewinding world or Client player pose mid-rewind.
            if (ctrl._network.IsHostOrSingleplayer && ctrl._phase == RewindPhase.Rewinding)
            {
                return false;
            }
            return true;
        }

        private static bool OnPlayerBotUpdatePrefix(object __instance)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl != null && ctrl.ShouldPauseSimulation)
            {
                ctrl._bridge.StopPhysicsMotion(__instance);
                return false;
            }
            return true;
        }

        private static bool OnDebrisEmitterTickPrefix(object __instance)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl != null && ctrl.ShouldPauseSimulation && ctrl._bridge.IsDebrisEmitter(__instance))
            {
                return false;
            }
            return true;
        }

        private static bool OnPauseableTickPrefix()
        {
            TimeRewindController ctrl = Instance;
            return ctrl == null || !ctrl.ShouldPauseSimulation;
        }

        private static bool OnPauseableBoolTickPrefix(ref bool __result)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl != null && ctrl.ShouldPauseSimulation)
            {
                __result = false;
                return false;
            }
            return true;
        }

        private static void OnEntityManagerAddPostfix(object __instance, object __0)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl != null && __0 != null && ctrl._network.IsHostOrSingleplayer)
            {
                ctrl._recorder.OnEntityAdded(__instance, __0);
            }
        }

        private static void OnEntityManagerRemovePrefix(object __instance, int __0)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl != null && ctrl._network.IsHostOrSingleplayer)
            {
                ctrl._recorder.OnEntityRemoving(__instance, __0);
            }
        }

        private static void OnEntityTimelineDirtyPostfix(object __instance)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl != null && __instance != null && ctrl._network.IsHostOrSingleplayer)
            {
                ctrl._recorder.OnEntityTimelineDirty(__instance);
            }
        }

        private static void OnUpdateSystemTickPostfix(object __instance, GameTime __0)
        {
            TimeRewindController ctrl = Instance;
            if (ctrl == null) return;
            if (__instance != null)
            {
                object simCtx = ctrl._lqBridge.ExtractSimContextFromUpdateSystem(__instance);
                if (simCtx != null)
                {
                    ctrl._bridge.CaptureActiveContext(null, simCtx);
                }
            }
            if (ctrl._network.IsHostOrSingleplayer)
            {
                if (ctrl._hasPendingHostTick)
                {
                    ctrl.ExecuteDeferredHostTick();
                }
            }
            else
            {
                float dt = __0 != null ? (float)__0.ElapsedGameTime.TotalSeconds : (1f / 60f);
                ctrl.TickClientFrame(dt);
            }
        }

        public void Dispose()
        {
            SetBgmPaused(false);
            if (ReferenceEquals(Instance, this)) Instance = null;
            for (int i = 0; i < _hookTokens.Count; i++)
            {
                try { _hookTokens[i]?.Dispose(); } catch { }
            }
            _hookTokens.Clear();

            for (int i = 0; i < _patchHandles.Count; i++)
            {
                try { _patchService?.Unpatch(_patchHandles[i]); } catch { }
            }
            _patchHandles.Clear();

            _network.Dispose();
            _postProcess.Dispose();
        }
    }
}
