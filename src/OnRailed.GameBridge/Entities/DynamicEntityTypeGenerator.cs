using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using OnRailed.Api;
using OnRailed.Api.Content;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime.Hashing;
using OnRailed.Runtime.Network;

namespace OnRailed.GameBridge.Entities
{
    public sealed class GeneratedEntityBinding
    {
        public ResourceId Id { get; }
        public ReplicableEntityCategory Category { get; }
        public Type EmittedType { get; }
        public Delegate FactoryDelegate { get; }

        public GeneratedEntityBinding(
            ResourceId id,
            ReplicableEntityCategory category,
            Type emittedType,
            Delegate factoryDelegate)
        {
            Id = id;
            Category = category;
            EmittedType = emittedType;
            FactoryDelegate = factoryDelegate;
        }
    }

    /// <summary>
    /// Emits a unique sealed CLR subclass in dynamic assembly 'OnRailed.DynamicEntities' for every registered
    /// ResourceId so Unrailed's j.jc 1-to-1 Dictionary&lt;Type, ushort&gt; / Dictionary&lt;ushort, Type&gt; invariant
    /// holds across Multiplayer (N.NB), Save/Load (N.NA), and Replay (N.Nb) with zero collisions (Design Section 3.2).
    /// </summary>
    public sealed class DynamicEntityTypeGenerator
    {
        public const string DynamicAssemblyName = "OnRailed.DynamicEntities";
        public const string DynamicTypeNamespace = "OnRailed.Dynamic";
        private const string FallbackVanillaWagonModel = "BoxWagon_1";

        private readonly SymbolBindingManager _symbols;
        private readonly IModLogger _logger;
        private readonly Dictionary<ResourceId, GeneratedEntityBinding> _bindings =
            new Dictionary<ResourceId, GeneratedEntityBinding>();
        private readonly HashSet<string> _usedTypeNames = new HashSet<string>(StringComparer.Ordinal);

        private AssemblyBuilder _assemblyBuilder;
        private ModuleBuilder _moduleBuilder;

        public IReadOnlyDictionary<ResourceId, GeneratedEntityBinding> Bindings =>
            new ReadOnlyDictionary<ResourceId, GeneratedEntityBinding>(_bindings);

        public DynamicEntityTypeGenerator(SymbolBindingManager symbols, IModLogger logger = null)
        {
            _symbols = symbols ?? throw new ArgumentNullException(nameof(symbols));
            _logger = logger;
        }

        public bool TryGetBinding(ResourceId id, out GeneratedEntityBinding binding) =>
            _bindings.TryGetValue(id, out binding);

