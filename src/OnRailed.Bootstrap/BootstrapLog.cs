using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OnRailed.Bootstrap
{
    internal static class BootstrapLog
    {
        private static readonly object Sync = new object();
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        private static readonly List<string> Buffer = new List<string>();
        private static string _fallbackPath;
        private static bool _handedOff;
        private static Action<string, string, string, Exception> _sink;

        internal static void Initialize(string gameRoot)
        {
            lock (Sync)
            {
                string logDir = Path.Combine(gameRoot, "onrailed", "logs");
                Directory.CreateDirectory(logDir);
                _fallbackPath = Path.Combine(logDir, "bootstrap-fallback.log");
                Buffer.Clear();
                _handedOff = false;

                Buffer.Add(FormatLine(
                    "INFO",
                    "Bootstrap",
                    "=== OnRailed session started (PID=" + System.Diagnostics.Process.GetCurrentProcess().Id + ") ===",
                    null));
            }
        }

        internal static string[] DrainBufferedLines()
        {
            lock (Sync)
            {
                string[] lines = Buffer.ToArray();
                Buffer.Clear();
                _handedOff = true;
                return lines;
            }
        }

        internal static void AttachSink(Action<string, string, string, Exception> sink)
        {
            lock (Sync)
            {
                _sink = sink;
                _handedOff = true;
            }
        }

        internal static void Info(string message)
        {
            Write("INFO", "Bootstrap", message, null);
        }

        internal static void Info(string source, string message)
        {
            Write("INFO", source, message, null);
        }

        internal static void Warn(string source, string message)
        {
            Write("WARN", source, message, null);
        }

        internal static void Error(string message, Exception exception = null)
        {
            Write("ERROR", "Bootstrap", message, exception);
        }

        internal static void Error(string source, string message, Exception exception = null)
        {
            Write("ERROR", source, message, exception);
        }

        internal static void FlushFallback(Exception fatalException)
        {
            lock (Sync)
            {
                if (string.IsNullOrEmpty(_fallbackPath))
                {
                    return;
                }

                try
                {
                    var sb = new StringBuilder();
                    for (int i = 0; i < Buffer.Count; i++)
                    {
                        sb.AppendLine(Buffer[i]);
                    }
                    if (fatalException != null)
                    {
                        sb.AppendLine(FormatLine("FATAL", "Bootstrap", "Runtime handoff failed.", fatalException));
                    }
                    File.WriteAllText(_fallbackPath, sb.ToString(), Utf8NoBom);
                }
                catch
                {
                }
            }
        }

        private static void Write(string level, string source, string message, Exception exception)
        {
            Action<string, string, string, Exception> activeSink;
            lock (Sync)
            {
                if (!_handedOff)
                {
                    Buffer.Add(FormatLine(level, source, message, exception));
                    return;
                }
                activeSink = _sink;
            }

            if (activeSink != null)
            {
                try
                {
                    activeSink(level, source ?? "Bootstrap", message ?? string.Empty, exception);
                    return;
                }
                catch
                {
                }
            }

            string line = FormatLine(level, source, message, exception);
            lock (Sync)
            {
                if (!string.IsNullOrEmpty(_fallbackPath))
                {
                    try
                    {
                        using (var fs = new FileStream(_fallbackPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                        using (var writer = new StreamWriter(fs, Utf8NoBom))
                        {
                            writer.WriteLine(line);
                            writer.Flush();
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static string FormatLine(string level, string source, string message, Exception exception)
        {
            string line = string.Format(
                "[{0}] [{1}] [T{2}] [{3}] {4}",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                level,
                System.Threading.Thread.CurrentThread.ManagedThreadId,
                source ?? "Bootstrap",
                message ?? string.Empty);

            if (exception != null)
            {
                line += Environment.NewLine + exception;
            }

            return line;
        }
    }
}
