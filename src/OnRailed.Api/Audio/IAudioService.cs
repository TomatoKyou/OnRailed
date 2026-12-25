using System;

namespace OnRailed.Api.Audio
{
    /// <summary>
    /// Vanilla FMOD audio mixer buses that mod sounds automatically follow for volume and mute state.
    /// </summary>
    public enum AudioBus
    {
        /// <summary>Music volume bus.</summary>
        Music = 0,
        /// <summary>Sound effects volume bus.</summary>
        Effects = 1,
        /// <summary>Ambient atmosphere volume bus.</summary>
        Atmosphere = 2
    }

    /// <summary>
    /// Opaque handle representing an active sound playback channel managed by OnRailed.
    /// </summary>
    public readonly struct AudioPlaybackHandle : IEquatable<AudioPlaybackHandle>
    {
        /// <summary>Sentinel invalid playback handle.</summary>
        public static readonly AudioPlaybackHandle Invalid = new AudioPlaybackHandle(0);

        /// <summary>Gets the internal positive channel handle identifier.</summary>
        public int Id { get; }

        /// <summary>Gets whether this handle represents a valid active playback request.</summary>
        public bool IsValid => Id > 0;

        /// <summary>Initializes a new <see cref="AudioPlaybackHandle"/>.</summary>
        public AudioPlaybackHandle(int id)
        {
            Id = id;
        }

        /// <inheritdoc />
        public bool Equals(AudioPlaybackHandle other)
        {
            return Id == other.Id;
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return obj is AudioPlaybackHandle other && Equals(other);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            return Id;
        }

        /// <summary>Tests handle equality.</summary>
        public static bool operator ==(AudioPlaybackHandle left, AudioPlaybackHandle right)
        {
            return left.Equals(right);
        }

        /// <summary>Tests handle inequality.</summary>
        public static bool operator !=(AudioPlaybackHandle left, AudioPlaybackHandle right)
        {
            return !left.Equals(right);
        }

        /// <inheritdoc />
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
        /// <summary>Checks whether the specified sound clip is loaded/registered.</summary>
        bool HasSound(ResourceId soundId);

        /// <summary>Plays a mod-supplied sound clip on the given mixer bus.</summary>
        AudioPlaybackHandle Play(ResourceId soundId, AudioBus bus = AudioBus.Effects, float volume = 1.0f, bool loop = false);

        /// <summary>Stops playback on the channel referenced by <paramref name="handle"/>.</summary>
        bool Stop(AudioPlaybackHandle handle);

        /// <summary>Updates the gain volume of an active playback channel.</summary>
        bool SetVolume(AudioPlaybackHandle handle, float volume);

        /// <summary>Checks whether <paramref name="handle"/> is currently playing.</summary>
        bool IsPlaying(AudioPlaybackHandle handle);

        /// <summary>Gets the current normalized vanilla volume [0, 1] of the given mixer bus.</summary>
        float GetBusVolume(AudioBus bus);
    }
}
