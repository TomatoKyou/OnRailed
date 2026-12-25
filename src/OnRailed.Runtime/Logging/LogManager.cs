using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using OnRailed.Api;

namespace OnRailed.Runtime.Logging
{
    public sealed class LogManager : IDisposable
    {
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        private readonly object _sync = new object();
        private readonly string _logsDir;
        private readonly string _latestLogPath;
        private readonly LogLevel _minLevel;
        private StreamWriter _writer;

        public string LogsDirectory => _logsDir;
        public string LatestLogPath => _latestLogPath;
        public LogLevel MinLevel => _minLevel;

        private LogManager(string logsDir, string latestLogPath, LogLevel minLevel)
        {
            _logsDir = logsDir;
            _latestLogPath = latestLogPath;
            _minLevel = minLevel;
            OpenWriterLocked();
        }

        private static string ResolveLatestLogFileName()
        {
            try
            {
                string raw = Environment.GetEnvironmentVariable("ONRAILED_LOOPBACK");
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    var sb = new StringBuilder(raw.Length);
                    for (int i = 0; i < raw.Length; i++)
                    {
                        char c = raw[i];
                        if (char.IsLetterOrDigit(c) || c == '_' || c == '-')
                        {
                            sb.Append(char.ToLowerInvariant(c));
                        }
                    }
                    if (sb.Length > 0)
                    {
                        return "latest-loopback-" + sb.ToString() + ".log";
                    }
                }
            }
            catch { }
            return "latest.log";
        }

        public static LogManager Initialize(
            string gameRoot,
            LogLevel minLevel,
            int maxArchivedLogs,
            IEnumerable<string> earlyBootstrapLines)
        {
            string logsDir = Path.Combine(gameRoot, "onrailed", "logs");
            Directory.CreateDirectory(logsDir);

            string logFileName = ResolveLatestLogFileName();
            string latestPath = Path.Combine(logsDir, logFileName);
            RotateExistingLog(logsDir, latestPath, maxArchivedLogs);

            var manager = new LogManager(logsDir, latestPath, minLevel);

            var sb = new StringBuilder();
            if (earlyBootstrapLines != null)
            {
                foreach (string line in earlyBootstrapLines)
                {
                    if (!string.IsNullOrEmpty(line))
                    {
                        sb.AppendLine(line);
                    }
                }
            }

            manager.AppendRaw(sb.ToString());
            return manager;
        }

        public IModLogger CreateLogger(string source)
        {
            return new ScopedLogger(this, string.IsNullOrEmpty(source) ? "Runtime" : source);
        }

        public string WriteCrashReport(
            string context,
            object exceptionObject,
            string gameBuildId,
            string frameworkVersion,
            IReadOnlyList<ModMetadata> activeMods)
        {
            return WriteCrashReport(context, exceptionObject, gameBuildId, frameworkVersion, activeMods, null, null, null);
        }

        public string WriteCrashReport(
            string context,
            object exceptionObject,
            string gameBuildId,
            string frameworkVersion,
            IReadOnlyList<ModMetadata> activeMods,
            string lowLevelBanner,
            IReadOnlyList<string> activeScopedPatches,
            IReadOnlyList<string> suspectedModAssemblies)
        {
            string crashPath = null;
            lock (_sync)
            {
                try
                {
                    Directory.CreateDirectory(_logsDir);
                    string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
                    crashPath = Path.Combine(_logsDir, "crash-" + stamp + ".log");
                    int suffix = 1;
                    while (File.Exists(crashPath))
                    {
                        crashPath = Path.Combine(_logsDir, "crash-" + stamp + "-" + suffix + ".log");
                        suffix++;
                    }

                    int pid;
                    using (Process proc = Process.GetCurrentProcess())
                    {
                        pid = proc.Id;
                    }

                    var sb = new StringBuilder();
                    sb.AppendLine("=== OnRailed Local Crash Report ===");
                    if (!string.IsNullOrEmpty(lowLevelBanner))
                    {
                        sb.AppendLine(lowLevelBanner);
                    }
                    sb.AppendLine("Timestamp: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"));
                    sb.AppendLine("Context: " + (context ?? "<unknown>"));
                    sb.AppendLine("OnRailed Version: " + (frameworkVersion ?? "<unknown>"));
                    sb.AppendLine("Game BuildID: " + (gameBuildId ?? "<unknown>"));
                    sb.AppendLine("CLR Version: " + Environment.Version + " (x64=" + Environment.Is64BitProcess + ")");
                    sb.AppendLine("PID: " + pid);
                    sb.AppendLine();
                    sb.AppendLine("Active Mods (" + (activeMods != null ? activeMods.Count : 0) + "):");
                    if (activeMods != null && activeMods.Count > 0)
                    {
                        for (int i = 0; i < activeMods.Count; i++)
                        {
                            ModMetadata mod = activeMods[i];
                            sb.AppendLine(
                                "  - " + mod.Id + " v" + mod.Version +
                                " (" + mod.Environment + (mod.UsesLowLevelApi ? ", LowLevel" : string.Empty) + ")");
                        }
                    }
                    else
                    {
                        sb.AppendLine("  (none)");
                    }

                    if (activeScopedPatches != null && activeScopedPatches.Count > 0)
                    {
                        sb.AppendLine();
                        sb.AppendLine("Scoped Low-Level Harmony Patches (" + activeScopedPatches.Count + "):");
                        for (int i = 0; i < activeScopedPatches.Count; i++)
                        {
                            sb.AppendLine("  - " + activeScopedPatches[i]);
                        }
                    }

                    if (suspectedModAssemblies != null && suspectedModAssemblies.Count > 0)
                    {
                        sb.AppendLine();
                        sb.AppendLine("Suspected Mod Assemblies in Exception (" + suspectedModAssemblies.Count + "):");
                        for (int i = 0; i < suspectedModAssemblies.Count; i++)
                        {
                            sb.AppendLine("  - " + suspectedModAssemblies[i]);
                        }
                    }

                    sb.AppendLine();
                    sb.AppendLine("Exception:");
                    sb.AppendLine(exceptionObject != null ? exceptionObject.ToString() : "<null>");

                    File.WriteAllText(crashPath, sb.ToString(), Utf8NoBom);
                }
                catch
                {
                    // Never throw out of crash reporting.
                }
            }

