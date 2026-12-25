namespace OnRailed.Api
{
    /// <summary>
    /// Entrypoint contract implemented by OnRailed mods referenced in <c>onrailed.mod.json</c>.
    /// </summary>
    public interface IModEntrypoint
    {
        /// <summary>Called once during startup to register content, modifiers, upgrades, configs, and event handlers.</summary>
        /// <param name="context">Mod initialization context.</param>
        void OnInitialize(IModContext context);

        /// <summary>Called after all mods initialize and registries are frozen for cross-mod integration.</summary>
        /// <param name="context">Post-initialization context.</param>
        void OnPostInitialize(IModPostContext context);

        /// <summary>Called on process shutdown or rollback to release mod resources.</summary>
        void OnShutdown();
    }
}
