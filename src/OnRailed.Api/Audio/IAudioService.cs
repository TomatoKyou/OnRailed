using System;

namespace OnRailed.Api.Audio
{
    /// <summary>
    /// Vanilla FMOD audio mixer buses that mod sounds automatically follow for volume and mute state.
    /// </summary>
    public enum AudioBus
    {
        Music = 0,
        Effects = 1,
        Atmosphere = 2
    }

    /// <summary>
    /// Opaque handle representing an active sound playback channel managed by OnRailed.
    /// </summary>
    public readonly struct AudioPlaybackHandle : IEquatable<AudioPlaybackHandle>
    {
        public static readonly AudioPlaybackHandle Invalid = new AudioPlaybackHandle(0);

        public int Id { get; }
        public bool IsValid => Id > 0;

        public AudioPlaybackHandle(int id)
        {
            Id = id;
        }

        public bool Equals(AudioPlaybackHandle other)
        {
            return Id == other.Id;
        }

        public override bool Equals(object obj)
        {
            return obj is AudioPlaybackHandle other && Equals(other);
        }

        public override int GetHashCode()
        {
            return Id;
        }

        public static bool operator ==(AudioPlaybackHandle left, AudioPlaybackHandle right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(AudioPlaybackHandle left, AudioPlaybackHandle right)
        {
            return !left.Equals(right);
        }

        public override string ToString()
        {
            return IsValid ? "AudioHandle#" + Id : "AudioHandle#Invalid";
        }
    }

    /// <summary>
    /// Plays mod-supplied .ogg and .wav audio clips through the game's native libfmod Core API
    /// synchronized with vanilla Music / Effects / Atmosphere mixer buses.
    /// </summary>
    public interface IAudioService
    {
        bool HasSound(ResourceId soundId);
        AudioPlaybackHandle Play(ResourceId soundId, AudioBus bus = AudioBus.Effects, float volume = 1.0f, bool loop = false);
        bool Stop(AudioPlaybackHandle handle);
        bool SetVolume(AudioPlaybackHandle handle, float volume);
        bool IsPlaying(AudioPlaybackHandle handle);
        float GetBusVolume(AudioBus bus);
    }
}
