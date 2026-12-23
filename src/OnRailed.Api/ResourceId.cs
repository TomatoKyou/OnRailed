using System;
using System.Text.RegularExpressions;

namespace OnRailed.Api
{
    public struct ResourceId : IEquatable<ResourceId>, IComparable<ResourceId>
    {
        private static readonly Regex NamespacePattern = new Regex("^[a-z][a-z0-9_]*$", RegexOptions.Compiled);
        private static readonly Regex PathPattern = new Regex("^[a-z0-9_/]+$", RegexOptions.Compiled);

        public string Namespace { get; }
        public string Path { get; }

        public ResourceId(string @namespace, string path)
        {
            Namespace = ValidateNamespace(@namespace);
            Path = ValidatePath(path);
        }

        public static ResourceId Parse(string fullId)
        {
            if (string.IsNullOrEmpty(fullId))
            {
                throw new ArgumentException("ResourceId string cannot be null or empty.", nameof(fullId));
            }

            int colonIndex = fullId.IndexOf(':');
            if (colonIndex <= 0 || colonIndex == fullId.Length - 1 || fullId.IndexOf(':', colonIndex + 1) >= 0)
            {
                throw new FormatException("Invalid ResourceId format (expected 'namespace:path'): " + fullId);
            }

            return new ResourceId(fullId.Substring(0, colonIndex), fullId.Substring(colonIndex + 1));
        }

        public bool Equals(ResourceId other)
        {
            return string.Equals(Namespace, other.Namespace, StringComparison.Ordinal) &&
                   string.Equals(Path, other.Path, StringComparison.Ordinal);
        }

        public override bool Equals(object obj)
        {
            return obj is ResourceId other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = Namespace != null ? StringComparer.Ordinal.GetHashCode(Namespace) : 0;
                int pathHash = Path != null ? StringComparer.Ordinal.GetHashCode(Path) : 0;
                return (hash * 397) ^ pathHash;
            }
        }

        public int CompareTo(ResourceId other)
        {
            int ns = string.CompareOrdinal(Namespace, other.Namespace);
            return ns != 0 ? ns : string.CompareOrdinal(Path, other.Path);
        }

        public override string ToString()
        {
            return Namespace + ":" + Path;
        }

        public static bool operator ==(ResourceId left, ResourceId right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(ResourceId left, ResourceId right)
        {
            return !left.Equals(right);
        }

        private static string ValidateNamespace(string value)
        {
            if (string.IsNullOrEmpty(value) || !NamespacePattern.IsMatch(value))
            {
                throw new ArgumentException("Invalid ResourceId namespace: " + value, nameof(value));
            }
            return value;
        }

        private static string ValidatePath(string value)
        {
            if (string.IsNullOrEmpty(value) || !PathPattern.IsMatch(value))
            {
                throw new ArgumentException("Invalid ResourceId path: " + value, nameof(value));
            }
            return value;
        }
    }
}
