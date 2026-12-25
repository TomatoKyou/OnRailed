using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using OnRailed.Api;
using OnRailed.Runtime;
using OnRailed.Runtime.Symbols;

namespace OnRailed.GameBridge.Symbols
{
    public sealed class SymbolBindingManager
    {
        private readonly object _sync = new object();
        private readonly Assembly _unrailedPc;
        private readonly IModLogger _logger;
        private readonly Dictionary<string, Type> _typeCache = new Dictionary<string, Type>(StringComparer.Ordinal);
        private readonly Dictionary<string, MethodBase> _methodCache = new Dictionary<string, MethodBase>(StringComparer.Ordinal);
        private readonly Dictionary<string, FieldInfo> _fieldCache = new Dictionary<string, FieldInfo>(StringComparer.Ordinal);

        public SymbolMap Map { get; }
        public string BindingsPath { get; }
        public bool LoadedFromCache { get; }

        private SymbolBindingManager(Assembly unrailedPc, SymbolMap map, string bindingsPath, bool loadedFromCache, IModLogger logger)
        {
            _unrailedPc = unrailedPc;
            Map = map;
            BindingsPath = bindingsPath;
            LoadedFromCache = loadedFromCache;
            _logger = logger;
        }

        public static SymbolBindingManager LoadOrGenerate(
            RuntimeSession session,
            Assembly unrailedPc,
            byte[] rawUnrailedPcBytes,
            IModLogger logger)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (unrailedPc == null) throw new ArgumentNullException(nameof(unrailedPc));

            string safeBuildId = SanitizeFileName(string.IsNullOrWhiteSpace(session.GameBuildId) ? "unknown" : session.GameBuildId);
            string bindingsDir = Path.Combine(session.GameRoot, "onrailed", "bindings");
            string bindingsPath = Path.Combine(bindingsDir, safeBuildId + ".json");

            string actualSha256 = rawUnrailedPcBytes != null && rawUnrailedPcBytes.Length > 0
                ? AnchorSymbolAnalyzer.ComputeSha256Hex(rawUnrailedPcBytes)
                : string.Empty;

            // 1. Try cached bindings file first
            try
            {
                SymbolMap cached = SymbolMap.Load(bindingsPath);
                if (cached != null && IsCacheValid(cached, session.GameBuildId, actualSha256, unrailedPc))
                {
                    logger?.Info(
                        "SymbolBindings: Loaded cached bindings from '" + bindingsPath + "' (" +
                        cached.Types.Count + " types, " + cached.Methods.Count + " methods, " +
                        cached.Wagons.Count + " wagons).");
                    return new SymbolBindingManager(unrailedPc, cached, bindingsPath, loadedFromCache: true, logger);
                }
                else if (cached != null)
                {
                    logger?.Warn("SymbolBindings: Cached bindings at '" + bindingsPath + "' are stale or incomplete; regenerating via anchor analysis.");
                }
            }
            catch (Exception ex)
            {
                logger?.Warn("SymbolBindings: Could not read cached bindings at '" + bindingsPath + "': " + ex.Message);
            }

            // 2. Regenerate from raw UnrailedPC PE bytes using Mono.Cecil anchor analysis (zero .cctor execution)
            if (rawUnrailedPcBytes == null || rawUnrailedPcBytes.Length == 0)
            {
                throw new InvalidOperationException(
                    "SymbolBindings: No valid cached bindings found at '" + bindingsPath +
                    "' and raw UnrailedPC PE bytes were not supplied for anchor analysis.");
            }

            SymbolAnalysisResult analysis = AnchorSymbolAnalyzer.Analyze(rawUnrailedPcBytes, session.GameBuildId);
            for (int i = 0; i < analysis.Warnings.Count; i++)
            {
                logger?.Warn("SymbolBindings: " + analysis.Warnings[i]);
            }

            if (analysis.MissingRequired.Count > 0)
            {
                logger?.Warn(
                    "SymbolBindings: Anchor analysis missed " + analysis.MissingRequired.Count +
                    " required symbol(s): " + string.Join(", ", analysis.MissingRequired) +
                    "; skipping persistence of incomplete bindings cache.");
            }
            else
            {
                try
                {
                    analysis.Map.SaveAtomic(bindingsPath);
                    logger?.Info(
                        "SymbolBindings: Generated and saved bindings to '" + bindingsPath + "' (" +
                        analysis.Map.Types.Count + " types, " + analysis.Map.Methods.Count + " methods, " +
                        analysis.Map.Wagons.Count + " wagons).");
                }
                catch (Exception ex)
                {
                    logger?.Warn("SymbolBindings: Could not persist generated bindings to '" + bindingsPath + "': " + ex.Message);
                }
            }

