using System;

namespace OnRailed.Api.Config
{
    public interface IConfigEntry
    {
        string Section { get; }
        string Key { get; }
        string Description { get; }
        SyncPolicy SyncPolicy { get; }
        Type ValueType { get; }
        object BoxedValue { get; set; }
        object BoxedDefaultValue { get; }
        void ResetToDefault();
    }

    public interface IConfigEntry<T> : IConfigEntry
    {
        T DefaultValue { get; }
        T Value { get; set; }
        event EventHandler<T> ValueChanged;
    }
}
