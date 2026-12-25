namespace OnRailed.Api.Events
{
    /// <summary>
    /// Execution order for event handlers and modifiers. Highest executes first; Monitor executes last for read-only observation.
    /// </summary>
    public enum EventPriority
    {
        /// <summary>Runs first.</summary>
        Highest = 0,
        /// <summary>Runs before normal priority.</summary>
        High = 1,
        /// <summary>Default execution priority.</summary>
        Normal = 2,
        /// <summary>Runs after normal priority.</summary>
        Low = 3,
        /// <summary>Runs last among mutating handlers.</summary>
        Lowest = 4,
        /// <summary>Read-only observer slot executed after all mutating handlers.</summary>
        Monitor = 5
    }
}
