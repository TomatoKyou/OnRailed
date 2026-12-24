using System;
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
        void DisposeAll();
    }

    /// <summary>
    /// Runtime implementation of IAudioService that resolves sound ResourceIds via ModAssetCatalog
    /// and delegates playback to the native libfmod backend attached by OnRailed.GameBridge.
    /// </summary>
    public sealed class ModAudioCoordinator : IAudioService
    {
        private readonly ModAssetCatalog _assets;
        private readonly IModLogger _logger;
        private volatile IAudioBackend _backend;

        public ModAudioCoordinator(ModAssetCatalog assets, IModLogger logger = null)
        {
            _assets = assets ?? throw new ArgumentNullException(nameof(assets));
            _logger = logger;
        }

        public void AttachBackend(IAudioBackend backend)
        {
            _backend = backend;
        }

        public bool HasSound(ResourceId soundId)
        {
            return _assets.HasSound(soundId);
        }

        public AudioPlaybackHandle Play(ResourceId soundId, AudioBus bus = AudioBus.Effects, float volume = 1.0f, bool loop = false)
        {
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
            IAudioBackend backend = _backend;
            return backend != null ? backend.GetBusVolume(bus) : 1.0f;
        }

        public void Shutdown()
        {
            IAudioBackend backend = _backend;
            _backend = null;
            if (backend != null)
            {
                try { backend.DisposeAll(); } catch { }
            }
        }

        private static float ClampVolume(float volume)
        {
            if (float.IsNaN(volume) || float.IsInfinity(volume) || volume < 0f) return 0f;
            if (volume > 2.0f) return 2.0f;
            return volume;
        }
    }
}
