using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework.Storage;
using OnRailed.Api;
using OnRailed.Api.LowLevel;
using OnRailed.GameBridge.Symbols;

namespace OnRailed.GameBridge.LowLevel
{
    internal sealed class LowLevelPatchManager
    {
        private static readonly HashSet<string> ProtectedAssemblyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "OnRailed.Api",
            "OnRailed.Bootstrap",
            "OnRailed.Runtime",
            "OnRailed.GameBridge",
            "OnRailed.HarmonyTrampolines",
            "OnRailed.DynamicEntities",
            "OnRailed.DynamicInterop",
            "0Harmony",
            "MonoMod.RuntimeDetour",
            "MonoMod.Utils"
        };

        private readonly object _sync = new object();
        private readonly IModLogger _logger;
        private readonly HashSet<MethodBase> _protectedMethods = new HashSet<MethodBase>();
        private readonly Dictionary<string, Harmony> _modHarmonies = new Dictionary<string, Harmony>(StringComparer.Ordinal);
        private readonly Dictionary<string, object> _modLocks = new Dictionary<string, object>(StringComparer.Ordinal);
        private readonly Dictionary<long, AppliedPatchEntry> _patches = new Dictionary<long, AppliedPatchEntry>();
        private long _nextHandleId = 1;

        public LowLevelPatchManager(SymbolBindingManager symbols, IModLogger logger)
        {
            _logger = logger;
            PopulateProtectedMethods(symbols);
        }

        private object GetModLock(string modId)
        {
            lock (_sync)
            {
                if (!_modLocks.TryGetValue(modId, out object lk))
                {
                    lk = new object();
                    _modLocks[modId] = lk;
                }
                return lk;
            }
        }

