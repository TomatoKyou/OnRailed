namespace OnRailed.Api.Localization
{
    /// <summary>
    /// Provides multi-language string resolution integrated with vanilla H.HU and mod assets/lang/*.json files.
    /// Personal translation overrides never trigger multiplayer GameplaySchemaHash disconnects.
    /// </summary>
    public interface ILocalizationService
    {
        /// <summary>
        /// Normalized BCP-47 lowercase locale identifier (e.g. "en", "ja", "de", "zh-cn", "pt-br").
        /// </summary>
        string CurrentLocale { get; }

        /// <summary>
        /// Resolves a localization key using the active locale, falling back to "en", vanilla H.HU, and finally the key itself.
        /// </summary>
        string Get(string key);

        /// <summary>
        /// Resolves a ResourceId localization key (formatted as "namespace:path").
        /// </summary>
        string Get(ResourceId key);

        /// <summary>
        /// Resolves and formats a localized string safely (returns the unformatted template if formatting fails).
        /// </summary>
        string Format(string key, params object[] args);

        /// <summary>
        /// Attempts to look up a localization key in mod or vanilla tables without returning the raw key on miss.
        /// </summary>
        bool TryGet(string key, out string value);

        /// <summary>
        /// Programmatically registers or overrides a translation entry for the specified locale.
        /// </summary>
        void RegisterTranslation(string locale, string key, string value);
    }
}
