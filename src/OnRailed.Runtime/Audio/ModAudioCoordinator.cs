using System;
using System.Collections.Generic;
using OnRailed.Api;
using OnRailed.Api.Audio;
using OnRailed.Runtime.Assets;

namespace OnRailed.Runtime.Audio
{
    public interface IAudioBackend
    {
        AudioPlaybackHandle PlayFile(string filePath, AudioBus bus, float volume, bool loop);
        bool Stop(AudioPlaybackHandle handle);
        bool SetVolume(AudioPlaybackHandle handle, float volume);
        bool IsPlaying(AudioPlaybackHandle handle);
        float GetBusVolume(AudioBus bus);
        void SetBusPauseOverride(AudioBus bus, bool active);
        void SetBusMuteOverride(AudioBus bus, bool active);
        void SetBusVolumeMultiplier(AudioBus bus, float multiplier);
        void StopAllOnBus(AudioBus bus, bool allowFadeOut);
        bool IsBusPaused(AudioBus bus);
        bool IsBusMuted(AudioBus bus);
        void DisposeAll();
    }

    /// <summary>
    /// Runtime implementation of <see cref="IAudioService"/> that resolves sound ResourceIds via
    /// <see cref="ModAssetCatalog"/>, composes per-mod bus interference leases (pause, mute, volume ducking),
    /// and delegates execution to the native FMOD backend attached by OnRailed.GameBridge.
    /// </summary>
    public sealed class ModAudioCoordinator : IAudioService
    {
        private enum OverrideKind
        {
            Pause = 0,
            Mute = 1,
            VolumeMultiplier = 2
        }

        private sealed class BusOverrideEntry
        {
            public long TokenId;
            public string OwnerModId;
            public AudioBus Bus;
            public OverrideKind Kind;
            public float Multiplier;
        }

        private sealed class BusOverrideLease : IDisposable
        {
            private readonly ModAudioCoordinator _owner;
            private readonly long _tokenId;
            private int _disposed;

            public BusOverrideLease(ModAudioCoordinator owner, long tokenId)
            {
                _owner = owner;
                _tokenId = tokenId;
            }

            public void Dispose()
            {
                if (System.Threading.Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    _owner.ReleaseOverride(_tokenId);
                }
            }
        }

        private sealed class ScopedModAudioService : IAudioService
        {
            private readonly ModAudioCoordinator _inner;
            private readonly string _modId;

            public ScopedModAudioService(ModAudioCoordinator inner, string modId)
            {
                _inner = inner;
                _modId = modId;
            }

            public bool HasSound(ResourceId soundId) => _inner.HasSound(soundId);
            public AudioPlaybackHandle Play(ResourceId soundId, AudioBus bus = AudioBus.Effects, float volume = 1.0f, bool loop = false)
                => _inner.Play(soundId, bus, volume, loop);
            public bool Stop(AudioPlaybackHandle handle) => _inner.Stop(handle);
            public bool SetVolume(AudioPlaybackHandle handle, float volume) => _inner.SetVolume(handle, volume);
            public bool IsPlaying(AudioPlaybackHandle handle) => _inner.IsPlaying(handle);
            public float GetBusVolume(AudioBus bus) => _inner.GetBusVolume(bus);
            public IDisposable PauseBus(AudioBus bus) => _inner.AcquireOverride(_modId, bus, OverrideKind.Pause, 1.0f);
            public IDisposable MuteBus(AudioBus bus) => _inner.AcquireOverride(_modId, bus, OverrideKind.Mute, 1.0f);
            public IDisposable AddBusVolumeMultiplier(AudioBus bus, float multiplier)
                => _inner.AcquireOverride(_modId, bus, OverrideKind.VolumeMultiplier, ValidateMultiplier(multiplier));
            public void StopAllOnBus(AudioBus bus) => _inner.StopAllOnBus(bus, true);
            public void StopAllOnBus(AudioBus bus, bool allowFadeOut) => _inner.StopAllOnBus(bus, allowFadeOut);
            public bool IsBusPaused(AudioBus bus) => _inner.IsBusPaused(bus);
            public bool IsBusMuted(AudioBus bus) => _inner.IsBusMuted(bus);
        }

