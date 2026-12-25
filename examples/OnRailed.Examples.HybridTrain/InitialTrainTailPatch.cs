using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using OnRailed.Api;
using OnRailed.Api.LowLevel;

namespace OnRailed.Examples.HybridTrain
{
    /// <summary>
    /// Uses OnRailed.Api.LowLevel (CustomSymbolAnchor + Scoped Harmony Patch) to append
    /// <see cref="HybridTrainMod.OmniWagonId"/> to the tail of the initial playable train.
    /// Excludes Tutorial and menu/credits background trains and runs only on the host peer.
    /// </summary>
    public static class InitialTrainTailPatch
    {
        public const string KeyAppendCarriage = "hybrid_train.Train.AppendCarriage";
        public const string KeySavedCarriagesField = "hybrid_train.Train.SavedCarriagesField";
        public const string KeySetupEndless = "hybrid_train.Train.SetupEndless";
        public const string KeySetupStandardA = "hybrid_train.Train.SetupStandardA";
        public const string KeySetupStandardB = "hybrid_train.Train.SetupStandardB";
        public const string KeySetupPresetList = "hybrid_train.Train.SetupPresetList";
        public const string KeyTutorialGameMode = "hybrid_train.GameMode.Tutorial";
        public const string KeyWagonTypeEnum = "hybrid_train.WagonTypeEnum";

        private static ILowLevelSymbolResolver _symbols;
        private static IModLogger _logger;
        private static MethodInfo _appendCarriage;
        private static MethodInfo _createWagonByType;
        private static MethodInfo _getCarriages;
        private static MethodInfo _getWagonTypeEnum;
        private static FieldInfo _savedCarriagesField;
        private static FieldInfo _trainSystemTrainsField;
        private static Type _trainSystemType;
        private static Type _tutorialModeType;
        private static Type _wagonTypeEnum;
        private static MemberInfo _entityIsHostMember;
        private static MemberInfo _spatialParentMember;

        public static void RegisterAnchors(ILowLevelModContext lowLevel, IModLogger logger)
        {
            if (lowLevel == null) throw new ArgumentNullException(nameof(lowLevel));
            _symbols = lowLevel.Symbols;
            _logger = logger;
            lowLevel.Symbols.RegisterAnchor(new InitialTrainSymbolAnchor());
        }

