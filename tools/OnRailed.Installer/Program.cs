using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace OnRailed.Installer
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }

            if (args != null && args.Length > 0)
            {
                return RunCli(args);
            }

            return RunInteractive();
        }

        private static int RunCli(string[] args)
        {
            string mode = null;
            string gameDir = null;
            string payloadDir = InstallerEngine.ResolveDefaultPayloadDir();
            bool installMods = true;
            bool resetModConfigs = false;
            bool removeBundledMods = false;
            bool forceStop = false;
            bool quiet = false;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                switch (a.ToLowerInvariant())
                {
                    case "--install":
                    case "-i":
                        mode = "install";
                        break;
                    case "--uninstall":
                    case "-u":
                        mode = "uninstall";
                        break;
                    case "--verify":
                    case "-v":
                        mode = "verify";
                        break;
                    case "--game-dir":
                    case "-g":
                        if (i + 1 < args.Length) gameDir = args[++i];
                        break;
                    case "--payload-dir":
                    case "-p":
                        if (i + 1 < args.Length) payloadDir = args[++i];
                        break;
                    case "--no-mods":
                        installMods = false;
                        break;
                    case "--reset-mod-configs":
                        resetModConfigs = true;
                        break;
                    case "--remove-bundled-mods":
                        removeBundledMods = true;
                        break;
                    case "--force":
                    case "-f":
                        forceStop = true;
                        break;
                    case "--quiet":
                    case "-q":
                        quiet = true;
                        break;
                    case "--help":
                    case "-h":
                    case "/?":
                        PrintUsage();
                        return 0;
                    default:
                        Console.Error.WriteLine("Unknown argument: " + a);
                        PrintUsage();
                        return 2;
                }
            }

            if (string.IsNullOrEmpty(mode))
            {
                PrintUsage();
                return 2;
            }

            if (string.IsNullOrEmpty(gameDir))
            {
                gameDir = SteamLocator.DetectUnrailedDirectory();
            }

            if (!SteamLocator.IsValidGameDirectory(gameDir))
            {
                Console.Error.WriteLine("[ERROR] Could not locate UnrailedGame.exe. Pass --game-dir \"<path>\".");
                return 1;
            }

            Action<string> log = quiet ? (Action<string>)null : Console.WriteLine;

            if (mode == "install")
            {
                InstallResult res = InstallerEngine.Install(new InstallOptions
                {
                    GameDir = gameDir,
                    PayloadDir = payloadDir,
                    InstallBundledMods = installMods,
                    ResetModConfigs = resetModConfigs,
                    ForceStopGame = forceStop
                }, log);

                if (!res.Success)
                {
                    Console.Error.WriteLine("[ERROR] " + res.ErrorMessage);
                    return 1;
                }

                if (!quiet)
                {
                    Console.WriteLine("[OK] OnRailed v" + InstallerEngine.FrameworkVersion + " installed to: " + gameDir);
                    VerifyResult vr = InstallerEngine.Verify(gameDir);
                    Console.WriteLine("     Core Build Check     : " + vr.CoreBuildFingerprint);
                    Console.WriteLine("     Multiplayer Mod Check: " + vr.MultiplayerModFingerprint);
                }
                return 0;
            }

            if (mode == "uninstall")
            {
                bool ok = InstallerEngine.Uninstall(new UninstallOptions
                {
                    GameDir = gameDir,
                    RemoveBundledMods = removeBundledMods,
                    RemoveLogsAndBindings = true,
                    ForceStopGame = forceStop
                }, log, out string err);

                if (!ok)
                {
                    Console.Error.WriteLine("[ERROR] " + err);
                    return 1;
                }

                if (!quiet) Console.WriteLine("[OK] OnRailed uninstalled from: " + gameDir);
                return 0;
            }

            // verify
            VerifyResult verify = InstallerEngine.Verify(gameDir);
            PrintVerifyResult(gameDir, verify);
            return verify.Healthy ? 0 : 1;
        }

        private static int RunInteractive()
        {
            string payloadDir = InstallerEngine.ResolveDefaultPayloadDir();
            string gameDir = SteamLocator.DetectUnrailedDirectory();
            List<ModSummary> bundledMods = InstallerEngine.DiscoverBundledMods(payloadDir);

            while (true)
            {
                Console.WriteLine();
                WriteColored("============================================================", ConsoleColor.Cyan);
                WriteColored("  OnRailed Installer v" + InstallerEngine.FrameworkVersion + " (Unrailed! Modding Framework)", ConsoleColor.Cyan);
                WriteColored("============================================================", ConsoleColor.Cyan);
                Console.WriteLine("  Unrailed! Folder : " + (gameDir ?? "(Not auto-detected - choose [4] to set path)"));
                Console.WriteLine("  Payload Source   : " + payloadDir);
                if (bundledMods.Count > 0)
                {
                    Console.WriteLine("  Bundled Mods     : " + FormatModList(bundledMods));
                }
                Console.WriteLine();
                Console.WriteLine("  [1] Install / Update OnRailed" + (bundledMods.Count > 0 ? " + Bundled Mods" : ""));
                Console.WriteLine("  [2] Verify Installation & Multiplayer Mod Check");
                Console.WriteLine("  [3] Uninstall OnRailed (Restore Vanilla Unrailed!)");
                Console.WriteLine("  [4] Change Unrailed! Folder Path");
                Console.WriteLine("  [0] Exit");
                Console.WriteLine();
                Console.Write("Select option [1]: ");

                string input = Console.ReadLine();
                if (input == null) return 0;
                input = input.Trim();
                if (input.Length == 0) input = "1";

                if (input == "0") return 0;

                if (input == "4")
                {
                    Console.Write("Enter full path to Unrailed folder (containing UnrailedGame.exe): ");
                    string entered = (Console.ReadLine() ?? string.Empty).Trim().Trim('"');
                    if (SteamLocator.IsValidGameDirectory(entered))
                    {
                        gameDir = Path.GetFullPath(entered);
                        WriteColored("[OK] Set Unrailed! folder to: " + gameDir, ConsoleColor.Green);
                    }
                    else
                    {
                        WriteColored("[ERROR] UnrailedGame.exe not found in: " + entered, ConsoleColor.Red);
                    }
                    continue;
                }

                if (!SteamLocator.IsValidGameDirectory(gameDir))
                {
                    WriteColored("[ERROR] Please set a valid Unrailed! folder first using option [4].", ConsoleColor.Red);
                    continue;
                }

                try
                {
                    if (input == "1")
                    {
                        bool forceStop = PromptStopGameIfRunning();
                        InstallResult res = InstallerEngine.Install(new InstallOptions
                        {
                            GameDir = gameDir,
                            PayloadDir = payloadDir,
                            InstallBundledMods = true,
                            ResetModConfigs = false,
                            ForceStopGame = forceStop
                        }, Console.WriteLine);

                        if (res.Success)
                        {
                            WriteColored("\n[SUCCESS] OnRailed installed! Launch Unrailed! via Steam as usual.", ConsoleColor.Green);
                            VerifyResult vr = InstallerEngine.Verify(gameDir);
                            WriteColored("Core Build Check     : " + vr.CoreBuildFingerprint, ConsoleColor.Cyan);
                            WriteColored("Multiplayer Mod Check: " + vr.MultiplayerModFingerprint, ConsoleColor.Yellow);
                            Console.WriteLine("Make sure Host and all Friends show the SAME Check codes above.");
                        }
                        else
                        {
                            WriteColored("\n[ERROR] " + res.ErrorMessage, ConsoleColor.Red);
                        }
                    }
                    else if (input == "2")
                    {
                        VerifyResult vr = InstallerEngine.Verify(gameDir);
                        PrintVerifyResult(gameDir, vr);
                    }
                    else if (input == "3")
                    {
                        bool forceStop = PromptStopGameIfRunning();
                        Console.Write("Also remove mods installed by this package? (y/N): ");
                        bool removeMods = string.Equals((Console.ReadLine() ?? string.Empty).Trim(), "y", StringComparison.OrdinalIgnoreCase);

                        bool ok = InstallerEngine.Uninstall(new UninstallOptions
                        {
                            GameDir = gameDir,
                            RemoveBundledMods = removeMods,
                            RemoveLogsAndBindings = true,
                            ForceStopGame = forceStop
                        }, Console.WriteLine, out string err);

                        if (ok) WriteColored("\n[SUCCESS] OnRailed uninstalled and vanilla UnrailedGame.exe.config restored.", ConsoleColor.Green);
                        else WriteColored("\n[ERROR] " + err, ConsoleColor.Red);
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    WriteColored("\n[ERROR] Permission denied writing to: " + gameDir, ConsoleColor.Red);
                    Console.Write("Relaunch installer as Administrator? (Y/n): ");
                    string ans = (Console.ReadLine() ?? string.Empty).Trim();
                    if (ans.Length == 0 || ans.Equals("y", StringComparison.OrdinalIgnoreCase))
                    {
                        if (TryRelaunchElevated()) return 0;
                    }
                }
                catch (Exception ex)
                {
                    WriteColored("\n[ERROR] Unexpected error: " + ex.Message, ConsoleColor.Red);
                }
            }
        }

        private static bool PromptStopGameIfRunning()
        {
            Process[] running = InstallerEngine.FindRunningGameProcesses();
            if (running.Length == 0) return false;
            WriteColored("[WARN] UnrailedGame is currently running.", ConsoleColor.Yellow);
            Console.Write("Close UnrailedGame automatically to continue? (Y/n): ");
            string ans = (Console.ReadLine() ?? string.Empty).Trim();
            return ans.Length == 0 || ans.Equals("y", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryRelaunchElevated()
        {
            try
            {
                string exePath = Process.GetCurrentProcess().MainModule?.FileName;
                if (string.IsNullOrEmpty(exePath)) return false;
                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    UseShellExecute = true,
                    Verb = "runas"
                });
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void PrintVerifyResult(string gameDir, VerifyResult vr)
        {
            Console.WriteLine();
            Console.WriteLine("--- OnRailed Verification Report ---");
            Console.WriteLine("Game Directory : " + gameDir);
            WriteColored("Status         : " + (vr.Healthy ? "HEALTHY (Ready to launch)" : "ISSUES DETECTED"),
                vr.Healthy ? ConsoleColor.Green : ConsoleColor.Red);

            if (vr.Issues.Count > 0)
            {
                Console.WriteLine("Issues:");
                for (int i = 0; i < vr.Issues.Count; i++)
                {
                    WriteColored("  - " + vr.Issues[i], ConsoleColor.Red);
                }
            }

            if (vr.Warnings.Count > 0)
            {
                Console.WriteLine("Warnings:");
                for (int i = 0; i < vr.Warnings.Count; i++)
                {
                    WriteColored("  - " + vr.Warnings[i], ConsoleColor.Yellow);
                }
            }

            Console.WriteLine("Installed Mods (" + vr.DiscoveredMods.Count + "):");
            for (int i = 0; i < vr.DiscoveredMods.Count; i++)
            {
                ModSummary m = vr.DiscoveredMods[i];
                Console.WriteLine("  - " + m.Id + " v" + m.Version + " [" + m.Environment + (m.UsesLowLevelApi ? ", LowLevel" : "") + "] (" + m.Name + ")");
            }
            WriteColored("Core Build Check     : " + vr.CoreBuildFingerprint, ConsoleColor.Cyan);
            WriteColored("Multiplayer Mod Check: " + vr.MultiplayerModFingerprint, ConsoleColor.Yellow);
        }

        private static string FormatModList(List<ModSummary> mods)
        {
            var parts = new List<string>(mods.Count);
            for (int i = 0; i < mods.Count; i++)
            {
                parts.Add(mods[i].Id + " v" + mods[i].Version);
            }
            return string.Join(", ", parts);
        }

        private static void PrintUsage()
        {
            Console.WriteLine("OnRailed Installer v" + InstallerEngine.FrameworkVersion);
            Console.WriteLine("Usage:");
            Console.WriteLine("  OnRailed.Installer.exe                        (Interactive menu)");
            Console.WriteLine("  OnRailed.Installer.exe --install [options]    (Install/update OnRailed)");
            Console.WriteLine("  OnRailed.Installer.exe --uninstall [options]  (Restore vanilla Unrailed!)");
            Console.WriteLine("  OnRailed.Installer.exe --verify [options]     (Verify installation & MP mod check)");
            Console.WriteLine();
            Console.WriteLine("Options:");
            Console.WriteLine("  --game-dir <path>         Path to Unrailed folder (auto-detected via Steam if omitted)");
            Console.WriteLine("  --payload-dir <path>      Path to payload folder (defaults to .\\payload)");
            Console.WriteLine("  --no-mods                 Install OnRailed core only (skip bundled mods)");
            Console.WriteLine("  --reset-mod-configs       Reset saved configs of bundled mods to defaults");
            Console.WriteLine("  --remove-bundled-mods     (With --uninstall) also delete mods installed by this pack");
            Console.WriteLine("  --force                   Automatically stop running UnrailedGame process");
            Console.WriteLine("  --quiet                   Minimal stdout output");
        }

        private static void WriteColored(string text, ConsoleColor color)
        {
            ConsoleColor prev = Console.ForegroundColor;
            try
            {
                Console.ForegroundColor = color;
                Console.WriteLine(text);
            }
            finally
            {
                Console.ForegroundColor = prev;
            }
        }
    }
}