        private const int BusCount = 3;

        private readonly object _overrideSync = new object();
        private readonly ModAssetCatalog _assets;
        private readonly IModLogger _logger;
        private readonly Dictionary<long, BusOverrideEntry> _overrides = new Dictionary<long, BusOverrideEntry>();
        private readonly int[] _pauseCounts = new int[BusCount];
        private readonly int[] _muteCounts = new int[BusCount];
        private readonly float[] _combinedMultipliers = { 1.0f, 1.0f, 1.0f };
        private long _nextTokenId = 1;
        private volatile IAudioBackend _backend;

        public ModAudioCoordinator(ModAssetCatalog assets, IModLogger logger = null)
        {
            _assets = assets ?? throw new ArgumentNullException(nameof(assets));
            _logger = logger;
        }

        /// <summary>Creates a mod-scoped <see cref="IAudioService"/> whose bus leases are tracked for automatic rollback.</summary>
        public IAudioService CreateScopedService(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId)) throw new ArgumentException("modId must be non-empty.", nameof(modId));
            return new ScopedModAudioService(this, modId);
        }

        public void AttachBackend(IAudioBackend backend)
        {
            _backend = backend;
            if (backend == null) return;

            // Push any mod bus overrides acquired before the native FMOD backend attached
            lock (_overrideSync)
            {
                for (int i = 0; i < BusCount; i++)
                {
                    AudioBus bus = (AudioBus)i;
                    if (_pauseCounts[i] > 0) backend.SetBusPauseOverride(bus, true);
                    if (_muteCounts[i] > 0) backend.SetBusMuteOverride(bus, true);
                    if (Math.Abs(_combinedMultipliers[i] - 1.0f) > 1e-6f)
                    {
                        backend.SetBusVolumeMultiplier(bus, _combinedMultipliers[i]);
                    }
                }
            }
        }

        public bool HasSound(ResourceId soundId)
        {
            return _assets.HasSound(soundId);
        }

        public AudioPlaybackHandle Play(ResourceId soundId, AudioBus bus = AudioBus.Effects, float volume = 1.0f, bool loop = false)
        {
            ValidateBus(bus);
            if (!_assets.TryGetSoundPath(soundId, out string filePath))
            {
                _logger?.Warn("Audio: Sound '" + soundId + "' is not registered in ModAssetCatalog.");
                return AudioPlaybackHandle.Invalid;
            }

            IAudioBackend backend = _backend;
            if (backend == null)
            {
                _logger?.Warn("Audio: Native FMOD backend is not ready yet; skipped playback of '" + soundId + "'.");
                return AudioPlaybackHandle.Invalid;
            }

            float clamped = ClampVolume(volume);
            return backend.PlayFile(filePath, bus, clamped, loop);
        }

        public bool Stop(AudioPlaybackHandle handle)
        {
            IAudioBackend backend = _backend;
            return backend != null && handle.IsValid && backend.Stop(handle);
        }

        public bool SetVolume(AudioPlaybackHandle handle, float volume)
        {
            IAudioBackend backend = _backend;
            return backend != null && handle.IsValid && backend.SetVolume(handle, ClampVolume(volume));
        }

        public bool IsPlaying(AudioPlaybackHandle handle)
        {
            IAudioBackend backend = _backend;
            return backend != null && handle.IsValid && backend.IsPlaying(handle);
        }

        public float GetBusVolume(AudioBus bus)
        {
            ValidateBus(bus);
            IAudioBackend backend = _backend;
            if (backend != null) return backend.GetBusVolume(bus);

            lock (_overrideSync)
            {
                int idx = (int)bus;
                if (_muteCounts[idx] > 0) return 0f;
                float vol = _combinedMultipliers[idx];
                if (bus == AudioBus.Atmosphere)
                {
                    if (_muteCounts[(int)AudioBus.Music] > 0) return 0f;
                    vol *= _combinedMultipliers[(int)AudioBus.Music];
                }
                return vol;
            }
        }

        public IDisposable PauseBus(AudioBus bus)
        {
            return AcquireOverride("runtime", bus, OverrideKind.Pause, 1.0f);
        }

        public IDisposable MuteBus(AudioBus bus)
        {
            return AcquireOverride("runtime", bus, OverrideKind.Mute, 1.0f);
        }

        public IDisposable AddBusVolumeMultiplier(AudioBus bus, float multiplier)
        {
            return AcquireOverride("runtime", bus, OverrideKind.VolumeMultiplier, ValidateMultiplier(multiplier));
        }

        public void StopAllOnBus(AudioBus bus)
        {
            StopAllOnBus(bus, true);
        }

        public void StopAllOnBus(AudioBus bus, bool allowFadeOut)
        {
            ValidateBus(bus);
            IAudioBackend backend = _backend;
            backend?.StopAllOnBus(bus, allowFadeOut);
        }

        public bool IsBusPaused(AudioBus bus)
        {
            ValidateBus(bus);
            IAudioBackend backend = _backend;
            if (backend != null) return backend.IsBusPaused(bus);

            lock (_overrideSync)
            {
                if (_pauseCounts[(int)bus] > 0) return true;
                return bus == AudioBus.Atmosphere && _pauseCounts[(int)AudioBus.Music] > 0;
            }
        }

        public bool IsBusMuted(AudioBus bus)
        {
            ValidateBus(bus);
            IAudioBackend backend = _backend;
            if (backend != null) return backend.IsBusMuted(bus);

            lock (_overrideSync)
            {
                if (_muteCounts[(int)bus] > 0) return true;
                return bus == AudioBus.Atmosphere && _muteCounts[(int)AudioBus.Music] > 0;
            }
        }

        /// <summary>Releases all active bus pause/mute/volume overrides acquired by the given mod.</summary>
        public void ReleaseAllForMod(string modId)
        {
            if (string.IsNullOrEmpty(modId)) return;

            var toRemove = new List<long>();
            lock (_overrideSync)
            {
                foreach (KeyValuePair<long, BusOverrideEntry> kvp in _overrides)
                {
                    if (string.Equals(kvp.Value.OwnerModId, modId, StringComparison.Ordinal))
                    {
                        toRemove.Add(kvp.Key);
                    }
                }
            }

            for (int i = 0; i < toRemove.Count; i++)
            {
                ReleaseOverride(toRemove[i]);
            }
        }

        public void Shutdown()
        {
            lock (_overrideSync)
            {
                _overrides.Clear();
                for (int i = 0; i < BusCount; i++)
                {
                    bool hadPause = _pauseCounts[i] > 0;
                    bool hadMute = _muteCounts[i] > 0;
                    bool hadMult = Math.Abs(_combinedMultipliers[i] - 1.0f) > 1e-6f;
                    _pauseCounts[i] = 0;
                    _muteCounts[i] = 0;
                    _combinedMultipliers[i] = 1.0f;

                    IAudioBackend b = _backend;
                    if (b != null)
                    {
                        AudioBus bus = (AudioBus)i;
                        if (hadPause) { try { b.SetBusPauseOverride(bus, false); } catch { } }
                        if (hadMute) { try { b.SetBusMuteOverride(bus, false); } catch { } }
                        if (hadMult) { try { b.SetBusVolumeMultiplier(bus, 1.0f); } catch { } }
                    }
                }
            }

            IAudioBackend backend = _backend;
            _backend = null;
            if (backend != null)
            {
                try { backend.DisposeAll(); } catch { }
            }
        }

        private IDisposable AcquireOverride(string modId, AudioBus bus, OverrideKind kind, float multiplier)
        {
            ValidateBus(bus);
            long tokenId;
            bool pauseChangedToActive = false;
            bool muteChangedToActive = false;
            float newCombinedMultiplier = 1.0f;
            bool multChanged = false;

            lock (_overrideSync)
            {
                tokenId = _nextTokenId++;
                _overrides[tokenId] = new BusOverrideEntry
                {
                    TokenId = tokenId,
                    OwnerModId = modId,
                    Bus = bus,
                    Kind = kind,
                    Multiplier = multiplier
                };

                int idx = (int)bus;
                if (kind == OverrideKind.Pause)
                {
                    _pauseCounts[idx]++;
                    pauseChangedToActive = _pauseCounts[idx] == 1;
                }
                else if (kind == OverrideKind.Mute)
                {
                    _muteCounts[idx]++;
                    muteChangedToActive = _muteCounts[idx] == 1;
                }
                else
                {
                    newCombinedMultiplier = RecomputeMultiplierLocked(bus);
                    _combinedMultipliers[idx] = newCombinedMultiplier;
                    multChanged = true;
                }
            }

            IAudioBackend backend = _backend;
            if (backend != null)
            {
                if (pauseChangedToActive) backend.SetBusPauseOverride(bus, true);
                if (muteChangedToActive) backend.SetBusMuteOverride(bus, true);
                if (multChanged) backend.SetBusVolumeMultiplier(bus, newCombinedMultiplier);
            }

            return new BusOverrideLease(this, tokenId);
        }

        private void ReleaseOverride(long tokenId)
        {
            AudioBus bus;
            bool pauseChangedToInactive = false;
            bool muteChangedToInactive = false;
            float newCombinedMultiplier = 1.0f;
            bool multChanged = false;

            lock (_overrideSync)
            {
                if (!_overrides.TryGetValue(tokenId, out BusOverrideEntry entry)) return;
                _overrides.Remove(tokenId);
                bus = entry.Bus;
                int idx = (int)bus;

                if (entry.Kind == OverrideKind.Pause)
                {
                    if (_pauseCounts[idx] > 0) _pauseCounts[idx]--;
                    pauseChangedToInactive = _pauseCounts[idx] == 0;
                }
                else if (entry.Kind == OverrideKind.Mute)
                {
                    if (_muteCounts[idx] > 0) _muteCounts[idx]--;
                    muteChangedToInactive = _muteCounts[idx] == 0;
                }
                else
                {
                    newCombinedMultiplier = RecomputeMultiplierLocked(bus);
                    _combinedMultipliers[idx] = newCombinedMultiplier;
                    multChanged = true;
                }
            }

            IAudioBackend backend = _backend;
            if (backend != null)
            {
                if (pauseChangedToInactive) backend.SetBusPauseOverride(bus, false);
                if (muteChangedToInactive) backend.SetBusMuteOverride(bus, false);
                if (multChanged) backend.SetBusVolumeMultiplier(bus, newCombinedMultiplier);
            }
        }

        private float RecomputeMultiplierLocked(AudioBus bus)
        {
            float product = 1.0f;
            foreach (BusOverrideEntry entry in _overrides.Values)
            {
                if (entry.Bus == bus && entry.Kind == OverrideKind.VolumeMultiplier)
                {
                    product *= entry.Multiplier;
                }
            }
            if (product < 0f) return 0f;
            if (product > 2.0f) return 2.0f;
            return product;
        }

        private static void ValidateBus(AudioBus bus)
        {
            int idx = (int)bus;
            if (idx < 0 || idx >= BusCount)
            {
                throw new ArgumentOutOfRangeException(nameof(bus), "Unsupported AudioBus value: " + bus);
            }
        }

        private static float ValidateMultiplier(float multiplier)
        {
            if (float.IsNaN(multiplier) || float.IsInfinity(multiplier) || multiplier < 0f || multiplier > 2.0f)
            {
                throw new ArgumentOutOfRangeException(nameof(multiplier), "Bus volume multiplier must be finite and within [0.0, 2.0].");
            }
            return multiplier;
        }

        private static float ClampVolume(float volume)
        {
            if (float.IsNaN(volume) || float.IsInfinity(volume) || volume < 0f) return 0f;
            if (volume > 2.0f) return 2.0f;
            return volume;
        }
    }
}
