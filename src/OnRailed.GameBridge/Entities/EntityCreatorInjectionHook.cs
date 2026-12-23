using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;
using OnRailed.Runtime.Network;

namespace OnRailed.GameBridge.Entities
{
    public static class EntityCreatorInjectionHook
    {
        private static readonly object LiveInstancesLock = new object();
        private static readonly List<WeakReference> LiveInstances = new List<WeakReference>();

        private static RuntimeSession _session;
        private static DynamicEntityTypeGenerator _generator;
        private static MethodInfo _registerSingleMethod;
        private static FieldInfo _idToTypeField;
        private static FieldInfo _typeToIdField;
        private static FieldInfo _typeToFactoryField;
        private static Action _mappingChangedHandler;
        private static IModLogger _logger;

        public static bool Install(
            Harmony harmony,
            RuntimeSession session,
            SymbolBindingManager symbols,
            DynamicEntityTypeGenerator generator,
            IModLogger logger)
        {
            if (_session != null && _mappingChangedHandler != null)
            {
                _session.IdMapping.MappingChanged -= _mappingChangedHandler;
            }

            _session = session;
            _generator = generator;
            _logger = logger;
            _registerSingleMethod = symbols.ResolveMethod(SymbolKeys.Methods.EntityCreatorRegister);
            _idToTypeField = symbols.ResolveField(SymbolKeys.Fields.EntityCreatorIdToType);
            _typeToIdField = symbols.ResolveField(SymbolKeys.Fields.EntityCreatorTypeToId);
            _typeToFactoryField = symbols.ResolveField(SymbolKeys.Fields.EntityCreatorTypeToFactory);
            MethodInfo registerDefaults = symbols.ResolveMethod(SymbolKeys.Methods.EntityCreatorRegisterDefaults);

            if (_registerSingleMethod == null ||
                registerDefaults == null ||
                _idToTypeField == null ||
                _typeToIdField == null ||
                _typeToFactoryField == null)
            {
                logger?.Error("EntityCreatorHook: Missing EntityCreator method or dictionary field symbols.");
                return false;
            }

            _mappingChangedHandler = ResyncLiveInstances;
            session.IdMapping.MappingChanged += _mappingChangedHandler;

            return MethodLookup.TryPatch(
                harmony,
                registerDefaults,
                prefix: null,
                postfix: new HarmonyMethod(typeof(EntityCreatorInjectionHook), nameof(OnRegisterDefaultsPostfix)),
                logger,
                "EntityCreatorHook: " + symbols.DescribeMethod(SymbolKeys.Methods.EntityCreatorRegisterDefaults) +
                " [inject & auto-resync OnRailed.DynamicEntities 4096..65535]");
        }

        public static void ResyncLiveInstances()
        {
            if (_session == null || _generator == null) return;

            var alive = new List<object>();
            lock (LiveInstancesLock)
            {
                for (int i = LiveInstances.Count - 1; i >= 0; i--)
                {
                    object target = LiveInstances[i].Target;
                    if (target == null)
                    {
                        LiveInstances.RemoveAt(i);
                    }
                    else
                    {
                        alive.Add(target);
                    }
                }
            }

            if (alive.Count == 0) return;

            IReadOnlyDictionary<ushort, ResourceId> activeMap = _session.IdMapping.SnapshotEntityIdToResource();
            for (int i = 0; i < alive.Count; i++)
            {
                ResyncSingleInstance(alive[i], activeMap);
            }

            _logger?.Debug("EntityCreatorHook: Re-synchronized " + alive.Count + " live j.jc instance(s) with updated session ID table.");
        }

        private static void OnRegisterDefaultsPostfix(object __instance)
        {
            if (__instance == null || _session == null || _generator == null || _registerSingleMethod == null)
            {
                return;
            }

            TrackInstance(__instance);

            IReadOnlyDictionary<ushort, ResourceId> activeMap = _session.IdMapping.SnapshotEntityIdToResource();
            if (activeMap.Count == 0)
            {
                return;
            }

            var idToType = _idToTypeField.GetValue(__instance) as Dictionary<ushort, Type>;
            int injected = 0;
            foreach (KeyValuePair<ushort, ResourceId> kvp in activeMap)
            {
                if (!_generator.TryGetBinding(kvp.Value, out GeneratedEntityBinding binding))
                {
                    _logger?.Error(
                        "EntityCreatorHook: Active session mapped ID " + kvp.Key + " -> '" + kvp.Value +
                        "', but no emitted dynamic type exists.");
                    continue;
                }

                if (idToType != null && idToType.ContainsKey(kvp.Key))
                {
                    continue;
                }

                _registerSingleMethod.Invoke(__instance, new object[]
                {
                    kvp.Key,
                    binding.EmittedType,
                    binding.FactoryDelegate
                });
                injected++;
            }

            _logger?.Debug("EntityCreatorHook: Injected " + injected + " dynamic entity registration(s) into j.jc instance.");
        }

        private static void ResyncSingleInstance(object jcInstance, IReadOnlyDictionary<ushort, ResourceId> activeMap)
        {
            try
            {
                var idToType = _idToTypeField.GetValue(jcInstance) as Dictionary<ushort, Type>;
                var typeToId = _typeToIdField.GetValue(jcInstance) as Dictionary<Type, ushort>;
                var typeToFactory = _typeToFactoryField.GetValue(jcInstance) as IDictionary;
                if (idToType == null || typeToFactory == null) return;

                // Remove existing custom registrations (>= 4096) before inserting the updated mapping
                var customIds = new List<ushort>();
                foreach (KeyValuePair<ushort, Type> kvp in idToType)
                {
                    if (kvp.Key >= SessionIdMapping.MinCustomEntityNetId)
                    {
                        customIds.Add(kvp.Key);
                        typeToId?.Remove(kvp.Value);
                        typeToFactory.Remove(kvp.Value);
                    }
                }

                for (int i = 0; i < customIds.Count; i++)
                {
                    idToType.Remove(customIds[i]);
                }

                foreach (KeyValuePair<ushort, ResourceId> kvp in activeMap)
                {
                    if (!_generator.TryGetBinding(kvp.Value, out GeneratedEntityBinding binding))
                    {
                        continue;
                    }

                    idToType[kvp.Key] = binding.EmittedType;
                    if (typeToId != null)
                    {
                        typeToId[binding.EmittedType] = kvp.Key;
                    }
                    typeToFactory[binding.EmittedType] = binding.FactoryDelegate;
                }
            }
            catch (Exception ex)
            {
                _logger?.Error("EntityCreatorHook: Failed re-synchronizing live j.jc instance.", ex);
            }
        }

        private static void TrackInstance(object jcInstance)
        {
            lock (LiveInstancesLock)
            {
                for (int i = LiveInstances.Count - 1; i >= 0; i--)
                {
                    object existing = LiveInstances[i].Target;
                    if (existing == null)
                    {
                        LiveInstances.RemoveAt(i);
                    }
                    else if (ReferenceEquals(existing, jcInstance))
                    {
                        return;
                    }
                }
                LiveInstances.Add(new WeakReference(jcInstance));
            }
        }
    }
}
