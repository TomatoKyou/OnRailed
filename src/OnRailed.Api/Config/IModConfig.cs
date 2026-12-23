using System.Collections.Generic;

namespace OnRailed.Api.Config
{
    public interface IModConfig
    {
        IConfigEntry<T> Bind<T>(
            string section,
            string key,
            T defaultValue,
            string description = "",
            SyncPolicy syncPolicy = SyncPolicy.LocalOnly);

        IReadOnlyCollection<IConfigEntry> Entries { get; }

        void Save();

        void Reload();
    }
}
