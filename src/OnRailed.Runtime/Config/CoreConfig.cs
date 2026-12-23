using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using OnRailed.Api;

namespace OnRailed.Runtime.Config
{
    public sealed class CoreConfig
    {
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        [JsonProperty("minLogLevel")]
        public string MinLogLevel { get; set; } = "Info";

        [JsonProperty("maxArchivedLogs")]
        public int MaxArchivedLogs { get; set; } = 10;

        [JsonProperty("strictModLoading")]
        public bool StrictModLoading { get; set; } = false;

        [JsonProperty("forceSaveIsolation")]
        public bool ForceSaveIsolation { get; set; } = false;

        public LogLevel GetParsedLogLevel()
        {
            if (!string.IsNullOrWhiteSpace(MinLogLevel) &&
                Enum.TryParse(MinLogLevel.Trim(), ignoreCase: true, out LogLevel level))
            {
                return level;
            }
            return LogLevel.Info;
        }

        public static CoreConfig LoadOrCreate(string gameRoot)
        {
            string configDir = Path.Combine(gameRoot, "onrailed", "config");
            Directory.CreateDirectory(configDir);

            string configPath = Path.Combine(configDir, "onrailed.core.json");
            if (File.Exists(configPath))
            {
                try
                {
                    string json = File.ReadAllText(configPath, Utf8NoBom);
                    CoreConfig loaded = JsonConvert.DeserializeObject<CoreConfig>(json);
                    if (loaded != null)
                    {
                        if (loaded.MaxArchivedLogs < 0)
                        {
                            loaded.MaxArchivedLogs = 10;
                        }
                        return loaded;
                    }
                }
                catch
                {
                    // Fall back to defaults below and leave corrupted file untouched? Rewrite only when missing.
                    return new CoreConfig();
                }
            }

            var defaults = new CoreConfig();
            WriteAtomic(configPath, JsonConvert.SerializeObject(defaults, Formatting.Indented));
            return defaults;
        }

        internal static void WriteAtomic(string path, string content)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tmpPath = path + ".tmp";
            File.WriteAllText(tmpPath, content, Utf8NoBom);
            if (File.Exists(path))
            {
                File.Replace(tmpPath, path, destinationBackupFileName: null);
            }
            else
            {
                File.Move(tmpPath, path);
            }
        }
    }
}
