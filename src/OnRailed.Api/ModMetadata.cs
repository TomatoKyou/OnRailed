using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace OnRailed.Api
{
    public sealed class ModMetadata
    {
        private static readonly IReadOnlyList<string> EmptyAuthors = new ReadOnlyCollection<string>(new string[0]);

        public string Id { get; }
        public string Version { get; }
        public string Name { get; }
        public string Description { get; }
        public IReadOnlyList<string> Authors { get; }
        public string License { get; }
        public ModEnvironment Environment { get; }

        public ModMetadata(
            string id,
            string version,
            string name,
            string description,
            IEnumerable<string> authors,
            string license,
            ModEnvironment environment)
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
