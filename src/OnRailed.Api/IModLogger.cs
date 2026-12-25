using System;

namespace OnRailed.Api
{
    /// <summary>
    /// Structured logger scoped to a mod or framework subsystem.
    /// </summary>
    public interface IModLogger
    {
        /// <summary>Returns whether messages at <paramref name="level"/> are currently emitted.</summary>
        bool IsEnabled(LogLevel level);

        /// <summary>Writes a verbose trace message.</summary>
        void Trace(string message);

        /// <summary>Writes a debug diagnostic message.</summary>
        void Debug(string message);

        /// <summary>Writes an informational message.</summary>
        void Info(string message);

        /// <summary>Writes a warning message.</summary>
        void Warn(string message);

        /// <summary>Writes an error message with optional exception details.</summary>
        void Error(string message, Exception exception = null);

        /// <summary>Writes a fatal error message with optional exception details.</summary>
        void Fatal(string message, Exception exception = null);
    }
}
