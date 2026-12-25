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
    /// Native libfmod Core API + libfmodstudio backend that attaches to Unrailed's active FMOD Studio system (h.hX),
    /// loads mod .ogg/.wav files via FMOD5_System_CreateSound, and synchronizes playback volume with vanilla
    /// Music / Effects / Atmosphere buses.
    /// </summary>
    internal sealed class FmodAudioBackend : IAudioBackend
    {
        private const uint FmodDefault = 0x00000000;
        private const uint FmodLoopOff = 0x00000001;
        private const uint FmodLoopNormal = 0x00000002;
        private const uint Fmod2D = 0x00000008;
        private const uint FmodCreateSample = 0x00000000;
        private const uint FmodCreateStream = 0x00000080;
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
        private readonly Dictionary<string, IntPtr> _soundCache = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, ActiveChannel> _channels = new Dictionary<int, ActiveChannel>();
        private readonly float[] _busVolumes = { 1.0f, 1.0f, 1.0f };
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

        private FmodAudioBackend(IntPtr studioSystem, IntPtr coreSystem)
        {
            _studioSystem = studioSystem;
            _coreSystem = coreSystem;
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
                "AudioFmod: " + symbols.DescribeMethod(SymbolKeys.Methods.AssetLoadSounds) + " [attach libfmod Core API to vanilla h.hX]");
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

                var backend = new FmodAudioBackend(studioPtr, corePtr);
                FmodAudioBackend previous = _activeInstance;
                _activeInstance = backend;
                _session.Audio.AttachBackend(backend);
                if (previous != null)
                {
                    try { previous.DisposeAll(); } catch { }
                }
                _logger?.Info("AudioFmod: Attached libfmod Core API backend to live FMOD Studio system.");
            }
            catch (Exception ex)
            {
                _logger?.Error("AudioFmod: Failed attaching native libfmod backend.", ex);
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
                if (_disposed || _coreSystem == IntPtr.Zero) return AudioPlaybackHandle.Invalid;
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
                    int createRes = FMOD5_System_CreateSound(_coreSystem, utf8Path, mode, IntPtr.Zero, out soundPtr);
                    if (createRes != 0 || soundPtr == IntPtr.Zero)
                    {
                        _logger?.Warn("AudioFmod: FMOD5_System_CreateSound failed (err=" + createRes + ") for '" + filePath + "'.");
                        return AudioPlaybackHandle.Invalid;
                    }
                    newlyCreated = true;
                }

                IntPtr busGroup = TryGetVanillaBusChannelGroup(bus);
                bool attachedToGroup = busGroup != IntPtr.Zero;

                int playRes = FMOD5_System_PlaySound(_coreSystem, soundPtr, busGroup, paused: true, out IntPtr channelPtr);
                if (playRes != 0 || channelPtr == IntPtr.Zero)
                {
                    if (newlyCreated) ReleaseSoundSafe(soundPtr);
                    _logger?.Warn("AudioFmod: FMOD5_System_PlaySound failed (err=" + playRes + ") for '" + filePath + "'.");
                    return AudioPlaybackHandle.Invalid;
                }

                float effectiveVol = attachedToGroup
                    ? volume
                    : volume * QueryBusEffectiveVolume(bus);
                FMOD5_Channel_SetVolume(channelPtr, effectiveVol);
                int unpauseRes = FMOD5_Channel_SetPaused(channelPtr, false);
                if (unpauseRes != 0)
                {
                    try { FMOD5_Channel_Stop(channelPtr); } catch { }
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
                bool stopped = FMOD5_Channel_Stop(ch.ChannelHandle) == 0;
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
                return FMOD5_Channel_SetVolume(ch.ChannelHandle, effective) == 0;
            }
        }

        public bool IsPlaying(AudioPlaybackHandle handle)
        {
            if (!handle.IsValid) return false;
            lock (_sync)
            {
                if (_disposed || !_channels.TryGetValue(handle.Id, out ActiveChannel ch)) return false;
                int res = FMOD5_Channel_IsPlaying(ch.ChannelHandle, out bool playing);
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

        public void DisposeAll()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;

                foreach (ActiveChannel ch in _channels.Values)
                {
                    try { FMOD5_Channel_Stop(ch.ChannelHandle); } catch { }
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
                }

                float effectiveTarget = QueryBusEffectiveVolume(bus);
                if (idx >= 0 && idx < _busVolumes.Length)
                {
                    _busVolumes[idx] = effectiveTarget;
                }

                // bus:/Music is the parent of bus:/Music/Atmosphere, so update Atmosphere whenever Music changes
                float effectiveAtmos = bus == AudioBus.Music
                    ? QueryBusEffectiveVolume(AudioBus.Atmosphere)
                    : _busVolumes[(int)AudioBus.Atmosphere];
                if (bus == AudioBus.Music)
                {
                    _busVolumes[(int)AudioBus.Atmosphere] = effectiveAtmos;
                }

                foreach (ActiveChannel ch in _channels.Values)
                {
                    if (ch.AttachedToBusGroup) continue;
                    if (ch.Bus == bus)
                    {
                        FMOD5_Channel_SetVolume(ch.ChannelHandle, ch.UserVolume * effectiveTarget);
                    }
                    else if (bus == AudioBus.Music && ch.Bus == AudioBus.Atmosphere)
                    {
                        FMOD5_Channel_SetVolume(ch.ChannelHandle, ch.UserVolume * effectiveAtmos);
                    }
                }
            }
        }

        private void RefreshBusVolume(AudioBus bus)
        {
            float v = QueryBusEffectiveVolume(bus);
            int idx = (int)bus;
            if (idx >= 0 && idx < _busVolumes.Length)
            {
                _busVolumes[idx] = v;
            }
        }

        private float QueryBusEffectiveVolume(AudioBus bus)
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
                    if (FMOD_Studio_Bus_GetVolume(busPtr, out float vol, out float finalVol) == 0)
                    {
                        return Math.Max(0f, finalVol >= 0f ? finalVol : vol);
                    }
                }
            }
            catch
            {
            }

            return fallback;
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
                if (FMOD5_Channel_IsPlaying(kvp.Value.ChannelHandle, out bool playing) != 0 || !playing)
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

        private static void ReleaseSoundSafe(IntPtr soundPtr)
        {
            if (soundPtr == IntPtr.Zero) return;
            try { FMOD5_Sound_Release(soundPtr); } catch { }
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

        [DllImport("libfmodstudio", CallingConvention = CallingConvention.Cdecl)]
        private static extern int FMOD_Studio_System_GetCoreSystem(IntPtr studioSystem, out IntPtr coreSystem);

        [DllImport("libfmodstudio", CallingConvention = CallingConvention.Cdecl)]
        private static extern int FMOD_Studio_System_GetBus(IntPtr studioSystem, byte[] path, out IntPtr bus);

        [DllImport("libfmodstudio", CallingConvention = CallingConvention.Cdecl)]
        private static extern int FMOD_Studio_Bus_GetVolume(IntPtr bus, out float volume, out float finalVolume);

        [DllImport("libfmodstudio", CallingConvention = CallingConvention.Cdecl)]
        private static extern int FMOD_Studio_Bus_GetMute(IntPtr bus, out bool mute);

        [DllImport("libfmodstudio", CallingConvention = CallingConvention.Cdecl)]
        private static extern int FMOD_Studio_Bus_GetChannelGroup(IntPtr bus, out IntPtr group);

        [DllImport("libfmod", CallingConvention = CallingConvention.Cdecl)]
        private static extern int FMOD5_System_CreateSound(IntPtr system, byte[] nameOrData, uint mode, IntPtr exinfo, out IntPtr sound);

        [DllImport("libfmod", CallingConvention = CallingConvention.Cdecl)]
        private static extern int FMOD5_System_PlaySound(IntPtr system, IntPtr sound, IntPtr channelGroup, bool paused, out IntPtr channel);

        [DllImport("libfmod", CallingConvention = CallingConvention.Cdecl)]
        private static extern int FMOD5_Sound_Release(IntPtr sound);

        [DllImport("libfmod", CallingConvention = CallingConvention.Cdecl)]
        private static extern int FMOD5_Channel_SetVolume(IntPtr channel, float volume);

        [DllImport("libfmod", CallingConvention = CallingConvention.Cdecl)]
        private static extern int FMOD5_Channel_SetPaused(IntPtr channel, bool paused);

        [DllImport("libfmod", CallingConvention = CallingConvention.Cdecl)]
        private static extern int FMOD5_Channel_Stop(IntPtr channel);

        [DllImport("libfmod", CallingConvention = CallingConvention.Cdecl)]
        private static extern int FMOD5_Channel_IsPlaying(IntPtr channel, out bool isPlaying);
    }
}
