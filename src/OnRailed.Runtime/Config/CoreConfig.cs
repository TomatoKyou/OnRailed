using System;
using System.IO;
using System.Text;
using System.Threading;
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
                    // Default UTF-8 encoding handles optional UTF-8 BOM safely.
                    string json = File.ReadAllText(configPath);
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

            string tmpPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmpPath, content, Utf8NoBom);

                const int maxAttempts = 3;
                for (int attempt = 1; attempt <= maxAttempts; attempt++)
                {
                    try
                    {
                        if (File.Exists(path))
                        {
                            File.Replace(tmpPath, path, destinationBackupFileName: null);
                        }
                        else
                        {
                            File.Move(tmpPath, path);
                        }
                        return;
                    }
                    catch (IOException) when (attempt < maxAttempts)
                    {
                        Thread.Sleep(15);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        break;
                    }
                }

                // Fallback for symlinks, cloud-synced files, or transient ReplaceFileW restrictions.
                File.WriteAllText(path, content, Utf8NoBom);
            }
            finally
            {
                try
                {
                    if (File.Exists(tmpPath))
                    {
                        File.Delete(tmpPath);
                    }
                }
                catch
                {
                }
            }
        }
    }
}
