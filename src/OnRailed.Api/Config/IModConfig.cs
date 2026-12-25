using System.Collections.Generic;

namespace OnRailed.Api.Config
{
    /// <summary>
    /// Mod-scoped JSON configuration store persisted under <c>mods/config/&lt;mod_id&gt;.json</c>.
    /// </summary>
    public interface IModConfig
    {
        /// <summary>Binds or retrieves a strongly typed configuration entry.</summary>
        IConfigEntry<T> Bind<T>(
            string section,
            string key,
            T defaultValue,
            string description = "",
            SyncPolicy syncPolicy = SyncPolicy.LocalOnly);

        /// <summary>Gets all bound configuration entries.</summary>
        IReadOnlyCollection<IConfigEntry> Entries { get; }

        /// <summary>Writes current local configuration values to disk.</summary>
        void Save();

        /// <summary>Reloads local configuration values from disk.</summary>
        void Reload();
    }
}
