using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.Runtime;

namespace OnRailed.GameBridge.Isolation
{
    internal static class CrashAndTelemetryIsolation
    {
        private static RuntimeSession _session;
        private static IModLogger _logger;
        private static string _localLogsDir;

        internal static int Install(Harmony harmony, RuntimeSession session, Assembly unrailedPc, IModLogger logger)
        {
            _session = session;
            _logger = logger;
            _localLogsDir = Path.Combine(session.GameRoot, "onrailed", "logs");
            Directory.CreateDirectory(_localLogsDir);

            int patched = 0;

            // 1. Block UnrailedCrashDumper.exe launch / remote upload: K.KI::A(string, bool, List<string>)
            MethodInfo launchDumper = MethodLookup.FindMethod(
                unrailedPc,
                "K.KI",
                "A",
                isStatic: true,
                returnType: typeof(void),
                typeof(string), typeof(bool), typeof(List<string>));
            if (launchDumper != null)
            {
                harmony.Patch(
                    launchDumper,
                    prefix: new HarmonyMethod(typeof(CrashAndTelemetryIsolation), nameof(BlockCrashDumperPrefix)));
                logger.Info("CrashGuard: Patched K.KI::A(string, bool, List<string>) to block UnrailedCrashDumper upload.");
                patched++;
            }
            else
            {
                logger.Warn("CrashGuard: Could not find K.KI::A(string, bool, List<string>).");
            }

            // 2. Capture unhandled exceptions locally: K.KI::A(object, UnhandledExceptionEventArgs)
            MethodInfo unhandled = MethodLookup.FindMethod(
                unrailedPc,
                "K.KI",
                "A",
                isStatic: true,
                returnType: typeof(void),
                typeof(object), typeof(UnhandledExceptionEventArgs));
            if (unhandled != null)
            {
                harmony.Patch(
                    unhandled,
                    prefix: new HarmonyMethod(typeof(CrashAndTelemetryIsolation), nameof(CaptureUnhandledExceptionPrefix)));
                logger.Info("CrashGuard: Patched K.KI::A(object, UnhandledExceptionEventArgs) for local crash reports.");
                patched++;
            }
            else
            {
                logger.Warn("CrashGuard: Could not find K.KI::A(object, UnhandledExceptionEventArgs).");
            }

            // 3. Redirect minidump output directory to onrailed\logs\: K.KI::A(string, string, List<string>)
            MethodInfo writeDump = MethodLookup.FindMethod(
                unrailedPc,
                "K.KI",
                "A",
                isStatic: true,
                returnType: typeof(void),
                typeof(string), typeof(string), typeof(List<string>));
            if (writeDump != null)
            {
                harmony.Patch(
                    writeDump,
                    prefix: new HarmonyMethod(typeof(CrashAndTelemetryIsolation), nameof(RedirectDumpDirectoryPrefix)));
                logger.Info("CrashGuard: Patched K.KI::A(string, string, List<string>) to redirect minidumps to onrailed\\logs.");
                patched++;
            }
            else
            {
                logger.Warn("CrashGuard: Could not find K.KI::A(string, string, List<string>).");
            }

            // 4. Suppress /statEvent analytics telemetry: M.Mt::A(string)
            MethodInfo statEvent = MethodLookup.FindMethod(
                unrailedPc,
                "M.Mt",
                "A",
                isStatic: false,
                returnType: typeof(void),
                typeof(string));
            if (statEvent != null)
            {
                harmony.Patch(
                    statEvent,
                    prefix: new HarmonyMethod(typeof(CrashAndTelemetryIsolation), nameof(BlockStatEventPrefix)));
                logger.Info("TelemetryGuard: Patched M.Mt::A(string) to suppress /statEvent analytics.");
                patched++;
            }
            else
            {
                logger.Warn("TelemetryGuard: Could not find M.Mt::A(string).");
            }

            return patched;
        }

        private static bool BlockCrashDumperPrefix(string __0)
        {
            _logger?.Warn("CrashGuard: Intercepted and blocked UnrailedCrashDumper launch/upload.");
            _session?.WriteCrashReport("CrashDumper upload intercepted", __0);
            return false;
        }

        private static void CaptureUnhandledExceptionPrefix(UnhandledExceptionEventArgs __1)
        {
            object exObj = __1 != null ? __1.ExceptionObject : null;
            if (exObj != null)
            {
                _session?.WriteCrashReport("AppDomain.UnhandledException", exObj);
            }
        }

        private static void RedirectDumpDirectoryPrefix(ref string __0)
        {
            if (!string.IsNullOrEmpty(_localLogsDir))
            {
                __0 = _localLogsDir;
                _logger?.Info("CrashGuard: Redirected minidump output directory to '" + _localLogsDir + "'.");
            }
        }

        private static bool BlockStatEventPrefix(string __0)
        {
            _logger?.Debug("TelemetryGuard: Suppressed /statEvent (" + (__0 ?? string.Empty) + ").");
            return false;
        }
    }
}
