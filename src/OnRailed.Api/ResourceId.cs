using System;
using System.Text.RegularExpressions;

namespace OnRailed.Api
{
    /// <summary>
    /// Immutable namespaced resource identifier formatted as <c>namespace:path</c> (lowercase alphanumeric, underscore, and slash).
    /// </summary>
    public struct ResourceId : IEquatable<ResourceId>, IComparable<ResourceId>
    {
        private static readonly Regex NamespacePattern = new Regex("^[a-z][a-z0-9_]*$", RegexOptions.Compiled);
        private static readonly Regex PathPattern = new Regex("^[a-z0-9_]+(?:/[a-z0-9_]+)*$", RegexOptions.Compiled);

        /// <summary>Gets the namespace component (mod ID, <c>unrailed</c>, or <c>onrailed</c>).</summary>
        public string Namespace { get; }

        /// <summary>Gets the normalized slash-separated path component.</summary>
        public string Path { get; }

        /// <summary>Gets whether both namespace and path are non-empty and valid.</summary>
        public bool IsValid => !string.IsNullOrEmpty(Namespace) && !string.IsNullOrEmpty(Path);

        /// <summary>Initializes a new <see cref="ResourceId"/> after validating namespace and path.</summary>
        /// <param name="namespace">Lowercase namespace identifier.</param>
        /// <param name="path">Lowercase slash-separated path.</param>
        public ResourceId(string @namespace, string path)
        {
            Namespace = ValidateNamespace(@namespace);
            Path = ValidatePath(path);
        }

        /// <summary>Attempts to parse a <c>namespace:path</c> string without throwing.</summary>
        /// <param name="fullId">Candidate resource ID string.</param>
        /// <param name="result">Receives the parsed <see cref="ResourceId"/> on success.</param>
        /// <returns><c>true</c> if valid.</returns>
        public static bool TryParse(string fullId, out ResourceId result)
        {
            result = default(ResourceId);
            if (string.IsNullOrEmpty(fullId))
            {
                return false;
            }

            int colonIndex = fullId.IndexOf(':');
            if (colonIndex <= 0 || colonIndex == fullId.Length - 1 || fullId.IndexOf(':', colonIndex + 1) >= 0)
            {
                return false;
            }

            string ns = fullId.Substring(0, colonIndex);
            string path = fullId.Substring(colonIndex + 1);
            if (!NamespacePattern.IsMatch(ns) || !PathPattern.IsMatch(path))
            {
                return false;
            }

            result = new ResourceId(ns, path);
            return true;
        }

        /// <summary>Parses a <c>namespace:path</c> string, throwing on invalid input.</summary>
        /// <param name="fullId">Resource ID string.</param>
        /// <returns>The parsed <see cref="ResourceId"/>.</returns>
        public static ResourceId Parse(string fullId)
        {
            if (string.IsNullOrEmpty(fullId))
            {
                throw new ArgumentException("ResourceId string cannot be null or empty.", nameof(fullId));
            }

            if (!TryParse(fullId, out ResourceId parsed))
            {
                throw new FormatException("Invalid ResourceId format (expected 'namespace:path' with no leading/trailing/empty slashes): " + fullId);
            }

            return parsed;
        }

        /// <inheritdoc />
        public bool Equals(ResourceId other)
        {
            return string.Equals(Namespace, other.Namespace, StringComparison.Ordinal) &&
                   string.Equals(Path, other.Path, StringComparison.Ordinal);
        }

        /// <inheritdoc />
        public override bool Equals(object obj)
        {
            return obj is ResourceId other && Equals(other);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                int hash = Namespace != null ? StringComparer.Ordinal.GetHashCode(Namespace) : 0;
                int pathHash = Path != null ? StringComparer.Ordinal.GetHashCode(Path) : 0;
                return (hash * 397) ^ pathHash;
            }
        }

        /// <inheritdoc />
        public int CompareTo(ResourceId other)
        {
            int ns = string.CompareOrdinal(Namespace, other.Namespace);
            return ns != 0 ? ns : string.CompareOrdinal(Path, other.Path);
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return IsValid ? Namespace + ":" + Path : string.Empty;
        }

        /// <summary>Tests Ordinal equality between two resource IDs.</summary>
        public static bool operator ==(ResourceId left, ResourceId right)
        {
            return left.Equals(right);
        }

        /// <summary>Tests Ordinal inequality between two resource IDs.</summary>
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
