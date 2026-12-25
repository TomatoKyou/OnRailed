using System;

namespace OnRailed.Api.Config
{
    /// <summary>
    /// Non-generic metadata and boxed access view over a mod configuration entry.
    /// </summary>
    public interface IConfigEntry
    {
        /// <summary>Gets the configuration section name.</summary>
        string Section { get; }

        /// <summary>Gets the configuration key within <see cref="Section"/>.</summary>
        string Key { get; }

        /// <summary>Gets the human-readable description shown in the generated Mods settings UI.</summary>
        string Description { get; }

        /// <summary>Gets whether this entry is local-only or enforced by the multiplayer host.</summary>
        SyncPolicy SyncPolicy { get; }

        /// <summary>Gets the CLR value type of this configuration entry.</summary>
        Type ValueType { get; }

        /// <summary>Gets or sets the current value as a boxed object.</summary>
        object BoxedValue { get; set; }

        /// <summary>Gets the default value as a boxed object.</summary>
        object BoxedDefaultValue { get; }

        /// <summary>Resets this entry's local value back to <see cref="BoxedDefaultValue"/>.</summary>
        void ResetToDefault();
    }

    /// <summary>
    /// Strongly typed mod configuration entry backed by JSON persistence.
    /// </summary>
    /// <typeparam name="T">Serializable configuration value type.</typeparam>
    public interface IConfigEntry<T> : IConfigEntry
    {
        /// <summary>Gets the default value.</summary>
        T DefaultValue { get; }

        /// <summary>Gets or sets the active effective value (reflects host override while connected to a remote host).</summary>
        T Value { get; set; }

        /// <summary>Raised whenever the effective value changes.</summary>
        event EventHandler<T> ValueChanged;
    }
}