        public int GenerateAll(IReadOnlyList<ReplicableEntityDescriptor> descriptors)
        {
            if (descriptors == null || descriptors.Count == 0)
            {
                _logger?.Info("DynamicEntities: 0 custom replicable entities registered; skipping dynamic assembly emission.");
                return 0;
            }

            EnsureModuleBuilder();

            Type entityBaseType = RequireType(SymbolKeys.Types.EntityBase);
            Type funcJfDelegateType = typeof(Func<>).MakeGenericType(entityBaseType);

            ConstructorInfo wagonBaseCtor = RequireCtor(SymbolKeys.Methods.WagonBaseCtor);
            ConstructorInfo locoBaseCtor = RequireCtor(SymbolKeys.Methods.LocomotiveBaseCtor);
            ConstructorInfo itemPropBaseCtor = RequireCtor(SymbolKeys.Methods.ItemPropBaseCtor);
            ConstructorInfo colliderRadiusCtor = RequireCtor(SymbolKeys.Methods.ColliderShapeRadiusCtor);
            ConstructorInfo tileBaseCtor = RequireCtor(SymbolKeys.Methods.TileBaseCtor);

            ConstructorInfo resourceIdCtor = typeof(ResourceId).GetConstructor(new[] { typeof(string), typeof(string) });
            MethodInfo getDefIdInterface = typeof(IModdedEntityProxy).GetProperty(nameof(IModdedEntityProxy.DefinitionId)).GetGetMethod();
            MethodInfo getCategoryInterface = typeof(IModdedEntityProxy).GetProperty(nameof(IModdedEntityProxy.Category)).GetGetMethod();

            int generated = 0;
            for (int i = 0; i < descriptors.Count; i++)
            {
                ReplicableEntityDescriptor desc = descriptors[i];
                if (_bindings.ContainsKey(desc.Id))
                {
                    continue;
                }

                Type parentType = ResolveParentType(desc.Category);
                if (!parentType.IsVisible || parentType.IsSealed)
                {
                    throw new InvalidOperationException(
                        "DynamicEntities: Base entity type '" + parentType.FullName + "' must be publicly visible and non-sealed.");
                }

                string fullTypeName = BuildUniqueClrTypeName(desc.Category, desc.Id);

                TypeBuilder tb = _moduleBuilder.DefineType(
                    fullTypeName,
                    TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
                    parentType,
                    new[] { typeof(IModdedEntityProxy) });

                // Emit public parameterless .ctor() calling the exact verified UnrailedPC base constructor
                ConstructorBuilder ctorBuilder = tb.DefineConstructor(
                    MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
                    CallingConventions.Standard,
                    Type.EmptyTypes);

                EmitBaseConstructorCall(
                    ctorBuilder.GetILGenerator(),
                    desc,
                    wagonBaseCtor,
                    locoBaseCtor,
                    itemPropBaseCtor,
                    colliderRadiusCtor,
                    tileBaseCtor);

                // Implement any unimplemented abstract virtual methods on parentType hierarchy for future-build resilience
                EmitAbstractMethodStubs(tb, parentType);

                // Implement IModdedEntityProxy.DefinitionId & IModdedEntityProxy.Category
                EmitProxyInterfaceMembers(tb, desc.Id, desc.Category, resourceIdCtor, getDefIdInterface, getCategoryInterface);

                Type emittedType = tb.CreateType();
                ConstructorInfo emittedCtor = emittedType.GetConstructor(Type.EmptyTypes);

                // Compile strongly-typed System.Func<j.jF> factory delegate required by j.jc::A(ushort, Type, Func<j.jF>)
                var dm = new DynamicMethod(
                    "Create__" + emittedType.Name,
                    entityBaseType,
                    Type.EmptyTypes,
                    typeof(DynamicEntityTypeGenerator).Module,
                    skipVisibility: true);
                ILGenerator dmIl = dm.GetILGenerator();
                dmIl.Emit(OpCodes.Newobj, emittedCtor);
                dmIl.Emit(OpCodes.Ret);
                Delegate factoryDelegate = dm.CreateDelegate(funcJfDelegateType);

                _bindings[desc.Id] = new GeneratedEntityBinding(desc.Id, desc.Category, emittedType, factoryDelegate);
                generated++;
            }

            _logger?.Info("DynamicEntities: Emitted " + generated + " dynamic entity proxy type(s) in '" + DynamicAssemblyName + "'.");
            return generated;
        }

        private void EnsureModuleBuilder()
        {
            if (_moduleBuilder != null) return;

            var asmName = new AssemblyName(DynamicAssemblyName)
            {
                Version = new Version(0, 1, 0, 0)
            };
            _assemblyBuilder = AppDomain.CurrentDomain.DefineDynamicAssembly(asmName, AssemblyBuilderAccess.Run);
            _moduleBuilder = _assemblyBuilder.DefineDynamicModule(DynamicAssemblyName + ".dll");
        }

        private Type ResolveParentType(ReplicableEntityCategory category)
        {
            switch (category)
            {
                case ReplicableEntityCategory.Wagon:
                    return RequireType(SymbolKeys.Types.WagonBase);
                case ReplicableEntityCategory.Locomotive:
                    return RequireType(SymbolKeys.Types.LocomotiveBase);
                case ReplicableEntityCategory.Item:
                case ReplicableEntityCategory.Entity:
                    return RequireType(SymbolKeys.Types.ItemPropBase);
                case ReplicableEntityCategory.Tile:
                    return RequireType(SymbolKeys.Types.TileBase);
                default:
                    throw new ArgumentOutOfRangeException(nameof(category), "Unsupported ReplicableEntityCategory: " + category);
            }
        }

