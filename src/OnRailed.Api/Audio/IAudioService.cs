using System;

namespace OnRailed.Api.Audio
{
    /// <summary>
    /// Vanilla FMOD audio mixer buses that mod sounds and bus overrides target.
    /// </summary>
    public enum AudioBus
    {
        /// <summary>Music volume bus (<c>bus:/Music</c>, parent of <see cref="Atmosphere"/>).</summary>
        Music = 0,
        /// <summary>Sound effects volume bus (<c>bus:/Effects</c>).</summary>
        Effects = 1,
        /// <summary>Ambient atmosphere volume bus (<c>bus:/Music/Atmosphere</c>).</summary>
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
        /// <param name="id">Positive channel identifier.</param>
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
    /// Plays mod-supplied .ogg and .wav audio clips through the game's native FMOD Core API
    /// and provides safe, composable high-level interference controls over vanilla FMOD Studio mixer buses
    /// (pause, mute, multiplicative volume ducking, and bus event stopping).
    /// </summary>
    public interface IAudioService
    {
        /// <summary>Checks whether the specified sound clip is loaded/registered.</summary>
        /// <param name="soundId">Registered mod sound identifier.</param>
        /// <returns><c>true</c> if the sound asset exists in the mod asset catalog.</returns>
        bool HasSound(ResourceId soundId);

        /// <summary>Plays a mod-supplied sound clip on the given mixer bus.</summary>
        /// <param name="soundId">Registered mod sound identifier.</param>
        /// <param name="bus">Target mixer bus.</param>
        /// <param name="volume">Playback gain multiplier in <c>[0.0, 2.0]</c>.</param>
        /// <param name="loop">Whether playback should loop continuously.</param>
        /// <returns>An <see cref="AudioPlaybackHandle"/>, or <see cref="AudioPlaybackHandle.Invalid"/> if playback failed.</returns>
        AudioPlaybackHandle Play(ResourceId soundId, AudioBus bus = AudioBus.Effects, float volume = 1.0f, bool loop = false);

        /// <summary>Stops playback on the channel referenced by <paramref name="handle"/>.</summary>
        /// <param name="handle">Playback handle returned by <see cref="Play"/>.</param>
        /// <returns><c>true</c> if an active channel was stopped.</returns>
        bool Stop(AudioPlaybackHandle handle);

        /// <summary>Updates the gain volume of an active playback channel.</summary>
        /// <param name="handle">Playback handle returned by <see cref="Play"/>.</param>
        /// <param name="volume">New gain multiplier in <c>[0.0, 2.0]</c>.</param>
        /// <returns><c>true</c> if the channel volume was updated.</returns>
        bool SetVolume(AudioPlaybackHandle handle, float volume);

        /// <summary>Checks whether <paramref name="handle"/> is currently playing.</summary>
        /// <param name="handle">Playback handle returned by <see cref="Play"/>.</param>
        /// <returns><c>true</c> while the channel is actively playing.</returns>
        bool IsPlaying(AudioPlaybackHandle handle);

        /// <summary>
        /// Gets the current effective normalized volume of the given mixer bus, taking vanilla settings,
        /// parent bus hierarchy (<see cref="AudioBus.Music"/> -&gt; <see cref="AudioBus.Atmosphere"/>), mute state,
        /// and active mod volume multipliers into account.
        /// </summary>
        /// <param name="bus">Target mixer bus.</param>
        /// <returns>Effective normalized bus gain (0 when muted or ducked to zero).</returns>
        float GetBusVolume(AudioBus bus);

        /// <summary>
        /// Acquires a reference-counted pause override on a vanilla FMOD Studio mixer bus (and its child buses,
        /// e.g. pausing <see cref="AudioBus.Music"/> also pauses <see cref="AudioBus.Atmosphere"/>).
        /// Dispose the returned handle to release this mod's pause lease; the bus resumes automatically once all
        /// active mod leases on it are released (or when the owning mod shuts down).
        /// </summary>
        /// <param name="bus">Target mixer bus to pause.</param>
        /// <returns>An idempotent <see cref="IDisposable"/> lease handle that releases the pause override when disposed.</returns>
        IDisposable PauseBus(AudioBus bus);

        /// <summary>
        /// Acquires a reference-counted mute override on a vanilla FMOD Studio mixer bus without halting
        /// playback time progression. Dispose the returned handle to release this mod's mute lease.
        /// </summary>
        /// <param name="bus">Target mixer bus to mute.</param>
        /// <returns>An idempotent <see cref="IDisposable"/> lease handle that releases the mute override when disposed.</returns>
        IDisposable MuteBus(AudioBus bus);

        /// <summary>
        /// Applies a composable multiplicative volume modifier (e.g. <c>0.25f</c> for BGM ducking) on top of
        /// the player's vanilla Settings volume slider without overwriting the user's configured volume.
        /// Multiple active multipliers across mods are multiplied together and automatically rolled back when disposed.
        /// </summary>
        /// <param name="bus">Target mixer bus.</param>
        /// <param name="multiplier">Finite volume multiplier in <c>[0.0, 2.0]</c>.</param>
        /// <returns>An idempotent <see cref="IDisposable"/> lease handle that removes this multiplier when disposed.</returns>
        IDisposable AddBusVolumeMultiplier(AudioBus bus, float multiplier);

        /// <summary>
        /// Stops all currently playing vanilla FMOD Studio events and mod audio channels on the specified bus
        /// using FMOD's smooth fade-out stop mode.
        /// </summary>
        /// <param name="bus">Target mixer bus.</param>
        void StopAllOnBus(AudioBus bus);

        /// <summary>
        /// Stops all currently playing vanilla FMOD Studio events and mod audio channels on the specified bus.
        /// </summary>
        /// <param name="bus">Target mixer bus.</param>
        /// <param name="allowFadeOut"><c>true</c> to allow FMOD fade-out envelopes; <c>false</c> for an immediate cut.</param>
        void StopAllOnBus(AudioBus bus, bool allowFadeOut);

        /// <summary>
        /// Checks whether the specified mixer bus is currently paused (by either vanilla or an active mod override).
        /// </summary>
        /// <param name="bus">Target mixer bus.</param>
        /// <returns><c>true</c> if the bus is currently paused.</returns>
        bool IsBusPaused(AudioBus bus);

        /// <summary>
        /// Checks whether the specified mixer bus is currently muted (by either vanilla or an active mod override).
        /// </summary>
        /// <param name="bus">Target mixer bus.</param>
        /// <returns><c>true</c> if the bus is currently muted.</returns>
        bool IsBusMuted(AudioBus bus);
    }
}