        private void PopulateProtectedMethods(SymbolBindingManager symbols)
        {
            EventInfo asmResolveEvent = typeof(AppDomain).GetEvent("AssemblyResolve");
            TryProtect(asmResolveEvent?.GetAddMethod());
            TryProtect(asmResolveEvent?.GetRemoveMethod());
            TryProtect(typeof(Assembly).GetMethod("Load", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(byte[]) }, null));
            TryProtect(typeof(StorageDevice).GetMethod(
                "BeginOpenContainer",
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(string), typeof(AsyncCallback), typeof(object) },
                null));

            if (symbols == null) return;

            string[] protectedSymbolKeys =
            {
                SymbolKeys.Methods.GameBootMain,
                SymbolKeys.Methods.CrashLaunchDumper,
                SymbolKeys.Methods.CrashOnUnhandledException,
                SymbolKeys.Methods.CrashWriteMinidump,
                SymbolKeys.Methods.TelemetrySendStatEvent,
                SymbolKeys.Methods.StorageUploadReplayHigh,
                SymbolKeys.Methods.StorageUploadReplayRaw,
                SymbolKeys.Methods.StorageUploadPendingQueue,
                SymbolKeys.Methods.ReplayRetryPending,
                SymbolKeys.Methods.VersionGetPhotonApp,
                SymbolKeys.Methods.PhotonInit,
                SymbolKeys.Methods.PhotonJoinOrCreateRoom,
                SymbolKeys.Methods.PhotonJoinRoom,
                SymbolKeys.Methods.PhotonJoinRandomRoom,
                SymbolKeys.Methods.PhotonSetRoomSettings,
                SymbolKeys.Methods.PhotonGetRoomName,
                SymbolKeys.Methods.PhotonOnEventCallback,
                SymbolKeys.Methods.PhotonDisconnect,
                SymbolKeys.Methods.SettingsGetBool2,
                SymbolKeys.Methods.SettingsGetBool3,
                SymbolKeys.Methods.StorageFileExists,
                SymbolKeys.Methods.StorageWriteBytes,
                SymbolKeys.Methods.StorageDeleteFile,
                SymbolKeys.Methods.SaveWriteEncrypted,
                SymbolKeys.Methods.SaveOpenStream,
                SymbolKeys.Methods.SessionLoaderCtor,
                SymbolKeys.Methods.SessionLoaderUpdate,
                SymbolKeys.Methods.SessionLoaderBuildWorld,
                SymbolKeys.Methods.SessionLoaderLoadSave,
                SymbolKeys.Methods.CrossplayToggleExecute
            };

            for (int i = 0; i < protectedSymbolKeys.Length; i++)
            {
                TryProtect(symbols.ResolveMethodBase(protectedSymbolKeys[i]));
            }

            MethodInfo unhandled = symbols.ResolveMethod(SymbolKeys.Methods.CrashOnUnhandledException);
            if (unhandled?.DeclaringType != null)
            {
                MethodInfo[] methods = unhandled.DeclaringType.GetMethods(
                    BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                for (int i = 0; i < methods.Length; i++)
                {
                    ParameterInfo[] ps = methods[i].GetParameters();
                    if (ps.Length == 2 &&
                        ps[0].ParameterType == typeof(object) &&
                        ps[1].ParameterType == typeof(System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs))
                    {
                        TryProtect(methods[i]);
                    }
                }
            }
        }

        private void TryProtect(MethodBase method)
        {
            if (method != null)
            {
                _protectedMethods.Add(method);
            }
        }

        public ILowLevelPatchService CreateScopedService(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId))
            {
                throw new ArgumentException("modId must be non-empty.", nameof(modId));
            }
            return new ScopedPatchService(this, modId);
        }

        public LowLevelPatchHandle ApplyPatch(string modId, MethodBase target, LowLevelPatchSpec spec)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            if (spec == null) throw new ArgumentNullException(nameof(spec));

            EnsureTargetAllowed(modId, target);

            string harmonyId = BuildHarmonyId(modId);
            string kinds = BuildKindsDescription(spec);
            long handleId;
            lock (GetModLock(modId))
            {
                Harmony harmony;
                lock (_sync)
                {
                    if (!_modHarmonies.TryGetValue(modId, out harmony))
                    {
                        harmony = new Harmony(harmonyId);
                        _modHarmonies[modId] = harmony;
                    }
                }

                LogExistingPatchOrdering(harmonyId, target, spec.Priority);

                HarmonyMethod prefix = BuildHarmonyMethod(spec.Prefix, spec);
                HarmonyMethod postfix = BuildHarmonyMethod(spec.Postfix, spec);
                HarmonyMethod transpiler = BuildHarmonyMethod(spec.Transpiler, spec);
                HarmonyMethod finalizer = BuildHarmonyMethod(spec.Finalizer, spec);

                harmony.Patch(target, prefix: prefix, postfix: postfix, transpiler: transpiler, finalizer: finalizer, ilmanipulator: null);

                lock (_sync)
                {
                    handleId = _nextHandleId++;
                    _patches[handleId] = new AppliedPatchEntry(handleId, modId, harmonyId, target, spec, kinds);
                }
            }

            _logger?.Info(
                "LowLevelPatch: Applied " + harmonyId + " [" + kinds + ", priority=" + spec.Priority + "] -> " +
                DescribeTarget(target));
            return new LowLevelPatchHandle(handleId);
        }

        public bool RemovePatch(string modId, LowLevelPatchHandle handle)
        {
            if (!handle.IsValid) return false;
            AppliedPatchEntry entry;
            lock (GetModLock(modId))
            {
                Harmony harmony;
                bool unpatchPrefix = false;
                bool unpatchPostfix = false;
                bool unpatchTranspiler = false;
                bool unpatchFinalizer = false;

                lock (_sync)
                {
                    if (!_patches.TryGetValue(handle.Id, out entry) || !string.Equals(entry.OwnerModId, modId, StringComparison.Ordinal))
                    {
                        return false;
                    }
                    _patches.Remove(handle.Id);
                    _modHarmonies.TryGetValue(modId, out harmony);

                    // Only remove patch MethodInfo if no other active handle still references it on the same target
                    unpatchPrefix = entry.Spec.Prefix != null && !HasRemainingReferenceLocked(entry.Target, entry.Spec.Prefix);
                    unpatchPostfix = entry.Spec.Postfix != null && !HasRemainingReferenceLocked(entry.Target, entry.Spec.Postfix);
                    unpatchTranspiler = entry.Spec.Transpiler != null && !HasRemainingReferenceLocked(entry.Target, entry.Spec.Transpiler);
                    unpatchFinalizer = entry.Spec.Finalizer != null && !HasRemainingReferenceLocked(entry.Target, entry.Spec.Finalizer);
                }

                if (harmony != null)
                {
                    if (unpatchPrefix) harmony.Unpatch(entry.Target, entry.Spec.Prefix);
                    if (unpatchPostfix) harmony.Unpatch(entry.Target, entry.Spec.Postfix);
                    if (unpatchTranspiler) harmony.Unpatch(entry.Target, entry.Spec.Transpiler);
                    if (unpatchFinalizer) harmony.Unpatch(entry.Target, entry.Spec.Finalizer);
                }
            }
            _logger?.Info("LowLevelPatch: Removed " + entry.HarmonyId + " [" + entry.Kinds + "] from " + DescribeTarget(entry.Target));
            return true;
        }

        private bool HasRemainingReferenceLocked(MethodBase target, MethodInfo patchMethod)
        {
            foreach (AppliedPatchEntry e in _patches.Values)
            {
                if (e.Target != target) continue;
                if (e.Spec.Prefix == patchMethod || e.Spec.Postfix == patchMethod ||
                    e.Spec.Transpiler == patchMethod || e.Spec.Finalizer == patchMethod)
                {
                    return true;
                }
            }
            return false;
        }

        public int UnpatchAllForMod(string modId)
        {
            if (string.IsNullOrEmpty(modId)) return 0;
            lock (GetModLock(modId))
            {
                Harmony harmony = null;
                int removed = 0;
                lock (_sync)
                {
                    var toRemove = new List<long>();
                    foreach (KeyValuePair<long, AppliedPatchEntry> kvp in _patches)
                    {
                        if (string.Equals(kvp.Value.OwnerModId, modId, StringComparison.Ordinal))
                        {
                            toRemove.Add(kvp.Key);
                        }
                    }
                    for (int i = 0; i < toRemove.Count; i++)
                    {
                        _patches.Remove(toRemove[i]);
                        removed++;
                    }
                    if (_modHarmonies.TryGetValue(modId, out harmony))
                    {
                        _modHarmonies.Remove(modId);
                    }
                }

                if (harmony != null)
                {
                    try
                    {
                        harmony.UnpatchSelf();
                    }
                    catch (Exception ex)
                    {
                        _logger?.Warn("LowLevelPatch: Error during UnpatchAll for mod '" + modId + "': " + ex.Message);
                    }
                }
                return removed;
            }
        }

        public void UnpatchAll()
        {
            List<string> modIds;
            lock (_sync)
            {
                modIds = new List<string>(_modHarmonies.Keys);
            }
            for (int i = 0; i < modIds.Count; i++)
            {
                UnpatchAllForMod(modIds[i]);
            }
        }

        public IReadOnlyList<LowLevelPatchInfo> GetAppliedPatchesForMod(string modId)
        {
            var list = new List<LowLevelPatchInfo>();
            lock (_sync)
            {
                foreach (AppliedPatchEntry entry in _patches.Values)
                {
                    if (string.Equals(entry.OwnerModId, modId, StringComparison.Ordinal))
                    {
                        list.Add(new LowLevelPatchInfo(entry.OwnerModId, entry.HarmonyId, entry.Target, entry.Kinds, entry.Spec.Priority));
                    }
                }
            }
            return new ReadOnlyCollection<LowLevelPatchInfo>(list);
        }

        public IReadOnlyList<string> FormatActivePatchesReport()
        {
            var lines = new List<string>();
            lock (_sync)
            {
                foreach (AppliedPatchEntry entry in _patches.Values.OrderBy(e => e.HarmonyId, StringComparer.Ordinal))
                {
                    lines.Add(
                        entry.HarmonyId + " [" + entry.Kinds + ", priority=" + entry.Spec.Priority + "] -> " +
                        DescribeTarget(entry.Target));
                }
            }
            return lines;
        }

        private void EnsureTargetAllowed(string modId, MethodBase target)
        {
            Assembly declAsm = target.DeclaringType != null ? target.DeclaringType.Assembly : null;
            string declAsmName = declAsm != null ? declAsm.GetName().Name : null;
            if (!string.IsNullOrEmpty(declAsmName) && ProtectedAssemblyNames.Contains(declAsmName))
            {
                string msg = "LowLevelPatch DENIED (fail-closed): mod '" + modId +
                             "' attempted to patch protected framework/Harmony assembly member " + DescribeTarget(target) + ".";
                _logger?.Error(msg);
                throw new UnauthorizedAccessException(msg);
            }

            if (_protectedMethods.Contains(target))
            {
                string msg = "LowLevelPatch DENIED (fail-closed): mod '" + modId +
                             "' attempted to patch protected OnRailed safety isolation target " + DescribeTarget(target) + ".";
                _logger?.Error(msg);
                throw new UnauthorizedAccessException(msg);
            }
        }

        private void LogExistingPatchOrdering(string harmonyId, MethodBase target, int priority)
        {
            try
            {
                Patches existing = Harmony.GetPatchInfo(target);
                if (existing == null || existing.Owners == null || existing.Owners.Count == 0)
                {
                    return;
                }
                string owners = string.Join(", ", existing.Owners.OrderBy(o => o, StringComparer.Ordinal));
                _logger?.Info(
                    "LowLevelPatch: Conflict/chain audit — target " + DescribeTarget(target) +
                    " already patched by [" + owners + "]; applying " + harmonyId + " (priority=" + priority + ").");
            }
            catch
            {
            }
        }

        private static HarmonyMethod BuildHarmonyMethod(MethodInfo method, LowLevelPatchSpec spec)
        {
            if (method == null) return null;
            var hm = new HarmonyMethod(method);
            hm.priority = spec.Priority;
            if (spec.Before.Count > 0) hm.before = spec.Before.ToArray();
            if (spec.After.Count > 0) hm.after = spec.After.ToArray();
            return hm;
        }

        private static string BuildKindsDescription(LowLevelPatchSpec spec)
        {
            var list = new List<string>(4);
            if (spec.Prefix != null) list.Add("Prefix");
            if (spec.Postfix != null) list.Add("Postfix");
            if (spec.Transpiler != null) list.Add("Transpiler");
            if (spec.Finalizer != null) list.Add("Finalizer");
            return string.Join(", ", list);
        }

        private static string BuildHarmonyId(string modId)
        {
            return "onrailed.mod." + modId;
        }

        private static string DescribeTarget(MethodBase target)
        {
            if (target == null) return "<null>";
            string decl = target.DeclaringType != null ? target.DeclaringType.FullName : "<global>";
            ParameterInfo[] ps = target.GetParameters();
            var pNames = new string[ps.Length];
            for (int i = 0; i < ps.Length; i++) pNames[i] = ps[i].ParameterType.Name;
            return decl + "::" + target.Name + "(" + string.Join(", ", pNames) + ")";
        }

        private sealed class AppliedPatchEntry
        {
            public long Id { get; }
            public string OwnerModId { get; }
            public string HarmonyId { get; }
            public MethodBase Target { get; }
            public LowLevelPatchSpec Spec { get; }
            public string Kinds { get; }

            public AppliedPatchEntry(long id, string ownerModId, string harmonyId, MethodBase target, LowLevelPatchSpec spec, string kinds)
            {
                Id = id;
                OwnerModId = ownerModId;
                HarmonyId = harmonyId;
                Target = target;
                Spec = spec;
                Kinds = kinds;
            }
        }

        private sealed class ScopedPatchService : ILowLevelPatchService
        {
            private readonly LowLevelPatchManager _owner;
            private readonly string _modId;

            public string HarmonyId => BuildHarmonyId(_modId);

            public ScopedPatchService(LowLevelPatchManager owner, string modId)
            {
                _owner = owner;
                _modId = modId;
            }

            public LowLevelPatchHandle Patch(MethodBase target, LowLevelPatchSpec spec) =>
                _owner.ApplyPatch(_modId, target, spec);

            public bool Unpatch(LowLevelPatchHandle handle) =>
                _owner.RemovePatch(_modId, handle);

            public int UnpatchAll() =>
                _owner.UnpatchAllForMod(_modId);

            public IReadOnlyList<LowLevelPatchInfo> GetAppliedPatches() =>
                _owner.GetAppliedPatchesForMod(_modId);
        }
    }
}