        public static void ApplyPatches(ILowLevelModContext lowLevel, IModLogger logger)
        {
            if (lowLevel == null) throw new ArgumentNullException(nameof(lowLevel));
            _symbols = lowLevel.Symbols;
            _logger = logger;

            if (!lowLevel.Symbols.TryResolveMethod(KeyAppendCarriage, out MethodBase appendMb) || !(appendMb is MethodInfo appendMi))
            {
                throw new InvalidOperationException("InitialTrainTailPatch: Could not resolve " + KeyAppendCarriage);
            }
            _appendCarriage = appendMi;

            if (lowLevel.Symbols.TryResolveField(KeySavedCarriagesField, out FieldInfo savedFi))
            {
                _savedCarriagesField = savedFi;
            }
            lowLevel.Symbols.TryResolveType(KeyTutorialGameMode, out _tutorialModeType);
            lowLevel.Symbols.TryResolveType(KeyWagonTypeEnum, out _wagonTypeEnum);
            if (_wagonTypeEnum == null)
            {
                lowLevel.Symbols.TryResolveType("WagonTypeEnum", out _wagonTypeEnum);
            }
            lowLevel.Symbols.TryResolveType("TrainSystem", out _trainSystemType);
            lowLevel.Symbols.TryResolveField("TrainSystem.Trains", out _trainSystemTrainsField);

            if (lowLevel.Symbols.TryResolveMethod("WagonBase.CreateByType", out MethodBase createMb))
            {
                _createWagonByType = createMb as MethodInfo;
            }
            if (lowLevel.Symbols.TryResolveMethod("TrainEntity.GetCarriages", out MethodBase getCarsMb))
            {
                _getCarriages = getCarsMb as MethodInfo;
            }
            if (lowLevel.Symbols.TryResolveMethod("WagonBase.GetTypeEnum", out MethodBase getTypeMb))
            {
                _getWagonTypeEnum = getTypeMb as MethodInfo;
            }

            if (lowLevel.Symbols.TryResolveType("EntityBase", out Type entityBase))
            {
                _entityIsHostMember = (MemberInfo)entityBase.GetProperty("DCq", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                                      ?? entityBase.GetField("DCq", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            }
            if (lowLevel.Symbols.TryResolveType("SpatialBase", out Type spatialBase))
            {
                _spatialParentMember = (MemberInfo)spatialBase.GetProperty("DCW", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
                                       ?? spatialBase.GetField("DCW", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            }

            MethodInfo endlessPrefix = typeof(InitialTrainTailPatch).GetMethod(nameof(SetupEndlessPrefix), BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo endlessPostfix = typeof(InitialTrainTailPatch).GetMethod(nameof(SetupEndlessPostfix), BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo standardPostfix = typeof(InitialTrainTailPatch).GetMethod(nameof(SetupStandardPostfix), BindingFlags.Static | BindingFlags.NonPublic);

            int patched = 0;
            if (lowLevel.Symbols.TryResolveMethod(KeySetupEndless, out MethodBase setupEndless))
            {
                lowLevel.Patches.Patch(
                    setupEndless,
                    new LowLevelPatchSpec.Builder()
                        .WithPrefix(endlessPrefix)
                        .WithPostfix(endlessPostfix)
                        .Build());
                patched++;
            }

            if (lowLevel.Symbols.TryResolveMethod(KeySetupStandardA, out MethodBase setupA))
            {
                lowLevel.Patches.Patch(setupA, new LowLevelPatchSpec.Builder().WithPostfix(standardPostfix).Build());
                patched++;
            }

            if (lowLevel.Symbols.TryResolveMethod(KeySetupStandardB, out MethodBase setupB))
            {
                lowLevel.Patches.Patch(setupB, new LowLevelPatchSpec.Builder().WithPostfix(standardPostfix).Build());
                patched++;
            }

            if (lowLevel.Symbols.TryResolveMethod(KeySetupPresetList, out MethodBase setupPreset))
            {
                lowLevel.Patches.Patch(setupPreset, new LowLevelPatchSpec.Builder().WithPostfix(standardPostfix).Build());
                patched++;
            }

            logger?.Info("InitialTrainTailPatch: Applied " + patched + " scoped Low-Level Harmony patch(es) to append hybrid_train:omni_wagon to initial train tail.");
        }

        private static void SetupEndlessPrefix(object __instance, out bool __state)
        {
            __state = false;
            if (__instance == null || _savedCarriagesField == null) return;
            try
            {
                if (_savedCarriagesField.GetValue(__instance) is ICollection list)
                {
                    __state = list.Count == 0;
                }
            }
            catch
            {
                __state = false;
            }
        }

        private static void SetupEndlessPostfix(object __instance, bool __state)
        {
            if (__state)
            {
                TryAppendOmniWagon(__instance);
            }
        }

        private static void SetupStandardPostfix(object __instance)
        {
            TryAppendOmniWagon(__instance);
        }

        private static void TryAppendOmniWagon(object train)
        {
            if (train == null || _symbols == null || _appendCarriage == null || _createWagonByType == null || _wagonTypeEnum == null)
            {
                return;
            }

            try
            {
                // 1. Host authority only (fail-closed: clients receive replicated carriage from host)
                if (!ReadBoolMember(_entityIsHostMember, train, defaultValue: false))
                {
                    return;
                }

                // 2. Exclude Tutorial & menu/credits background trains
                object parentMode = ReadObjectMember(_spatialParentMember, train);
                if (parentMode == null)
                {
                    return;
                }
                if (_tutorialModeType != null && _tutorialModeType.IsInstanceOfType(parentMode))
                {
                    return;
                }
                if (!IsTrainRegisteredInActiveWorld(parentMode, train))
                {
                    return;
                }

                // 3. Resolve allocated virtual H.HH byte [32..191] for hybrid_train:omni_wagon
                if (!_symbols.TryGetVirtualWagonByte(HybridTrainMod.OmniWagonId, out byte virtualByte))
                {
                    _logger?.Warn("InitialTrainTailPatch: No virtual wagon byte allocated for '" + HybridTrainMod.OmniWagonId + "'.");
                    return;
                }

                // 4. Prevent duplicate append on the same train (fail-closed if carriages cannot be inspected)
                if (!TryCheckTrainContainsWagonByte(train, virtualByte, out bool alreadyPresent) || alreadyPresent)
                {
                    return;
                }

                object enumVal = Enum.ToObject(_wagonTypeEnum, virtualByte);
                object wagon = _createWagonByType.Invoke(null, new object[] { enumVal });
                if (wagon == null)
                {
                    _logger?.Warn("InitialTrainTailPatch: WagonBase.CreateByType returned null for virtual byte " + virtualByte + ".");
                    return;
                }

                _appendCarriage.Invoke(train, new object[] { wagon });
                _logger?.Info("InitialTrainTailPatch: Appended '" + HybridTrainMod.OmniWagonId + "' (byte=" + virtualByte + ") to tail of initial train.");
            }
            catch (Exception ex)
            {
                _logger?.Error("InitialTrainTailPatch: Failed appending omni_wagon to initial train.", ex);
            }
        }

        private static bool IsTrainRegisteredInActiveWorld(object parentMode, object train)
        {
            if (_trainSystemType == null || _trainSystemTrainsField == null)
            {
                return false;
            }

            Type cur = parentMode.GetType();
            while (cur != null && cur != typeof(object))
            {
                foreach (FieldInfo f in cur.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (_trainSystemType.IsAssignableFrom(f.FieldType))
                    {
                        object world = f.GetValue(parentMode);
                        if (world == null) continue;
                        if (_trainSystemTrainsField.GetValue(world) is IList trains)
                        {
                            for (int i = 0; i < trains.Count; i++)
                            {
                                if (ReferenceEquals(trains[i], train)) return true;
                            }
                        }
                    }
                }
                cur = cur.BaseType;
            }
            return false;
        }

        private static bool TryCheckTrainContainsWagonByte(object train, byte targetByte, out bool found)
        {
            found = false;
            if (_getCarriages == null || _getWagonTypeEnum == null) return false;
            try
            {
                if (!(_getCarriages.Invoke(train, null) is IList list)) return false;
                for (int i = 0; i < list.Count; i++)
                {
                    object w = list[i];
                    if (w == null) continue;
                    if (Convert.ToByte(_getWagonTypeEnum.Invoke(w, null)) == targetByte)
                    {
                        found = true;
                        return true;
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool ReadBoolMember(MemberInfo member, object instance, bool defaultValue)
        {
            if (member == null || instance == null) return defaultValue;
            try
            {
                if (member is PropertyInfo p) return Convert.ToBoolean(p.GetValue(instance, null));
                if (member is FieldInfo f) return Convert.ToBoolean(f.GetValue(instance));
            }
            catch
            {
            }
            return defaultValue;
        }

        private static object ReadObjectMember(MemberInfo member, object instance)
        {
            if (member == null || instance == null) return null;
            try
            {
                if (member is PropertyInfo p) return p.GetValue(instance, null);
                if (member is FieldInfo f) return f.GetValue(instance);
            }
            catch
            {
            }
            return null;
        }

        /// <summary>
        /// Pure static IL metadata anchor discovering TrainEntity initial setup &amp; append methods
        /// and Tutorial GameMode without referencing obfuscated CLR names.
        /// </summary>
        public sealed class InitialTrainSymbolAnchor : CustomSymbolAnchor
        {
            public override string AnchorId
            {
                get { return "hybrid_train.initial_train_tail"; }
            }

            public override int SchemaVersion
            {
                get { return 1; }
            }

            public override void Analyze(ISymbolInspectionContext context, ISymbolAnchorOutput output)
            {
                IReadOnlyList<IInspectedMethod> tutHits = context.FindMethodsContainingString("there should be at least 5 initial tracks");
                if (tutHits.Count == 0)
                {
                    throw new InvalidOperationException("Could not locate Tutorial mode anchor string.");
                }

                IInspectedMethod tutorialMethod = tutHits[0];
                output.RecordType(KeyTutorialGameMode, tutorialMethod.DeclaringTypeFullName);

                // Find TrainEntity and SetupStandardA (ao) called from Tutorial setup
                IInspectedType trainType = null;
                IInspectedMethod setupStandardA = null;
                string appendName = null;
                string wagonBaseName = null;
                var fourNewObjTypes = new HashSet<string>(StringComparer.Ordinal);

                for (int i = 0; i < tutorialMethod.OutgoingCalls.Count; i++)
                {
                    InspectedCallTarget call = tutorialMethod.OutgoingCalls[i];
                    if (call.ParameterTypeFullNames.Count != 0 || call.ReturnTypeFullName != "System.Void") continue;
                    if (!context.TryGetType(call.DeclaringTypeFullName, out IInspectedType candType)) continue;

                    IInspectedMethod candMethod = FindDeclaredMethod(candType, call.MethodName, 0, "System.Void");
                    if (candMethod == null) continue;

                    var ctors = new HashSet<string>(StringComparer.Ordinal);
                    var oneArgVoidCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                    var oneArgParamType = new Dictionary<string, string>(StringComparer.Ordinal);

                    for (int c = 0; c < candMethod.OutgoingCalls.Count; c++)
                    {
                        InspectedCallTarget inner = candMethod.OutgoingCalls[c];
                        if (inner.MethodName == ".ctor" && inner.ParameterTypeFullNames.Count == 0)
                        {
                            ctors.Add(inner.DeclaringTypeFullName);
                        }
                        else if (inner.DeclaringTypeFullName == candType.FullName &&
                                 inner.ReturnTypeFullName == "System.Void" &&
                                 inner.ParameterTypeFullNames.Count == 1)
                        {
                            string key = inner.MethodName;
                            oneArgVoidCounts[key] = oneArgVoidCounts.TryGetValue(key, out int prev) ? prev + 1 : 1;
                            oneArgParamType[key] = inner.ParameterTypeFullNames[0];
                        }
                    }

                    if (ctors.Count == 4)
                    {
                        foreach (KeyValuePair<string, int> kvp in oneArgVoidCounts)
                        {
                            if (kvp.Value == 4)
                            {
                                trainType = candType;
                                setupStandardA = candMethod;
                                appendName = kvp.Key;
                                wagonBaseName = oneArgParamType[kvp.Key];
                                fourNewObjTypes = ctors;
                                break;
                            }
                        }
                    }
                    if (trainType != null) break;
                }

                if (trainType == null || setupStandardA == null || appendName == null || wagonBaseName == null)
                {
                    throw new InvalidOperationException("Could not resolve TrainEntity initial setup method from Tutorial anchor.");
                }

                output.RecordMethod(KeySetupStandardA, setupStandardA);

                // Verify append method takes (wagonBase), does NOT call List.Remove, and calls (Int32, wagonBase) overload on trainType
                IInspectedMethod appendMethod = null;
                for (int i = 0; i < trainType.Methods.Count; i++)
                {
                    IInspectedMethod m = trainType.Methods[i];
                    if (m.IsStatic || m.IsConstructor || m.ReturnTypeFullName != "System.Void") continue;
                    if (m.Name != appendName || m.ParameterTypeFullNames.Count != 1 || m.ParameterTypeFullNames[0] != wagonBaseName) continue;

                    bool callsRemove = false;
                    bool callsInsertAtIndex = false;
                    for (int c = 0; c < m.OutgoingCalls.Count; c++)
                    {
                        InspectedCallTarget call = m.OutgoingCalls[c];
                        if (call.MethodName == "Remove") callsRemove = true;
                        if (call.DeclaringTypeFullName == trainType.FullName &&
                            call.ReturnTypeFullName == "System.Void" &&
                            call.ParameterTypeFullNames.Count == 2 &&
                            call.ParameterTypeFullNames[0] == "System.Int32" &&
                            call.ParameterTypeFullNames[1] == wagonBaseName)
                        {
                            callsInsertAtIndex = true;
                        }
                    }
                    if (!callsRemove && callsInsertAtIndex)
                    {
                        appendMethod = m;
                        break;
                    }
                }
                if (appendMethod == null)
                {
                    throw new InvalidOperationException("Could not verify Train.AppendCarriage semantics (must insert at index, not remove).");
                }
                output.RecordMethod(KeyAppendCarriage, appendMethod);

                // First pass: locate SetupPresetList (A(IEnumerable<HH>)) to obtain exact WagonTypeEnum CLR name
                IInspectedMethod setupStandardB = null;
                IInspectedMethod setupEndless = null;
                IInspectedMethod setupPresetList = null;
                string savedCarriagesFieldName = null;
                string wagonTypeEnumName = null;

                for (int i = 0; i < trainType.Methods.Count; i++)
                {
                    IInspectedMethod m = trainType.Methods[i];
                    if (m.IsStatic || m.IsConstructor || m.ReturnTypeFullName != "System.Void") continue;
                    if (m.ParameterTypeFullNames.Count == 1 &&
                        m.ParameterTypeFullNames[0].StartsWith("System.Collections.Generic.IEnumerable`1[", StringComparison.Ordinal) &&
                        m.ParameterTypeFullNames[0].EndsWith("]", StringComparison.Ordinal))
                    {
                        bool callsAppend = false;
                        for (int c = 0; c < m.OutgoingCalls.Count; c++)
                        {
                            InspectedCallTarget call = m.OutgoingCalls[c];
                            if (call.DeclaringTypeFullName == trainType.FullName && call.MethodName == appendName &&
                                call.ParameterTypeFullNames.Count == 1 && call.ParameterTypeFullNames[0] == wagonBaseName)
                            {
                                callsAppend = true;
                                break;
                            }
                        }
                        if (callsAppend)
                        {
                            setupPresetList = m;
                            string p = m.ParameterTypeFullNames[0];
                            int open = p.IndexOf('[');
                            wagonTypeEnumName = p.Substring(open + 1, p.Length - open - 2);
                            break;
                        }
                    }
                }

                // Second pass: distinguish SetupEndless (reads List<...<WagonTypeEnum>...> CHu) vs SetupStandardB (no saved list read)
                for (int i = 0; i < trainType.Methods.Count; i++)
                {
                    IInspectedMethod m = trainType.Methods[i];
                    if (m.IsStatic || m.IsConstructor || m.ReturnTypeFullName != "System.Void") continue;
                    if (m.ParameterTypeFullNames.Count != 0 || m.Name == setupStandardA.Name) continue;

                    var ctors = new HashSet<string>(StringComparer.Ordinal);
                    int appendCalls = 0;
                    string readListField = null;
                    for (int c = 0; c < m.OutgoingCalls.Count; c++)
                    {
                        InspectedCallTarget call = m.OutgoingCalls[c];
                        if (call.MethodName == ".ctor" && call.ParameterTypeFullNames.Count == 0) ctors.Add(call.DeclaringTypeFullName);
                        if (call.DeclaringTypeFullName == trainType.FullName && call.MethodName == appendName &&
                            call.ParameterTypeFullNames.Count == 1 && call.ParameterTypeFullNames[0] == wagonBaseName)
                        {
                            appendCalls++;
                        }
                    }
                    for (int a = 0; a < m.FieldAccesses.Count; a++)
                    {
                        InspectedFieldAccess acc = m.FieldAccesses[a];
                        if (!acc.IsWrite && acc.DeclaringTypeFullName == trainType.FullName &&
                            acc.FieldTypeFullName.StartsWith("System.Collections.Generic.List`1[", StringComparison.Ordinal) &&
                            (string.IsNullOrEmpty(wagonTypeEnumName) || acc.FieldTypeFullName.IndexOf(wagonTypeEnumName, StringComparison.Ordinal) >= 0))
                        {
                            readListField = acc.FieldName;
                            break;
                        }
                    }

                    if (ctors.SetEquals(fourNewObjTypes) && appendCalls >= 4)
                    {
                        if (readListField != null)
                        {
                            setupEndless = m;
                            savedCarriagesFieldName = readListField;
                        }
                        else
                        {
                            setupStandardB = m;
                        }
                    }
                }

                if (setupEndless != null) output.RecordMethod(KeySetupEndless, setupEndless);
                if (setupStandardB != null) output.RecordMethod(KeySetupStandardB, setupStandardB);
                if (setupPresetList != null) output.RecordMethod(KeySetupPresetList, setupPresetList);
                if (!string.IsNullOrEmpty(wagonTypeEnumName)) output.RecordType(KeyWagonTypeEnum, wagonTypeEnumName);

                if (!string.IsNullOrEmpty(savedCarriagesFieldName))
                {
                    for (int i = 0; i < trainType.Fields.Count; i++)
                    {
                        if (trainType.Fields[i].Name == savedCarriagesFieldName)
                        {
                            output.RecordField(KeySavedCarriagesField, trainType.Fields[i]);
                            break;
                        }
                    }
                }
            }

            private static IInspectedMethod FindDeclaredMethod(IInspectedType type, string name, int paramCount, string retType)
            {
                for (int i = 0; i < type.Methods.Count; i++)
                {
                    IInspectedMethod m = type.Methods[i];
                    if (!m.IsStatic && !m.IsConstructor && m.Name == name &&
                        m.ParameterTypeFullNames.Count == paramCount && m.ReturnTypeFullName == retType)
                    {
                        return m;
                    }
                }
                return null;
            }
        }
    }
}
