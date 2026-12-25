using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;

namespace OnRailed.GameBridge.Isolation
{
    internal static class CrashAndTelemetryIsolation
    {
        private static RuntimeSession _session;
        private static IModLogger _logger;
        private static string _localLogsDir;

        internal static int Install(Harmony harmony, RuntimeSession session, SymbolBindingManager symbols, IModLogger logger, out bool essentialOk)
        {
            _session = session;
            _logger = logger;
            _localLogsDir = Path.Combine(session.GameRoot, "onrailed", "logs")
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            Directory.CreateDirectory(_localLogsDir);

            int patched = 0;

            // 1. Block UnrailedCrashDumper.exe launch / remote upload
            MethodInfo launchDumper = symbols.ResolveMethod(SymbolKeys.Methods.CrashLaunchDumper);
            essentialOk = MethodLookup.TryPatch(
                harmony,
                launchDumper,
                prefix: new HarmonyMethod(typeof(CrashAndTelemetryIsolation), nameof(BlockCrashDumperPrefix)),
                postfix: null,
                logger,
                "CrashGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.CrashLaunchDumper) + " [block UnrailedCrashDumper upload]");
            if (essentialOk)
            {
                patched++;
            }

            // 2. Capture unhandled exceptions locally
            MethodInfo unhandled = symbols.ResolveMethod(SymbolKeys.Methods.CrashOnUnhandledException);
            if (MethodLookup.TryPatch(
                harmony,
                unhandled,
                prefix: new HarmonyMethod(typeof(CrashAndTelemetryIsolation), nameof(CaptureUnhandledExceptionPrefix)),
                postfix: null,
                logger,
                "CrashGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.CrashOnUnhandledException) + " [local crash reports]"))
            {
                patched++;
            }

            // 3. Redirect minidump output directory to onrailed\logs\
            MethodInfo writeDump = symbols.ResolveMethod(SymbolKeys.Methods.CrashWriteMinidump);
            if (MethodLookup.TryPatch(
                harmony,
                writeDump,
                prefix: new HarmonyMethod(typeof(CrashAndTelemetryIsolation), nameof(RedirectDumpDirectoryPrefix)),
                postfix: null,
                logger,
                "CrashGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.CrashWriteMinidump) + " [redirect minidumps to onrailed\\logs]"))
            {
                patched++;
            }

            // 3b. Guard K.KI::A(object, FirstChanceExceptionEventArgs) so Unrailed's stack-frame formatter (K.Ki)
            // cannot throw an unhandled exception inside FirstChanceException and trigger CLR 0x80131506.
            if (unhandled != null && unhandled.DeclaringType != null)
            {
                foreach (MethodInfo m in unhandled.DeclaringType.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length == 2 && ps[0].ParameterType == typeof(object) &&
                        ps[1].ParameterType == typeof(System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs))
                    {
                        try
                        {
                            harmony.Patch(m, finalizer: new HarmonyMethod(typeof(CrashAndTelemetryIsolation), nameof(SwallowFirstChanceLoggerExceptionFinalizer)));
                            logger?.Info("Patched: CrashGuard: " + m.DeclaringType.FullName + "::" + m.Name + "(object, FirstChanceExceptionEventArgs) [guard CLR 0x80131506]");
                            patched++;
                        }
                        catch (Exception ex)
                        {
                            logger?.Warn("CrashGuard: Failed to patch FirstChanceException guard: " + ex.Message);
                        }
                        break;
                    }
                }
            }

            // 4. Suppress /statEvent analytics telemetry
            MethodInfo statEvent = symbols.ResolveMethod(SymbolKeys.Methods.TelemetrySendStatEvent);
            if (MethodLookup.TryPatch(
                harmony,
                statEvent,
                prefix: new HarmonyMethod(typeof(CrashAndTelemetryIsolation), nameof(BlockStatEventPrefix)),
                postfix: null,
                logger,
                "TelemetryGuard: " + symbols.DescribeMethod(SymbolKeys.Methods.TelemetrySendStatEvent) + " [suppress /statEvent analytics]"))
            {
                patched++;
            }

            return patched;
        }

        private static bool BlockCrashDumperPrefix(string __0, bool __1, List<string> __2)
        {
            try
            {
                string fileList = __2 != null && __2.Count > 0 ? string.Join(", ", __2) : "<none>";
                _logger?.Warn(
                    "CrashGuard: Intercepted and blocked UnrailedCrashDumper upload (id=" +
                    (__0 ?? "<null>") + ", optIn=" + __1 + ", files=[" + fileList + "]).");
            }
            catch
            {
            }
            return false;
        }

        private static bool CaptureUnhandledExceptionPrefix(UnhandledExceptionEventArgs __1)
        {
            try
            {
                if (__1 != null && __1.ExceptionObject != null)
                {
                    string context = __1.IsTerminating
                        ? "AppDomain.UnhandledException"
                        : "AppDomain.ProcessExit (ExitCode=" + Environment.ExitCode + ")";
                    _session?.WriteCrashReport(context, __1.ExceptionObject);
                    return true;
                }

                // Non-terminating ProcessExit invoked with null ExceptionObject (e.g. intentional Exit(1)):
                // avoid generating multi-hundred-MB .full.dmp files.
                if (__1 != null && !__1.IsTerminating && __1.ExceptionObject == null)
                {
                    _logger?.Warn("CrashGuard: Process exiting with non-zero ExitCode=" + Environment.ExitCode + " (no exception object); skipping minidump.");
                    return false;
                }
            }
            catch
            {
            }
            return true;
        }

        private static void RedirectDumpDirectoryPrefix(ref string __0)
        {
            try
            {
                if (!string.IsNullOrEmpty(_localLogsDir))
                {
                    Directory.CreateDirectory(_localLogsDir);
                    __0 = _localLogsDir;
                    _logger?.Info("CrashGuard: Redirected minidump output directory to '" + _localLogsDir + "'.");
                }
            }
            catch
            {
            }
        }

        private static Exception SwallowFirstChanceLoggerExceptionFinalizer(Exception __exception)
        {
            return null;
        }

        private static bool BlockStatEventPrefix(string __0)
        {
            _logger?.Debug("TelemetryGuard: Suppressed /statEvent (" + (__0 ?? string.Empty) + ").");
            return false;
        }
    }
}
