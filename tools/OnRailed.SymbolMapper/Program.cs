using System;
using System.Collections.Generic;
using System.IO;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime.Loader;

namespace OnRailed.SymbolMapper
{
    internal static class Program
    {
        private const string DefaultGameDir = @"C:\Program Files (x86)\Steam\steamapps\common\Unrailed";

        private static int Main(string[] args)
        {
            string gameDir = null;
            string exePath = null;
            string outPath = null;
            string buildIdOverride = null;
            bool verifyOnly = false;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.Equals(arg, "--game-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    gameDir = args[++i];
                }
                else if (string.Equals(arg, "--exe", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    exePath = args[++i];
                }
                else if (string.Equals(arg, "--out", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    outPath = args[++i];
                }
                else if (string.Equals(arg, "--build-id", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    buildIdOverride = args[++i];
                }
                else if (string.Equals(arg, "--verify", StringComparison.OrdinalIgnoreCase))
                {
                    verifyOnly = true;
                }
                else if (string.Equals(arg, "--help", StringComparison.OrdinalIgnoreCase) || string.Equals(arg, "-h", StringComparison.OrdinalIgnoreCase))
                {
                    PrintUsage();
                    return 0;
                }
            }

            if (string.IsNullOrEmpty(gameDir))
            {
                if (!string.IsNullOrEmpty(exePath))
                {
                    gameDir = Path.GetDirectoryName(Path.GetFullPath(exePath));
                }

                if (string.IsNullOrEmpty(gameDir))
                {
                    gameDir = DefaultGameDir;
                }
            }

            if (string.IsNullOrEmpty(exePath))
            {
                exePath = Path.Combine(gameDir, "UnrailedGame.exe");
            }

            if (!File.Exists(exePath))
            {
                Console.Error.WriteLine("[ERROR] Target executable not found: " + exePath);
                return 2;
            }

            string buildId = !string.IsNullOrWhiteSpace(buildIdOverride)
                ? buildIdOverride.Trim()
                : GameBuildDetector.DetectBuildId(gameDir, out _);

            if (string.IsNullOrEmpty(outPath))
            {
                outPath = Path.Combine(gameDir, "onrailed", "bindings", buildId + ".json");
            }

            try
            {
                Console.WriteLine("OnRailed.SymbolMapper v0.1.0");
                Console.WriteLine("  Executable : " + exePath);
                Console.WriteLine("  BuildID    : " + buildId);

                byte[] unrailedPcBytes = UnrailedPackerDecryptor.ExtractUnrailedPcBytes(exePath);
                Console.WriteLine("  UnrailedPC : " + unrailedPcBytes.Length + " bytes decrypted in memory");

                SymbolAnalysisResult result = AnchorSymbolAnalyzer.Analyze(unrailedPcBytes, buildId);
                Console.WriteLine("  SHA-256    : " + result.Map.AssemblySha256);
                Console.WriteLine("  Resolved   : " + result.Map.Types.Count + " types, " +
                                  result.Map.Methods.Count + " methods, " +
                                  result.Map.Fields.Count + " fields, " +
                                  result.Map.Wagons.Count + " wagons");

                for (int i = 0; i < result.Warnings.Count; i++)
                {
                    Console.WriteLine("  [WARN] " + result.Warnings[i]);
                }

                if (result.MissingRequired.Count > 0)
                {
                    Console.Error.WriteLine("  [FAIL] Missing " + result.MissingRequired.Count + " required symbol(s):");
                    for (int i = 0; i < result.MissingRequired.Count; i++)
                    {
                        Console.Error.WriteLine("    - " + result.MissingRequired[i]);
                    }
                    return 1;
                }

                if (!verifyOnly)
                {
                    result.Map.SaveAtomic(outPath);
                    Console.WriteLine("  Output     : " + outPath);
                }
                else
                {
                    Console.WriteLine("  VerifyOnly : OK (no file written)");
                }

                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[ERROR] Symbol mapping failed: " + ex);
                return 1;
            }
        }

        private static void PrintUsage()
        {
            Console.WriteLine("Usage: OnRailed.SymbolMapper [--game-dir <dir>] [--exe <UnrailedGame.exe>] [--build-id <id>] [--out <bindings.json>] [--verify]");
        }
    }
}
