using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OnRailed.Installer
{
    internal static class SteamLocator
    {
        public const string UnrailedAppId = "1016920";
        public const string GameExecutableName = "UnrailedGame.exe";

        private static readonly Regex QuotedPairRegex = new Regex(
            "\"([^\"]+)\"\\s+\"([^\"]+)\"",
            RegexOptions.Compiled);

        public static bool IsValidGameDirectory(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            try
            {
                return Directory.Exists(dir) && File.Exists(Path.Combine(dir, GameExecutableName));
            }
            catch
            {
                return false;
            }
        }

        public static string DetectUnrailedDirectory()
        {
            var candidates = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddCandidate(string path)
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                try
                {
                    string full = Path.GetFullPath(path.Trim().Trim('"'));
                    if (seen.Add(full)) candidates.Add(full);
                }
                catch { }
            }

            // 1. Discover Steam root(s) via Windows Registry
            foreach (string steamRoot in FindSteamRoots())
            {
                AddCandidate(Path.Combine(steamRoot, "steamapps", "common", "Unrailed"));
                foreach (string libraryRoot in ParseLibraryFolders(steamRoot))
                {
                    string manifestPath = Path.Combine(libraryRoot, "steamapps", "appmanifest_" + UnrailedAppId + ".acf");
                    string installDir = TryReadAcfInstallDir(manifestPath);
                    if (!string.IsNullOrEmpty(installDir))
                    {
                        AddCandidate(Path.Combine(libraryRoot, "steamapps", "common", installDir));
                    }
                    AddCandidate(Path.Combine(libraryRoot, "steamapps", "common", "Unrailed"));
                }
            }

            // 2. Common fallback locations across drives
            AddCandidate(@"C:\Program Files (x86)\Steam\steamapps\common\Unrailed");
            AddCandidate(@"C:\Program Files\Steam\steamapps\common\Unrailed");
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                string root = drive.RootDirectory.FullName;
                AddCandidate(Path.Combine(root, @"SteamLibrary\steamapps\common\Unrailed"));
                AddCandidate(Path.Combine(root, @"Steam\steamapps\common\Unrailed"));
                AddCandidate(Path.Combine(root, @"Games\Steam\steamapps\common\Unrailed"));
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                if (IsValidGameDirectory(candidates[i]))
                {
                    return candidates[i];
                }
            }

            return null;
        }

        private static List<string> FindSteamRoots()
        {
            var roots = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void TryReg(RegistryKey hive, string subKey, string valueName)
            {
                try
                {
                    using (RegistryKey key = hive.OpenSubKey(subKey))
                    {
                        string val = key?.GetValue(valueName) as string;
                        if (string.IsNullOrWhiteSpace(val)) return;
                        string normalized = val.Replace('/', Path.DirectorySeparatorChar).Trim();
                        if (File.Exists(normalized))
                        {
                            normalized = Path.GetDirectoryName(normalized);
                        }
                        if (!string.IsNullOrEmpty(normalized) && Directory.Exists(normalized) && seen.Add(normalized))
                        {
                            roots.Add(normalized);
                        }
                    }
                }
                catch { }
            }

            TryReg(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
            TryReg(Registry.CurrentUser, @"Software\Valve\Steam", "SteamExe");
            TryReg(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
            TryReg(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");

            return roots;
        }

        private static List<string> ParseLibraryFolders(string steamRoot)
        {
            var libraries = new List<string> { steamRoot };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamRoot };

            string vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdfPath)) return libraries;

            try
            {
                string content = File.ReadAllText(vdfPath);
                foreach (Match m in QuotedPairRegex.Matches(content))
                {
                    string key = m.Groups[1].Value;
                    string rawVal = m.Groups[2].Value.Replace(@"\\", @"\");

                    bool isPathEntry = string.Equals(key, "path", StringComparison.OrdinalIgnoreCase) ||
                                       (IsAllDigits(key) && rawVal.Contains(":"));
                    if (!isPathEntry) continue;

                    if (Directory.Exists(rawVal) && seen.Add(rawVal))
                    {
                        libraries.Add(rawVal);
                    }
                }
            }
            catch { }

            return libraries;
        }

        private static string TryReadAcfInstallDir(string acfPath)
        {
            if (!File.Exists(acfPath)) return null;
            try
            {
                string content = File.ReadAllText(acfPath);
                foreach (Match m in QuotedPairRegex.Matches(content))
                {
                    if (string.Equals(m.Groups[1].Value, "installdir", StringComparison.OrdinalIgnoreCase))
                    {
                        return m.Groups[2].Value;
                    }
                }
            }
            catch { }
            return null;
        }

        private static bool IsAllDigits(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] < '0' || s[i] > '9') return false;
            }
            return true;
        }
    }
}