            return new SymbolBindingManager(unrailedPc, analysis.Map, bindingsPath, loadedFromCache: false, logger);
        }

        public Type ResolveType(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            lock (_sync)
            {
                if (_typeCache.TryGetValue(key, out Type cached)) return cached;

                if (!Map.Types.TryGetValue(key, out string clrName) || string.IsNullOrEmpty(clrName))
                {
                    _typeCache[key] = null;
                    return null;
                }

                Type resolved = ResolveClrType(clrName, _unrailedPc);
                _typeCache[key] = resolved;
                return resolved;
            }
        }

        public MethodInfo ResolveMethod(string key)
        {
            return ResolveMethodBase(key) as MethodInfo;
        }

        public ConstructorInfo ResolveConstructor(string key)
        {
            return ResolveMethodBase(key) as ConstructorInfo;
        }

        public MethodBase ResolveMethodBase(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            lock (_sync)
            {
                if (_methodCache.TryGetValue(key, out MethodBase cached)) return cached;

                if (!Map.Methods.TryGetValue(key, out MethodSymbol sym) || sym == null)
                {
                    _methodCache[key] = null;
                    return null;
                }

                MethodBase resolved = ResolveMethodSymbol(sym, _unrailedPc);
                _methodCache[key] = resolved;
                return resolved;
            }
        }

        public FieldInfo ResolveField(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            lock (_sync)
            {
                if (_fieldCache.TryGetValue(key, out FieldInfo cached)) return cached;

                if (!Map.Fields.TryGetValue(key, out FieldSymbol sym) || sym == null)
                {
                    _fieldCache[key] = null;
                    return null;
                }

                Type declaring = ResolveClrType(sym.DeclaringType, _unrailedPc);
                if (declaring == null)
                {
                    _fieldCache[key] = null;
                    return null;
                }

                BindingFlags flags = (sym.IsStatic ? BindingFlags.Static : BindingFlags.Instance) |
                                     BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                FieldInfo[] fields = declaring.GetFields(flags);
                FieldInfo resolved = null;
                for (int i = 0; i < fields.Length; i++)
                {
                    FieldInfo f = fields[i];
                    if (string.Equals(f.Name, sym.Name, StringComparison.Ordinal) &&
                        string.Equals(FormatRuntimeType(f.FieldType), sym.FieldType, StringComparison.Ordinal))
                    {
                        resolved = f;
                        break;
                    }
                }

                _fieldCache[key] = resolved;
                return resolved;
            }
        }

        public string DescribeMethod(string key)
        {
            if (Map.Methods.TryGetValue(key, out MethodSymbol sym) && sym != null)
            {
                return sym.DeclaringType + "::" + sym.Name + "(" + string.Join(", ", sym.ParameterTypes) + ")";
            }
            return "<unresolved:" + key + ">";
        }

        private static bool IsCacheValid(SymbolMap map, string expectedBuildId, string actualSha256, Assembly unrailedPc)
        {
            if (map.SchemaVersion != SymbolMap.CurrentSchemaVersion)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(expectedBuildId) &&
                !string.Equals(map.GameBuildId, expectedBuildId, StringComparison.Ordinal))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(actualSha256) &&
                !string.Equals(map.AssemblySha256, actualSha256, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            for (int i = 0; i < SymbolKeys.RequiredTypes.Length; i++)
            {
                string key = SymbolKeys.RequiredTypes[i];
                if (!map.Types.TryGetValue(key, out string clrName) || ResolveClrType(clrName, unrailedPc) == null)
                {
                    return false;
                }
            }

            for (int i = 0; i < SymbolKeys.RequiredMethods.Length; i++)
            {
                string key = SymbolKeys.RequiredMethods[i];
                if (!map.Methods.TryGetValue(key, out MethodSymbol sym) || ResolveMethodSymbol(sym, unrailedPc) == null)
                {
                    return false;
                }
            }

            for (int i = 0; i < SymbolKeys.RequiredFields.Length; i++)
            {
                string key = SymbolKeys.RequiredFields[i];
                if (!map.Fields.TryGetValue(key, out FieldSymbol fsym) || ResolveFieldSymbol(fsym, unrailedPc) == null)
                {
                    return false;
                }
            }

            return true;
        }

