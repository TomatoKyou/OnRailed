using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace OnRailed.Runtime.Versioning
{
    public sealed class SemVersion : IEquatable<SemVersion>, IComparable<SemVersion>
    {
        private static readonly Regex SemVerPattern = new Regex(
            @"^(?<major>0|[1-9]\d*)(?:\.(?<minor>0|[1-9]\d*)(?:\.(?<patch>0|[1-9]\d*))?)?(?:-(?<pre>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+(?<build>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$",
            RegexOptions.Compiled);

        private static readonly Regex NumericIdPattern = new Regex(@"^\d+$", RegexOptions.Compiled);

        public int Major { get; }
        public int Minor { get; }
        public int Patch { get; }
        public string Prerelease { get; }
        public string BuildMetadata { get; }

        public bool IsPrerelease => !string.IsNullOrEmpty(Prerelease);

        public SemVersion(int major, int minor, int patch, string prerelease = null, string buildMetadata = null)
        {
            if (major < 0) throw new ArgumentOutOfRangeException(nameof(major));
            if (minor < 0) throw new ArgumentOutOfRangeException(nameof(minor));
            if (patch < 0) throw new ArgumentOutOfRangeException(nameof(patch));

            Major = major;
            Minor = minor;
            Patch = patch;
            Prerelease = string.IsNullOrEmpty(prerelease) ? null : prerelease;
            BuildMetadata = string.IsNullOrEmpty(buildMetadata) ? null : buildMetadata;
        }

        public static SemVersion Parse(string text)
        {
            if (!TryParse(text, out SemVersion version))
            {
                throw new FormatException("Invalid SemVer string: '" + text + "'.");
            }
            return version;
        }

        public static bool TryParse(string text, out SemVersion version)
        {
            return TryParse(text, out version, allowPartial: true);
        }

        public static bool TryParse(string text, out SemVersion version, bool allowPartial)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string trimmed = text.Trim();
            Match match = SemVerPattern.Match(trimmed);
            if (!match.Success)
            {
                return false;
            }

            if (!allowPartial && (!match.Groups["minor"].Success || !match.Groups["patch"].Success))
            {
                return false;
            }

            if (!int.TryParse(match.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int major))
            {
                return false;
            }

            int minor = 0;
            if (match.Groups["minor"].Success &&
                !int.TryParse(match.Groups["minor"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out minor))
            {
                return false;
            }

            int patch = 0;
            if (match.Groups["patch"].Success &&
                !int.TryParse(match.Groups["patch"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out patch))
            {
                return false;
            }

            string pre = match.Groups["pre"].Success ? match.Groups["pre"].Value : null;
            if (pre != null)
            {
                string[] ids = pre.Split('.');
                for (int i = 0; i < ids.Length; i++)
                {
                    if (ids[i].Length == 0)
                    {
                        return false;
                    }
                    if (ids[i].Length > 1 && ids[i][0] == '0' && NumericIdPattern.IsMatch(ids[i]))
                    {
                        return false;
                    }
                }
            }

            string build = match.Groups["build"].Success ? match.Groups["build"].Value : null;
            version = new SemVersion(major, minor, patch, pre, build);
            return true;
        }

        public int CompareTo(SemVersion other)
        {
            if (ReferenceEquals(other, null))
            {
                return 1;
            }

            int cmp = Major.CompareTo(other.Major);
            if (cmp != 0) return cmp;

            cmp = Minor.CompareTo(other.Minor);
            if (cmp != 0) return cmp;

            cmp = Patch.CompareTo(other.Patch);
            if (cmp != 0) return cmp;

            if (!IsPrerelease && !other.IsPrerelease) return 0;
            if (!IsPrerelease) return 1;
            if (!other.IsPrerelease) return -1;

            string[] leftIds = Prerelease.Split('.');
            string[] rightIds = other.Prerelease.Split('.');
            int minLen = Math.Min(leftIds.Length, rightIds.Length);

            for (int i = 0; i < minLen; i++)
            {
                string l = leftIds[i];
                string r = rightIds[i];
                if (string.Equals(l, r, StringComparison.Ordinal))
                {
                    continue;
                }

                bool lNum = NumericIdPattern.IsMatch(l);
                bool rNum = NumericIdPattern.IsMatch(r);

                if (lNum && rNum)
                {
                    if (l.Length != r.Length)
                    {
                        return l.Length.CompareTo(r.Length);
                    }
                    return string.CompareOrdinal(l, r);
                }

                if (lNum) return -1;
                if (rNum) return 1;

                return string.CompareOrdinal(l, r);
            }

            return leftIds.Length.CompareTo(rightIds.Length);
        }

        public bool Equals(SemVersion other)
        {
            return !ReferenceEquals(other, null) && CompareTo(other) == 0;
        }

        public override bool Equals(object obj)
        {
            return Equals(obj as SemVersion);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = Major;
                hash = (hash * 397) ^ Minor;
                hash = (hash * 397) ^ Patch;
                hash = (hash * 397) ^ (Prerelease != null ? StringComparer.Ordinal.GetHashCode(Prerelease) : 0);
                return hash;
            }
        }

        public override string ToString()
        {
            string core = string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}", Major, Minor, Patch);
            if (Prerelease != null)
            {
                core += "-" + Prerelease;
            }
            if (BuildMetadata != null)
            {
                core += "+" + BuildMetadata;
            }
            return core;
        }

        public static bool operator ==(SemVersion left, SemVersion right)
        {
            if (ReferenceEquals(left, null)) return ReferenceEquals(right, null);
            return left.Equals(right);
        }

        public static bool operator !=(SemVersion left, SemVersion right) => !(left == right);
        public static bool operator <(SemVersion left, SemVersion right) => Compare(left, right) < 0;
        public static bool operator <=(SemVersion left, SemVersion right) => Compare(left, right) <= 0;
        public static bool operator >(SemVersion left, SemVersion right) => Compare(left, right) > 0;
        public static bool operator >=(SemVersion left, SemVersion right) => Compare(left, right) >= 0;

        private static int Compare(SemVersion left, SemVersion right)
        {
            if (ReferenceEquals(left, null)) return ReferenceEquals(right, null) ? 0 : -1;
            return left.CompareTo(right);
        }
    }
}
