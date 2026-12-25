using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Newtonsoft.Json;
using OnRailed.Api;
using OnRailed.Api.LowLevel;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;
using OnRailed.Runtime.Symbols;

namespace OnRailed.GameBridge.LowLevel
{
    internal sealed class LowLevelSymbolService
    {
        private const int ModAnchorCacheSchemaVersion = 1;
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        private readonly object _inspectLock = new object();
        private readonly object _modMapLock = new object();
        private readonly RuntimeSession _session;
        private readonly SymbolBindingManager _coreSymbols;
        private readonly Assembly _unrailedPc;
        private readonly byte[] _rawUnrailedPcBytes;
        private readonly string _assemblySha256;
        private readonly IModLogger _logger;
        private readonly Dictionary<string, ModAnchorState> _modStates =
            new Dictionary<string, ModAnchorState>(StringComparer.Ordinal);
        private CecilInspectionContext _cachedInspection;

        public LowLevelSymbolService(
            RuntimeSession session,
            SymbolBindingManager coreSymbols,
            Assembly unrailedPc,
            byte[] rawUnrailedPcBytes,
            IModLogger logger)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _coreSymbols = coreSymbols ?? throw new ArgumentNullException(nameof(coreSymbols));
            _unrailedPc = unrailedPc ?? throw new ArgumentNullException(nameof(unrailedPc));
            _rawUnrailedPcBytes = rawUnrailedPcBytes;
            _assemblySha256 = rawUnrailedPcBytes != null && rawUnrailedPcBytes.Length > 0
                ? AnchorSymbolAnalyzer.ComputeSha256Hex(rawUnrailedPcBytes)
                : coreSymbols.Map.AssemblySha256 ?? string.Empty;
            _logger = logger;
        }

