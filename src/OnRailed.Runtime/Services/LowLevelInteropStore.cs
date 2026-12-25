using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Reflection.Emit;
using OnRailed.Api;
using OnRailed.Api.LowLevel;

namespace OnRailed.Runtime.Services
{
    /// <summary>
    /// Decoupled ResourceId-keyed interop registry with runtime Reflection.Emit duck-typed proxy generation.
    /// </summary>
    public sealed class LowLevelInteropStore
    {
        private const string DynamicInteropAssemblyName = "OnRailed.DynamicInterop";

        private readonly object _sync = new object();
        private readonly IModLogger _logger;
        private readonly Dictionary<ResourceId, InteropEntry> _entries =
            new Dictionary<ResourceId, InteropEntry>();
        private readonly Dictionary<string, Type> _proxyTypeCache =
            new Dictionary<string, Type>(StringComparer.Ordinal);
        private AssemblyBuilder _assemblyBuilder;
        private ModuleBuilder _moduleBuilder;
        private int _proxyCounter;

        public LowLevelInteropStore(IModLogger logger)
        {
            _logger = logger;
        }

        public ILowLevelInteropRegistry CreateScopedRegistry(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId))
            {
                throw new ArgumentException("modId must be non-empty.", nameof(modId));
            }
            return new ScopedInteropRegistry(this, modId);
        }

        public void UnpublishAllForMod(string modId)
        {
            if (string.IsNullOrEmpty(modId)) return;
            lock (_sync)
            {
                var toRemove = new List<ResourceId>();
                foreach (KeyValuePair<ResourceId, InteropEntry> kvp in _entries)
                {
                    if (string.Equals(kvp.Value.OwnerModId, modId, StringComparison.Ordinal))
                    {
                        toRemove.Add(kvp.Key);
                    }
                }
                for (int i = 0; i < toRemove.Count; i++)
                {
                    _entries.Remove(toRemove[i]);
                }
            }
        }

        public void Clear()
        {
            lock (_sync)
            {
                _entries.Clear();
            }
        }

        private void Export(string modId, ResourceId endpointId, InteropKind kind, object value)
        {
            if (!endpointId.IsValid)
            {
                throw new ArgumentException("endpointId must be a valid ResourceId.", nameof(endpointId));
            }
            if (!string.Equals(endpointId.Namespace, modId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Mod '" + modId + "' cannot export interop endpoint under foreign namespace '" + endpointId.Namespace + "'.");
            }
            if (value == null)
            {
                throw new ArgumentNullException(nameof(value));
            }

            lock (_sync)
            {
                if (_entries.ContainsKey(endpointId))
                {
                    throw new InvalidOperationException("Interop endpoint '" + endpointId + "' is already exported.");
                }
                _entries[endpointId] = new InteropEntry(modId, kind, value);
            }

            _logger?.Info("Interop: Mod '" + modId + "' exported " + kind + " endpoint '" + endpointId + "'.");
        }

        private bool Contains(ResourceId endpointId)
        {
            if (!endpointId.IsValid) return false;
            lock (_sync)
            {
                return _entries.ContainsKey(endpointId);
            }
        }

        private bool TryImportDelegate(ResourceId endpointId, out Delegate handler)
        {
            handler = null;
            if (!endpointId.IsValid) return false;
            lock (_sync)
            {
                if (_entries.TryGetValue(endpointId, out InteropEntry entry) && entry.Kind == InteropKind.Delegate)
                {
                    handler = entry.Value as Delegate;
                    return handler != null;
                }
            }
            return false;
        }

        private bool TryImportDelegate<TDelegate>(ResourceId endpointId, out TDelegate typedDelegate) where TDelegate : class
        {
            typedDelegate = null;
            if (!typeof(Delegate).IsAssignableFrom(typeof(TDelegate)))
            {
                throw new ArgumentException("TDelegate must be a delegate type.", nameof(TDelegate));
            }
            if (!TryImportDelegate(endpointId, out Delegate raw))
            {
                return false;
            }
            if (raw is TDelegate direct)
            {
                typedDelegate = direct;
                return true;
            }

            Delegate[] invList = raw.GetInvocationList();
            if (invList.Length == 1)
            {
                Delegate rebound = Delegate.CreateDelegate(typeof(TDelegate), invList[0].Target, invList[0].Method, throwOnBindFailure: false);
                if (rebound is TDelegate typed)
                {
                    typedDelegate = typed;
                    return true;
                }
                return false;
            }

            var reboundList = new Delegate[invList.Length];
            for (int i = 0; i < invList.Length; i++)
            {
                Delegate item = Delegate.CreateDelegate(typeof(TDelegate), invList[i].Target, invList[i].Method, throwOnBindFailure: false);
                if (item == null) return false;
                reboundList[i] = item;
            }
            Delegate combined = Delegate.Combine(reboundList);
            if (combined is TDelegate combinedTyped)
            {
                typedDelegate = combinedTyped;
                return true;
            }
            return false;
        }

        private bool TryImportMap(ResourceId endpointId, out IReadOnlyDictionary<string, object> contractMap)
        {
            contractMap = null;
            if (!endpointId.IsValid) return false;
            lock (_sync)
            {
                if (_entries.TryGetValue(endpointId, out InteropEntry entry) && entry.Kind == InteropKind.Map)
                {
                    contractMap = entry.Value as IReadOnlyDictionary<string, object>;
                    return contractMap != null;
                }
            }
            return false;
        }

        private object Invoke(ResourceId endpointId, object[] arguments)
        {
            if (!TryImportDelegate(endpointId, out Delegate handler))
            {
                throw new KeyNotFoundException("No delegate interop endpoint registered for '" + endpointId + "'.");
            }
            return handler.DynamicInvoke(arguments ?? new object[0]);
        }

        private bool TryImportDuckTyped<TInterface>(ResourceId endpointId, out TInterface proxy) where TInterface : class
        {
            proxy = null;
            Type ifaceType = typeof(TInterface);
            if (!ifaceType.IsInterface || !ifaceType.IsVisible)
            {
                throw new ArgumentException("TInterface must be a publicly visible interface type.", nameof(TInterface));
            }
            if (!endpointId.IsValid) return false;

            InteropEntry entry;
            lock (_sync)
            {
                if (!_entries.TryGetValue(endpointId, out entry))
                {
                    return false;
                }
            }

            if (entry.Value is TInterface directMatch)
            {
                proxy = directMatch;
                return true;
            }

            if (entry.Kind == InteropKind.Object)
            {
                return TryCreateObjectProxy(entry.Value, ifaceType, out proxy);
            }

            if (entry.Kind == InteropKind.Map && entry.Value is IReadOnlyDictionary<string, object> map)
            {
                return TryCreateMapProxy(map, ifaceType, out proxy);
            }

            return false;
        }

        private bool TryCreateObjectProxy<TInterface>(object target, Type ifaceType, out TInterface proxy) where TInterface : class
        {
            proxy = null;
            Type targetType = target.GetType();
            List<MethodInfo> ifaceMethods = CollectInterfaceMethods(ifaceType);
            var matchedTargets = new List<MethodInfo>(ifaceMethods.Count);

            bool canDirectCall = targetType.IsVisible && !targetType.IsValueType;
            for (int i = 0; i < ifaceMethods.Count; i++)
            {
                MethodInfo im = ifaceMethods[i];
                if (im.IsGenericMethodDefinition) return false;
                ParameterInfo[] ips = im.GetParameters();
                var pTypes = new Type[ips.Length];
                for (int p = 0; p < ips.Length; p++)
                {
                    pTypes[p] = ips[p].ParameterType;
                    if (pTypes[p].IsByRef && !canDirectCall) return false;
                    if (!pTypes[p].IsVisible) canDirectCall = false;
                }

                MethodInfo tm = targetType.GetMethod(im.Name, BindingFlags.Instance | BindingFlags.Public, null, pTypes, null);
                if (tm == null || !IsReturnCompatible(im.ReturnType, tm.ReturnType))
                {
                    return false;
                }
                if (canDirectCall && (!tm.IsPublic || tm.DeclaringType == null || !tm.DeclaringType.IsVisible || !tm.ReturnType.IsVisible))
                {
                    canDirectCall = false;
                }
                if (!canDirectCall)
                {
                    for (int p = 0; p < pTypes.Length; p++)
                    {
                        if (pTypes[p].IsByRef) return false;
                    }
                }
                matchedTargets.Add(tm);
            }

            if (!canDirectCall)
            {
                var typedInvokers = new Func<object[], object>[ifaceMethods.Count];
                for (int i = 0; i < ifaceMethods.Count; i++)
                {
                    MethodInfo captured = matchedTargets[i];
                    object capturedTarget = target;
                    typedInvokers[i] = args => captured.Invoke(capturedTarget, args);
                }
                string fallbackKey = "obj_ref:" + ifaceType.AssemblyQualifiedName;
                Type fallbackType;
                lock (_sync)
                {
                    if (!_proxyTypeCache.TryGetValue(fallbackKey, out fallbackType))
                    {
                        fallbackType = EmitDuckProxyType(ifaceType, typeof(Func<object[], object>[]), ifaceMethods, null, ProxyDispatchMode.InvokerArray);
                        _proxyTypeCache[fallbackKey] = fallbackType;
                    }
                }
                proxy = Activator.CreateInstance(fallbackType, new object[] { typedInvokers }) as TInterface;
                return proxy != null;
            }

            string cacheKey = "obj:" + ifaceType.AssemblyQualifiedName + "<-" + targetType.AssemblyQualifiedName;
            Type proxyType;
            lock (_sync)
            {
                if (!_proxyTypeCache.TryGetValue(cacheKey, out proxyType))
                {
                    proxyType = EmitDuckProxyType(ifaceType, targetType, ifaceMethods, matchedTargets, ProxyDispatchMode.DirectObject);
                    _proxyTypeCache[cacheKey] = proxyType;
                }
            }

            proxy = Activator.CreateInstance(proxyType, new object[] { target }) as TInterface;
            return proxy != null;
        }

        private bool TryCreateMapProxy<TInterface>(IReadOnlyDictionary<string, object> map, Type ifaceType, out TInterface proxy) where TInterface : class
        {
            proxy = null;
            List<MethodInfo> ifaceMethods = CollectInterfaceMethods(ifaceType);
            var delegates = new Delegate[ifaceMethods.Count];

            for (int i = 0; i < ifaceMethods.Count; i++)
            {
                MethodInfo im = ifaceMethods[i];
                if (im.IsGenericMethodDefinition) return false;
                if (!map.TryGetValue(im.Name, out object rawVal) || !(rawVal is Delegate del))
                {
                    return false;
                }

                MethodInfo invokeSig = del.GetType().GetMethod("Invoke", BindingFlags.Instance | BindingFlags.Public);
                if (invokeSig == null) return false;

                ParameterInfo[] ips = im.GetParameters();
                ParameterInfo[] tps = invokeSig.GetParameters();
                if (ips.Length != tps.Length || !IsReturnCompatible(im.ReturnType, invokeSig.ReturnType))
                {
                    return false;
                }
                for (int p = 0; p < ips.Length; p++)
                {
                    if (ips[p].ParameterType.IsByRef || tps[p].ParameterType.IsByRef)
                    {
                        return false;
                    }
                    if (tps[p].ParameterType != ips[p].ParameterType && !tps[p].ParameterType.IsAssignableFrom(ips[p].ParameterType))
                    {
                        return false;
                    }
                }
                delegates[i] = del;
            }

            string cacheKey = "map:" + ifaceType.AssemblyQualifiedName;
            Type proxyType;
            lock (_sync)
            {
                if (!_proxyTypeCache.TryGetValue(cacheKey, out proxyType))
                {
                    proxyType = EmitDuckProxyType(ifaceType, typeof(Delegate[]), ifaceMethods, null, ProxyDispatchMode.DelegateArray);
                    _proxyTypeCache[cacheKey] = proxyType;
                }
            }

            proxy = Activator.CreateInstance(proxyType, new object[] { delegates }) as TInterface;
            return proxy != null;
        }

        private enum ProxyDispatchMode
        {
            DirectObject,
            DelegateArray,
            InvokerArray
        }

        private Type EmitDuckProxyType(
            Type ifaceType,
            Type backingFieldType,
            List<MethodInfo> ifaceMethods,
            List<MethodInfo> targetMethods,
            ProxyDispatchMode mode)
        {
            EnsureModuleBuilder();
            string typeName = "OnRailed.DynamicInterop.Proxy_" + (++_proxyCounter) + "_" + Sanitize(ifaceType.Name);
            TypeBuilder tb = _moduleBuilder.DefineType(
                typeName,
                TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
                typeof(object),
                new[] { ifaceType });

            FieldBuilder targetField = tb.DefineField("_target", backingFieldType, FieldAttributes.Private | FieldAttributes.InitOnly);

            ConstructorBuilder cb = tb.DefineConstructor(
                MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
                CallingConventions.Standard,
                new[] { backingFieldType });
            ILGenerator cil = cb.GetILGenerator();
            cil.Emit(OpCodes.Ldarg_0);
            cil.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes));
            cil.Emit(OpCodes.Ldarg_0);
            cil.Emit(OpCodes.Ldarg_1);
            cil.Emit(OpCodes.Stfld, targetField);
            cil.Emit(OpCodes.Ret);

            MethodInfo dynamicInvoke = typeof(Delegate).GetMethod("DynamicInvoke", new[] { typeof(object[]) });
            MethodInfo funcInvoke = typeof(Func<object[], object>).GetMethod("Invoke", new[] { typeof(object[]) });

            for (int i = 0; i < ifaceMethods.Count; i++)
            {
                MethodInfo im = ifaceMethods[i];
                ParameterInfo[] ps = im.GetParameters();
                var pTypes = new Type[ps.Length];
                for (int p = 0; p < ps.Length; p++) pTypes[p] = ps[p].ParameterType;

                string explicitName = (im.DeclaringType != null ? im.DeclaringType.FullName : ifaceType.FullName) + "." + im.Name;
                MethodBuilder mb = tb.DefineMethod(
                    explicitName,
                    MethodAttributes.Private | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.Final | MethodAttributes.NewSlot,
                    im.ReturnType,
                    pTypes);
                ILGenerator il = mb.GetILGenerator();

                if (mode == ProxyDispatchMode.DirectObject)
                {
                    MethodInfo tm = targetMethods[i];
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, targetField);
                    for (int p = 0; p < ps.Length; p++)
                    {
                        il.Emit(OpCodes.Ldarg, p + 1);
                    }
                    il.Emit(tm.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, tm);
                    if (im.ReturnType != typeof(void) && tm.ReturnType.IsValueType && !im.ReturnType.IsValueType)
                    {
                        il.Emit(OpCodes.Box, tm.ReturnType);
                    }
                    il.Emit(OpCodes.Ret);
                }
                else
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, targetField);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldelem_Ref);

                    il.Emit(OpCodes.Ldc_I4, ps.Length);
                    il.Emit(OpCodes.Newarr, typeof(object));
                    for (int p = 0; p < ps.Length; p++)
                    {
                        il.Emit(OpCodes.Dup);
                        il.Emit(OpCodes.Ldc_I4, p);
                        il.Emit(OpCodes.Ldarg, p + 1);
                        if (pTypes[p].IsValueType)
                        {
                            il.Emit(OpCodes.Box, pTypes[p]);
                        }
                        il.Emit(OpCodes.Stelem_Ref);
                    }
                    il.Emit(OpCodes.Callvirt, mode == ProxyDispatchMode.InvokerArray ? funcInvoke : dynamicInvoke);
                    if (im.ReturnType == typeof(void))
                    {
                        il.Emit(OpCodes.Pop);
                    }
                    else if (im.ReturnType.IsValueType)
                    {
                        il.Emit(OpCodes.Unbox_Any, im.ReturnType);
                    }
                    else if (im.ReturnType != typeof(object))
                    {
                        il.Emit(OpCodes.Castclass, im.ReturnType);
                    }
                    il.Emit(OpCodes.Ret);
                }

                tb.DefineMethodOverride(mb, im);
            }

            return tb.CreateType();
        }

        private void EnsureModuleBuilder()
        {
            if (_moduleBuilder != null) return;
            var asmName = new AssemblyName(DynamicInteropAssemblyName) { Version = new Version(0, 1, 0, 0) };
            _assemblyBuilder = AppDomain.CurrentDomain.DefineDynamicAssembly(asmName, AssemblyBuilderAccess.Run);
            _moduleBuilder = _assemblyBuilder.DefineDynamicModule(DynamicInteropAssemblyName + ".dll");
        }

        private static List<MethodInfo> CollectInterfaceMethods(Type ifaceType)
        {
            var result = new List<MethodInfo>();
            var seen = new HashSet<MethodInfo>();
            var queue = new Queue<Type>();
            var visited = new HashSet<Type>();
            queue.Enqueue(ifaceType);
            visited.Add(ifaceType);

            while (queue.Count > 0)
            {
                Type cur = queue.Dequeue();
                foreach (MethodInfo m in cur.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    if (seen.Add(m)) result.Add(m);
                }
                foreach (Type parent in cur.GetInterfaces())
                {
                    if (visited.Add(parent)) queue.Enqueue(parent);
                }
            }
            return result;
        }

        private static bool IsReturnCompatible(Type expectedReturn, Type actualReturn)
        {
            if (expectedReturn == typeof(void)) return actualReturn == typeof(void);
            if (actualReturn == typeof(void)) return false;
            return expectedReturn == actualReturn || expectedReturn.IsAssignableFrom(actualReturn);
        }

        private static string Sanitize(string name)
        {
            char[] chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (!char.IsLetterOrDigit(chars[i]) && chars[i] != '_') chars[i] = '_';
            }
            return new string(chars);
        }

        private enum InteropKind
        {
            Delegate,
            Map,
            Object
        }

        private sealed class InteropEntry
        {
            public string OwnerModId { get; }
            public InteropKind Kind { get; }
            public object Value { get; }

            public InteropEntry(string ownerModId, InteropKind kind, object value)
            {
                OwnerModId = ownerModId;
                Kind = kind;
                Value = value;
            }
        }

        private sealed class ScopedInteropRegistry : ILowLevelInteropRegistry
        {
            private readonly LowLevelInteropStore _root;
            private readonly string _modId;

            public ScopedInteropRegistry(LowLevelInteropStore root, string modId)
            {
                _root = root;
                _modId = modId;
            }

            public void ExportDelegate(ResourceId endpointId, Delegate handler) =>
                _root.Export(_modId, endpointId, InteropKind.Delegate, handler);

            public void ExportMap(ResourceId endpointId, IReadOnlyDictionary<string, object> contractMap)
            {
                if (contractMap == null) throw new ArgumentNullException(nameof(contractMap));
                var copy = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, object> kvp in contractMap)
                {
                    copy[kvp.Key] = kvp.Value;
                }
                _root.Export(_modId, endpointId, InteropKind.Map, new ReadOnlyDictionary<string, object>(copy));
            }

            public void ExportObject(ResourceId endpointId, object serviceObject) =>
                _root.Export(_modId, endpointId, InteropKind.Object, serviceObject);

            public bool Contains(ResourceId endpointId) => _root.Contains(endpointId);
            public bool TryImportDelegate(ResourceId endpointId, out Delegate handler) => _root.TryImportDelegate(endpointId, out handler);
            public bool TryImportDelegate<TDelegate>(ResourceId endpointId, out TDelegate typedDelegate) where TDelegate : class =>
                _root.TryImportDelegate(endpointId, out typedDelegate);
            public bool TryImportMap(ResourceId endpointId, out IReadOnlyDictionary<string, object> contractMap) =>
                _root.TryImportMap(endpointId, out contractMap);
            public bool TryImportDuckTyped<TInterface>(ResourceId endpointId, out TInterface proxy) where TInterface : class =>
                _root.TryImportDuckTyped(endpointId, out proxy);
            public object Invoke(ResourceId endpointId, object[] arguments) => _root.Invoke(endpointId, arguments);
        }
    }
}
