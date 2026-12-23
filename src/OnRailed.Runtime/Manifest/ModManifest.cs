using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using OnRailed.Api;
using OnRailed.Runtime.Versioning;

namespace OnRailed.Runtime.Manifest
{
    public sealed class ModManifest
    {
        public static readonly Regex ModIdPattern = new Regex("^[a-z][a-z0-9_]{1,62}$", RegexOptions.Compiled);

        [JsonProperty("schemaVersion")]
        public int SchemaVersion { get; set; }

        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("version")]
        public string Version { get; set; }

        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("description")]
        public string Description { get; set; }

        [JsonProperty("authors")]
        public List<string> Authors { get; set; }

        [JsonProperty("license")]
        public string License { get; set; }

        [JsonProperty("environment")]
        public string Environment { get; set; }

        [JsonProperty("entrypoints")]
        public ModEntrypoints Entrypoints { get; set; }

        [JsonProperty("depends")]
        public Dictionary<string, string> Depends { get; set; }

        [JsonProperty("suggests")]
        public Dictionary<string, string> Suggests { get; set; }

        [JsonProperty("breaks")]
        public Dictionary<string, string> Breaks { get; set; }

        [JsonProperty("assets")]
        public ModAssets Assets { get; set; }

        public bool TryValidate(out SemVersion parsedVersion, out ModEnvironment parsedEnvironment, out string error)
        {
            parsedVersion = null;
            parsedEnvironment = ModEnvironment.Both;
            error = null;

            if (SchemaVersion != 1)
            {
                error = "Unsupported manifest schemaVersion: " + SchemaVersion + " (expected 1).";
                return false;
            }

            if (!IsValidModId(Id))
            {
                error = "Invalid or reserved mod id: '" + Id + "'.";
                return false;
            }

            if (!SemVersion.TryParse(Version, out parsedVersion))
            {
                error = "Invalid SemVer version '" + Version + "' for mod '" + Id + "'.";
                return false;
            }

            if (!TryParseEnvironment(Environment, out parsedEnvironment))
            {
                error = "Invalid environment '" + Environment + "' for mod '" + Id + "' (expected 'both', 'client', or 'host').";
                return false;
            }

            if (Depends != null)
            {
                foreach (KeyValuePair<string, string> kv in Depends)
                {
                    if (!SemVersionRange.TryParse(kv.Value, out _))
                    {
                        error = "Invalid depends range '" + kv.Value + "' for dependency '" + kv.Key + "' in mod '" + Id + "'.";
                        return false;
                    }
                }
            }

            if (Suggests != null)
            {
                foreach (KeyValuePair<string, string> kv in Suggests)
                {
                    if (!SemVersionRange.TryParse(kv.Value, out _))
                    {
                        error = "Invalid suggests range '" + kv.Value + "' for '" + kv.Key + "' in mod '" + Id + "'.";
                        return false;
                    }
                }
            }

            if (Breaks != null)
            {
                foreach (KeyValuePair<string, string> kv in Breaks)
                {
                    if (!SemVersionRange.TryParse(kv.Value, out _))
                    {
                        error = "Invalid breaks range '" + kv.Value + "' for '" + kv.Key + "' in mod '" + Id + "'.";
                        return false;
                    }
                }
            }

            return true;
        }

        public static bool IsValidModId(string id)
        {
            if (string.IsNullOrEmpty(id) || !ModIdPattern.IsMatch(id))
            {
                return false;
            }

            return !string.Equals(id, "onrailed", StringComparison.Ordinal) &&
                   !string.Equals(id, "unrailed", StringComparison.Ordinal);
        }

        public static bool TryParseEnvironment(string value, out ModEnvironment environment)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                environment = ModEnvironment.Both;
                return true;
            }

            switch (value.Trim().ToLowerInvariant())
            {
                case "both":
                    environment = ModEnvironment.Both;
                    return true;
                case "client":
                    environment = ModEnvironment.Client;
                    return true;
                case "host":
                    environment = ModEnvironment.Host;
                    return true;
                default:
                    environment = ModEnvironment.Both;
                    return false;
            }
        }

        public ModMetadata ToMetadata(ModEnvironment parsedEnvironment)
        {
            return new ModMetadata(
                Id,
                Version,
                Name,
                Description,
                Authors,
                License,
                parsedEnvironment);
        }
    }

    public sealed class ModEntrypoints
    {
        [JsonProperty("main")]
        public List<string> Main { get; set; }
    }

    public sealed class ModAssets
    {
        [JsonProperty("root")]
        public string Root { get; set; } = "assets";

        [JsonProperty("overridesVanilla")]
        public bool OverridesVanilla { get; set; }
    }
}
