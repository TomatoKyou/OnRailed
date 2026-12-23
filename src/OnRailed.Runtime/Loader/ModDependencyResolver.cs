using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using OnRailed.Api;
using OnRailed.Runtime.Versioning;

namespace OnRailed.Runtime.Loader
{
    public sealed class RejectedMod
    {
        public string ModId { get; }
        public string Reason { get; }

        public RejectedMod(string modId, string reason)
        {
            ModId = modId;
            Reason = reason;
        }
    }

    public sealed class ModResolutionResult
    {
        public IReadOnlyList<DiscoveredMod> OrderedMods { get; }
        public IReadOnlyList<RejectedMod> RejectedMods { get; }
        public IReadOnlyList<string> Warnings { get; }

        public ModResolutionResult(
            List<DiscoveredMod> orderedMods,
            List<RejectedMod> rejectedMods,
            List<string> warnings)
        {
            OrderedMods = new ReadOnlyCollection<DiscoveredMod>(orderedMods);
            RejectedMods = new ReadOnlyCollection<RejectedMod>(rejectedMods);
            Warnings = new ReadOnlyCollection<string>(warnings);
        }
    }

    public static class ModDependencyResolver
    {
        public static ModResolutionResult Resolve(
            IReadOnlyList<DiscoveredMod> discovered,
            SemVersion onrailedVersion,
            SemVersion unrailedBuildVersion)
        {
            var rejected = new List<RejectedMod>();
            var warnings = new List<string>();
            var active = new Dictionary<string, DiscoveredMod>(StringComparer.Ordinal);
            var duplicateIds = new HashSet<string>(StringComparer.Ordinal);

            // 1. Group & reject duplicate mod IDs
            for (int i = 0; i < discovered.Count; i++)
            {
                DiscoveredMod mod = discovered[i];
                string id = mod.Metadata.Id;
                if (duplicateIds.Contains(id))
                {
                    rejected.Add(new RejectedMod(id, "Duplicate mod id detected at '" + mod.DirectoryPath + "'."));
                    continue;
                }

                if (active.ContainsKey(id))
                {
                    duplicateIds.Add(id);
                    active.Remove(id);
                    rejected.Add(new RejectedMod(id, "Duplicate mod id detected; all conflicting copies rejected."));
                    continue;
                }

                active[id] = mod;
            }

            // 2. Iteratively validate hard 'depends' constraints (cascading exclusions)
            bool changed;
            do
            {
                changed = false;
                var toReject = new List<RejectedMod>();

                foreach (KeyValuePair<string, DiscoveredMod> kv in active)
                {
                    string modId = kv.Key;
                    Dictionary<string, string> depends = kv.Value.Manifest.Depends;
                    if (depends == null)
                    {
                        continue;
                    }

                    foreach (KeyValuePair<string, string> dep in depends)
                    {
                        string depId = dep.Key;
                        SemVersionRange range = SemVersionRange.Parse(dep.Value);

                        if (string.Equals(depId, "onrailed", StringComparison.Ordinal))
                        {
                            if (!range.IsSatisfiedBy(onrailedVersion))
                            {
                                toReject.Add(new RejectedMod(
                                    modId,
                                    "Requires onrailed " + range + ", found " + onrailedVersion + "."));
                                break;
                            }
                        }
                        else if (string.Equals(depId, "unrailed", StringComparison.Ordinal))
                        {
                            if (!range.IsSatisfiedBy(unrailedBuildVersion))
                            {
                                toReject.Add(new RejectedMod(
                                    modId,
                                    "Requires unrailed build " + range + ", found " + unrailedBuildVersion.Major + "."));
                                break;
                            }
                        }
                        else
                        {
                            if (!active.TryGetValue(depId, out DiscoveredMod depMod))
                            {
                                toReject.Add(new RejectedMod(
                                    modId,
                                    "Missing required dependency '" + depId + "' (" + range + ")."));
                                break;
                            }

                            if (!range.IsSatisfiedBy(depMod.Version))
                            {
                                toReject.Add(new RejectedMod(
                                    modId,
                                    "Requires '" + depId + "' " + range + ", found " + depMod.Version + "."));
                                break;
                            }
                        }
                    }
                }

                for (int i = 0; i < toReject.Count; i++)
                {
                    if (active.Remove(toReject[i].ModId))
                    {
                        rejected.Add(toReject[i]);
                        changed = true;
                    }
                }
            }
            while (changed);

            // 3. Validate 'breaks' conflicts deterministically
            var breakRejected = new Dictionary<string, string>(StringComparer.Ordinal);
            var sortedActiveIds = new List<string>(active.Keys);
            sortedActiveIds.Sort(StringComparer.Ordinal);

            for (int i = 0; i < sortedActiveIds.Count; i++)
            {
                string modId = sortedActiveIds[i];
                Dictionary<string, string> breaks = active[modId].Manifest.Breaks;
                if (breaks == null)
                {
                    continue;
                }

                foreach (KeyValuePair<string, string> brk in breaks)
                {
                    if (active.TryGetValue(brk.Key, out DiscoveredMod targetMod))
                    {
                        SemVersionRange range = SemVersionRange.Parse(brk.Value);
                        if (range.IsSatisfiedBy(targetMod.Version))
                        {
                            string reason = "Incompatible mod conflict: '" + modId + "' breaks '" + brk.Key + "' (" + range + ", found " + targetMod.Version + ").";
                            if (!breakRejected.ContainsKey(modId)) breakRejected[modId] = reason;
                            if (!breakRejected.ContainsKey(brk.Key)) breakRejected[brk.Key] = reason;
                        }
                    }
                }
            }

            foreach (KeyValuePair<string, string> brkRej in breakRejected)
            {
                if (active.Remove(brkRej.Key))
                {
                    rejected.Add(new RejectedMod(brkRej.Key, brkRej.Value));
                }
            }

            // Re-run cascading 'depends' removal if 'breaks' removed a dependency
            do
            {
                changed = false;
                var toReject = new List<RejectedMod>();
                foreach (KeyValuePair<string, DiscoveredMod> kv in active)
                {
                    Dictionary<string, string> depends = kv.Value.Manifest.Depends;
                    if (depends == null) continue;
                    foreach (KeyValuePair<string, string> dep in depends)
                    {
                        if (string.Equals(dep.Key, "onrailed", StringComparison.Ordinal) ||
                            string.Equals(dep.Key, "unrailed", StringComparison.Ordinal))
                        {
                            continue;
                        }

                        if (!active.ContainsKey(dep.Key))
                        {
                            toReject.Add(new RejectedMod(
                                kv.Key,
                                "Dependency '" + dep.Key + "' was rejected due to an earlier conflict."));
                            break;
                        }
                    }
                }

                for (int i = 0; i < toReject.Count; i++)
                {
                    if (active.Remove(toReject[i].ModId))
                    {
                        rejected.Add(toReject[i]);
                        changed = true;
                    }
                }
            }
            while (changed);

            // 4. Build dependency graph (hard depends + soft suggests)
            var edges = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var inDegree = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (string id in active.Keys)
            {
                edges[id] = new HashSet<string>(StringComparer.Ordinal);
                inDegree[id] = 0;
            }

            foreach (KeyValuePair<string, DiscoveredMod> kv in active)
            {
                string modId = kv.Key;
                Dictionary<string, string> depends = kv.Value.Manifest.Depends;
                if (depends != null)
                {
                    foreach (KeyValuePair<string, string> dep in depends)
                    {
                        if (active.ContainsKey(dep.Key) && edges[dep.Key].Add(modId))
                        {
                            inDegree[modId]++;
                        }
                    }
                }

                Dictionary<string, string> suggests = kv.Value.Manifest.Suggests;
                if (suggests != null)
                {
                    foreach (KeyValuePair<string, string> sug in suggests)
                    {
                        if (active.TryGetValue(sug.Key, out DiscoveredMod sugMod))
                        {
                            SemVersionRange range = SemVersionRange.Parse(sug.Value);
                            if (!range.IsSatisfiedBy(sugMod.Version))
                            {
                                warnings.Add(
                                    "Mod '" + modId + "' suggests '" + sug.Key + "' " + range +
                                    ", but found " + sugMod.Version + ".");
                            }

                            if (!string.Equals(sug.Key, modId, StringComparison.Ordinal) &&
                                edges[sug.Key].Add(modId))
                            {
                                inDegree[modId]++;
                            }
                        }
                    }
                }
            }

            // 5. Kahn's topological sort with deterministic Ordinal SortedSet
            var ready = new SortedSet<string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, int> kv in inDegree)
            {
                if (kv.Value == 0)
                {
                    ready.Add(kv.Key);
                }
            }

            var ordered = new List<DiscoveredMod>(active.Count);
            while (ready.Count > 0)
            {
                string current = ready.Min;
                ready.Remove(current);
                ordered.Add(active[current]);

                foreach (string next in edges[current])
                {
                    inDegree[next]--;
                    if (inDegree[next] == 0)
                    {
                        ready.Add(next);
                    }
                }
            }

            if (ordered.Count < active.Count)
            {
                var cyclicIds = new List<string>();
                foreach (KeyValuePair<string, int> kv in inDegree)
                {
                    if (kv.Value > 0)
                    {
                        cyclicIds.Add(kv.Key);
                    }
                }
                cyclicIds.Sort(StringComparer.Ordinal);

                string cycleList = string.Join(", ", cyclicIds);
                for (int i = 0; i < cyclicIds.Count; i++)
                {
                    rejected.Add(new RejectedMod(cyclicIds[i], "Circular dependency detected involving: " + cycleList));
                }
            }

            return new ModResolutionResult(ordered, rejected, warnings);
        }
    }
}
