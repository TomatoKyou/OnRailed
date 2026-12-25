namespace OnRailed.Api
{
    /// <summary>
    /// Severity level for structured log messages.
    /// </summary>
    public enum LogLevel
    {
        /// <summary>Fine-grained diagnostic trace output.</summary>
        Trace = 0,
        /// <summary>Developer debugging output.</summary>
        Debug = 1,
        /// <summary>Standard operational message.</summary>
        Info = 2,
        /// <summary>Recoverable anomaly or deprecation notice.</summary>
        Warn = 3,
        /// <summary>Failure affecting a mod or subsystem.</summary>
        Error = 4,
        /// <summary>Unrecoverable failure halting execution.</summary>
        Fatal = 5
    }
}
