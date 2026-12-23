using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
            SemVersion unrailedBuildVersion,
            IEnumerable<RejectedMod> initialRejections = null)
        {
            var rejected = new List<RejectedMod>();
            if (initialRejections != null)
            {
                rejected.AddRange(initialRejections);
            }

            var warnings = new List<string>();
            var active = new Dictionary<string, DiscoveredMod>(StringComparer.Ordinal);
            var duplicateFirstPaths = new Dictionary<string, string>(StringComparer.Ordinal);
            var duplicateIds = new HashSet<string>(StringComparer.Ordinal);

            // 1. Group & reject duplicate mod IDs with explicit paths for ALL conflicting folders
            for (int i = 0; i < discovered.Count; i++)
            {
                DiscoveredMod mod = discovered[i];
                string id = mod.Metadata.Id;
                if (duplicateIds.Contains(id))
                {
                    rejected.Add(new RejectedMod(id, "Duplicate mod id detected at '" + mod.DirectoryPath + "'."));
                    continue;
                }

                if (active.TryGetValue(id, out DiscoveredMod firstCopy))
                {
                    duplicateIds.Add(id);
                    active.Remove(id);
                    duplicateFirstPaths[id] = firstCopy.DirectoryPath;
                    rejected.Add(new RejectedMod(id, "Duplicate mod id detected at '" + firstCopy.DirectoryPath + "' (conflicts with '" + mod.DirectoryPath + "')."));
                    rejected.Add(new RejectedMod(id, "Duplicate mod id detected at '" + mod.DirectoryPath + "' (conflicts with '" + firstCopy.DirectoryPath + "')."));
                    continue;
                }

                active[id] = mod;
            }

            // 2. Iteratively validate hard 'depends' constraints (cascading exclusions)
            RemoveUnsatisfiedDepends(active, onrailedVersion, unrailedBuildVersion, rejected, checkFrameworkVersions: true);

            // 3. Remove hard-dependency cycles BEFORE evaluating 'breaks'
            //    so unloadable cyclic mods cannot falsely reject innocent mods via 'breaks'.
            List<string> hardCyclic = FindHardCycleNodes(active);
            if (hardCyclic.Count > 0)
            {
                hardCyclic.Sort(StringComparer.Ordinal);
                string cycleList = string.Join(", ", hardCyclic);
                for (int i = 0; i < hardCyclic.Count; i++)
                {
                    if (active.Remove(hardCyclic[i]))
                    {
                        rejected.Add(new RejectedMod(hardCyclic[i], "Circular dependency detected involving: " + cycleList));
                    }
                }
                RemoveUnsatisfiedDepends(active, onrailedVersion, unrailedBuildVersion, rejected, checkFrameworkVersions: false);
            }

            // 4. Validate 'breaks' conflicts deterministically (including 'onrailed' / 'unrailed')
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
                    SemVersionRange range = SemVersionRange.Parse(brk.Value);

                    if (string.Equals(brk.Key, "onrailed", StringComparison.Ordinal))
                    {
                        if (range.IsSatisfiedBy(onrailedVersion))
                        {
                            string reason = "Incompatible with onrailed " + range + " (found " + onrailedVersion + ").";
                            if (!breakRejected.ContainsKey(modId)) breakRejected[modId] = reason;
                        }
                    }
                    else if (string.Equals(brk.Key, "unrailed", StringComparison.Ordinal))
                    {
                        if (range.IsSatisfiedBy(unrailedBuildVersion))
                        {
                            string reason = "Incompatible with unrailed build " + range + " (found " + unrailedBuildVersion.Major + ").";
                            if (!breakRejected.ContainsKey(modId)) breakRejected[modId] = reason;
                        }
                    }
                    else if (active.TryGetValue(brk.Key, out DiscoveredMod targetMod))
                    {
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
            RemoveUnsatisfiedDepends(active, onrailedVersion, unrailedBuildVersion, rejected, checkFrameworkVersions: false);

            // 5. Build hard DAG first, then add soft 'suggests' edges only if acyclic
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
                if (depends == null) continue;

                foreach (KeyValuePair<string, string> dep in depends)
                {
                    if (active.ContainsKey(dep.Key) && edges[dep.Key].Add(modId))
                    {
                        inDegree[modId]++;
                    }
                }
            }

            var remainingIds = new List<string>(active.Keys);
            remainingIds.Sort(StringComparer.Ordinal);

            for (int i = 0; i < remainingIds.Count; i++)
            {
                string modId = remainingIds[i];
                Dictionary<string, string> suggests = active[modId].Manifest.Suggests;
                if (suggests == null) continue;

                var sortedSuggestKeys = new List<string>(suggests.Keys);
                sortedSuggestKeys.Sort(StringComparer.Ordinal);

                for (int j = 0; j < sortedSuggestKeys.Count; j++)
                {
                    string sugKey = sortedSuggestKeys[j];
                    if (!active.TryGetValue(sugKey, out DiscoveredMod sugMod))
                    {
                        continue;
                    }

                    SemVersionRange range = SemVersionRange.Parse(suggests[sugKey]);
                    if (!range.IsSatisfiedBy(sugMod.Version))
                    {
                        warnings.Add(
                            "Mod '" + modId + "' suggests '" + sugKey + "' " + range +
                            ", but found " + sugMod.Version + ".");
                    }

                    if (string.Equals(sugKey, modId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (edges[sugKey].Contains(modId))
                    {
                        continue;
                    }

                    if (CanReach(edges, modId, sugKey))
                    {
                        warnings.Add(
                            "Ignored soft 'suggests' ordering '" + modId + "' -> '" + sugKey +
                            "' because it would create a dependency cycle.");
                        continue;
                    }

                    edges[sugKey].Add(modId);
                    inDegree[modId]++;
                }
            }

            // 6. Kahn's topological sort with deterministic Ordinal SortedSet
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

            return new ModResolutionResult(ordered, rejected, warnings);
        }

        private static void RemoveUnsatisfiedDepends(
            Dictionary<string, DiscoveredMod> active,
            SemVersion onrailedVersion,
            SemVersion unrailedBuildVersion,
            List<RejectedMod> rejected,
            bool checkFrameworkVersions)
        {
            bool changed;
            do
            {
                changed = false;
                var toReject = new List<RejectedMod>();

                foreach (KeyValuePair<string, DiscoveredMod> kv in active)
                {
                    string modId = kv.Key;
                    Dictionary<string, string> depends = kv.Value.Manifest.Depends;
                    if (depends == null) continue;

                    foreach (KeyValuePair<string, string> dep in depends)
                    {
                        string depId = dep.Key;
                        SemVersionRange range = SemVersionRange.Parse(dep.Value);

                        if (string.Equals(depId, "onrailed", StringComparison.Ordinal))
                        {
                            if (checkFrameworkVersions && !range.IsSatisfiedBy(onrailedVersion))
                            {
                                toReject.Add(new RejectedMod(
                                    modId,
                                    "Requires onrailed " + range + ", found " + onrailedVersion + "."));
                                break;
                            }
                        }
                        else if (string.Equals(depId, "unrailed", StringComparison.Ordinal))
                        {
                            if (checkFrameworkVersions && !range.IsSatisfiedBy(unrailedBuildVersion))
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
                                    checkFrameworkVersions
                                        ? "Missing required dependency '" + depId + "' (" + range + ")."
                                        : "Dependency '" + depId + "' was rejected due to an earlier conflict or cycle."));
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
        }

        private static List<string> FindHardCycleNodes(Dictionary<string, DiscoveredMod> active)
        {
            var edges = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var inDegree = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (string id in active.Keys)
            {
                edges[id] = new List<string>();
                inDegree[id] = 0;
            }

            foreach (KeyValuePair<string, DiscoveredMod> kv in active)
            {
                Dictionary<string, string> depends = kv.Value.Manifest.Depends;
                if (depends == null) continue;

                foreach (KeyValuePair<string, string> dep in depends)
                {
                    if (active.ContainsKey(dep.Key))
                    {
                        edges[dep.Key].Add(kv.Key);
                        inDegree[kv.Key]++;
                    }
                }
            }

            var queue = new Queue<string>();
            foreach (KeyValuePair<string, int> kv in inDegree)
            {
                if (kv.Value == 0)
                {
                    queue.Enqueue(kv.Key);
                }
            }

            int visited = 0;
            while (queue.Count > 0)
            {
                string node = queue.Dequeue();
                visited++;
                List<string> nexts = edges[node];
                for (int i = 0; i < nexts.Count; i++)
                {
                    string next = nexts[i];
                    inDegree[next]--;
                    if (inDegree[next] == 0)
                    {
                        queue.Enqueue(next);
                    }
                }
            }

            var cyclic = new List<string>();
            if (visited < active.Count)
            {
                foreach (KeyValuePair<string, int> kv in inDegree)
                {
                    if (kv.Value > 0)
                    {
                        cyclic.Add(kv.Key);
                    }
                }
            }

            return cyclic;
        }

        private static bool CanReach(Dictionary<string, HashSet<string>> edges, string start, string target)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var stack = new Stack<string>();
            stack.Push(start);

            while (stack.Count > 0)
            {
                string current = stack.Pop();
                if (string.Equals(current, target, StringComparison.Ordinal))
                {
                    return true;
                }

                if (!visited.Add(current))
                {
                    continue;
                }

                if (edges.TryGetValue(current, out HashSet<string> nexts))
                {
                    foreach (string next in nexts)
                    {
                        if (!visited.Contains(next))
                        {
                            stack.Push(next);
                        }
                    }
                }
            }

            return false;
        }
    }
}
