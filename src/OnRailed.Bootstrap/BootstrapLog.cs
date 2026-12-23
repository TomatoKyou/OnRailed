using System;
using System.IO;
using System.Text;

namespace OnRailed.Bootstrap
{
    internal static class BootstrapLog
    {
        private static readonly object Sync = new object();
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        private static string _logPath;

        internal static void Initialize(string gameRoot)
        {
            lock (Sync)
            {
                string logDir = Path.Combine(gameRoot, "onrailed", "logs");
                Directory.CreateDirectory(logDir);
                _logPath = Path.Combine(logDir, "poc.log");

                string header = string.Format(
                    "[{0}] [INFO] [Bootstrap] === OnRailed PoC session started (PID={1}) ==={2}",
                    FormatTimestamp(),
                    System.Diagnostics.Process.GetCurrentProcess().Id,
                    Environment.NewLine);

                using (var fs = new FileStream(_logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
                using (var writer = new StreamWriter(fs, Utf8NoBom))
                {
                    writer.Write(header);
                    writer.Flush();
                }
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

        private static void Write(string level, string source, string message, Exception exception)
        {
            lock (Sync)
            {
                if (string.IsNullOrEmpty(_logPath))
                {
                    return;
                }

                try
                {
                    var sb = new StringBuilder();
                    sb.Append('[')
                      .Append(FormatTimestamp())
                      .Append("] [")
                      .Append(level)
                      .Append("] [")
                      .Append(source ?? "Bootstrap")
                      .Append("] ")
                      .AppendLine(message ?? string.Empty);

                    if (exception != null)
                    {
                        sb.AppendLine(exception.ToString());
                    }

                    using (var fs = new FileStream(_logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    using (var writer = new StreamWriter(fs, Utf8NoBom))
                    {
                        writer.Write(sb.ToString());
                        writer.Flush();
                    }
                }
                catch
                {
                    // Avoid secondary crashes during bootstrap logging.
                }
            }
        }

        private static string FormatTimestamp()
        {
            return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
        }
    }
}