        private static FieldInfo ResolveFieldSymbol(FieldSymbol sym, Assembly unrailedPc)
        {
            if (sym == null || string.IsNullOrEmpty(sym.DeclaringType) || string.IsNullOrEmpty(sym.Name))
            {
                return null;
            }

            Type declaring = ResolveClrType(sym.DeclaringType, unrailedPc);
            if (declaring == null) return null;

            BindingFlags flags = (sym.IsStatic ? BindingFlags.Static : BindingFlags.Instance) |
                                 BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            FieldInfo[] fields = declaring.GetFields(flags);
            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo f = fields[i];
                if (string.Equals(f.Name, sym.Name, StringComparison.Ordinal) &&
                    string.Equals(FormatRuntimeType(f.FieldType), sym.FieldType, StringComparison.Ordinal))
                {
                    return f;
                }
            }
            return null;
        }

        private static MethodBase ResolveMethodSymbol(MethodSymbol sym, Assembly unrailedPc)
        {
            if (sym == null || string.IsNullOrEmpty(sym.DeclaringType) || string.IsNullOrEmpty(sym.Name))
            {
                return null;
            }

            Type declaring = ResolveClrType(sym.DeclaringType, unrailedPc);
            if (declaring == null)
            {
                return null;
            }

            BindingFlags flags = (sym.IsStatic ? BindingFlags.Static : BindingFlags.Instance) |
                                 BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

            if (string.Equals(sym.Name, ".ctor", StringComparison.Ordinal))
            {
                ConstructorInfo[] ctors = declaring.GetConstructors(flags);
                for (int i = 0; i < ctors.Length; i++)
                {
                    if (ParametersMatch(ctors[i].GetParameters(), sym.ParameterTypes))
                    {
                        return ctors[i];
                    }
                }
                return null;
            }

            MethodInfo[] methods = declaring.GetMethods(flags);
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo m = methods[i];
                if (!string.Equals(m.Name, sym.Name, StringComparison.Ordinal)) continue;
                if (!string.Equals(FormatRuntimeType(m.ReturnType), sym.ReturnType, StringComparison.Ordinal)) continue;
                if (ParametersMatch(m.GetParameters(), sym.ParameterTypes))
                {
                    return m;
                }
            }

            return null;
        }

        private static bool ParametersMatch(ParameterInfo[] actual, List<string> expected)
        {
            int expectedCount = expected != null ? expected.Count : 0;
            if (actual.Length != expectedCount)
            {
                return false;
            }

            for (int i = 0; i < actual.Length; i++)
            {
                if (!string.Equals(FormatRuntimeType(actual[i].ParameterType), expected[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private static Type ResolveClrType(string clrName, Assembly unrailedPc)
        {
            if (string.IsNullOrEmpty(clrName)) return null;

            Type t = unrailedPc.GetType(clrName, throwOnError: false);
            if (t != null) return t;

            t = Type.GetType(clrName, throwOnError: false);
            if (t != null) return t;

            Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < loaded.Length; i++)
            {
                t = loaded[i].GetType(clrName, throwOnError: false);
                if (t != null) return t;
            }

            return null;
        }

        internal static string FormatRuntimeType(Type type)
        {
            if (type == null) return string.Empty;

            if (type.IsByRef)
            {
                return FormatRuntimeType(type.GetElementType()) + "&";
            }

            if (type.IsArray)
            {
                int rank = type.GetArrayRank();
                string suffix = rank <= 1 ? "[]" : "[" + new string(',', rank - 1) + "]";
                return FormatRuntimeType(type.GetElementType()) + suffix;
            }

            if (type.IsGenericType && !type.IsGenericTypeDefinition)
            {
                Type def = type.GetGenericTypeDefinition();
                Type[] args = type.GetGenericArguments();
                var sb = new StringBuilder();
                sb.Append(def.FullName);
                sb.Append('[');
                for (int i = 0; i < args.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(FormatRuntimeType(args[i]));
                }
                sb.Append(']');
                return sb.ToString();
            }

            return type.FullName ?? type.Name;
        }

        private static string SanitizeFileName(string name)
        {
            var sb = new StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.')
                {
                    sb.Append(c);
                }
                else
                {
                    sb.Append('_');
                }
            }
            return sb.Length > 0 ? sb.ToString() : "unknown";
        }
    }
}