            Write(
                LogLevel.Fatal,
                "CrashGuard",
                "Crash report saved locally: " + (crashPath ?? "<failed>") + " (" + context + ")",
                exceptionObject as Exception);
            return crashPath;
        }

        public void Write(LogLevel level, string source, string message, Exception exception)
        {
            if (level < _minLevel)
            {
                return;
            }

            var sb = new StringBuilder();
            sb.Append('[')
              .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
              .Append("] [")
              .Append(level.ToString().ToUpperInvariant())
              .Append("] [T")
              .Append(Thread.CurrentThread.ManagedThreadId)
              .Append("] [")
              .Append(source)
              .Append("] ")
              .AppendLine(message ?? string.Empty);

            if (exception != null)
            {
                sb.AppendLine(exception.ToString());
            }

            AppendRaw(sb.ToString());
        }

        public void FlushAndClose()
        {
            lock (_sync)
            {
                if (_writer != null)
                {
                    try
                    {
                        _writer.Flush();
                        _writer.Dispose();
                    }
                    catch
                    {
                    }
                    _writer = null;
                }
            }
        }

        public void Dispose()
        {
            FlushAndClose();
        }

        private void OpenWriterLocked()
        {
            try
            {
                var fs = new FileStream(_latestLogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                _writer = new StreamWriter(fs, Utf8NoBom) { AutoFlush = true };
            }
            catch
            {
                _writer = null;
            }
        }

        private void AppendRaw(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            lock (_sync)
            {
                try
                {
                    if (_writer == null)
                    {
                        OpenWriterLocked();
                    }

                    if (_writer != null)
                    {
                        _writer.Write(text);
                    }
                }
                catch
                {
                    try
                    {
                        _writer?.Dispose();
                    }
                    catch
                    {
                    }
                    _writer = null;
                }
            }
        }

        private static void RotateExistingLog(string logsDir, string latestPath, int maxArchivedLogs)
        {
            try
            {
                if (File.Exists(latestPath))
                {
                    var info = new FileInfo(latestPath);
                    if (info.Length > 0)
                    {
                        string stamp = info.LastWriteTime.ToString("yyyyMMdd-HHmmss");
                        string archivePath = Path.Combine(logsDir, "session-" + stamp + ".log");
                        int suffix = 1;
                        while (File.Exists(archivePath))
                        {
                            archivePath = Path.Combine(logsDir, "session-" + stamp + "-" + suffix + ".log");
                            suffix++;
                        }
                        File.Move(latestPath, archivePath);
                    }
                    else
                    {
                        File.Delete(latestPath);
                    }
                }

                using (var fs = new FileStream(latestPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
                {
                }

                if (maxArchivedLogs >= 0)
                {
                    PruneOldFiles(logsDir, "session-*.log", maxArchivedLogs);
                    PruneOldFiles(logsDir, "*.dmp", maxArchivedLogs);
                }
            }
            catch
            {
            }
        }

        private static void PruneOldFiles(string dir, string pattern, int keepCount)
        {
            string[] files = Directory.GetFiles(dir, pattern);
            if (files.Length <= keepCount)
            {
                return;
            }

            Array.Sort(files, (a, b) => File.GetLastWriteTimeUtc(a).CompareTo(File.GetLastWriteTimeUtc(b)));
            int toDelete = files.Length - keepCount;
            for (int i = 0; i < toDelete; i++)
            {
                try
                {
                    File.Delete(files[i]);
                }
                catch
                {
                }
            }
        }

        private sealed class ScopedLogger : IModLogger
        {
            private readonly LogManager _manager;
            private readonly string _source;

            public ScopedLogger(LogManager manager, string source)
            {
                _manager = manager;
                _source = source;
            }

            public bool IsEnabled(LogLevel level) => level >= _manager.MinLevel;
            public void Trace(string message) => _manager.Write(LogLevel.Trace, _source, message, null);
            public void Debug(string message) => _manager.Write(LogLevel.Debug, _source, message, null);
            public void Info(string message) => _manager.Write(LogLevel.Info, _source, message, null);
            public void Warn(string message) => _manager.Write(LogLevel.Warn, _source, message, null);
            public void Error(string message, Exception exception = null) => _manager.Write(LogLevel.Error, _source, message, exception);
            public void Fatal(string message, Exception exception = null) => _manager.Write(LogLevel.Fatal, _source, message, exception);
        }
    }
}
