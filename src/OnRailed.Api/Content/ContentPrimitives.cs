using System;
using System.Globalization;

namespace OnRailed.Api.Content
{
    public readonly struct Float2 : IEquatable<Float2>
    {
        public float X { get; }
        public float Y { get; }

        public Float2(float x, float y)
        {
            if (float.IsNaN(x) || float.IsInfinity(x))
            {
                throw new ArgumentOutOfRangeException(nameof(x), "Float2.X must be finite.");
            }
            if (float.IsNaN(y) || float.IsInfinity(y))
            {
                throw new ArgumentOutOfRangeException(nameof(y), "Float2.Y must be finite.");
            }

            X = x;
            Y = y;
        }

        public bool Equals(Float2 other) => X.Equals(other.X) && Y.Equals(other.Y);

        public override bool Equals(object obj) => obj is Float2 other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return (X.GetHashCode() * 397) ^ Y.GetHashCode();
            }
        }

        public override string ToString() =>
            "(" + X.ToString("R", CultureInfo.InvariantCulture) + ", " + Y.ToString("R", CultureInfo.InvariantCulture) + ")";
    }

    public enum SyncedPropertyValueKind
    {
        Bool = 1,
        Int32 = 2,
        UInt32 = 3,
        Int64 = 4,
        Single = 5,
        Double = 6
    }

    public readonly struct SyncedPropertySpec : IEquatable<SyncedPropertySpec>
    {
        public string Key { get; }
        public SyncedPropertyValueKind Kind { get; }

        public SyncedPropertySpec(string key, SyncedPropertyValueKind kind)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("Synced property key must be non-empty.", nameof(key));
            }
            if (!Enum.IsDefined(typeof(SyncedPropertyValueKind), kind))
            {
                throw new ArgumentOutOfRangeException(nameof(kind), "Invalid SyncedPropertyValueKind.");
            }

            Key = key.Trim();
            Kind = kind;
        }

        public static SyncedPropertyValueKind ResolveKind<T>() where T : struct
        {
            Type t = typeof(T);
            if (t == typeof(bool)) return SyncedPropertyValueKind.Bool;
            if (t == typeof(int)) return SyncedPropertyValueKind.Int32;
            if (t == typeof(uint)) return SyncedPropertyValueKind.UInt32;
            if (t == typeof(long)) return SyncedPropertyValueKind.Int64;
            if (t == typeof(float)) return SyncedPropertyValueKind.Single;
            if (t == typeof(double)) return SyncedPropertyValueKind.Double;

            throw new NotSupportedException(
                "Type '" + t.FullName + "' is not supported for synced replication properties. " +
                "Supported types: bool, int, uint, long, float, double.");
        }

        public bool Equals(SyncedPropertySpec other) =>
            string.Equals(Key, other.Key, StringComparison.Ordinal) && Kind == other.Kind;

        public override bool Equals(object obj) => obj is SyncedPropertySpec other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return ((Key != null ? StringComparer.Ordinal.GetHashCode(Key) : 0) * 397) ^ (int)Kind;
            }
        }
    }

    public interface ISyncedProperty<T> where T : struct
    {
        string Key { get; }
        T Value { get; set; }
        T DefaultValue { get; }
    }
}
