using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace OnRailed.Runtime.Symbols
{
    public sealed class SymbolMap
    {
        public const int CurrentSchemaVersion = 1;

        [JsonProperty("schemaVersion")]
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;

        [JsonProperty("gameBuildId")]
        public string GameBuildId { get; set; } = string.Empty;

        [JsonProperty("assemblySha256")]
        public string AssemblySha256 { get; set; } = string.Empty;

        [JsonProperty("generatedAtUtc")]
        public string GeneratedAtUtc { get; set; } = string.Empty;

        [JsonProperty("types")]
        public Dictionary<string, string> Types { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

        [JsonProperty("methods")]
        public Dictionary<string, MethodSymbol> Methods { get; set; } = new Dictionary<string, MethodSymbol>(StringComparer.Ordinal);

        [JsonProperty("fields")]
        public Dictionary<string, FieldSymbol> Fields { get; set; } = new Dictionary<string, FieldSymbol>(StringComparer.Ordinal);

        [JsonProperty("wagons")]
        public Dictionary<string, string> Wagons { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

        public static SymbolMap Load(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return null;
            }

            string json = File.ReadAllText(path, Encoding.UTF8);
            SymbolMap map = JsonConvert.DeserializeObject<SymbolMap>(json);
            if (map == null || map.SchemaVersion != CurrentSchemaVersion)
            {
                return null;
            }

            if (map.Types == null) map.Types = new Dictionary<string, string>(StringComparer.Ordinal);
            if (map.Methods == null) map.Methods = new Dictionary<string, MethodSymbol>(StringComparer.Ordinal);
            if (map.Fields == null) map.Fields = new Dictionary<string, FieldSymbol>(StringComparer.Ordinal);
            if (map.Wagons == null) map.Wagons = new Dictionary<string, string>(StringComparer.Ordinal);
            return map;
        }

        public void SaveAtomic(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                throw new ArgumentException("Output path must be non-empty.", nameof(path));
            }

            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonConvert.SerializeObject(this, Formatting.Indented);
            string tempPath = path + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                if (File.Exists(path))
                {
                    File.Replace(tempPath, path, null);
                }
                else
                {
                    File.Move(tempPath, path);
                }
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                }
                throw;
            }
        }
    }

    public sealed class MethodSymbol
    {
        [JsonProperty("declaringType")]
        public string DeclaringType { get; set; } = string.Empty;

        [JsonProperty("name")]
        public string Name { get; set; } = string.Empty;

        [JsonProperty("isStatic")]
        public bool IsStatic { get; set; }

        [JsonProperty("returnType")]
        public string ReturnType { get; set; } = string.Empty;

        [JsonProperty("parameterTypes")]
        public List<string> ParameterTypes { get; set; } = new List<string>();

        [JsonProperty("genericArity", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int GenericArity { get; set; }
    }

    public sealed class FieldSymbol
    {
        [JsonProperty("declaringType")]
        public string DeclaringType { get; set; } = string.Empty;

        [JsonProperty("name")]
        public string Name { get; set; } = string.Empty;

        [JsonProperty("isStatic")]
        public bool IsStatic { get; set; }

        [JsonProperty("fieldType")]
        public string FieldType { get; set; } = string.Empty;
    }
}