        private static void EmitBaseConstructorCall(
            ILGenerator il,
            ReplicableEntityDescriptor desc,
            ConstructorInfo wagonBaseCtor,
            ConstructorInfo locoBaseCtor,
            ConstructorInfo itemPropBaseCtor,
            ConstructorInfo colliderRadiusCtor,
            ConstructorInfo tileBaseCtor)
        {
            switch (desc.Category)
            {
                case ReplicableEntityCategory.Wagon:
                {
                    var def = (WagonDefinition)desc.Definition;
                    // Pass safe vanilla model fallback until M4 injects custom models into L.Lg
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldstr, FallbackVanillaWagonModel);
                    il.Emit(OpCodes.Ldc_R4, def.Footprint.X);
                    il.Emit(OpCodes.Ldc_R4, def.Footprint.Y);
                    il.Emit(OpCodes.Ldc_I4_1); // j.je.BEd = 1 (replicated)
                    il.Emit(OpCodes.Call, wagonBaseCtor);
                    il.Emit(OpCodes.Ret);
                    break;
                }
                case ReplicableEntityCategory.Locomotive:
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Call, locoBaseCtor);
                    il.Emit(OpCodes.Ret);
                    break;
                }
                case ReplicableEntityCategory.Item:
                {
                    var def = (ItemDefinition)desc.Definition;
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldc_R4, 0f);
                    il.Emit(OpCodes.Ldc_R4, 0.5f);
                    il.Emit(OpCodes.Ldc_R4, 0f);
                    il.Emit(OpCodes.Ldc_R4, def.CollisionRadius);
                    il.Emit(OpCodes.Newobj, colliderRadiusCtor);
                    il.Emit(OpCodes.Call, itemPropBaseCtor);
                    il.Emit(OpCodes.Ret);
                    break;
                }
                case ReplicableEntityCategory.Entity:
                {
                    var def = (EntityDefinition)desc.Definition;
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldc_R4, def.Size.X);
                    il.Emit(OpCodes.Ldc_R4, def.Size.Y);
                    il.Emit(OpCodes.Ldc_R4, 0f);
                    il.Emit(OpCodes.Ldc_R4, def.CollisionRadius);
                    il.Emit(OpCodes.Newobj, colliderRadiusCtor);
                    il.Emit(OpCodes.Call, itemPropBaseCtor);
                    il.Emit(OpCodes.Ret);
                    break;
                }
                case ReplicableEntityCategory.Tile:
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldc_I4_1); // j.je.BEd = 1 (replicated)
                    il.Emit(OpCodes.Call, tileBaseCtor);
                    il.Emit(OpCodes.Ret);
                    break;
                }
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        private static void EmitProxyInterfaceMembers(
            TypeBuilder tb,
            ResourceId id,
            ReplicableEntityCategory category,
            ConstructorInfo resourceIdCtor,
            MethodInfo getDefIdInterface,
            MethodInfo getCategoryInterface)
        {
            MethodBuilder getDefMb = tb.DefineMethod(
                "get_DefinitionId",
                MethodAttributes.Public | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.NewSlot | MethodAttributes.Virtual,
                typeof(ResourceId),
                Type.EmptyTypes);
            ILGenerator defIl = getDefMb.GetILGenerator();
            defIl.Emit(OpCodes.Ldstr, id.Namespace);
            defIl.Emit(OpCodes.Ldstr, id.Path);
            defIl.Emit(OpCodes.Newobj, resourceIdCtor);
            defIl.Emit(OpCodes.Ret);
            tb.DefineMethodOverride(getDefMb, getDefIdInterface);

            PropertyBuilder defProp = tb.DefineProperty(nameof(IModdedEntityProxy.DefinitionId), PropertyAttributes.None, typeof(ResourceId), null);
            defProp.SetGetMethod(getDefMb);

            MethodBuilder getCatMb = tb.DefineMethod(
                "get_Category",
                MethodAttributes.Public | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.NewSlot | MethodAttributes.Virtual,
                typeof(ReplicableEntityCategory),
                Type.EmptyTypes);
            ILGenerator catIl = getCatMb.GetILGenerator();
            catIl.Emit(OpCodes.Ldc_I4, (int)category);
            catIl.Emit(OpCodes.Ret);
            tb.DefineMethodOverride(getCatMb, getCategoryInterface);

            PropertyBuilder catProp = tb.DefineProperty(nameof(IModdedEntityProxy.Category), PropertyAttributes.None, typeof(ReplicableEntityCategory), null);
            catProp.SetGetMethod(getCatMb);
        }

        private static void EmitAbstractMethodStubs(TypeBuilder tb, Type parentType)
        {
            var concreteBaseDefinitions = new HashSet<MethodInfo>();
            var abstractMethods = new List<MethodInfo>();

            for (Type cur = parentType; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                MethodInfo[] methods = cur.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo m = methods[i];
                    if (!m.IsVirtual) continue;
                    MethodInfo baseDef = m.GetBaseDefinition();
                    if (!m.IsAbstract)
                    {
                        concreteBaseDefinitions.Add(baseDef);
                    }
                    else if (!concreteBaseDefinitions.Contains(baseDef))
                    {
                        abstractMethods.Add(m);
                        concreteBaseDefinitions.Add(baseDef);
                    }
                }
            }

            for (int i = 0; i < abstractMethods.Count; i++)
            {
                MethodInfo abs = abstractMethods[i];
                if (!abs.IsPublic && !abs.IsFamily && !abs.IsFamilyOrAssembly)
                {
                    throw new InvalidOperationException(
                        "DynamicEntities: Cannot override internal abstract method '" + abs.DeclaringType.FullName + "::" + abs.Name + "'.");
                }

                ParameterInfo[] ps = abs.GetParameters();
                var paramTypes = new Type[ps.Length];
                for (int p = 0; p < ps.Length; p++) paramTypes[p] = ps[p].ParameterType;

                MethodAttributes vis = abs.IsPublic
                    ? MethodAttributes.Public
                    : (abs.IsFamilyOrAssembly ? MethodAttributes.FamORAssem : MethodAttributes.Family);

                MethodBuilder mb = tb.DefineMethod(
                    abs.Name,
                    vis | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.ReuseSlot,
                    abs.ReturnType,
                    paramTypes);

                ILGenerator il = mb.GetILGenerator();
                // Zero-initialize any out parameters
                for (int p = 0; p < ps.Length; p++)
                {
                    if (ps[p].ParameterType.IsByRef && ps[p].IsOut)
                    {
                        Type elem = ps[p].ParameterType.GetElementType();
                        il.Emit(OpCodes.Ldarg, p + 1);
                        il.Emit(OpCodes.Initobj, elem);
                    }
                }

                if (abs.ReturnType != typeof(void))
                {
                    LocalBuilder retLocal = il.DeclareLocal(abs.ReturnType);
                    il.Emit(OpCodes.Ldloca_S, retLocal);
                    il.Emit(OpCodes.Initobj, abs.ReturnType);
                    il.Emit(OpCodes.Ldloc, retLocal);
                }

                il.Emit(OpCodes.Ret);
                tb.DefineMethodOverride(mb, abs);
            }
        }

        private string BuildUniqueClrTypeName(ReplicableEntityCategory category, ResourceId id)
        {
            var sb = new StringBuilder();
            sb.Append(DynamicTypeNamespace).Append('.').Append(category).Append("__").Append(id.Namespace).Append("__");

            for (int i = 0; i < id.Path.Length; i++)
            {
                char c = id.Path[i];
                if (char.IsLetterOrDigit(c) || c == '_')
                {
                    sb.Append(c);
                }
                else if (c == '/')
                {
                    sb.Append("__");
                }
                else
                {
                    sb.Append('_');
                }
            }

            string baseCandidate = sb.ToString();
            string candidate = baseCandidate;
            int salt = 0;
            while (!_usedTypeNames.Add(candidate))
            {
                string hash = XxHash64.ComputeHex(Encoding.UTF8.GetBytes(category + ":" + id + ":" + salt++));
                candidate = baseCandidate + "_" + hash;
            }

            return candidate;
        }

        private Type RequireType(string key)
        {
            Type t = _symbols.ResolveType(key);
            if (t == null)
            {
                throw new InvalidOperationException("DynamicEntities: Required runtime type symbol '" + key + "' could not be resolved.");
            }
            return t;
        }

        private ConstructorInfo RequireCtor(string key)
        {
            ConstructorInfo c = _symbols.ResolveConstructor(key);
            if (c == null || (!c.IsPublic && !c.IsFamily && !c.IsFamilyOrAssembly))
            {
                throw new InvalidOperationException("DynamicEntities: Required accessible constructor symbol '" + key + "' could not be resolved.");
            }
            return c;
        }
    }
}
