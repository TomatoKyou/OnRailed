using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace OnRailed.Api
{
    /// <summary>
    /// Immutable summary metadata parsed from a mod's <c>onrailed.mod.json</c> manifest.
    /// </summary>
    public sealed class ModMetadata
    {
        private static readonly IReadOnlyList<string> EmptyAuthors = new ReadOnlyCollection<string>(new string[0]);

        /// <summary>Gets the unique mod identifier.</summary>
        public string Id { get; }

        /// <summary>Gets the SemVer version string.</summary>
        public string Version { get; }

        /// <summary>Gets the human-readable display name.</summary>
        public string Name { get; }

        /// <summary>Gets the mod description.</summary>
        public string Description { get; }

        /// <summary>Gets the ordered list of author names.</summary>
        public IReadOnlyList<string> Authors { get; }

        /// <summary>Gets the SPDX or custom license identifier.</summary>
        public string License { get; }

        /// <summary>Gets the multiplayer environment scope.</summary>
        public ModEnvironment Environment { get; }

        /// <summary>Gets whether the mod explicitly opted into <c>OnRailed.Api.LowLevel</c> via <c>"usesLowLevelApi": true</c>.</summary>
        public bool UsesLowLevelApi { get; }

        /// <summary>Initializes a new <see cref="ModMetadata"/> instance with Low-Level API access disabled.</summary>
        public ModMetadata(
            string id,
            string version,
            string name,
            string description,
            IEnumerable<string> authors,
            string license,
            ModEnvironment environment)
            : this(id, version, name, description, authors, license, environment, false)
        {
        }

        /// <summary>Initializes a new <see cref="ModMetadata"/> instance with explicit Low-Level API opt-in flag.</summary>
        /// <param name="id">Unique mod identifier.</param>
        /// <param name="version">SemVer version string.</param>
        /// <param name="name">Human-readable display name.</param>
        /// <param name="description">Mod description.</param>
        /// <param name="authors">Ordered list of author names.</param>
        /// <param name="license">License identifier.</param>
        /// <param name="environment">Multiplayer environment scope.</param>
        /// <param name="usesLowLevelApi"><c>true</c> if the mod declared <c>"usesLowLevelApi": true</c> in its manifest.</param>
        public ModMetadata(
            string id,
            string version,
            string name,
            string description,
            IEnumerable<string> authors,
            string license,
            ModEnvironment environment,
            bool usesLowLevelApi)
        {
            if (string.IsNullOrEmpty(id))
            {
                throw new ArgumentException("Mod id cannot be null or empty.", nameof(id));
            }

            Id = id;
            Version = version ?? "0.0.0";
            Name = string.IsNullOrEmpty(name) ? id : name;
            Description = description ?? string.Empty;
            License = license ?? string.Empty;
            Environment = environment;
            UsesLowLevelApi = usesLowLevelApi;

            if (authors != null)
            {
                var list = new List<string>();
                foreach (string author in authors)
                {
                    if (!string.IsNullOrEmpty(author))
                    {
                        list.Add(author);
                    }
                }
                Authors = list.Count > 0 ? new ReadOnlyCollection<string>(list) : EmptyAuthors;
            }
            else
            {
                Authors = EmptyAuthors;
            }
        }
    }
}
