using System;
using System.IO;
using System.Text.RegularExpressions;
using OnRailed.Runtime.Versioning;

namespace OnRailed.Runtime.Loader
{
    public static class GameBuildDetector
    {
        public const string DefaultBuildId = "13338815";
        private static readonly Regex BuildIdPattern = new Regex("\"buildid\"\\s+\"(\\d+)\"", RegexOptions.Compiled);

        public static string DetectBuildId(string gameRoot)
        {
            return DetectBuildId(gameRoot, out _);
        }

        public static string DetectBuildId(string gameRoot, out bool fromSteamManifest)
        {
            fromSteamManifest = false;
            try
            {
                if (!string.IsNullOrEmpty(gameRoot))
                {
                    string fullRoot = Path.GetFullPath(gameRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (fullRoot.Length == 2 && fullRoot[1] == ':')
                    {
                        fullRoot += Path.DirectorySeparatorChar;
                    }

                    DirectoryInfo steamappsDir = Directory.GetParent(fullRoot)?.Parent;
                    if (steamappsDir != null)
                    {
                        string acfPath = Path.Combine(steamappsDir.FullName, "appmanifest_1016920.acf");
                        if (File.Exists(acfPath))
                        {
                            string text = File.ReadAllText(acfPath);
                            Match match = BuildIdPattern.Match(text);
                            if (match.Success)
                            {
                                fromSteamManifest = true;
                                return match.Groups[1].Value;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Fall back to known build ID.
            }

            return DefaultBuildId;
        }

        public static SemVersion BuildIdToSemVersion(string buildId)
        {
            if (SemVersion.TryParse(buildId, out SemVersion version))
            {
                return version;
            }
            return SemVersion.Parse(DefaultBuildId);
        }
    }
}
