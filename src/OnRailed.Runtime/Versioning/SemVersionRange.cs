using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace OnRailed.Runtime.Versioning
{
    public sealed class SemVersionRange
    {
        private static readonly Regex OperatorSpacePattern = new Regex(@"(>=|<=|>|<|=|\^|~)\s+", RegexOptions.Compiled);
        private static readonly Regex HyphenRangePattern = new Regex(@"^(\S+)\s+-\s+(\S+)$", RegexOptions.Compiled);

        private readonly List<List<Comparator>> _orClauses;
        public string Raw { get; }

        private SemVersionRange(string raw, List<List<Comparator>> orClauses)
        {
            Raw = raw ?? "*";
            _orClauses = orClauses;
        }

        public static SemVersionRange Any { get; } = new SemVersionRange("*", new List<List<Comparator>>());

        public static SemVersionRange Parse(string rangeText)
        {
            if (!TryParse(rangeText, out SemVersionRange range))
            {
                throw new FormatException("Invalid SemVer range: '" + rangeText + "'.");
            }
            return range;
        }

        public static bool TryParse(string rangeText, out SemVersionRange range)
        {
            return TryParse(rangeText, out range, allowEmptyAsAny: true);
        }

        public static bool TryParse(string rangeText, out SemVersionRange range, bool allowEmptyAsAny)
        {
            range = null;
            if (string.IsNullOrWhiteSpace(rangeText))
            {
                if (!allowEmptyAsAny)
                {
                    return false;
                }
                range = Any;
                return true;
            }

            string trimmed = rangeText.Trim();
            if (trimmed == "*")
            {
                range = Any;
                return true;
            }

            string[] orParts = trimmed.Split(new[] { "||" }, StringSplitOptions.None);
            var orClauses = new List<List<Comparator>>(orParts.Length);

            for (int i = 0; i < orParts.Length; i++)
            {
                string part = orParts[i].Trim();
                if (part.Length == 0)
                {
                    return false;
                }

                // Normalize spaces after operators (e.g. ">= 1.0.0" -> ">=1.0.0")
                part = OperatorSpacePattern.Replace(part, "$1");

                // Support simple hyphen ranges ("1.0.0 - 2.0.0" -> ">=1.0.0 <=2.0.0")
                Match hyphenMatch = HyphenRangePattern.Match(part);
                if (hyphenMatch.Success)
                {
                    string low = hyphenMatch.Groups[1].Value;
                    string high = hyphenMatch.Groups[2].Value;
                    if (!SemVersion.TryParse(low, out _) || !SemVersion.TryParse(high, out _))
                    {
                        return false;
                    }
                    part = ">=" + low + " <=" + high;
                }

                string[] tokens = part.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                var comparators = new List<Comparator>();

                for (int j = 0; j < tokens.Length; j++)
                {
                    if (!ParseTokenInto(tokens[j], comparators))
                    {
                        return false;
                    }
                }

                orClauses.Add(comparators);
            }

            range = new SemVersionRange(trimmed, orClauses);
            return true;
        }

        public bool IsSatisfiedBy(SemVersion version)
        {
            if (version == null)
            {
                return false;
            }

            if (_orClauses.Count == 0)
            {
                return true;
            }

            for (int i = 0; i < _orClauses.Count; i++)
            {
                List<Comparator> andSet = _orClauses[i];
                if (version.IsPrerelease && andSet.Count > 0)
                {
                    bool allowsPrereleaseForTuple = false;
                    for (int j = 0; j < andSet.Count; j++)
                    {
                        SemVersion v = andSet[j].Version;
                        if (v.IsPrerelease &&
                            v.Major == version.Major &&
                            v.Minor == version.Minor &&
                            v.Patch == version.Patch)
                        {
                            allowsPrereleaseForTuple = true;
                            break;
                        }
                    }

                    if (!allowsPrereleaseForTuple)
                    {
                        continue;
                    }
                }

                bool allMatch = true;
                for (int j = 0; j < andSet.Count; j++)
                {
                    if (!andSet[j].Matches(version))
                    {
                        allMatch = false;
                        break;
                    }
                }

                if (allMatch)
                {
                    return true;
                }
            }

            return false;
        }

        public override string ToString()
        {
            return Raw;
        }

        private static bool ParseTokenInto(string token, List<Comparator> target)
        {
            if (IsWildcardPart(token))
            {
                return true;
            }

            if (token.StartsWith(">=", StringComparison.Ordinal))
            {
                return AddSimple(token.Substring(2), CompareOp.GreaterOrEqual, target);
            }
            if (token.StartsWith("<=", StringComparison.Ordinal))
            {
                return AddSimple(token.Substring(2), CompareOp.LessOrEqual, target);
            }
            if (token.StartsWith(">", StringComparison.Ordinal))
            {
                return AddSimple(token.Substring(1), CompareOp.Greater, target);
            }
            if (token.StartsWith("<", StringComparison.Ordinal))
            {
                return AddSimple(token.Substring(1), CompareOp.Less, target);
            }
            if (token.StartsWith("=", StringComparison.Ordinal))
            {
                return AddSimple(token.Substring(1), CompareOp.Equal, target);
            }
            if (token.StartsWith("^", StringComparison.Ordinal))
            {
                return AddCaret(token.Substring(1), target);
            }
            if (token.StartsWith("~", StringComparison.Ordinal))
            {
                return AddTilde(token.Substring(1), target);
            }

            if (IsWildcardToken(token))
            {
                return AddWildcard(token, target);
            }

            return AddSimple(token, CompareOp.Equal, target);
        }

        private static bool AddSimple(string versionText, CompareOp op, List<Comparator> target)
        {
            if (!SemVersion.TryParse(versionText, out SemVersion ver))
            {
                return false;
            }
            target.Add(new Comparator(op, ver));
            return true;
        }

        private static bool AddCaret(string versionText, List<Comparator> target)
        {
            if (!SemVersion.TryParse(versionText, out SemVersion ver))
            {
                return false;
            }

            SemVersion upper;
            if (ver.Major > 0)
            {
                if (ver.Major == int.MaxValue) return false;
                upper = new SemVersion(ver.Major + 1, 0, 0);
            }
            else if (ver.Minor > 0)
            {
                if (ver.Minor == int.MaxValue) return false;
                upper = new SemVersion(0, ver.Minor + 1, 0);
            }
            else
            {
                if (ver.Patch == int.MaxValue) return false;
                upper = new SemVersion(0, 0, ver.Patch + 1);
            }

            target.Add(new Comparator(CompareOp.GreaterOrEqual, ver));
            target.Add(new Comparator(CompareOp.Less, upper));
            return true;
        }

        private static bool AddTilde(string versionText, List<Comparator> target)
        {
            if (!SemVersion.TryParse(versionText, out SemVersion ver))
            {
                return false;
            }

            string core = versionText.Split(new[] { '-', '+' })[0];
            string[] dotParts = core.Split('.');
            SemVersion upper;
            if (dotParts.Length == 1)
            {
                if (ver.Major == int.MaxValue) return false;
                upper = new SemVersion(ver.Major + 1, 0, 0);
            }
            else
            {
                if (ver.Minor == int.MaxValue) return false;
                upper = new SemVersion(ver.Major, ver.Minor + 1, 0);
            }

            target.Add(new Comparator(CompareOp.GreaterOrEqual, ver));
            target.Add(new Comparator(CompareOp.Less, upper));
            return true;
        }

        private static bool IsWildcardPart(string part)
        {
            return part == "*" || part.Equals("x", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsWildcardToken(string token)
        {
            string[] parts = token.Split('.');
            for (int i = 0; i < parts.Length; i++)
            {
                if (IsWildcardPart(parts[i]))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool TryParseStrictNonNegativeInt(string part, out int value)
        {
            value = 0;
            if (string.IsNullOrEmpty(part))
            {
                return false;
            }
            if (part.Length > 1 && part[0] == '0')
            {
                return false;
            }
            return int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        private static bool AddWildcard(string token, List<Comparator> target)
        {
            string[] parts = token.Split('.');
            if (parts.Length < 2 || parts.Length > 3)
            {
                return false;
            }

            if (IsWildcardPart(parts[0]))
            {
                if (!IsWildcardPart(parts[1])) return false;
                if (parts.Length == 3 && !IsWildcardPart(parts[2])) return false;
                return true;
            }

            if (!TryParseStrictNonNegativeInt(parts[0], out int major))
            {
                return false;
            }

            if (IsWildcardPart(parts[1]))
            {
                if (parts.Length == 3 && !IsWildcardPart(parts[2]))
                {
                    return false;
                }
                if (major == int.MaxValue) return false;
                target.Add(new Comparator(CompareOp.GreaterOrEqual, new SemVersion(major, 0, 0)));
                target.Add(new Comparator(CompareOp.Less, new SemVersion(major + 1, 0, 0)));
                return true;
            }

            if (!TryParseStrictNonNegativeInt(parts[1], out int minor))
            {
                return false;
            }

            if (parts.Length == 3 && IsWildcardPart(parts[2]))
            {
                if (minor == int.MaxValue) return false;
                target.Add(new Comparator(CompareOp.GreaterOrEqual, new SemVersion(major, minor, 0)));
                target.Add(new Comparator(CompareOp.Less, new SemVersion(major, minor + 1, 0)));
                return true;
            }

            return false;
        }

        private enum CompareOp
        {
            Equal,
            Greater,
            GreaterOrEqual,
            Less,
            LessOrEqual
        }

        private struct Comparator
        {
            public CompareOp Op { get; }
            public SemVersion Version { get; }

            public Comparator(CompareOp op, SemVersion version)
            {
                Op = op;
                Version = version;
            }

            public bool Matches(SemVersion candidate)
            {
                if (Op == CompareOp.Less &&
                    !Version.IsPrerelease &&
                    candidate.IsPrerelease &&
                    candidate.Major == Version.Major &&
                    candidate.Minor == Version.Minor &&
                    candidate.Patch == Version.Patch)
                {
                    return false;
                }

                int cmp = candidate.CompareTo(Version);
                switch (Op)
                {
                    case CompareOp.Equal: return cmp == 0;
                    case CompareOp.Greater: return cmp > 0;
                    case CompareOp.GreaterOrEqual: return cmp >= 0;
                    case CompareOp.Less: return cmp < 0;
                    case CompareOp.LessOrEqual: return cmp <= 0;
                    default: return false;
                }
            }
        }
    }
}
