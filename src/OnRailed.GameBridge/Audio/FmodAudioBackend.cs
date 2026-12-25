using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.Api.Audio;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;
using OnRailed.Runtime.Audio;

namespace OnRailed.GameBridge.Audio
{
    /// <summary>
    /// Native FMOD Core API + libfmodstudio backend that attaches to Unrailed's active FMOD Studio system (h.hX),
    /// loads mod .ogg/.wav files via FMOD5_System_CreateSound, and synchronizes playback volume with vanilla
    /// Music / Effects / Atmosphere buses.
    /// </summary>
    internal sealed class FmodAudioBackend : IAudioBackend
    {
        private const uint FmodDefault = 0x00000000;
        private const uint FmodLoopOff = 0x00000001;
        private const uint FmodLoopNormal = 0x00000002;
        private const uint Fmod2D = 0x00000008;
        private const uint FmodCreateStream = 0x00000080;
        private const uint FmodCreateSample = 0x00000100;
        private const long StreamThresholdBytes = 2 * 1024 * 1024;
        private const int MaxCachedSounds = 256;

        private static RuntimeSession _session;
        private static IModLogger _logger;
        private static FieldInfo _assetAudioMgrField;
        private static FieldInfo _studioSystemField;
        private static volatile FmodAudioBackend _activeInstance;

        private readonly object _sync = new object();
        private readonly IntPtr _studioSystem;
        private readonly IntPtr _coreSystem;
        private readonly IFmodCoreApi _coreApi;
        private readonly Dictionary<string, IntPtr> _soundCache = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, ActiveChannel> _channels = new Dictionary<int, ActiveChannel>();
        private readonly float[] _busVolumes = { 1.0f, 1.0f, 1.0f };
        private readonly float[] _modVolumeMultipliers = { 1.0f, 1.0f, 1.0f };
        private readonly bool[] _modPauseActive = { false, false, false };
        private readonly bool[] _preOverridePause = { false, false, false };
        private readonly bool[] _modMuteActive = { false, false, false };
        private readonly bool[] _preOverrideMute = { false, false, false };
        private readonly bool[] _lockedBuses = { false, false, false };
        private int _nextHandleId = 1;
        private bool _disposed;

        private sealed class ActiveChannel
        {
            public IntPtr ChannelHandle;
            public IntPtr OwnedSoundHandle; // Non-zero for streams or uncached overflow sounds owned by this voice
            public AudioBus Bus;
            public float UserVolume;
            public bool AttachedToBusGroup;
        }

        private FmodAudioBackend(IntPtr studioSystem, IntPtr coreSystem, IFmodCoreApi coreApi)
        {
            _studioSystem = studioSystem;
            _coreSystem = coreSystem;
            _coreApi = coreApi;
            LockVanillaBusChannelGroup(AudioBus.Music);
            LockVanillaBusChannelGroup(AudioBus.Effects);
            LockVanillaBusChannelGroup(AudioBus.Atmosphere);
            RefreshBusVolume(AudioBus.Music);
            RefreshBusVolume(AudioBus.Effects);
            RefreshBusVolume(AudioBus.Atmosphere);
        }

        internal static int Install(
            Harmony harmony,
            RuntimeSession session,
            SymbolBindingManager symbols,
            IModLogger logger,
            out bool essentialOk)
        {
            _session = session;
            _logger = logger;
            _assetAudioMgrField = symbols.ResolveField(SymbolKeys.Fields.AssetAudioManager);
            _studioSystemField = symbols.ResolveField(SymbolKeys.Fields.AudioStudioSystem);

            int patched = 0;

            bool loadSoundsOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.AssetLoadSounds),
                prefix: null,
                postfix: new HarmonyMethod(typeof(FmodAudioBackend), nameof(OnLoadSoundsPostfix)),
                logger,
                "AudioFmod: " + symbols.DescribeMethod(SymbolKeys.Methods.AssetLoadSounds) + " [attach FMOD Core API to vanilla h.hX]");
            if (loadSoundsOk) patched++;

