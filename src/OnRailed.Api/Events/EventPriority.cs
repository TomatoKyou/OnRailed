namespace OnRailed.Api.Events
{
    /// <summary>
    /// Execution order for event handlers. Highest executes first; Monitor executes last for read-only observation.
    /// </summary>
    public enum EventPriority
    {
        Highest = 0,
        High = 1,
        Normal = 2,
        Low = 3,
        Lowest = 4,
        Monitor = 5
    }
}
