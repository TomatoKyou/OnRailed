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
            try
            {
                if (!string.IsNullOrEmpty(gameRoot))
                {
                    string trimmed = gameRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    string acfPath = Path.GetFullPath(Path.Combine(trimmed, "..", "..", "appmanifest_1016920.acf"));
                    if (File.Exists(acfPath))
                    {
                        string text = File.ReadAllText(acfPath);
                        Match match = BuildIdPattern.Match(text);
                        if (match.Success)
                        {
                            return match.Groups[1].Value;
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
