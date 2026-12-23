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

        internal static int Install(Harmony harmony, RuntimeSession session, Assembly unrailedPc, IModLogger logger, out bool essentialOk)
        {
            _session = session;
            _logger = logger;
            _localLogsDir = Path.Combine(session.GameRoot, "onrailed", "logs")
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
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
            essentialOk = MethodLookup.TryPatch(
                harmony,
                launchDumper,
                prefix: new HarmonyMethod(typeof(CrashAndTelemetryIsolation), nameof(BlockCrashDumperPrefix)),
                postfix: null,
                logger,
                "CrashGuard: K.KI::A(string, bool, List<string>) [block UnrailedCrashDumper upload]");
            if (essentialOk)
            {
                patched++;
            }

            // 2. Capture unhandled exceptions locally: K.KI::A(object, UnhandledExceptionEventArgs)
            MethodInfo unhandled = MethodLookup.FindMethod(
                unrailedPc,
                "K.KI",
                "A",
                isStatic: true,
                returnType: typeof(void),
                typeof(object), typeof(UnhandledExceptionEventArgs));
            if (MethodLookup.TryPatch(
                harmony,
                unhandled,
                prefix: new HarmonyMethod(typeof(CrashAndTelemetryIsolation), nameof(CaptureUnhandledExceptionPrefix)),
                postfix: null,
                logger,
                "CrashGuard: K.KI::A(object, UnhandledExceptionEventArgs) [local crash reports]"))
            {
                patched++;
            }

            // 3. Redirect minidump output directory to onrailed\logs\: K.KI::A(string, string, List<string>)
            MethodInfo writeDump = MethodLookup.FindMethod(
                unrailedPc,
                "K.KI",
                "A",
                isStatic: true,
                returnType: typeof(void),
                typeof(string), typeof(string), typeof(List<string>));
            if (MethodLookup.TryPatch(
                harmony,
                writeDump,
                prefix: new HarmonyMethod(typeof(CrashAndTelemetryIsolation), nameof(RedirectDumpDirectoryPrefix)),
                postfix: null,
                logger,
                "CrashGuard: K.KI::A(string, string, List<string>) [redirect minidumps to onrailed\\logs]"))
            {
                patched++;
            }

            // 4. Suppress /statEvent analytics telemetry: M.Mt::A(string)
            MethodInfo statEvent = MethodLookup.FindMethod(
                unrailedPc,
                "M.Mt",
                "A",
                isStatic: false,
                returnType: typeof(void),
                typeof(string));
            if (MethodLookup.TryPatch(
                harmony,
                statEvent,
                prefix: new HarmonyMethod(typeof(CrashAndTelemetryIsolation), nameof(BlockStatEventPrefix)),
                postfix: null,
                logger,
                "TelemetryGuard: M.Mt::A(string) [suppress /statEvent analytics]"))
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

        private static bool BlockStatEventPrefix(string __0)
        {
            _logger?.Debug("TelemetryGuard: Suppressed /statEvent (" + (__0 ?? string.Empty) + ").");
            return false;
        }
    }
}
