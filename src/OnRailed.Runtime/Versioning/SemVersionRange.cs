using System;
using System.Collections.Generic;
using System.Globalization;

namespace OnRailed.Runtime.Versioning
{
    public sealed class SemVersionRange
    {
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
            range = null;
            if (string.IsNullOrWhiteSpace(rangeText) || rangeText.Trim() == "*")
            {
                range = Any;
                return true;
            }

            string trimmed = rangeText.Trim();
            string[] orParts = trimmed.Split(new[] { "||" }, StringSplitOptions.None);
            var orClauses = new List<List<Comparator>>(orParts.Length);

            for (int i = 0; i < orParts.Length; i++)
            {
                string part = orParts[i].Trim();
                if (part.Length == 0)
                {
                    return false;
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
            if (token == "*" || token.Equals("x", StringComparison.OrdinalIgnoreCase) || token.Equals("X", StringComparison.OrdinalIgnoreCase))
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

            target.Add(new Comparator(CompareOp.GreaterOrEqual, ver));

            SemVersion upper;
            if (ver.Major > 0)
            {
                upper = new SemVersion(ver.Major + 1, 0, 0);
            }
            else if (ver.Minor > 0)
            {
                upper = new SemVersion(0, ver.Minor + 1, 0);
            }
            else
            {
                upper = new SemVersion(0, 0, ver.Patch + 1);
            }

            target.Add(new Comparator(CompareOp.Less, upper));
            return true;
        }

        private static bool AddTilde(string versionText, List<Comparator> target)
        {
            if (!SemVersion.TryParse(versionText, out SemVersion ver))
            {
                return false;
            }

            target.Add(new Comparator(CompareOp.GreaterOrEqual, ver));

            string[] dotParts = versionText.Split('-')[0].Split('.');
            SemVersion upper = dotParts.Length == 1
                ? new SemVersion(ver.Major + 1, 0, 0)
                : new SemVersion(ver.Major, ver.Minor + 1, 0);

            target.Add(new Comparator(CompareOp.Less, upper));
            return true;
        }

        private static bool IsWildcardToken(string token)
        {
            string[] parts = token.Split('.');
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] == "*" || parts[i].Equals("x", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool AddWildcard(string token, List<Comparator> target)
        {
            string[] parts = token.Split('.');
            if (parts.Length < 2 || parts.Length > 3)
            {
                return false;
            }

            if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major))
            {
                return false;
            }

            if (parts[1] == "*" || parts[1].Equals("x", StringComparison.OrdinalIgnoreCase))
            {
                target.Add(new Comparator(CompareOp.GreaterOrEqual, new SemVersion(major, 0, 0)));
                target.Add(new Comparator(CompareOp.Less, new SemVersion(major + 1, 0, 0)));
                return true;
            }

            if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor))
            {
                return false;
            }

            if (parts.Length == 3 && (parts[2] == "*" || parts[2].Equals("x", StringComparison.OrdinalIgnoreCase)))
            {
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
