namespace OnRailed.Api.Config
{
    /// <summary>
    /// Synchronization policy controlling whether a configuration entry is enforced across multiplayer peers.
    /// </summary>
    public enum SyncPolicy
    {
        /// <summary>Local client preference; never synchronized from the host.</summary>
        LocalOnly = 0,
        /// <summary>Authoritative host value overlaid in memory on clients without overwriting local disk config.</summary>
        HostEnforced = 1
    }
}