            bool busVolOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.AudioSetBusVolume),
                prefix: null,
                postfix: new HarmonyMethod(typeof(FmodAudioBackend), nameof(OnSetBusVolumePostfix)),
                logger,
                "AudioFmod: " + symbols.DescribeMethod(SymbolKeys.Methods.AudioSetBusVolume) + " [sync vanilla Music/Effects/Atmosphere bus volumes]");
            if (busVolOk) patched++;

            essentialOk = loadSoundsOk && busVolOk && _assetAudioMgrField != null && _studioSystemField != null;
            return patched;
        }

        private static void OnLoadSoundsPostfix(object __instance)
        {
            if (__instance == null || _session == null || _assetAudioMgrField == null || _studioSystemField == null)
            {
                return;
            }

            try
            {
                object audioMgr = _assetAudioMgrField.GetValue(__instance);
                if (audioMgr == null) return;

                object studioStruct = _studioSystemField.GetValue(audioMgr);
                if (studioStruct == null) return;

                IntPtr studioPtr = ExtractIntPtrField(studioStruct);
                if (studioPtr == IntPtr.Zero)
                {
                    _logger?.Warn("AudioFmod: Native FMOD Studio system handle was zero.");
                    return;
                }

                int res = FMOD_Studio_System_GetCoreSystem(studioPtr, out IntPtr corePtr);
                if (res != 0 || corePtr == IntPtr.Zero)
                {
                    _logger?.Warn("AudioFmod: FMOD_Studio_System_GetCoreSystem returned error code " + res + ".");
                    return;
                }

                if (!TryResolveCoreApi(corePtr, out IFmodCoreApi coreApi, out uint coreVersion))
                {
                    _logger?.Error("AudioFmod: Failed to bind native FMOD Core API module for live FMOD Studio Core system handle.");
                    return;
                }

                var backend = new FmodAudioBackend(studioPtr, corePtr, coreApi);
                FmodAudioBackend previous = _activeInstance;
                _activeInstance = backend;
                _session.Audio.AttachBackend(backend);
                if (previous != null)
                {
                    try { previous.DisposeAll(); } catch { }
                }
                _logger?.Info("AudioFmod: Attached native FMOD Core API backend (module='" + coreApi.ModuleName + "', version=" + FormatFmodVersion(coreVersion) + ") to live FMOD Studio system.");
            }
            catch (Exception ex)
            {
                _logger?.Error("AudioFmod: Failed attaching native FMOD Core backend.", ex);
            }
        }

        private static void OnSetBusVolumePostfix(object __0, float __1)
        {
            FmodAudioBackend inst = _activeInstance;
            if (inst == null || __0 == null) return;

            try
            {
                int busIdx = Convert.ToInt32(__0);
                if (busIdx >= 0 && busIdx <= 2)
                {
                    inst.OnVanillaBusVolumeUpdated((AudioBus)busIdx, __1);
                }
            }
            catch
            {
            }
        }

        public AudioPlaybackHandle PlayFile(string filePath, AudioBus bus, float volume, bool loop)
        {
            if (string.IsNullOrEmpty(filePath)) return AudioPlaybackHandle.Invalid;

            lock (_sync)
            {
                if (_disposed || _coreSystem == IntPtr.Zero || _coreApi == null) return AudioPlaybackHandle.Invalid;
                PruneFinishedChannelsLocked();

                bool useStream = bus == AudioBus.Music || bus == AudioBus.Atmosphere;
                if (!useStream)
                {
                    try
                    {
                        var fi = new System.IO.FileInfo(filePath);
                        if (fi.Exists && fi.Length > StreamThresholdBytes) useStream = true;
                    }
                    catch { }
                }

                string cacheKey = (loop ? "L|" : "O|") + filePath;
                IntPtr soundPtr = IntPtr.Zero;
                bool newlyCreated = false;

                if (useStream || !_soundCache.TryGetValue(cacheKey, out soundPtr) || soundPtr == IntPtr.Zero)
                {
                    uint mode = FmodDefault | Fmod2D | (useStream ? FmodCreateStream : FmodCreateSample) | (loop ? FmodLoopNormal : FmodLoopOff);
                    byte[] utf8Path = ToNullTerminatedUtf8(filePath);
                    int createRes = _coreApi.SystemCreateSound(_coreSystem, utf8Path, mode, IntPtr.Zero, out soundPtr);
                    if (createRes != 0 || soundPtr == IntPtr.Zero)
                    {
                        _logger?.Warn("AudioFmod: FMOD5_System_CreateSound failed (err=" + createRes + ", module='" + _coreApi.ModuleName + "') for '" + filePath + "'.");
                        return AudioPlaybackHandle.Invalid;
                    }
                    newlyCreated = true;
                }

                IntPtr busGroup = TryGetVanillaBusChannelGroup(bus);
                bool attachedToGroup = busGroup != IntPtr.Zero;

                int playRes = _coreApi.SystemPlaySound(_coreSystem, soundPtr, busGroup, paused: true, out IntPtr channelPtr);
                if ((playRes != 0 || channelPtr == IntPtr.Zero) && attachedToGroup)
                {
                    // Fallback to master channel group if the Studio bus ChannelGroup wasn't ready yet
                    attachedToGroup = false;
                    playRes = _coreApi.SystemPlaySound(_coreSystem, soundPtr, IntPtr.Zero, paused: true, out channelPtr);
                }

                if (playRes != 0 || channelPtr == IntPtr.Zero)
                {
                    if (newlyCreated) ReleaseSoundSafe(soundPtr);
                    _logger?.Warn("AudioFmod: FMOD5_System_PlaySound failed (err=" + playRes + ") for '" + filePath + "'.");
                    return AudioPlaybackHandle.Invalid;
                }

                float effectiveVol = attachedToGroup
                    ? volume
                    : volume * QueryBusEffectiveVolume(bus);
                _coreApi.ChannelSetVolume(channelPtr, effectiveVol);
                bool startPaused = !attachedToGroup && IsBusPausedEffectiveLocked(bus);
                int unpauseRes = _coreApi.ChannelSetPaused(channelPtr, startPaused);
                if (unpauseRes != 0)
                {
                    try { _coreApi.ChannelStop(channelPtr); } catch { }
                    if (newlyCreated) ReleaseSoundSafe(soundPtr);
                    _logger?.Warn("AudioFmod: FMOD5_Channel_SetPaused failed (err=" + unpauseRes + ") for '" + filePath + "'.");
                    return AudioPlaybackHandle.Invalid;
                }

                // Ownership transfer: cacheable SFX samples go into _soundCache; streams & >MaxCachedSounds voices are channel-owned.
                IntPtr channelOwnedSound = IntPtr.Zero;
                if (newlyCreated)
                {
                    if (!useStream && _soundCache.Count < MaxCachedSounds)
                    {
                        _soundCache[cacheKey] = soundPtr;
                    }
                    else
                    {
                        channelOwnedSound = soundPtr;
                    }
                }

                int handleId = _nextHandleId++;
                _channels[handleId] = new ActiveChannel
                {
                    ChannelHandle = channelPtr,
                    OwnedSoundHandle = channelOwnedSound,
                    Bus = bus,
                    UserVolume = volume,
                    AttachedToBusGroup = attachedToGroup
                };

                return new AudioPlaybackHandle(handleId);
            }
        }

        public bool Stop(AudioPlaybackHandle handle)
        {
            if (!handle.IsValid) return false;
            lock (_sync)
            {
                if (_disposed || !_channels.TryGetValue(handle.Id, out ActiveChannel ch)) return false;
                _channels.Remove(handle.Id);
                bool stopped = _coreApi.ChannelStop(ch.ChannelHandle) == 0;
                if (ch.OwnedSoundHandle != IntPtr.Zero)
                {
                    ReleaseSoundSafe(ch.OwnedSoundHandle);
                }
                return stopped;
            }
        }

        public bool SetVolume(AudioPlaybackHandle handle, float volume)
        {
            if (!handle.IsValid) return false;
            lock (_sync)
            {
                if (_disposed || !_channels.TryGetValue(handle.Id, out ActiveChannel ch)) return false;
                ch.UserVolume = volume;
                float effective = ch.AttachedToBusGroup ? volume : volume * QueryBusEffectiveVolume(ch.Bus);
                return _coreApi.ChannelSetVolume(ch.ChannelHandle, effective) == 0;
            }
        }

        public bool IsPlaying(AudioPlaybackHandle handle)
        {
            if (!handle.IsValid) return false;
            lock (_sync)
            {
                if (_disposed || !_channels.TryGetValue(handle.Id, out ActiveChannel ch)) return false;
                int res = _coreApi.ChannelIsPlaying(ch.ChannelHandle, out bool playing);
                if (res != 0 || !playing)
                {
                    _channels.Remove(handle.Id);
                    if (ch.OwnedSoundHandle != IntPtr.Zero)
                    {
                        ReleaseSoundSafe(ch.OwnedSoundHandle);
                    }
                    return false;
                }
                return true;
            }
        }

        public float GetBusVolume(AudioBus bus)
        {
            lock (_sync)
            {
                return QueryBusEffectiveVolume(bus);
            }
        }

        public void SetBusPauseOverride(AudioBus bus, bool active)
        {
            int idx = (int)bus;
            if (idx < 0 || idx >= _modPauseActive.Length) return;

            lock (_sync)
            {
                if (_disposed || _modPauseActive[idx] == active) return;
                _modPauseActive[idx] = active;

                IntPtr busPtr = TryGetVanillaBusLocked(bus);
                if (busPtr != IntPtr.Zero)
                {
                    try
                    {
                        if (active)
                        {
                            _preOverridePause[idx] = FMOD_Studio_Bus_GetPaused(busPtr, out bool wasPaused) == 0 && wasPaused;
                            FMOD_Studio_Bus_SetPaused(busPtr, true);
                        }
                        else
                        {
                            FMOD_Studio_Bus_SetPaused(busPtr, _preOverridePause[idx]);
                            _preOverridePause[idx] = false;
                        }
                    }
                    catch { }
                }

                SyncFallbackChannelsPauseLocked(bus);
            }
        }

        public void SetBusMuteOverride(AudioBus bus, bool active)
        {
            int idx = (int)bus;
            if (idx < 0 || idx >= _modMuteActive.Length) return;

            lock (_sync)
            {
                if (_disposed || _modMuteActive[idx] == active) return;
                _modMuteActive[idx] = active;

                IntPtr busPtr = TryGetVanillaBusLocked(bus);
                if (busPtr != IntPtr.Zero)
                {
                    try
                    {
                        if (active)
                        {
                            _preOverrideMute[idx] = FMOD_Studio_Bus_GetMute(busPtr, out bool wasMuted) == 0 && wasMuted;
                            FMOD_Studio_Bus_SetMute(busPtr, true);
                        }
                        else
                        {
                            FMOD_Studio_Bus_SetMute(busPtr, _preOverrideMute[idx]);
                            _preOverrideMute[idx] = false;
                        }
                    }
                    catch { }
                }

                SyncFallbackChannelsVolumeLocked(bus);
            }
        }

        public void SetBusVolumeMultiplier(AudioBus bus, float multiplier)
        {
            int idx = (int)bus;
            if (idx < 0 || idx >= _modVolumeMultipliers.Length) return;
            float clamped = Math.Max(0f, Math.Min(2.0f, multiplier));

            lock (_sync)
            {
                if (_disposed) return;
                _modVolumeMultipliers[idx] = clamped;

                IntPtr busPtr = TryGetVanillaBusLocked(bus);
                if (busPtr != IntPtr.Zero)
                {
                    try
                    {
                        float target = Math.Max(0f, _busVolumes[idx] * clamped);
                        FMOD_Studio_Bus_SetVolume(busPtr, target);
                    }
                    catch { }
                }

                SyncFallbackChannelsVolumeLocked(bus);
            }
        }

        public void StopAllOnBus(AudioBus bus, bool allowFadeOut)
        {
            lock (_sync)
            {
                if (_disposed) return;

                IntPtr busPtr = TryGetVanillaBusLocked(bus);
                if (busPtr != IntPtr.Zero)
                {
                    try
                    {
                        // FMOD_STUDIO_STOP_ALLOWFADEOUT = 0, FMOD_STUDIO_STOP_IMMEDIATE = 1
                        FMOD_Studio_Bus_StopAllEvents(busPtr, allowFadeOut ? 0 : 1);
                    }
                    catch { }
                }

                var toStop = new List<int>();
                foreach (KeyValuePair<int, ActiveChannel> kvp in _channels)
                {
                    AudioBus chBus = kvp.Value.Bus;
                    if (chBus == bus || (bus == AudioBus.Music && chBus == AudioBus.Atmosphere))
                    {
                        toStop.Add(kvp.Key);
                    }
                }
                for (int i = 0; i < toStop.Count; i++)
                {
                    if (_channels.TryGetValue(toStop[i], out ActiveChannel ch))
                    {
                        _channels.Remove(toStop[i]);
                        try { _coreApi.ChannelStop(ch.ChannelHandle); } catch { }
                        if (ch.OwnedSoundHandle != IntPtr.Zero)
                        {
                            ReleaseSoundSafe(ch.OwnedSoundHandle);
                        }
                    }
                }
            }
        }

        public bool IsBusPaused(AudioBus bus)
        {
            lock (_sync)
            {
                return IsBusPausedEffectiveLocked(bus);
            }
        }

        public bool IsBusMuted(AudioBus bus)
        {
            lock (_sync)
            {
                return IsBusMutedEffectiveLocked(bus);
            }
        }

        public void DisposeAll()
        {
            lock (_sync)
            {
                if (_disposed) return;
                RestoreAllVanillaBusOverridesLocked();
                _disposed = true;

                foreach (ActiveChannel ch in _channels.Values)
                {
                    try { _coreApi.ChannelStop(ch.ChannelHandle); } catch { }
                    if (ch.OwnedSoundHandle != IntPtr.Zero)
                    {
                        ReleaseSoundSafe(ch.OwnedSoundHandle);
                    }
                }
                _channels.Clear();

                foreach (IntPtr soundPtr in _soundCache.Values)
                {
                    if (soundPtr != IntPtr.Zero)
                    {
                        ReleaseSoundSafe(soundPtr);
                    }
                }
                _soundCache.Clear();

                UnlockVanillaBusChannelGroupsLocked();
            }
        }

        private void OnVanillaBusVolumeUpdated(AudioBus bus, float volume)
        {
            lock (_sync)
            {
                if (_disposed) return;
                PruneFinishedChannelsLocked();

                int idx = (int)bus;
                if (idx >= 0 && idx < _busVolumes.Length)
                {
                    _busVolumes[idx] = Math.Max(0f, volume);

                    // Re-apply active mod ducking multiplier on top of the player's newly updated vanilla slider value
                    if (Math.Abs(_modVolumeMultipliers[idx] - 1.0f) > 1e-6f)
                    {
                        IntPtr busPtr = TryGetVanillaBusLocked(bus);
                        if (busPtr != IntPtr.Zero)
                        {
                            try { FMOD_Studio_Bus_SetVolume(busPtr, _busVolumes[idx] * _modVolumeMultipliers[idx]); } catch { }
                        }
                    }
                }

                SyncFallbackChannelsVolumeLocked(bus);
            }
        }

        private void RestoreAllVanillaBusOverridesLocked()
        {
            if (_studioSystem == IntPtr.Zero) return;
            try
            {
                if (!FMOD_Studio_System_IsValid(_studioSystem)) return;
                for (int i = 0; i < 3; i++)
                {
                    AudioBus bus = (AudioBus)i;
                    IntPtr busPtr = TryGetVanillaBusLocked(bus);
                    if (busPtr == IntPtr.Zero) continue;

                    if (_modPauseActive[i])
                    {
                        _modPauseActive[i] = false;
                        try { FMOD_Studio_Bus_SetPaused(busPtr, _preOverridePause[i]); } catch { }
                        _preOverridePause[i] = false;
                    }
                    if (_modMuteActive[i])
                    {
                        _modMuteActive[i] = false;
                        try { FMOD_Studio_Bus_SetMute(busPtr, _preOverrideMute[i]); } catch { }
                        _preOverrideMute[i] = false;
                    }
                    if (Math.Abs(_modVolumeMultipliers[i] - 1.0f) > 1e-6f)
                    {
                        _modVolumeMultipliers[i] = 1.0f;
                        try { FMOD_Studio_Bus_SetVolume(busPtr, _busVolumes[i]); } catch { }
                    }
                }
            }
            catch { }
        }

        private IntPtr TryGetVanillaBusLocked(AudioBus bus)
        {
            if (_studioSystem == IntPtr.Zero) return IntPtr.Zero;
            try
            {
                if (!FMOD_Studio_System_IsValid(_studioSystem)) return IntPtr.Zero;
                byte[] busPath = ToNullTerminatedUtf8(GetBusPath(bus));
                if (FMOD_Studio_System_GetBus(_studioSystem, busPath, out IntPtr busPtr) == 0 && busPtr != IntPtr.Zero)
                {
                    return busPtr;
                }
            }
            catch { }
            return IntPtr.Zero;
        }

        private bool IsBusPausedSingleLocked(AudioBus bus)
        {
            int idx = (int)bus;
            if (idx >= 0 && idx < _modPauseActive.Length && _modPauseActive[idx]) return true;
            IntPtr busPtr = TryGetVanillaBusLocked(bus);
            if (busPtr != IntPtr.Zero)
            {
                try
                {
                    if (FMOD_Studio_Bus_GetPaused(busPtr, out bool paused) == 0) return paused;
                }
                catch { }
            }
            return false;
        }

        private bool IsBusPausedEffectiveLocked(AudioBus bus)
        {
            if (IsBusPausedSingleLocked(bus)) return true;
            return bus == AudioBus.Atmosphere && IsBusPausedSingleLocked(AudioBus.Music);
        }

        private bool IsBusMutedSingleLocked(AudioBus bus)
        {
            int idx = (int)bus;
            if (idx >= 0 && idx < _modMuteActive.Length && _modMuteActive[idx]) return true;
            IntPtr busPtr = TryGetVanillaBusLocked(bus);
            if (busPtr != IntPtr.Zero)
            {
                try
                {
                    if (FMOD_Studio_Bus_GetMute(busPtr, out bool muted) == 0) return muted;
                }
                catch { }
            }
            return false;
        }

        private bool IsBusMutedEffectiveLocked(AudioBus bus)
        {
            if (IsBusMutedSingleLocked(bus)) return true;
            return bus == AudioBus.Atmosphere && IsBusMutedSingleLocked(AudioBus.Music);
        }

        private void SyncFallbackChannelsVolumeLocked(AudioBus bus)
        {
            PruneFinishedChannelsLocked();
            float effectiveTarget = QueryBusEffectiveVolume(bus);
            float effectiveAtmos = bus == AudioBus.Music
                ? QueryBusEffectiveVolume(AudioBus.Atmosphere)
                : 0f;

            foreach (ActiveChannel ch in _channels.Values)
            {
                if (ch.AttachedToBusGroup) continue;
                if (ch.Bus == bus)
                {
                    _coreApi.ChannelSetVolume(ch.ChannelHandle, ch.UserVolume * effectiveTarget);
                }
                else if (bus == AudioBus.Music && ch.Bus == AudioBus.Atmosphere)
                {
                    _coreApi.ChannelSetVolume(ch.ChannelHandle, ch.UserVolume * effectiveAtmos);
                }
            }
        }

        private void SyncFallbackChannelsPauseLocked(AudioBus bus)
        {
            PruneFinishedChannelsLocked();
            bool targetPaused = IsBusPausedEffectiveLocked(bus);
            bool atmosPaused = bus == AudioBus.Music && IsBusPausedEffectiveLocked(AudioBus.Atmosphere);

            foreach (ActiveChannel ch in _channels.Values)
            {
                if (ch.AttachedToBusGroup) continue;
                if (ch.Bus == bus)
                {
                    _coreApi.ChannelSetPaused(ch.ChannelHandle, targetPaused);
                }
                else if (bus == AudioBus.Music && ch.Bus == AudioBus.Atmosphere)
                {
                    _coreApi.ChannelSetPaused(ch.ChannelHandle, atmosPaused);
                }
            }
        }

        private void LockVanillaBusChannelGroup(AudioBus bus)
        {
            int idx = (int)bus;
            if (_studioSystem == IntPtr.Zero || idx < 0 || idx >= _lockedBuses.Length) return;
            try
            {
                byte[] busPath = ToNullTerminatedUtf8(GetBusPath(bus));
                if (FMOD_Studio_System_GetBus(_studioSystem, busPath, out IntPtr busPtr) == 0 && busPtr != IntPtr.Zero)
                {
                    if (FMOD_Studio_Bus_LockChannelGroup(busPtr) == 0)
                    {
                        _lockedBuses[idx] = true;
                    }
                }
            }
            catch
            {
            }
        }

        private void UnlockVanillaBusChannelGroupsLocked()
        {
            if (_studioSystem == IntPtr.Zero) return;
            try
            {
                if (!FMOD_Studio_System_IsValid(_studioSystem)) return;
                for (int i = 0; i < _lockedBuses.Length; i++)
                {
                    if (!_lockedBuses[i]) continue;
                    _lockedBuses[i] = false;
                    byte[] busPath = ToNullTerminatedUtf8(GetBusPath((AudioBus)i));
                    if (FMOD_Studio_System_GetBus(_studioSystem, busPath, out IntPtr busPtr) == 0 && busPtr != IntPtr.Zero)
                    {
                        FMOD_Studio_Bus_UnlockChannelGroup(busPtr);
                    }
                }
            }
            catch
            {
            }
        }

        private void RefreshBusVolume(AudioBus bus)
        {
            float v = QuerySingleBusVolume(bus);
            int idx = (int)bus;
            if (idx >= 0 && idx < _busVolumes.Length)
            {
                _busVolumes[idx] = v;
            }
        }

        private float QuerySingleBusVolume(AudioBus bus)
        {
            int idx = (int)bus;
            float fallback = idx >= 0 && idx < _busVolumes.Length ? _busVolumes[idx] : 1.0f;
            if (_studioSystem == IntPtr.Zero) return fallback;

            try
            {
                byte[] busPath = ToNullTerminatedUtf8(GetBusPath(bus));
                if (FMOD_Studio_System_GetBus(_studioSystem, busPath, out IntPtr busPtr) == 0 && busPtr != IntPtr.Zero)
                {
                    if (FMOD_Studio_Bus_GetMute(busPtr, out bool muted) == 0 && muted)
                    {
                        return 0f;
                    }
                    // Use the directly set 'vol' rather than 'finalVol': FMOD Studio computes 'finalVol'
                    // asynchronously on Studio::System::update() and only when the bus ChannelGroup exists,
                    // so 'finalVol' is stale immediately after SetBusVolume.
                    if (FMOD_Studio_Bus_GetVolume(busPtr, out float vol, out float unusedFinalVol) == 0)
                    {
                        return Math.Max(0f, vol);
                    }
                }
            }
            catch
            {
            }

            return fallback;
        }

        private float QueryBusEffectiveVolume(AudioBus bus)
        {
            float vol = QuerySingleBusVolume(bus);
            // bus:/Music is the parent of bus:/Music/Atmosphere
            if (bus == AudioBus.Atmosphere)
            {
                vol *= QuerySingleBusVolume(AudioBus.Music);
            }
            return vol;
        }

        private IntPtr TryGetVanillaBusChannelGroup(AudioBus bus)
        {
            if (_studioSystem == IntPtr.Zero) return IntPtr.Zero;
            try
            {
                byte[] busPath = ToNullTerminatedUtf8(GetBusPath(bus));
                if (FMOD_Studio_System_GetBus(_studioSystem, busPath, out IntPtr busPtr) == 0 && busPtr != IntPtr.Zero)
                {
                    if (FMOD_Studio_Bus_GetChannelGroup(busPtr, out IntPtr groupPtr) == 0 && groupPtr != IntPtr.Zero)
                    {
                        return groupPtr;
                    }
                }
            }
            catch
            {
            }
            return IntPtr.Zero;
        }

        private void PruneFinishedChannelsLocked()
        {
            if (_channels.Count == 0) return;
            var stale = new List<int>();
            foreach (KeyValuePair<int, ActiveChannel> kvp in _channels)
            {
                if (_coreApi.ChannelIsPlaying(kvp.Value.ChannelHandle, out bool playing) != 0 || !playing)
                {
                    stale.Add(kvp.Key);
                }
            }
            for (int i = 0; i < stale.Count; i++)
            {
                if (_channels.TryGetValue(stale[i], out ActiveChannel finished))
                {
                    _channels.Remove(stale[i]);
                    if (finished.OwnedSoundHandle != IntPtr.Zero)
                    {
                        ReleaseSoundSafe(finished.OwnedSoundHandle);
                    }
                }
            }
        }

        private void ReleaseSoundSafe(IntPtr soundPtr)
        {
            if (soundPtr == IntPtr.Zero || _coreApi == null) return;
            try { _coreApi.SoundRelease(soundPtr); } catch { }
        }

        private static bool TryResolveCoreApi(IntPtr coreSystem, out IFmodCoreApi coreApi, out uint coreVersion)
        {
            // On Windows, Unrailed ships both windows\fmod.dll and windows\libfmod.dll as byte-identical copies,
            // while windows\libfmodstudio.dll's PE import directory statically links against fmod.dll (NOT libfmod.dll).
            // Calling P/Invokes against libfmod.dll maps a second independent copy of FMOD Core with an empty handle
            // table, causing every Core API call on Studio's Core system handle to fail with FMOD_ERR_INVALID_HANDLE (30).
            // Probe fmod first so we bind directly to the already-loaded Core module that owns coreSystem, and fall back
            // to libfmod only if a platform/build links libfmodstudio against libfmod.
            IFmodCoreApi[] candidates = { FmodDllCoreApi.Instance, LibFmodDllCoreApi.Instance };
            for (int i = 0; i < candidates.Length; i++)
            {
                IFmodCoreApi candidate = candidates[i];
                try
                {
                    int res = candidate.SystemGetVersion(coreSystem, out uint ver);
                    if (res == 0)
                    {
                        coreApi = candidate;
                        coreVersion = ver;
                        return true;
                    }
                    _logger?.Warn("AudioFmod: Core API probe '" + candidate.ModuleName + "' rejected Core system handle (err=" + res + ").");
                }
                catch (DllNotFoundException)
                {
                }
                catch (EntryPointNotFoundException)
                {
                }
                catch (Exception ex)
                {
                    _logger?.Warn("AudioFmod: Core API probe '" + candidate.ModuleName + "' threw " + ex.GetType().Name + ": " + ex.Message);
                }
            }

            coreApi = null;
            coreVersion = 0;
            return false;
        }

        private static string FormatFmodVersion(uint version)
        {
            uint product = (version >> 16) & 0xFFFF;
            uint major = (version >> 8) & 0xFF;
            uint minor = version & 0xFF;
            return product + "." + major.ToString("D2") + "." + minor.ToString("D2");
        }

        private static string GetBusPath(AudioBus bus)
        {
            switch (bus)
            {
                case AudioBus.Music: return "bus:/Music";
                case AudioBus.Atmosphere: return "bus:/Music/Atmosphere";
                default: return "bus:/Effects";
            }
        }

        private static byte[] ToNullTerminatedUtf8(string s)
        {
            if (string.IsNullOrEmpty(s)) return new byte[] { 0 };
            int byteCount = Encoding.UTF8.GetByteCount(s);
            byte[] buf = new byte[byteCount + 1];
            Encoding.UTF8.GetBytes(s, 0, s.Length, buf, 0);
            return buf;
        }

        private static IntPtr ExtractIntPtrField(object structInstance)
        {
            FieldInfo[] fields = structInstance.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            for (int i = 0; i < fields.Length; i++)
            {
                if (fields[i].FieldType == typeof(IntPtr))
                {
                    return (IntPtr)fields[i].GetValue(structInstance);
                }
            }
            return IntPtr.Zero;
        }

        [DllImport("libfmodstudio")]
        private static extern bool FMOD_Studio_System_IsValid(IntPtr studioSystem);

        [DllImport("libfmodstudio")]
        private static extern int FMOD_Studio_System_GetCoreSystem(IntPtr studioSystem, out IntPtr coreSystem);

        [DllImport("libfmodstudio")]
        private static extern int FMOD_Studio_System_GetBus(IntPtr studioSystem, byte[] path, out IntPtr bus);

        [DllImport("libfmodstudio")]
        private static extern int FMOD_Studio_Bus_GetVolume(IntPtr bus, out float volume, out float finalVolume);

        [DllImport("libfmodstudio")]
        private static extern int FMOD_Studio_Bus_SetVolume(IntPtr bus, float volume);

        [DllImport("libfmodstudio")]
        private static extern int FMOD_Studio_Bus_GetPaused(IntPtr bus, out bool paused);

        [DllImport("libfmodstudio")]
        private static extern int FMOD_Studio_Bus_SetPaused(IntPtr bus, bool paused);

        [DllImport("libfmodstudio")]
        private static extern int FMOD_Studio_Bus_GetMute(IntPtr bus, out bool mute);

        [DllImport("libfmodstudio")]
        private static extern int FMOD_Studio_Bus_SetMute(IntPtr bus, bool mute);

        [DllImport("libfmodstudio")]
        private static extern int FMOD_Studio_Bus_StopAllEvents(IntPtr bus, int mode);

        [DllImport("libfmodstudio")]
        private static extern int FMOD_Studio_Bus_LockChannelGroup(IntPtr bus);

        [DllImport("libfmodstudio")]
        private static extern int FMOD_Studio_Bus_UnlockChannelGroup(IntPtr bus);

        [DllImport("libfmodstudio")]
        private static extern int FMOD_Studio_Bus_GetChannelGroup(IntPtr bus, out IntPtr group);

        private interface IFmodCoreApi
        {
            string ModuleName { get; }
            int SystemGetVersion(IntPtr system, out uint version);
            int SystemCreateSound(IntPtr system, byte[] nameOrData, uint mode, IntPtr exinfo, out IntPtr sound);
            int SystemPlaySound(IntPtr system, IntPtr sound, IntPtr channelGroup, bool paused, out IntPtr channel);
            int SoundRelease(IntPtr sound);
            int ChannelSetVolume(IntPtr channel, float volume);
            int ChannelSetPaused(IntPtr channel, bool paused);
            int ChannelStop(IntPtr channel);
            int ChannelIsPlaying(IntPtr channel, out bool isPlaying);
        }

        private sealed class FmodDllCoreApi : IFmodCoreApi
        {
            public static readonly FmodDllCoreApi Instance = new FmodDllCoreApi();

            public string ModuleName => "fmod";

            public int SystemGetVersion(IntPtr system, out uint version)
                => FMOD5_System_GetVersion(system, out version);

            public int SystemCreateSound(IntPtr system, byte[] nameOrData, uint mode, IntPtr exinfo, out IntPtr sound)
                => FMOD5_System_CreateSound(system, nameOrData, mode, exinfo, out sound);

            public int SystemPlaySound(IntPtr system, IntPtr sound, IntPtr channelGroup, bool paused, out IntPtr channel)
                => FMOD5_System_PlaySound(system, sound, channelGroup, paused, out channel);

            public int SoundRelease(IntPtr sound)
                => FMOD5_Sound_Release(sound);

            public int ChannelSetVolume(IntPtr channel, float volume)
                => FMOD5_Channel_SetVolume(channel, volume);

            public int ChannelSetPaused(IntPtr channel, bool paused)
                => FMOD5_Channel_SetPaused(channel, paused);

            public int ChannelStop(IntPtr channel)
                => FMOD5_Channel_Stop(channel);

            public int ChannelIsPlaying(IntPtr channel, out bool isPlaying)
                => FMOD5_Channel_IsPlaying(channel, out isPlaying);

            [DllImport("fmod")]
            private static extern int FMOD5_System_GetVersion(IntPtr system, out uint version);

            [DllImport("fmod")]
            private static extern int FMOD5_System_CreateSound(IntPtr system, byte[] nameOrData, uint mode, IntPtr exinfo, out IntPtr sound);

            [DllImport("fmod")]
            private static extern int FMOD5_System_PlaySound(IntPtr system, IntPtr sound, IntPtr channelGroup, bool paused, out IntPtr channel);

            [DllImport("fmod")]
            private static extern int FMOD5_Sound_Release(IntPtr sound);

            [DllImport("fmod")]
            private static extern int FMOD5_Channel_SetVolume(IntPtr channel, float volume);

            [DllImport("fmod")]
            private static extern int FMOD5_Channel_SetPaused(IntPtr channel, bool paused);

            [DllImport("fmod")]
            private static extern int FMOD5_Channel_Stop(IntPtr channel);

            [DllImport("fmod")]
            private static extern int FMOD5_Channel_IsPlaying(IntPtr channel, out bool isPlaying);
        }

        private sealed class LibFmodDllCoreApi : IFmodCoreApi
        {
            public static readonly LibFmodDllCoreApi Instance = new LibFmodDllCoreApi();

            public string ModuleName => "libfmod";

            public int SystemGetVersion(IntPtr system, out uint version)
                => FMOD5_System_GetVersion(system, out version);

            public int SystemCreateSound(IntPtr system, byte[] nameOrData, uint mode, IntPtr exinfo, out IntPtr sound)
                => FMOD5_System_CreateSound(system, nameOrData, mode, exinfo, out sound);

            public int SystemPlaySound(IntPtr system, IntPtr sound, IntPtr channelGroup, bool paused, out IntPtr channel)
                => FMOD5_System_PlaySound(system, sound, channelGroup, paused, out channel);

            public int SoundRelease(IntPtr sound)
                => FMOD5_Sound_Release(sound);

            public int ChannelSetVolume(IntPtr channel, float volume)
                => FMOD5_Channel_SetVolume(channel, volume);

            public int ChannelSetPaused(IntPtr channel, bool paused)
                => FMOD5_Channel_SetPaused(channel, paused);

            public int ChannelStop(IntPtr channel)
                => FMOD5_Channel_Stop(channel);

            public int ChannelIsPlaying(IntPtr channel, out bool isPlaying)
                => FMOD5_Channel_IsPlaying(channel, out isPlaying);

            [DllImport("libfmod")]
            private static extern int FMOD5_System_GetVersion(IntPtr system, out uint version);

            [DllImport("libfmod")]
            private static extern int FMOD5_System_CreateSound(IntPtr system, byte[] nameOrData, uint mode, IntPtr exinfo, out IntPtr sound);

            [DllImport("libfmod")]
            private static extern int FMOD5_System_PlaySound(IntPtr system, IntPtr sound, IntPtr channelGroup, bool paused, out IntPtr channel);

            [DllImport("libfmod")]
            private static extern int FMOD5_Sound_Release(IntPtr sound);

            [DllImport("libfmod")]
            private static extern int FMOD5_Channel_SetVolume(IntPtr channel, float volume);

            [DllImport("libfmod")]
            private static extern int FMOD5_Channel_SetPaused(IntPtr channel, bool paused);

            [DllImport("libfmod")]
            private static extern int FMOD5_Channel_Stop(IntPtr channel);

            [DllImport("libfmod")]
            private static extern int FMOD5_Channel_IsPlaying(IntPtr channel, out bool isPlaying);
        }
    }
}
