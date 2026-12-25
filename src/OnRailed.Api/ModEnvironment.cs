namespace OnRailed.Api
{
    /// <summary>
    /// Multiplayer deployment scope declared by <c>onrailed.mod.json</c>.
    /// </summary>
    public enum ModEnvironment
    {
        /// <summary>Required on both host and clients; may register gameplay content, modifiers, and upgrades.</summary>
        Both = 0,
        /// <summary>Client-side presentation and UI only; excluded from lobby isolation and schema hashes.</summary>
        Client = 1,
        /// <summary>Host-authoritative rule adjustments within vanilla schemas; triggers lobby isolation.</summary>
        Host = 2
    }
}
