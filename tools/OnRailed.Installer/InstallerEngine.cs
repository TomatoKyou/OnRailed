using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OnRailed.Installer
{
    internal sealed class InstallOptions
    {
        public string GameDir { get; set; }
        public string PayloadDir { get; set; }
        public bool InstallBundledMods { get; set; } = true;
        public bool ResetModConfigs { get; set; }
        public bool ForceStopGame { get; set; }
    }

    internal sealed class UninstallOptions
    {
        public string GameDir { get; set; }
        public bool RemoveBundledMods { get; set; }
        public bool RemoveLogsAndBindings { get; set; } = true;
        public bool ForceStopGame { get; set; }
    }

    internal sealed class ModSummary
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public string Environment { get; set; }
        public bool UsesLowLevelApi { get; set; }
        public string FolderName { get; set; }
    }

    internal sealed class InstallResult
    {
        public bool Success { get; set; }
        public string ErrorMessage { get; set; }
        public int CoreFilesCopied { get; set; }
        public int BindingsCopied { get; set; }
        public List<ModSummary> InstalledMods { get; } = new List<ModSummary>();
    }

    internal sealed class VerifyResult
    {
        public bool Healthy { get; set; }
        public List<string> Issues { get; } = new List<string>();
        public List<string> Warnings { get; } = new List<string>();
        public List<ModSummary> DiscoveredMods { get; } = new List<ModSummary>();
        public string CoreBuildFingerprint { get; set; }
        public string MultiplayerModFingerprint { get; set; }
    }

    internal static class InstallerEngine
    {
        public const string FrameworkVersion = "0.1.0";

        public static readonly string[] RequiredCoreFiles =
        {
            "OnRailed.Bootstrap.dll",
            "OnRailed.Api.dll",
            "OnRailed.Runtime.dll",
            "OnRailed.GameBridge.dll",
            "0Harmony.dll",
            "Mono.Cecil.dll",
            "MonoMod.RuntimeDetour.dll",
            "MonoMod.Utils.dll"
        };

        private static readonly string DefaultCoreConfigJson =
            "{\r\n" +
            "  \"minLogLevel\": \"Info\",\r\n" +
            "  \"maxArchivedLogs\": 10,\r\n" +
            "  \"strictModLoading\": false,\r\n" +
            "  \"forceSaveIsolation\": false\r\n" +
            "}\r\n";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteFileW(string lpFileName);

        public static string ResolveDefaultPayloadDir()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string payloadNextToExe = Path.Combine(exeDir, "payload");
            if (Directory.Exists(Path.Combine(payloadNextToExe, "onrailed", "core")))
            {
                return payloadNextToExe;
            }
            if (Directory.Exists(Path.Combine(exeDir, "onrailed", "core")))
            {
                return exeDir;
            }
            return payloadNextToExe;
        }

        public static Process[] FindRunningGameProcesses()
        {
            var list = new List<Process>();
            foreach (string name in new[] { "UnrailedGame", "UnrailedCrashDumper" })
            {
                try
                {
                    list.AddRange(Process.GetProcessesByName(name));
                }
                catch { }
            }
            return list.ToArray();
        }

        public static bool StopRunningGameProcesses(Action<string> log)
        {
            Process[] procs = FindRunningGameProcesses();
            if (procs.Length == 0) return true;

            foreach (Process p in procs)
            {
                try
                {
                    log?.Invoke("Stopping running process: " + p.ProcessName + " (PID " + p.Id + ")");
                    p.Kill();
                    p.WaitForExit(5000);
                }
                catch (Exception ex)
                {
                    log?.Invoke("Warning: Failed stopping " + p.ProcessName + ": " + ex.Message);
                    return false;
                }
            }
            return true;
        }

        public static InstallResult Install(InstallOptions options, Action<string> log)
        {
            var res = new InstallResult();
            if (options == null || !SteamLocator.IsValidGameDirectory(options.GameDir))
            {
                res.ErrorMessage = "Invalid Unrailed! game directory (UnrailedGame.exe not found).";
                return res;
            }

            string payloadCoreDir = Path.Combine(options.PayloadDir ?? string.Empty, "onrailed", "core");
            if (!Directory.Exists(payloadCoreDir))
            {
                res.ErrorMessage = "Payload directory not found: " + payloadCoreDir;
                return res;
            }

            Process[] running = FindRunningGameProcesses();
            if (running.Length > 0)
            {
                if (options.ForceStopGame)
                {
                    if (!StopRunningGameProcesses(log))
                    {
                        res.ErrorMessage = "Could not stop running UnrailedGame process. Please close Unrailed! manually and retry.";
                        return res;
                    }
                }
                else
                {
                    res.ErrorMessage = "Unrailed! is currently running. Close the game (or pass --force) before installing.";
                    return res;
                }
            }

            string gameDir = Path.GetFullPath(options.GameDir);
            string onrailedDir = Path.Combine(gameDir, "onrailed");
            string coreDst = Path.Combine(onrailedDir, "core");
            string configDstDir = Path.Combine(onrailedDir, "config");
            string bindingsDstDir = Path.Combine(onrailedDir, "bindings");
            string backupConfigPath = Path.Combine(onrailedDir, "backup", "UnrailedGame.exe.config.vanilla");
            string gameConfigPath = Path.Combine(gameDir, "UnrailedGame.exe.config");

            Directory.CreateDirectory(coreDst);
            Directory.CreateDirectory(configDstDir);
            Directory.CreateDirectory(bindingsDstDir);
            Directory.CreateDirectory(Path.Combine(gameDir, "mods"));

            // 1. Back up vanilla UnrailedGame.exe.config before patching
            GameConfigPatcher.BackupVanillaIfNeeded(gameConfigPath, backupConfigPath);
            log?.Invoke("Verified vanilla config backup: " + backupConfigPath);

            // 2. Copy core DLLs cleanly (remove stale core assemblies first) and strip Mark-of-the-Web
            foreach (string existing in Directory.GetFiles(coreDst, "*", SearchOption.TopDirectoryOnly))
            {
                string ext = Path.GetExtension(existing);
                if (string.Equals(ext, ".dll", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ext, ".pdb", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ext, ".xml", StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(existing);
                }
            }

            var installedFileHashes = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string srcFile in Directory.GetFiles(payloadCoreDir, "*", SearchOption.TopDirectoryOnly))
            {
                string fileName = Path.GetFileName(srcFile);
                string dstFile = Path.Combine(coreDst, fileName);
                CopyAndUnblock(srcFile, dstFile);
                res.CoreFilesCopied++;
                installedFileHashes["onrailed/core/" + fileName] = ComputeSha256(dstFile);
            }
            log?.Invoke("Installed " + res.CoreFilesCopied + " core file(s) into onrailed\\core\\");

            // 3. Initialize default onrailed.core.json only if missing (preserve user settings on update)
            string coreCfgDst = Path.Combine(configDstDir, "onrailed.core.json");
            if (!File.Exists(coreCfgDst))
            {
                string payloadCfg = Path.Combine(options.PayloadDir, "onrailed", "config", "onrailed.core.json");
                if (File.Exists(payloadCfg)) CopyAndUnblock(payloadCfg, coreCfgDst);
                else File.WriteAllText(coreCfgDst, DefaultCoreConfigJson, new UTF8Encoding(false));
                log?.Invoke("Created default onrailed\\config\\onrailed.core.json");
            }

            // 4. Copy pre-verified symbol bindings if bundled (only when absent or newer)
            string payloadBindingsDir = Path.Combine(options.PayloadDir, "onrailed", "bindings");
            if (Directory.Exists(payloadBindingsDir))
            {
                foreach (string srcFile in Directory.GetFiles(payloadBindingsDir, "*.json", SearchOption.TopDirectoryOnly))
                {
                    string fileName = Path.GetFileName(srcFile);
                    string dstFile = Path.Combine(bindingsDstDir, fileName);
                    if (!File.Exists(dstFile) || File.GetLastWriteTimeUtc(srcFile) > File.GetLastWriteTimeUtc(dstFile))
                    {
                        CopyAndUnblock(srcFile, dstFile);
                        res.BindingsCopied++;
                    }
                }
                if (res.BindingsCopied > 0)
                {
                    log?.Invoke("Installed " + res.BindingsCopied + " symbol cache file(s) into onrailed\\bindings\\");
                }
            }

            // 5. Copy any bundled mods from payload/mods/<mod_dir>/
            string payloadModsDir = Path.Combine(options.PayloadDir, "mods");
            if (options.InstallBundledMods && Directory.Exists(payloadModsDir))
            {
                string modsDstRoot = Path.Combine(gameDir, "mods");
                foreach (string modSrcDir in Directory.GetDirectories(payloadModsDir))
                {
                    string folderName = Path.GetFileName(modSrcDir);
                    if (string.Equals(folderName, "config", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!File.Exists(Path.Combine(modSrcDir, "onrailed.mod.json"))) continue;

                    string modDstDir = Path.Combine(modsDstRoot, folderName);
                    if (Directory.Exists(modDstDir))
                    {
                        Directory.Delete(modDstDir, recursive: true);
                    }
                    CopyDirectoryRecursiveAndUnblock(modSrcDir, modDstDir);
                    ModSummary summary = TryReadModSummary(modDstDir);
                    if (summary != null)
                    {
                        res.InstalledMods.Add(summary);
                        log?.Invoke("Installed bundled mod: " + summary.Id + " v" + summary.Version + " (" + summary.Environment + ")");
                    }

                    if (options.ResetModConfigs && summary != null && !string.IsNullOrEmpty(summary.Id))
                    {
                        string modCfg = Path.Combine(modsDstRoot, "config", summary.Id + ".json");
                        if (File.Exists(modCfg))
                        {
                            try { File.Delete(modCfg); } catch { }
                        }
                    }
                }
            }

            // 6. Patch UnrailedGame.exe.config
            GameConfigPatcher.PatchFile(gameConfigPath);
            log?.Invoke("Patched UnrailedGame.exe.config with OnRailed AppDomainManager hook.");

            // 7. Write install manifest receipt
            string manifestPath = Path.Combine(onrailedDir, "install-manifest.json");
            WriteInstallManifest(manifestPath, installedFileHashes, res.InstalledMods);

            res.Success = true;
            return res;
        }

        public static bool Uninstall(UninstallOptions options, Action<string> log, out string error)
        {
            error = null;
            if (options == null || !SteamLocator.IsValidGameDirectory(options.GameDir))
            {
                error = "Invalid Unrailed! game directory (UnrailedGame.exe not found).";
                return false;
            }

            if (FindRunningGameProcesses().Length > 0)
            {
                if (options.ForceStopGame)
                {
                    if (!StopRunningGameProcesses(log))
                    {
                        error = "Could not stop running UnrailedGame process.";
                        return false;
                    }
                }
                else
                {
                    error = "Unrailed! is currently running. Close the game (or pass --force) before uninstalling.";
                    return false;
                }
            }

            string gameDir = Path.GetFullPath(options.GameDir);
            string onrailedDir = Path.Combine(gameDir, "onrailed");
            string backupConfigPath = Path.Combine(onrailedDir, "backup", "UnrailedGame.exe.config.vanilla");
            string gameConfigPath = Path.Combine(gameDir, "UnrailedGame.exe.config");

            // 1. Restore vanilla UnrailedGame.exe.config
            GameConfigPatcher.RestoreOrUnpatchFile(gameConfigPath, backupConfigPath);
            log?.Invoke("Restored vanilla UnrailedGame.exe.config.");

            // 2. Remove onrailed\core\
            string coreDir = Path.Combine(onrailedDir, "core");
            if (Directory.Exists(coreDir))
            {
                Directory.Delete(coreDir, recursive: true);
                log?.Invoke("Removed onrailed\\core\\.");
            }

            // 3. Optionally remove bindings & logs (NEVER delete onrailed\saves\!)
            if (options.RemoveLogsAndBindings)
            {
                foreach (string sub in new[] { "bindings", "logs" })
                {
                    string subPath = Path.Combine(onrailedDir, sub);
                    if (Directory.Exists(subPath))
                    {
                        try { Directory.Delete(subPath, recursive: true); } catch { }
                    }
                }
            }

            // 4. Optionally remove bundled mods listed in install-manifest.json
            string manifestPath = Path.Combine(onrailedDir, "install-manifest.json");
            if (options.RemoveBundledMods && File.Exists(manifestPath))
            {
                foreach (string modFolder in ReadInstalledModFoldersFromManifest(manifestPath))
                {
                    string modDir = Path.Combine(gameDir, "mods", modFolder);
                    if (Directory.Exists(modDir))
                    {
                        try
                        {
                            Directory.Delete(modDir, recursive: true);
                            log?.Invoke("Removed bundled mod folder: mods\\" + modFolder);
                        }
                        catch { }
                    }
                }
            }

            if (File.Exists(manifestPath))
            {
                try { File.Delete(manifestPath); } catch { }
            }

            log?.Invoke("Note: User saves in onrailed\\saves\\ (if any) and custom mods in mods\\ were preserved.");
            return true;
        }

        public static VerifyResult Verify(string gameDir)
        {
            var res = new VerifyResult();
            if (!SteamLocator.IsValidGameDirectory(gameDir))
            {
                res.Issues.Add("UnrailedGame.exe not found in: " + (gameDir ?? "<empty>"));
                res.Healthy = false;
                return res;
            }

            string configPath = Path.Combine(gameDir, "UnrailedGame.exe.config");
            if (!GameConfigPatcher.VerifyPatched(configPath, out List<string> cfgIssues))
            {
                res.Issues.AddRange(cfgIssues);
            }

            string coreDir = Path.Combine(gameDir, "onrailed", "core");
            if (!Directory.Exists(coreDir))
            {
                res.Issues.Add("Missing directory: onrailed\\core\\");
            }
            else
            {
                for (int i = 0; i < RequiredCoreFiles.Length; i++)
                {
                    string path = Path.Combine(coreDir, RequiredCoreFiles[i]);
                    if (!File.Exists(path))
                    {
                        res.Issues.Add("Missing core assembly: onrailed\\core\\" + RequiredCoreFiles[i]);
                    }
                }
            }

            string modsRoot = Path.Combine(gameDir, "mods");
            if (Directory.Exists(modsRoot))
            {
                foreach (string dir in Directory.GetDirectories(modsRoot))
                {
                    string name = Path.GetFileName(dir);
                    if (string.Equals(name, "config", StringComparison.OrdinalIgnoreCase)) continue;
                    ModSummary mod = TryReadModSummary(dir);
                    if (mod != null)
                    {
                        res.DiscoveredMods.Add(mod);
                    }
                    else if (Directory.GetFiles(dir, "*.dll", SearchOption.TopDirectoryOnly).Length > 0)
                    {
                        res.Warnings.Add("Folder mods\\" + name + " has DLLs but no valid onrailed.mod.json.");
                    }
                }
            }

            res.DiscoveredMods.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));

            // Core framework binary fingerprint (catches core DLL mismatches between host & clients)
            res.CoreBuildFingerprint = ComputeCoreFingerprint(coreDir);

            // Compute multiplayer mod fingerprint covering both 'id@version' and actual DLL/manifest/data content hashes
            List<ModSummary> bothMods = res.DiscoveredMods
                .Where(m => string.Equals(m.Environment, "both", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (bothMods.Count == 0)
            {
                res.MultiplayerModFingerprint = "NONE (Vanilla-compatible / Client-only mods)";
            }
            else
            {
                var displaySpecs = new List<string>(bothMods.Count);
                var hashBuilder = new StringBuilder();
                for (int i = 0; i < bothMods.Count; i++)
                {
                    ModSummary m = bothMods[i];
                    displaySpecs.Add(m.Id + "@" + m.Version);
                    string modFolder = Path.Combine(modsRoot, m.FolderName);
                    hashBuilder.Append(m.Id).Append('@').Append(m.Version).Append('=');
                    hashBuilder.Append(ComputeModContentDigest(modFolder)).Append('\n');
                }
                string shortHash = ComputeShortSha256(hashBuilder.ToString());
                res.MultiplayerModFingerprint = "[" + shortHash + "] " + string.Join(", ", displaySpecs);
            }

            res.Healthy = res.Issues.Count == 0;
            return res;
        }

        private static string ComputeCoreFingerprint(string coreDir)
        {
            if (!Directory.Exists(coreDir)) return "MISSING";
            string[] tracked =
            {
                "OnRailed.Bootstrap.dll",
                "OnRailed.Api.dll",
                "OnRailed.Runtime.dll",
                "OnRailed.GameBridge.dll"
            };
            var sb = new StringBuilder();
            for (int i = 0; i < tracked.Length; i++)
            {
                string path = Path.Combine(coreDir, tracked[i]);
                if (!File.Exists(path)) return "INCOMPLETE";
                sb.Append(tracked[i]).Append('=').Append(ComputeSha256(path)).Append('\n');
            }
            return "[" + ComputeShortSha256(sb.ToString()) + "] v" + FrameworkVersion;
        }

        private static string ComputeModContentDigest(string modDir)
        {
            if (!Directory.Exists(modDir)) return "missing";
            var files = new List<string>();
            string manifest = Path.Combine(modDir, "onrailed.mod.json");
            if (File.Exists(manifest)) files.Add(manifest);

            foreach (string dll in Directory.GetFiles(modDir, "*.dll", SearchOption.TopDirectoryOnly))
            {
                files.Add(dll);
            }

            string dataDir = Path.Combine(modDir, "assets", "data");
            if (Directory.Exists(dataDir))
            {
                foreach (string json in Directory.GetFiles(dataDir, "*.json", SearchOption.AllDirectories))
                {
                    files.Add(json);
                }
            }

            files.Sort(StringComparer.OrdinalIgnoreCase);
            var sb = new StringBuilder();
            for (int i = 0; i < files.Count; i++)
            {
                string rel = files[i].Substring(modDir.Length).TrimStart('\\', '/').Replace('\\', '/').ToLowerInvariant();
                sb.Append(rel).Append(':').Append(ComputeSha256(files[i])).Append('\n');
            }
            return ComputeShortSha256(sb.ToString());
        }

        public static List<ModSummary> DiscoverBundledMods(string payloadDir)
        {
            var result = new List<ModSummary>();
            string payloadModsDir = Path.Combine(payloadDir ?? string.Empty, "mods");
            if (!Directory.Exists(payloadModsDir)) return result;

            foreach (string dir in Directory.GetDirectories(payloadModsDir))
            {
                ModSummary m = TryReadModSummary(dir);
                if (m != null) result.Add(m);
            }
            result.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        public static ModSummary TryReadModSummary(string modDir)
        {
            string manifestPath = Path.Combine(modDir, "onrailed.mod.json");
            if (!File.Exists(manifestPath)) return null;
            try
            {
                string json = File.ReadAllText(manifestPath, Encoding.UTF8);
                string id = ExtractJsonString(json, "id");
                if (string.IsNullOrEmpty(id)) return null;
                return new ModSummary
                {
                    Id = id,
                    Name = ExtractJsonString(json, "name") ?? id,
                    Version = ExtractJsonString(json, "version") ?? "0.0.0",
                    Environment = ExtractJsonString(json, "environment") ?? "both",
                    UsesLowLevelApi = ExtractJsonBool(json, "usesLowLevelApi"),
                    FolderName = Path.GetFileName(modDir)
                };
            }
            catch
            {
                return null;
            }
        }

        private static void CopyDirectoryRecursiveAndUnblock(string srcDir, string dstDir)
        {
            Directory.CreateDirectory(dstDir);
            foreach (string file in Directory.GetFiles(srcDir, "*", SearchOption.TopDirectoryOnly))
            {
                string dstFile = Path.Combine(dstDir, Path.GetFileName(file));
                CopyAndUnblock(file, dstFile);
            }
            foreach (string sub in Directory.GetDirectories(srcDir))
            {
                string dstSub = Path.Combine(dstDir, Path.GetFileName(sub));
                CopyDirectoryRecursiveAndUnblock(sub, dstSub);
            }
        }

        private static void CopyAndUnblock(string src, string dst)
        {
            string dir = Path.GetDirectoryName(dst);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.Copy(src, dst, overwrite: true);
            UnblockZoneIdentifier(dst);
        }

        public static void UnblockZoneIdentifier(string filePath)
        {
            try
            {
                DeleteFileW(filePath + ":Zone.Identifier");
            }
            catch { }
        }

        private static void WriteInstallManifest(
            string path,
            SortedDictionary<string, string> fileHashes,
            List<ModSummary> installedMods)
        {
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"frameworkVersion\": \"" + EscapeJson(FrameworkVersion) + "\",");
            sb.AppendLine("  \"installedAtUtc\": \"" + DateTime.UtcNow.ToString("o") + "\",");
            sb.AppendLine("  \"bundledModFolders\": [");
            for (int i = 0; i < installedMods.Count; i++)
            {
                string comma = i < installedMods.Count - 1 ? "," : "";
                sb.AppendLine("    \"" + EscapeJson(installedMods[i].FolderName) + "\"" + comma);
            }
            sb.AppendLine("  ],");
            sb.AppendLine("  \"coreFilesSha256\": {");
            int idx = 0;
            foreach (KeyValuePair<string, string> kvp in fileHashes)
            {
                string comma = idx < fileHashes.Count - 1 ? "," : "";
                sb.AppendLine("    \"" + EscapeJson(kvp.Key) + "\": \"" + kvp.Value + "\"" + comma);
                idx++;
            }
            sb.AppendLine("  }");
            sb.AppendLine("}");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        private static List<string> ReadInstalledModFoldersFromManifest(string manifestPath)
        {
            var result = new List<string>();
            try
            {
                string json = File.ReadAllText(manifestPath, Encoding.UTF8);
                Match m = Regex.Match(json, "\"bundledModFolders\"\\s*:\\s*\\[(.*?)\\]", RegexOptions.Singleline);
                if (m.Success)
                {
                    foreach (Match item in Regex.Matches(m.Groups[1].Value, "\"([^\"]+)\""))
                    {
                        result.Add(item.Groups[1].Value);
                    }
                }
            }
            catch { }
            return result;
        }

        private static string ExtractJsonString(string json, string field)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(field) + "\"\\s*:\\s*\"([^\"]+)\"");
            return m.Success ? m.Groups[1].Value : null;
        }

        private static bool ExtractJsonBool(string json, string field)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(field) + "\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
            return m.Success && string.Equals(m.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static string EscapeJson(string s)
        {
            return (s ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static string ComputeSha256(string filePath)
        {
            using (var sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(filePath))
            {
                byte[] hash = sha.ComputeHash(fs);
                return BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        private static string ComputeShortSha256(string text)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? string.Empty));
                return BitConverter.ToString(hash, 0, 4).Replace("-", string.Empty).ToUpperInvariant();
            }
        }
    }
}