        public ILowLevelSymbolResolver CreateScopedResolver(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId))
            {
                throw new ArgumentException("modId must be non-empty.", nameof(modId));
            }
            return new ScopedSymbolResolver(this, modId);
        }

        public void UnregisterMod(string modId)
        {
            if (string.IsNullOrEmpty(modId)) return;
            lock (_modMapLock)
            {
                _modStates.Remove(modId);
            }
        }

        private ModAnchorState GetOrLoadModStateLocked(string modId)
        {
            if (_modStates.TryGetValue(modId, out ModAnchorState existing))
            {
                return existing;
            }

            string cachePath = GetModCachePath(modId);
            ModAnchorCacheFile file = null;
            if (File.Exists(cachePath))
            {
                try
                {
                    string json = File.ReadAllText(cachePath, Utf8NoBom);
                    ModAnchorCacheFile loaded = JsonConvert.DeserializeObject<ModAnchorCacheFile>(json);
                    if (loaded != null &&
                        loaded.SchemaVersion == ModAnchorCacheSchemaVersion &&
                        string.Equals(loaded.GameBuildId, _session.GameBuildId, StringComparison.Ordinal) &&
                        string.Equals(loaded.AssemblySha256, _assemblySha256, StringComparison.OrdinalIgnoreCase))
                    {
                        file = loaded;
                    }
                }
                catch (Exception ex)
                {
                    _logger?.Warn("LowLevelSymbols: Ignoring invalid anchor cache '" + cachePath + "': " + ex.Message);
                }
            }

            if (file == null)
            {
                file = new ModAnchorCacheFile
                {
                    SchemaVersion = ModAnchorCacheSchemaVersion,
                    GameBuildId = _session.GameBuildId,
                    AssemblySha256 = _assemblySha256,
                    Anchors = new Dictionary<string, AnchorCacheEntry>(StringComparer.Ordinal)
                };
            }
            if (file.Anchors == null)
            {
                file.Anchors = new Dictionary<string, AnchorCacheEntry>(StringComparer.Ordinal);
            }

            var state = new ModAnchorState(cachePath, file);
            _modStates[modId] = state;
            return state;
        }

        private string GetModCachePath(string modId)
        {
            string safeBuild = SanitizeFileName(string.IsNullOrWhiteSpace(_session.GameBuildId) ? "unknown" : _session.GameBuildId);
            string safeMod = SanitizeFileName(modId);
            return Path.Combine(_session.GameRoot, "onrailed", "bindings", safeBuild + ".mod." + safeMod + ".json");
        }

        private void RegisterAnchor(string modId, CustomSymbolAnchor anchor)
        {
            if (anchor == null) throw new ArgumentNullException(nameof(anchor));
            if (string.IsNullOrWhiteSpace(anchor.AnchorId))
            {
                throw new ArgumentException("CustomSymbolAnchor.AnchorId must be non-empty.", nameof(anchor));
            }

            ModAnchorState state;
            AnchorCacheEntry cachedEntry = null;
            lock (_modMapLock)
            {
                state = GetOrLoadModStateLocked(modId);
                state.CacheFile.Anchors.TryGetValue(anchor.AnchorId, out cachedEntry);
            }

            if (cachedEntry != null &&
                cachedEntry.SchemaVersion == anchor.SchemaVersion &&
                TryBindCacheEntry(cachedEntry, out Dictionary<string, Type> ct, out Dictionary<string, MethodBase> cm, out Dictionary<string, FieldInfo> cf))
            {
                lock (_modMapLock)
                {
                    MergeResolvedIntoStateLocked(state, ct, cm, cf);
                }
                _logger?.Info(
                    "LowLevelSymbols: Loaded cached custom anchor '" + anchor.AnchorId +
                    "' for mod '" + modId + "' (" + ct.Count + " types, " + cm.Count + " methods, " + cf.Count + " fields).");
                return;
            }

            CecilInspectionContext inspection = GetOrBuildInspectionContext();
            var output = new AnchorOutputCollector();
            anchor.Analyze(inspection, output);

            var freshEntry = new AnchorCacheEntry
            {
                SchemaVersion = anchor.SchemaVersion,
                Types = output.Types,
                Methods = output.Methods,
                Fields = output.Fields
            };

            if (!TryBindCacheEntry(freshEntry, out Dictionary<string, Type> resolvedTypes, out Dictionary<string, MethodBase> resolvedMethods, out Dictionary<string, FieldInfo> resolvedFields))
            {
                throw new InvalidOperationException(
                    "CustomSymbolAnchor '" + anchor.AnchorId + "' for mod '" + modId + "' recorded one or more unresolvable CLR symbols.");
            }

            string cachePath;
            string serializedSnapshot;
            lock (_modMapLock)
            {
                cachePath = state.CachePath;
                var clone = new ModAnchorCacheFile
                {
                    SchemaVersion = state.CacheFile.SchemaVersion,
                    GameBuildId = state.CacheFile.GameBuildId,
                    AssemblySha256 = state.CacheFile.AssemblySha256,
                    Anchors = new Dictionary<string, AnchorCacheEntry>(state.CacheFile.Anchors, StringComparer.Ordinal)
                };
                clone.Anchors[anchor.AnchorId] = freshEntry;
                serializedSnapshot = JsonConvert.SerializeObject(clone, Formatting.Indented);
            }

            // Write atomically OUTSIDE _modMapLock and commit in-memory state only after persistence succeeds
            SaveCacheJsonAtomic(cachePath, serializedSnapshot);

            lock (_modMapLock)
            {
                MergeResolvedIntoStateLocked(state, resolvedTypes, resolvedMethods, resolvedFields);
                state.CacheFile.Anchors[anchor.AnchorId] = freshEntry;
            }

            _logger?.Info(
                "LowLevelSymbols: Resolved and cached custom anchor '" + anchor.AnchorId +
                "' for mod '" + modId + "' (" + resolvedTypes.Count + " types, " +
                resolvedMethods.Count + " methods, " + resolvedFields.Count + " fields).");
        }

        private static void MergeResolvedIntoStateLocked(
            ModAnchorState state,
            Dictionary<string, Type> types,
            Dictionary<string, MethodBase> methods,
            Dictionary<string, FieldInfo> fields)
        {
            foreach (KeyValuePair<string, Type> kvp in types) state.Types[kvp.Key] = kvp.Value;
            foreach (KeyValuePair<string, MethodBase> kvp in methods) state.Methods[kvp.Key] = kvp.Value;
            foreach (KeyValuePair<string, FieldInfo> kvp in fields) state.Fields[kvp.Key] = kvp.Value;
        }

        private bool TryBindCacheEntry(
            AnchorCacheEntry entry,
            out Dictionary<string, Type> types,
            out Dictionary<string, MethodBase> methods,
            out Dictionary<string, FieldInfo> fields)
        {
            types = new Dictionary<string, Type>(StringComparer.Ordinal);
            methods = new Dictionary<string, MethodBase>(StringComparer.Ordinal);
            fields = new Dictionary<string, FieldInfo>(StringComparer.Ordinal);

            if (entry.Types != null)
            {
                foreach (KeyValuePair<string, string> kvp in entry.Types)
                {
                    Type t = _unrailedPc.GetType(kvp.Value, throwOnError: false);
                    if (t == null) return false;
                    types[kvp.Key] = t;
                }
            }

            if (entry.Methods != null)
            {
                foreach (KeyValuePair<string, MethodSymbol> kvp in entry.Methods)
                {
                    MethodBase mb = ResolveMethodSymbol(kvp.Value);
                    if (mb == null) return false;
                    methods[kvp.Key] = mb;
                }
            }

            if (entry.Fields != null)
            {
                foreach (KeyValuePair<string, FieldSymbol> kvp in entry.Fields)
                {
                    FieldInfo fi = ResolveFieldSymbol(kvp.Value);
                    if (fi == null) return false;
                    fields[kvp.Key] = fi;
                }
            }

            return true;
        }

        private MethodBase ResolveMethodSymbol(MethodSymbol sym)
        {
            if (sym == null || string.IsNullOrEmpty(sym.DeclaringType) || string.IsNullOrEmpty(sym.Name)) return null;
            Type declaring = _unrailedPc.GetType(sym.DeclaringType, throwOnError: false);
            if (declaring == null) return null;

            BindingFlags flags = (sym.IsStatic ? BindingFlags.Static : BindingFlags.Instance) |
                                 BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            if (string.Equals(sym.Name, ".cctor", StringComparison.Ordinal))
            {
                return declaring.TypeInitializer;
            }
            if (string.Equals(sym.Name, ".ctor", StringComparison.Ordinal))
            {
                foreach (ConstructorInfo ctor in declaring.GetConstructors(flags))
                {
                    if (ParametersMatch(ctor.GetParameters(), sym.ParameterTypes)) return ctor;
                }
                return null;
            }

            foreach (MethodInfo m in declaring.GetMethods(flags))
            {
                if (!string.Equals(m.Name, sym.Name, StringComparison.Ordinal)) continue;
                int actualArity = m.IsGenericMethodDefinition ? m.GetGenericArguments().Length : 0;
                if (actualArity != sym.GenericArity) continue;
                if (!string.Equals(SymbolBindingManager.FormatRuntimeType(m.ReturnType), sym.ReturnType, StringComparison.Ordinal)) continue;
                if (ParametersMatch(m.GetParameters(), sym.ParameterTypes)) return m;
            }
            return null;
        }

        private FieldInfo ResolveFieldSymbol(FieldSymbol sym)
        {
            if (sym == null || string.IsNullOrEmpty(sym.DeclaringType) || string.IsNullOrEmpty(sym.Name)) return null;
            Type declaring = _unrailedPc.GetType(sym.DeclaringType, throwOnError: false);
            if (declaring == null) return null;

            BindingFlags flags = (sym.IsStatic ? BindingFlags.Static : BindingFlags.Instance) |
                                 BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (FieldInfo f in declaring.GetFields(flags))
            {
                if (string.Equals(f.Name, sym.Name, StringComparison.Ordinal) &&
                    string.Equals(SymbolBindingManager.FormatRuntimeType(f.FieldType), sym.FieldType, StringComparison.Ordinal))
                {
                    return f;
                }
            }
            return null;
        }

        private static bool ParametersMatch(ParameterInfo[] actual, List<string> expected)
        {
            int count = expected != null ? expected.Count : 0;
            if (actual.Length != count) return false;
            for (int i = 0; i < count; i++)
            {
                if (!string.Equals(SymbolBindingManager.FormatRuntimeType(actual[i].ParameterType), expected[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }
            return true;
        }

        private CecilInspectionContext GetOrBuildInspectionContext()
        {
            lock (_inspectLock)
            {
                if (_cachedInspection != null) return _cachedInspection;
                if (_rawUnrailedPcBytes == null || _rawUnrailedPcBytes.Length == 0)
                {
                    throw new InvalidOperationException(
                        "LowLevelSymbols: Raw UnrailedPC PE bytes are unavailable for custom anchor static metadata inspection.");
                }
                _cachedInspection = CecilInspectionContext.Build(_rawUnrailedPcBytes, _session.GameBuildId, _assemblySha256);
                return _cachedInspection;
            }
        }

        private static void SaveCacheJsonAtomic(string path, string json)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, json, Utf8NoBom);
                if (File.Exists(path))
                {
                    File.Replace(tmp, path, null);
                }
                else
                {
                    File.Move(tmp, path);
                }
            }
            catch
            {
                try
                {
                    if (File.Exists(tmp)) File.Delete(tmp);
                }
                catch
                {
                }
                throw;
            }
        }

        private static string SanitizeFileName(string name)
        {
            var sb = new StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' ? c : '_');
            }
            return sb.Length > 0 ? sb.ToString() : "unknown";
        }

        private sealed class ModAnchorState
        {
            public string CachePath { get; }
            public ModAnchorCacheFile CacheFile { get; }
            public readonly Dictionary<string, Type> Types = new Dictionary<string, Type>(StringComparer.Ordinal);
            public readonly Dictionary<string, MethodBase> Methods = new Dictionary<string, MethodBase>(StringComparer.Ordinal);
            public readonly Dictionary<string, FieldInfo> Fields = new Dictionary<string, FieldInfo>(StringComparer.Ordinal);

            public ModAnchorState(string cachePath, ModAnchorCacheFile cacheFile)
            {
                CachePath = cachePath;
                CacheFile = cacheFile;
            }
        }

        private sealed class ModAnchorCacheFile
        {
            public int SchemaVersion { get; set; }
            public string GameBuildId { get; set; }
            public string AssemblySha256 { get; set; }
            public Dictionary<string, AnchorCacheEntry> Anchors { get; set; }
        }

        private sealed class AnchorCacheEntry
        {
            public int SchemaVersion { get; set; }
            public Dictionary<string, string> Types { get; set; }
            public Dictionary<string, MethodSymbol> Methods { get; set; }
            public Dictionary<string, FieldSymbol> Fields { get; set; }
        }

        private sealed class AnchorOutputCollector : ISymbolAnchorOutput
        {
            public readonly Dictionary<string, string> Types = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, MethodSymbol> Methods = new Dictionary<string, MethodSymbol>(StringComparer.Ordinal);
            public readonly Dictionary<string, FieldSymbol> Fields = new Dictionary<string, FieldSymbol>(StringComparer.Ordinal);

            public void RecordType(string key, string clrFullName)
            {
                if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Symbol key must be non-empty.", nameof(key));
                if (string.IsNullOrWhiteSpace(clrFullName)) throw new ArgumentException("clrFullName must be non-empty.", nameof(clrFullName));
                Types[key] = clrFullName;
            }

            public void RecordMethod(string key, IInspectedMethod method)
            {
                if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Symbol key must be non-empty.", nameof(key));
                if (method == null) throw new ArgumentNullException(nameof(method));
                Methods[key] = new MethodSymbol
                {
                    DeclaringType = method.DeclaringTypeFullName,
                    Name = method.Name,
                    ReturnType = method.ReturnTypeFullName,
                    IsStatic = method.IsStatic,
                    ParameterTypes = new List<string>(method.ParameterTypeFullNames),
                    GenericArity = method is InspectedMethodImpl impl ? impl.GenericArity : 0
                };
            }

            public void RecordField(string key, IInspectedField field)
            {
                if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Symbol key must be non-empty.", nameof(key));
                if (field == null) throw new ArgumentNullException(nameof(field));
                Fields[key] = new FieldSymbol
                {
                    DeclaringType = field.DeclaringTypeFullName,
                    Name = field.Name,
                    FieldType = field.FieldTypeFullName,
                    IsStatic = field.IsStatic
                };
            }
        }

        private sealed class ScopedSymbolResolver : ILowLevelSymbolResolver
        {
            private readonly LowLevelSymbolService _owner;
            private readonly string _modId;

            public Assembly GameAssembly { get { return _owner._unrailedPc; } }
            public string GameBuildId { get { return _owner._session.GameBuildId; } }

            public IReadOnlyCollection<string> KnownTypeKeys
            {
                get
                {
                    var keys = new HashSet<string>(_owner._coreSymbols.Map.Types.Keys, StringComparer.Ordinal);
                    lock (_owner._modMapLock)
                    {
                        if (_owner._modStates.TryGetValue(_modId, out ModAnchorState st))
                            foreach (string k in st.Types.Keys) keys.Add(k);
                    }
                    return new ReadOnlyCollection<string>(keys.OrderBy(k => k, StringComparer.Ordinal).ToList());
                }
            }

            public IReadOnlyCollection<string> KnownMethodKeys
            {
                get
                {
                    var keys = new HashSet<string>(_owner._coreSymbols.Map.Methods.Keys, StringComparer.Ordinal);
                    lock (_owner._modMapLock)
                    {
                        if (_owner._modStates.TryGetValue(_modId, out ModAnchorState st))
                            foreach (string k in st.Methods.Keys) keys.Add(k);
                    }
                    return new ReadOnlyCollection<string>(keys.OrderBy(k => k, StringComparer.Ordinal).ToList());
                }
            }

            public IReadOnlyCollection<string> KnownFieldKeys
            {
                get
                {
                    var keys = new HashSet<string>(_owner._coreSymbols.Map.Fields.Keys, StringComparer.Ordinal);
                    lock (_owner._modMapLock)
                    {
                        if (_owner._modStates.TryGetValue(_modId, out ModAnchorState st))
                            foreach (string k in st.Fields.Keys) keys.Add(k);
                    }
                    return new ReadOnlyCollection<string>(keys.OrderBy(k => k, StringComparer.Ordinal).ToList());
                }
            }

            public ScopedSymbolResolver(LowLevelSymbolService owner, string modId)
            {
                _owner = owner;
                _modId = modId;
            }

            public bool TryResolveType(string symbolKey, out Type type)
            {
                type = null;
                if (string.IsNullOrEmpty(symbolKey)) return false;
                lock (_owner._modMapLock)
                {
                    if (_owner._modStates.TryGetValue(_modId, out ModAnchorState st) &&
                        st.Types.TryGetValue(symbolKey, out type) && type != null)
                    {
                        return true;
                    }
                }
                type = _owner._coreSymbols.ResolveType(symbolKey);
                return type != null;
            }

            public bool TryResolveMethod(string symbolKey, out MethodBase method)
            {
                method = null;
                if (string.IsNullOrEmpty(symbolKey)) return false;
                lock (_owner._modMapLock)
                {
                    if (_owner._modStates.TryGetValue(_modId, out ModAnchorState st) &&
                        st.Methods.TryGetValue(symbolKey, out method) && method != null)
                    {
                        return true;
                    }
                }
                method = _owner._coreSymbols.ResolveMethodBase(symbolKey);
                return method != null;
            }

            public bool TryResolveField(string symbolKey, out FieldInfo field)
            {
                field = null;
                if (string.IsNullOrEmpty(symbolKey)) return false;
                lock (_owner._modMapLock)
                {
                    if (_owner._modStates.TryGetValue(_modId, out ModAnchorState st) &&
                        st.Fields.TryGetValue(symbolKey, out field) && field != null)
                    {
                        return true;
                    }
                }
                field = _owner._coreSymbols.ResolveField(symbolKey);
                return field != null;
            }

            public bool TryResolveWagonType(string vanillaWagonKey, out Type wagonClrType)
            {
                wagonClrType = null;
                if (string.IsNullOrEmpty(vanillaWagonKey)) return false;
                if (!_owner._coreSymbols.Map.Wagons.TryGetValue(vanillaWagonKey, out string clrName) || string.IsNullOrEmpty(clrName))
                {
                    return false;
                }
                wagonClrType = _owner._unrailedPc.GetType(clrName, throwOnError: false);
                return wagonClrType != null;
            }

            public bool TryGetVirtualWagonByte(ResourceId customWagonId, out byte virtualWagonByte) =>
                _owner._session.IdMapping.TryGetVirtualWagonByte(customWagonId, out virtualWagonByte);

            public bool TryGetVirtualModuleByte(ResourceId moduleId, out byte virtualModuleByte) =>
                _owner._session.IdMapping.TryGetVirtualModuleByte(moduleId, out virtualModuleByte);

            public bool TryGetEntityNetworkId(ResourceId entityId, out ushort networkId) =>
                _owner._session.IdMapping.TryGetEntityNetId(entityId, out networkId);

            public void RegisterAnchor(CustomSymbolAnchor anchor) =>
                _owner.RegisterAnchor(_modId, anchor);
        }

        private sealed class CecilInspectionContext : ISymbolInspectionContext
        {
            private readonly Dictionary<string, IInspectedType> _typeMap;
            private readonly List<IInspectedMethod> _methodsWithStrings;

            public string GameBuildId { get; }
            public string AssemblySha256 { get; }
            public IReadOnlyList<IInspectedType> Types { get; }

            private CecilInspectionContext(
                string buildId,
                string sha256,
                List<IInspectedType> types,
                Dictionary<string, IInspectedType> typeMap,
                List<IInspectedMethod> methodsWithStrings)
            {
                GameBuildId = buildId;
                AssemblySha256 = sha256;
                Types = new ReadOnlyCollection<IInspectedType>(types);
                _typeMap = typeMap;
                _methodsWithStrings = methodsWithStrings;
            }

            public static CecilInspectionContext Build(byte[] peBytes, string buildId, string sha256)
            {
                var allTypes = new List<IInspectedType>();
                var typeMap = new Dictionary<string, IInspectedType>(StringComparer.Ordinal);
                var methodsWithStrings = new List<IInspectedMethod>();

                using (var ms = new MemoryStream(peBytes, writable: false))
                using (AssemblyDefinition asmDef = AssemblyDefinition.ReadAssembly(ms))
                {
                    foreach (TypeDefinition top in asmDef.MainModule.Types)
                    {
                        VisitTypeRecursive(top, allTypes, typeMap, methodsWithStrings);
                    }
                }

                return new CecilInspectionContext(buildId, sha256, allTypes, typeMap, methodsWithStrings);
            }

            private static void VisitTypeRecursive(
                TypeDefinition td,
                List<IInspectedType> allTypes,
                Dictionary<string, IInspectedType> typeMap,
                List<IInspectedMethod> methodsWithStrings)
            {
                string fullName = FormatCecilType(td);
                var fields = new List<IInspectedField>(td.Fields.Count);
                for (int i = 0; i < td.Fields.Count; i++)
                {
                    FieldDefinition fd = td.Fields[i];
                    fields.Add(new InspectedFieldImpl(fullName, fd.Name, FormatCecilType(fd.FieldType), fd.IsStatic, fd.IsPublic));
                }

                var methods = new List<IInspectedMethod>(td.Methods.Count);
                for (int i = 0; i < td.Methods.Count; i++)
                {
                    MethodDefinition md = td.Methods[i];
                    var pTypes = new string[md.Parameters.Count];
                    for (int p = 0; p < md.Parameters.Count; p++)
                    {
                        pTypes[p] = FormatCecilType(md.Parameters[p].ParameterType);
                    }

                    var strings = new List<string>();
                    HashSet<string> stringSet = null;
                    var calls = new List<InspectedCallTarget>();
                    var accesses = new List<InspectedFieldAccess>();
                    int insCount = 0;

                    if (md.HasBody)
                    {
                        insCount = md.Body.Instructions.Count;
                        for (int k = 0; k < insCount; k++)
                        {
                            Instruction ins = md.Body.Instructions[k];
                            Code code = ins.OpCode.Code;
                            if (code == Code.Ldstr && ins.Operand is string s)
                            {
                                if (stringSet == null) stringSet = new HashSet<string>(StringComparer.Ordinal);
                                if (stringSet.Add(s)) strings.Add(s);
                            }
                            else if ((code == Code.Call || code == Code.Callvirt || code == Code.Newobj) && ins.Operand is MethodReference mr)
                            {
                                var cp = new string[mr.Parameters.Count];
                                for (int p = 0; p < mr.Parameters.Count; p++) cp[p] = FormatCecilType(mr.Parameters[p].ParameterType);
                                calls.Add(new InspectedCallTarget(FormatCecilType(mr.DeclaringType), mr.Name, FormatCecilType(mr.ReturnType), cp));
                            }
                            else if ((code == Code.Ldfld || code == Code.Ldflda || code == Code.Ldsfld || code == Code.Ldsflda || code == Code.Stfld || code == Code.Stsfld) &&
                                     ins.Operand is FieldReference fr)
                            {
                                bool isWrite = code == Code.Stfld || code == Code.Stsfld;
                                accesses.Add(new InspectedFieldAccess(FormatCecilType(fr.DeclaringType), fr.Name, FormatCecilType(fr.FieldType), isWrite));
                            }
                        }
                    }

                    var methodImpl = new InspectedMethodImpl(
                        fullName,
                        md.Name,
                        FormatCecilType(md.ReturnType),
                        md.IsStatic,
                        md.IsPublic,
                        md.IsVirtual,
                        md.IsConstructor,
                        pTypes,
                        strings,
                        calls,
                        accesses,
                        insCount,
                        md.HasGenericParameters ? md.GenericParameters.Count : 0);
                    methods.Add(methodImpl);
                    if (strings.Count > 0) methodsWithStrings.Add(methodImpl);
                }

                var ifaces = new string[td.Interfaces.Count];
                for (int i = 0; i < td.Interfaces.Count; i++) ifaces[i] = FormatCecilType(td.Interfaces[i].InterfaceType);

                var typeImpl = new InspectedTypeImpl(
                    fullName,
                    td.Namespace ?? string.Empty,
                    td.Name ?? string.Empty,
                    td.BaseType != null ? FormatCecilType(td.BaseType) : string.Empty,
                    td.IsEnum,
                    td.IsValueType,
                    td.IsInterface,
                    td.IsAbstract,
                    td.IsSealed,
                    ifaces,
                    fields,
                    methods);
                allTypes.Add(typeImpl);
                typeMap[fullName] = typeImpl;

                if (td.HasNestedTypes)
                {
                    for (int n = 0; n < td.NestedTypes.Count; n++)
                    {
                        VisitTypeRecursive(td.NestedTypes[n], allTypes, typeMap, methodsWithStrings);
                    }
                }
            }

            public bool TryGetType(string fullName, out IInspectedType type)
            {
                type = null;
                if (string.IsNullOrEmpty(fullName)) return false;
                return _typeMap.TryGetValue(fullName, out type);
            }

            public IReadOnlyList<IInspectedMethod> FindMethodsContainingString(string literalSubstring)
            {
                if (string.IsNullOrEmpty(literalSubstring)) return new ReadOnlyCollection<IInspectedMethod>(new IInspectedMethod[0]);
                var hits = new List<IInspectedMethod>();
                for (int i = 0; i < _methodsWithStrings.Count; i++)
                {
                    IInspectedMethod m = _methodsWithStrings[i];
                    for (int s = 0; s < m.StringLiterals.Count; s++)
                    {
                        if (m.StringLiterals[s].IndexOf(literalSubstring, StringComparison.Ordinal) >= 0)
                        {
                            hits.Add(m);
                            break;
                        }
                    }
                }
                return new ReadOnlyCollection<IInspectedMethod>(hits);
            }

            private static string FormatCecilType(TypeReference tr)
            {
                if (tr == null) return string.Empty;
                if (tr is ByReferenceType br) return FormatCecilType(br.ElementType) + "&";
                if (tr is ArrayType ar)
                {
                    string suffix = ar.Rank <= 1 ? "[]" : "[" + new string(',', ar.Rank - 1) + "]";
                    return FormatCecilType(ar.ElementType) + suffix;
                }
                if (tr is GenericInstanceType git)
                {
                    var sb = new StringBuilder();
                    sb.Append(git.ElementType.FullName.Replace('/', '+'));
                    sb.Append('[');
                    for (int i = 0; i < git.GenericArguments.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        sb.Append(FormatCecilType(git.GenericArguments[i]));
                    }
                    sb.Append(']');
                    return sb.ToString();
                }
                return (tr.FullName ?? tr.Name).Replace('/', '+');
            }
        }

        private sealed class InspectedFieldImpl : IInspectedField
        {
            public string DeclaringTypeFullName { get; }
            public string Name { get; }
            public string FieldTypeFullName { get; }
            public bool IsStatic { get; }
            public bool IsPublic { get; }

            public InspectedFieldImpl(string decl, string name, string fieldType, bool isStatic, bool isPublic)
            {
                DeclaringTypeFullName = decl;
                Name = name;
                FieldTypeFullName = fieldType;
                IsStatic = isStatic;
                IsPublic = isPublic;
            }
        }

        private sealed class InspectedMethodImpl : IInspectedMethod
        {
            public string DeclaringTypeFullName { get; }
            public string Name { get; }
            public string ReturnTypeFullName { get; }
            public bool IsStatic { get; }
            public bool IsPublic { get; }
            public bool IsVirtual { get; }
            public bool IsConstructor { get; }
            public IReadOnlyList<string> ParameterTypeFullNames { get; }
            public IReadOnlyList<string> StringLiterals { get; }
            public IReadOnlyList<InspectedCallTarget> OutgoingCalls { get; }
            public IReadOnlyList<InspectedFieldAccess> FieldAccesses { get; }
            public int InstructionCount { get; }
            public int GenericArity { get; }

            public InspectedMethodImpl(
                string decl,
                string name,
                string retType,
                bool isStatic,
                bool isPublic,
                bool isVirtual,
                bool isCtor,
                string[] paramTypes,
                List<string> strings,
                List<InspectedCallTarget> calls,
                List<InspectedFieldAccess> accesses,
                int insCount,
                int genericArity)
            {
                DeclaringTypeFullName = decl;
                Name = name;
                ReturnTypeFullName = retType;
                IsStatic = isStatic;
                IsPublic = isPublic;
                IsVirtual = isVirtual;
                IsConstructor = isCtor;
                ParameterTypeFullNames = new ReadOnlyCollection<string>(paramTypes);
                StringLiterals = new ReadOnlyCollection<string>(strings);
                OutgoingCalls = new ReadOnlyCollection<InspectedCallTarget>(calls);
                FieldAccesses = new ReadOnlyCollection<InspectedFieldAccess>(accesses);
                InstructionCount = insCount;
                GenericArity = genericArity;
            }
        }

        private sealed class InspectedTypeImpl : IInspectedType
        {
            public string FullName { get; }
            public string Namespace { get; }
            public string Name { get; }
            public string BaseTypeFullName { get; }
            public bool IsEnum { get; }
            public bool IsValueType { get; }
            public bool IsInterface { get; }
            public bool IsAbstract { get; }
            public bool IsSealed { get; }
            public IReadOnlyList<string> InterfaceFullNames { get; }
            public IReadOnlyList<IInspectedField> Fields { get; }
            public IReadOnlyList<IInspectedMethod> Methods { get; }

            public InspectedTypeImpl(
                string fullName,
                string ns,
                string name,
                string baseType,
                bool isEnum,
                bool isValueType,
                bool isInterface,
                bool isAbstract,
                bool isSealed,
                string[] ifaces,
                List<IInspectedField> fields,
                List<IInspectedMethod> methods)
            {
                FullName = fullName;
                Namespace = ns;
                Name = name;
                BaseTypeFullName = baseType;
                IsEnum = isEnum;
                IsValueType = isValueType;
                IsInterface = isInterface;
                IsAbstract = isAbstract;
                IsSealed = isSealed;
                InterfaceFullNames = new ReadOnlyCollection<string>(ifaces);
                Fields = new ReadOnlyCollection<IInspectedField>(fields);
                Methods = new ReadOnlyCollection<IInspectedMethod>(methods);
            }
        }
    }
}
