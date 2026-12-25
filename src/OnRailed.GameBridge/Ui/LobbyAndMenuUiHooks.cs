using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.GameBridge.Persistence;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;

namespace OnRailed.GameBridge.Ui
{
    /// <summary>
    /// Hooks Unrailed's MainMenu and Lobby floor screens (N.Nj / O.OI / O.OH):
    /// 1. Appends "OnRailed v{version}" next to the MainMenu build number (N.Nj::aD).
    /// 2. Places a local interactive "MOD設定" floor panel in the Lobby below the Save Data [Select] panel
    ///    and to the right of the Add Player panel (read-only for non-host clients).
    /// 3. Renders a vertical list of all shared required (Both) mods underneath the "Start Game / Gather Here"
    ///    floor trigger (O.Oh) in the Lobby.
    /// </summary>
    internal static class LobbyAndMenuUiHooks
    {
        [ThreadStatic]
        private static bool _inMenuBuildLabel;

        private static readonly ConditionalWeakTable<object, LobbyUiInjectionState> InjectedLobbies =
            new ConditionalWeakTable<object, LobbyUiInjectionState>();

        private static RuntimeSession _session;
        private static IModLogger _logger;

        private static Type _menuBaseType;       // N.Nj
        private static Type _mainMenuFloorType;  // O.OI
        private static Type _lobbyType;          // O.OH
        private static Type _savePanelType;      // P.Pa
        private static Type _savePanelAltType;   // P.pA
        private static Type _startPanelType;     // O.Oh
        private static Type _floorButtonType;    // P.Pf
        private static Type _floorTextType;      // n.nq
        private static Type _floorVisualType;    // h.hL
        private static Type _playerType;         // P.PK
        private static Type _ioType;             // I.Io
        private static Type _huIdEnumType;       // H.HU+ID
        private static Type _hlStyleEnumType;    // h.hL+A
        private static Type _hnEnumType;         // h.hn
        private static Type _hoEnumType;         // h.hO
        private static Type _jeEnumType;         // j.je

        private static Type _vec3Type;
        private static ConstructorInfo _vec3Ctor;
        private static FieldInfo _vec3XField;
        private static FieldInfo _vec3YField;
        private static Type _vec4Type;
        private static ConstructorInfo _vec4Ctor;

        private static PropertyInfo _entityChildrenProp;// M.Mc::DCw (List<jb>)
        private static FieldInfo _entityChildrenField;
        private static PropertyInfo _entityDisposedProp;// j.jF::DCs (bool)
        private static FieldInfo _entityDisposedField;
        private static PropertyInfo _entityPosProp;     // M.Mc::DCU (Vector3)
        private static FieldInfo _entityPosField;
        private static MethodInfo _entityGetSizeMethod; // Mc::G() -> Vector3
        private static FieldInfo _njSplitInputField;    // N.Nj::CNQ (Add Player panel)
        private static FieldInfo _lobbyIsOnlineField;   // O.OH::CzF
        private static PropertyInfo _entityIsHostProp;  // j.jF::DCq
        private static FieldInfo _entityIsHostField;
        private static PropertyInfo _playerIsLocalProp; // P.PK::DCP
        private static FieldInfo _playerIsLocalField;
        private static MethodInfo _playerGetInputMethod;// P.PK::BG()
        private static MethodInfo _lobbyGetModeMethod;  // O.OH::aT() -> GameMode

        private static ConstructorInfo _pfCtor;
        private static MethodInfo _pfSetPredicateMethod;
        private static ConstructorInfo _nqCtor;
        private static MethodInfo _nqSetPosMethod;      // nq::A(Vector3)
        private static MethodInfo _nqSetSizeMethod;     // nq::b(Vector3)
        private static MethodInfo _nqSetTextMethod;     // nq::A(HU.ID, string, hn, List<KH>)
        private static MethodInfo _nqAttachMenuMethod;  // nq::A(Nj)
        private static MethodInfo _nqGetVisualMethod;   // nq::aR() -> hL

        private static MethodInfo _hlSetFontScaleMethod;// hL::B(float)
        private static MethodInfo _hlSetShowBoxMethod;  // hL::b(bool)
        private static MethodInfo _hlSetBgAlphaMethod;  // hL::A(float)
        private static MethodInfo _hlSetAlignMethod;    // hL::A(hO)
        private static MethodInfo _hlSetFontStyleMethod;// hL::A(hn)
        private static MethodInfo _hlSetTextColorMethod;// hL::A(Vector4)
        private static MethodInfo _hlSetWrapMethod;     // hL::A(float, float)
        private static FieldInfo _hlPaddingField;       // hL::atI

        private sealed class LobbyUiInjectionState
        {
            public object ModSettingsButton;
            public object SharedModsHeader;
            public object SharedModsList;
            public bool LastQuickVs;
            public float LastOhY;
            public float LastPaY;
            public bool LastHadAddPlayer;
        }

        internal static int Install(
            Harmony harmony,
            RuntimeSession session,
            SymbolBindingManager symbols,
            IModLogger logger)
        {
            _session = session;
            _logger = logger;

            ResolveTypesAndMembers(symbols);

            int patched = 0;

            // 1. MainMenu build version suffix: N.Nj::aD() + g.gS::E()
            MethodInfo buildLabelMethod = _menuBaseType?.GetMethod("aD", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            MethodInfo getDisplayVerMethod = symbols.ResolveMethod(SymbolKeys.Methods.VersionGetDisplay);
            if (buildLabelMethod != null && getDisplayVerMethod != null)
            {
                if (MethodLookup.TryPatch(
                    harmony,
                    buildLabelMethod,
                    prefix: new HarmonyMethod(typeof(LobbyAndMenuUiHooks), nameof(OnBuildLabelPrefix)),
                    postfix: null,
                    logger,
                    "MenuVersion: N.Nj::aD() [scope MainMenu build number label]",
                    finalizer: new HarmonyMethod(typeof(LobbyAndMenuUiHooks), nameof(OnBuildLabelFinalizer))))
                {
                    patched++;
                }

                if (MethodLookup.TryPatch(
                    harmony,
                    getDisplayVerMethod,
                    prefix: null,
                    postfix: new HarmonyMethod(typeof(LobbyAndMenuUiHooks), nameof(OnGetDisplayVersionPostfix)),
                    logger,
                    "MenuVersion: " + symbols.DescribeMethod(SymbolKeys.Methods.VersionGetDisplay) + " [append OnRailed version on MainMenu]"))
                {
                    patched++;
                }
            }

            // 2. MainMenu init (O.OI::ac): clear any leftover per-save config scope when returning to MainMenu
            MethodInfo mainMenuInit = _mainMenuFloorType?.GetMethod("ac", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (mainMenuInit != null)
            {
                if (MethodLookup.TryPatch(
                    harmony,
                    mainMenuInit,
                    prefix: null,
                    postfix: new HarmonyMethod(typeof(LobbyAndMenuUiHooks), nameof(OnMainMenuInitPostfix)),
                    logger,
                    "MenuLifecycle: O.OI::ac() [restore global mod config scope on MainMenu]"))
                {
                    patched++;
                }
            }

            // 3. Lobby update (O.OH::A(Io)): inject client-local MOD設定 floor panel & Both-mods list
            MethodInfo lobbyUpdate = _lobbyType != null && _ioType != null
                ? _lobbyType.GetMethod("A", BindingFlags.Public | BindingFlags.Instance, null, new[] { _ioType }, null)
                : null;
            if (lobbyUpdate != null)
            {
                if (MethodLookup.TryPatch(
                    harmony,
                    lobbyUpdate,
                    prefix: null,
                    postfix: new HarmonyMethod(typeof(LobbyAndMenuUiHooks), nameof(OnLobbyUpdatePostfix)),
                    logger,
                    "LobbyUi: O.OH::A(Io) [place MOD設定 floor panel & shared Both-mods list]"))
                {
                    patched++;
                }
            }

            return patched;
        }

        private static void ResolveTypesAndMembers(SymbolBindingManager symbols)
        {
            try
            {
                Assembly gameAsm = symbols.ResolveType(SymbolKeys.Types.Game)?.Assembly;
                if (gameAsm == null) return;

                _menuBaseType = gameAsm.GetType("N.Nj", throwOnError: false);
                _mainMenuFloorType = gameAsm.GetType("O.OI", throwOnError: false);
                _lobbyType = gameAsm.GetType("O.OH", throwOnError: false);
                _savePanelType = gameAsm.GetType("P.Pa", throwOnError: false);
                _savePanelAltType = gameAsm.GetType("P.pA", throwOnError: false);
                _startPanelType = gameAsm.GetType("O.Oh", throwOnError: false);
                _floorButtonType = gameAsm.GetType("P.Pf", throwOnError: false);
                _floorTextType = gameAsm.GetType("n.nq", throwOnError: false);
                _floorVisualType = gameAsm.GetType("h.hL", throwOnError: false);
                _playerType = gameAsm.GetType("P.PK", throwOnError: false);
                _ioType = gameAsm.GetType("I.Io", throwOnError: false);
                _huIdEnumType = gameAsm.GetType("H.HU+ID", throwOnError: false);
                _hlStyleEnumType = gameAsm.GetType("h.hL+A", throwOnError: false);
                _hnEnumType = gameAsm.GetType("h.hn", throwOnError: false);
                _hoEnumType = gameAsm.GetType("h.hO", throwOnError: false);
                _jeEnumType = gameAsm.GetType("j.je", throwOnError: false);

                Type entityBase = symbols.ResolveType(SymbolKeys.Types.EntityBase);
                Type worldEntityBase = gameAsm.GetType("M.Mc", throwOnError: false) ?? _menuBaseType ?? entityBase;
                if (worldEntityBase != null)
                {
                    _entityChildrenProp = worldEntityBase.GetProperty("DCw", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _entityChildrenField = worldEntityBase.GetField("DCw", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _entityDisposedProp = worldEntityBase.GetProperty("DCs", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _entityDisposedField = worldEntityBase.GetField("DCs", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _entityPosProp = worldEntityBase.GetProperty("DCU", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _entityPosField = worldEntityBase.GetField("DCU", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _entityIsHostProp = worldEntityBase.GetProperty("DCq", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _entityIsHostField = worldEntityBase.GetField("DCq", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                }

                if (_entityChildrenProp == null && _entityChildrenField == null)
                {
                    _logger?.Warn("LobbyUi: Could not resolve M.Mc::DCw children member.");
                }
                if (_entityPosProp == null && _entityPosField == null)
                {
                    _logger?.Warn("LobbyUi: Could not resolve M.Mc::DCU position member.");
                }

                _vec3Type = _entityPosProp?.PropertyType ?? _entityPosField?.FieldType;
                if (_vec3Type != null)
                {
                    _vec3Ctor = _vec3Type.GetConstructor(new[] { typeof(float), typeof(float), typeof(float) });
                    _vec3XField = _vec3Type.GetField("X", BindingFlags.Public | BindingFlags.Instance);
                    _vec3YField = _vec3Type.GetField("Y", BindingFlags.Public | BindingFlags.Instance);
                }

                if (_menuBaseType != null)
                {
                    _njSplitInputField = _menuBaseType.GetField("CNQ", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                }

                if (_lobbyType != null)
                {
                    _lobbyIsOnlineField = _lobbyType.GetField("CzF", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _lobbyGetModeMethod = _lobbyType.GetMethod("aT", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                }

                if (_playerType != null)
                {
                    _playerIsLocalProp = _playerType.GetProperty("DCP", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _playerIsLocalField = _playerType.GetField("DCP", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _playerGetInputMethod = _playerType.GetMethod("BG", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                }

                if (_floorButtonType != null)
                {
                    foreach (ConstructorInfo c in _floorButtonType.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
                    {
                        if (c.GetParameters().Length == 9)
                        {
                            _pfCtor = c;
                            break;
                        }
                    }

                    if (_playerType != null)
                    {
                        Type predType = typeof(Predicate<>).MakeGenericType(_playerType);
                        _pfSetPredicateMethod = _floorButtonType.GetMethod("A", BindingFlags.Public | BindingFlags.Instance, null, new[] { predType }, null);
                    }
                }

                if (_floorTextType != null)
                {
                    _entityGetSizeMethod = _floorTextType.GetMethod("G", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                    if (_jeEnumType != null)
                    {
                        _nqCtor = _floorTextType.GetConstructor(new[] { _jeEnumType });
                    }
                    if (_vec3Type != null)
                    {
                        _nqSetPosMethod = _floorTextType.GetMethod("A", BindingFlags.Public | BindingFlags.Instance, null, new[] { _vec3Type }, null);
                        _nqSetSizeMethod = _floorTextType.GetMethod("b", BindingFlags.Public | BindingFlags.Instance, null, new[] { _vec3Type }, null);
                    }
                    if (_menuBaseType != null)
                    {
                        _nqAttachMenuMethod = _floorTextType.GetMethod("A", BindingFlags.Public | BindingFlags.Instance, null, new[] { _menuBaseType }, null);
                    }
                    _nqGetVisualMethod = _floorTextType.GetMethod("aR", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                    foreach (MethodInfo m in _floorTextType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                    {
                        ParameterInfo[] ps = m.GetParameters();
                        if (m.Name == "A" && ps.Length == 4 && ps[0].ParameterType == _huIdEnumType && ps[1].ParameterType == typeof(string))
                        {
                            _nqSetTextMethod = m;
                            break;
                        }
                    }
                }

                if (_floorVisualType != null)
                {
                    _hlSetFontScaleMethod = _floorVisualType.GetMethod("B", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(float) }, null);
                    _hlSetShowBoxMethod = _floorVisualType.GetMethod("b", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(bool) }, null);
                    _hlSetBgAlphaMethod = _floorVisualType.GetMethod("A", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(float) }, null);
                    _hlSetWrapMethod = _floorVisualType.GetMethod("A", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(float), typeof(float) }, null);
                    if (_hoEnumType != null)
                    {
                        _hlSetAlignMethod = _floorVisualType.GetMethod("A", BindingFlags.Public | BindingFlags.Instance, null, new[] { _hoEnumType }, null);
                    }
                    if (_hnEnumType != null)
                    {
                        _hlSetFontStyleMethod = _floorVisualType.GetMethod("A", BindingFlags.Public | BindingFlags.Instance, null, new[] { _hnEnumType }, null);
                    }
                    _hlPaddingField = _floorVisualType.GetField("atI", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    foreach (MethodInfo m in _floorVisualType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                    {
                        ParameterInfo[] ps = m.GetParameters();
                        if (m.Name == "A" && ps.Length == 1 && ps[0].ParameterType.Name == "Vector4")
                        {
                            _hlSetTextColorMethod = m;
                            _vec4Type = ps[0].ParameterType;
                            _vec4Ctor = _vec4Type.GetConstructor(new[] { typeof(float), typeof(float), typeof(float), typeof(float) });
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("LobbyUi: Partial reflection resolution: " + ex.Message);
            }
        }

        private static void OnBuildLabelPrefix()
        {
            _inMenuBuildLabel = true;
        }

        private static Exception OnBuildLabelFinalizer(Exception __exception)
        {
            _inMenuBuildLabel = false;
            return __exception;
        }

        private static void OnGetDisplayVersionPostfix(ref string __result)
        {
            if (!_inMenuBuildLabel || _session == null || string.IsNullOrEmpty(__result))
            {
                return;
            }

            string suffix = "  OnRailed v" + _session.FrameworkVersion;
            if (__result.IndexOf("OnRailed", StringComparison.OrdinalIgnoreCase) < 0)
            {
                __result = __result + suffix;
            }
        }

        private static void OnMainMenuInitPostfix()
        {
            SaveSidecarHooks.ClearActiveLobbySaveSelection();
        }

        private static void OnLobbyUpdatePostfix(object __instance)
        {
            if (__instance == null || _session == null || !_session.HasAnyActiveMods || _vec3Ctor == null)
            {
                return;
            }

            try
            {
                FindLobbyAnchorPanels(__instance, out object savePanel, out object startPanel, out object addPlayerPanel);
                if (savePanel == null || startPanel == null)
                {
                    return;
                }

                bool isQuickVs = IsQuickVsLobby(__instance);
                GetVec3XY(GetEntityPosition(startPanel), out float ohX, out float ohY);
                GetVec3XY(GetEntityPosition(savePanel), out float paX, out float paY);
                bool hasAddPlayer = addPlayerPanel != null && !IsEntityDisposed(addPlayerPanel);

                if (InjectedLobbies.TryGetValue(__instance, out LobbyUiInjectionState existing))
                {
                    bool buttonAlive = existing.ModSettingsButton != null && !IsEntityDisposed(existing.ModSettingsButton);
                    if (buttonAlive)
                    {
                        // Reposition smoothly if game mode switches (Endless <-> QuickVS) or anchor shifts
                        if (existing.LastQuickVs != isQuickVs || Math.Abs(existing.LastOhY - ohY) > 0.05f)
                        {
                            existing.LastQuickVs = isQuickVs;
                            existing.LastOhY = ohY;
                            PositionSharedModsList(existing, ohX, ohY, isQuickVs);
                        }
                        if (Math.Abs(existing.LastPaY - paY) > 0.05f || existing.LastHadAddPlayer != hasAddPlayer)
                        {
                            existing.LastPaY = paY;
                            existing.LastHadAddPlayer = hasAddPlayer;
                            PositionModSettingsButton(existing.ModSettingsButton, savePanel, hasAddPlayer ? addPlayerPanel : null);
                        }
                        return;
                    }
                    InjectedLobbies.Remove(__instance);
                }

                var state = new LobbyUiInjectionState
                {
                    LastQuickVs = isQuickVs,
                    LastOhY = ohY,
                    LastPaY = paY,
                    LastHadAddPlayer = hasAddPlayer
                };

                // Entering a Lobby switches Mod Settings to world-scoped overrides (Main Menu remains defaults)
                if (!IsLobbyReadOnlyForLocalClient(__instance))
                {
                    SaveSidecarHooks.EnterFreshLobbyWorldScope();
                }

                state.ModSettingsButton = CreateLobbyModSettingsButton(__instance, savePanel, hasAddPlayer ? addPlayerPanel : null);
                CreateSharedBothModsList(__instance, state, ohX, ohY, isQuickVs);

                InjectedLobbies.Add(__instance, state);
                _logger?.Info(
                    "LobbyUi: Injected Lobby MOD設定 ground panel (PaY=" + paY.ToString("0.0") +
                    ", HasAddPlayer=" + hasAddPlayer + ") and shared Both-mods list (OhY=" + ohY.ToString("0.0") + ").");
            }
            catch (Exception ex)
            {
                _logger?.Warn("LobbyUi: Error injecting Lobby Mod panels: " + ex.Message);
            }
        }

        private static object CreateLobbyModSettingsButton(object lobby, object savePanel, object addPlayerPanel)
        {
            if (_pfCtor == null || _huIdEnumType == null || _hlStyleEnumType == null || _hnEnumType == null || _jeEnumType == null)
            {
                return null;
            }

            string buttonText = _session.Localization.Get("onrailed:lobby_mod_settings");
            object huNone = Enum.Parse(_huIdEnumType, "None");
            object styleBox = Enum.Parse(_hlStyleEnumType, "BrT");
            object hnDefault = Enum.Parse(_hnEnumType, "aUx");
            object jeLocalOnly = Enum.Parse(_jeEnumType, "BED");

            Delegate onActivate = BuildActivateCallback(lobby);
            object pf = _pfCtor.Invoke(new object[]
            {
                huNone,
                buttonText,
                onActivate,
                styleBox,
                hnDefault,
                jeLocalOnly,
                null,
                true,
                false
            });

            // Restrict activation strictly to the local machine's player entity (PK.DCP == true)
            if (_pfSetPredicateMethod != null)
            {
                Delegate localOnlyPred = BuildLocalPlayerPredicate();
                if (localOnlyPred != null)
                {
                    _pfSetPredicateMethod.Invoke(pf, new object[] { localOnlyPred });
                }
            }

            PositionModSettingsButton(pf, savePanel, addPlayerPanel);
            _nqAttachMenuMethod?.Invoke(pf, new[] { lobby });
            return pf;
        }

        private static void PositionModSettingsButton(object pf, object savePanel, object addPlayerPanel)
        {
            if (pf == null || savePanel == null || _vec3Ctor == null) return;

            GetVec3XY(GetEntityPosition(savePanel), out float paX, out float paY);
            GetVec3XY(GetEntitySize(savePanel), out float paW, out float paH);
            if (paW <= 0.1f) paW = 12f;
            if (paH <= 0.1f) paH = 1.5f;

            // Place directly underneath the Save Data [Select] half (X = paX + 6..paX + paW),
            // and cleanly to the right of Add Player (CNQ) whenever present in offline lobby.
            float x = paX + 6.0f;
            float width = Math.Max(4.5f, (paX + paW) - x);
            float y = paY - paH - 1.0f;
            float height = 1.8f;

            if (addPlayerPanel != null)
            {
                GetVec3XY(GetEntityPosition(addPlayerPanel), out float addX, out float addY);
                GetVec3XY(GetEntitySize(addPlayerPanel), out float addW, out float addH);
                if (addW <= 0.1f) addW = 3.5f;
                if (addH <= 0.1f) addH = 2.5f;

                float minRightOfAdd = addX + addW + 0.5f;
                if (x < minRightOfAdd)
                {
                    x = minRightOfAdd;
                    width = Math.Max(4.5f, (paX + paW) - x);
                }
                y = addY;
                height = addH;
            }

            _nqSetSizeMethod?.Invoke(pf, new[] { MakeVec3(width, height, 1f) });
            object vis = _nqGetVisualMethod?.Invoke(pf, null);
            if (vis != null)
            {
                _hlSetWrapMethod?.Invoke(vis, new object[] { width, 0.55f });
            }
            _nqSetPosMethod?.Invoke(pf, new[] { MakeVec3(x, y, 0f) });
        }

        private static void CreateSharedBothModsList(object lobby, LobbyUiInjectionState state, float ohX, float ohY, bool isQuickVs)
        {
            if (_nqCtor == null || _jeEnumType == null || _huIdEnumType == null || _hnEnumType == null)
            {
                return;
            }

            var bothMods = new List<ModMetadata>();
            IReadOnlyList<ModMetadata> initMods = _session.InitializedModMetadata;
            for (int i = 0; i < initMods.Count; i++)
            {
                if (initMods[i].Environment == ModEnvironment.Both)
                {
                    bothMods.Add(initMods[i]);
                }
            }
            if (bothMods.Count == 0)
            {
                return;
            }

            bothMods.Sort((a, b) => string.Compare(a.Name ?? a.Id, b.Name ?? b.Id, StringComparison.OrdinalIgnoreCase));

            string headerText = _session.Localization.Get("onrailed:lobby_shared_mods_header");
            var lines = new List<string>(bothMods.Count);
            for (int i = 0; i < bothMods.Count; i++)
            {
                string displayName = string.IsNullOrWhiteSpace(bothMods[i].Name) ? bothMods[i].Id : bothMods[i].Name;
                if (displayName.Length > 26)
                {
                    displayName = displayName.Substring(0, 23) + "...";
                }
                lines.Add("・" + displayName + " v" + bothMods[i].Version);
            }

            state.SharedModsHeader = CreateFloorTextBanner(lobby, headerText, width: 7.0f, height: 0.8f, fontScale: 0.56f, r: 1.0f, g: 0.84f, b: 0.40f);
            float listHeight = Math.Max(1.0f, lines.Count * 0.72f + 0.35f);
            state.SharedModsList = CreateFloorTextBanner(lobby, string.Join("\n", lines), width: 7.0f, height: listHeight, fontScale: 0.48f, r: 0.96f, g: 0.97f, b: 1.0f);

            PositionSharedModsList(state, ohX, ohY, isQuickVs);
        }

        private static void PositionSharedModsList(LobbyUiInjectionState state, float ohX, float ohY, bool isQuickVs)
        {
            // O.Oh draws CzS (height 2.5) at ohY, and in QuickVS also draws Czs (height 2.5) at ohY - 3.5 (total 6.0)
            float startPanelHeight = isQuickVs ? 6.0f : 2.5f;
            float headerY = ohY - startPanelHeight - 0.65f;
            if (state.SharedModsHeader != null)
            {
                _nqSetPosMethod?.Invoke(state.SharedModsHeader, new[] { MakeVec3(ohX, headerY, 0f) });
            }
            if (state.SharedModsList != null)
            {
                _nqSetPosMethod?.Invoke(state.SharedModsList, new[] { MakeVec3(ohX, headerY - 0.85f, 0f) });
            }
        }

        private static object CreateFloorTextBanner(
            object lobby,
            string text,
            float width,
            float height,
            float fontScale,
            float r,
            float g,
            float b)
        {
            object jeLocalOnly = Enum.Parse(_jeEnumType, "BED");
            object huNone = Enum.Parse(_huIdEnumType, "None");
            object hnDefault = Enum.Parse(_hnEnumType, "aUx");

            object nq = _nqCtor.Invoke(new[] { jeLocalOnly });
            object vis = _nqGetVisualMethod?.Invoke(nq, null);
            if (vis != null)
            {
                _hlSetFontScaleMethod?.Invoke(vis, new object[] { fontScale });
                _hlSetShowBoxMethod?.Invoke(vis, new object[] { false });
                _hlSetBgAlphaMethod?.Invoke(vis, new object[] { 0f });
                _hlPaddingField?.SetValue(vis, 0.08f);
                if (_hlSetTextColorMethod != null && _vec4Ctor != null)
                {
                    _hlSetTextColorMethod.Invoke(vis, new[] { _vec4Ctor.Invoke(new object[] { r, g, b, 1f }) });
                }
                if (_hlSetAlignMethod != null && _hoEnumType != null)
                {
                    try { _hlSetAlignMethod.Invoke(vis, new[] { Enum.Parse(_hoEnumType, "aUZ") }); } catch { }
                }
                _hlSetFontStyleMethod?.Invoke(vis, new[] { hnDefault });
            }

            _nqSetTextMethod?.Invoke(nq, new object[] { huNone, text, hnDefault, null });
            _nqSetSizeMethod?.Invoke(nq, new[] { MakeVec3(width, height, 1f) });
            _nqAttachMenuMethod?.Invoke(nq, new[] { lobby });
            return nq;
        }

        private static Delegate BuildActivateCallback(object lobby)
        {
            if (_ioType == null || _playerType == null) return null;
            Action<object, object> handler = (ioObj, playerObj) =>
            {
                try
                {
                    object playerInput = playerObj != null && _playerGetInputMethod != null
                        ? _playerGetInputMethod.Invoke(playerObj, null)
                        : null;
                    bool isReadOnly = IsLobbyReadOnlyForLocalClient(lobby);
                    UiDslAndConfigScreenHooks.OpenLobbyModSettings(playerInput, isReadOnly);
                }
                catch (Exception ex)
                {
                    _logger?.Warn("LobbyUi: Failed activating Lobby MOD設定 panel: " + ex.Message);
                }
            };

            Type actionType = typeof(Action<,>).MakeGenericType(_ioType, _playerType);
            ParameterExpression p0 = Expression.Parameter(_ioType, "io");
            ParameterExpression p1 = Expression.Parameter(_playerType, "pk");
            MethodCallExpression call = Expression.Call(
                Expression.Constant(handler),
                typeof(Action<object, object>).GetMethod("Invoke"),
                Expression.Convert(p0, typeof(object)),
                Expression.Convert(p1, typeof(object)));
            return Expression.Lambda(actionType, call, p0, p1).Compile();
        }

        private static Delegate BuildLocalPlayerPredicate()
        {
            if (_playerType == null) return null;
            Func<object, bool> check = playerObj =>
            {
                if (playerObj == null) return false;
                try
                {
                    if (_playerIsLocalProp != null) return (bool)_playerIsLocalProp.GetValue(playerObj, null);
                    if (_playerIsLocalField != null) return (bool)_playerIsLocalField.GetValue(playerObj);
                }
                catch { }
                return true;
            };

            Type predType = typeof(Predicate<>).MakeGenericType(_playerType);
            ParameterExpression p = Expression.Parameter(_playerType, "pk");
            MethodCallExpression call = Expression.Call(
                Expression.Constant(check),
                typeof(Func<object, bool>).GetMethod("Invoke"),
                Expression.Convert(p, typeof(object)));
            return Expression.Lambda(predType, call, p).Compile();
        }

        private static bool IsLobbyReadOnlyForLocalClient(object lobby)
        {
            if (_session != null && _session.Multiplayer.IsConnectedNonHostClient)
            {
                return true;
            }
            if (lobby == null) return false;
            try
            {
                bool isOnline = _lobbyIsOnlineField != null && (bool)_lobbyIsOnlineField.GetValue(lobby);
                if (!isOnline) return false;

                bool isHost = true;
                if (_entityIsHostProp != null) isHost = (bool)_entityIsHostProp.GetValue(lobby, null);
                else if (_entityIsHostField != null) isHost = (bool)_entityIsHostField.GetValue(lobby);
                return !isHost;
            }
            catch
            {
                return false;
            }
        }

        private static void FindLobbyAnchorPanels(object lobby, out object savePanel, out object startPanel, out object addPlayerPanel)
        {
            savePanel = null;
            startPanel = null;
            addPlayerPanel = _njSplitInputField?.GetValue(lobby);

            IEnumerable children = null;
            if (_entityChildrenProp != null) children = _entityChildrenProp.GetValue(lobby, null) as IEnumerable;
            else if (_entityChildrenField != null) children = _entityChildrenField.GetValue(lobby) as IEnumerable;
            if (children == null) return;

            foreach (object child in children)
            {
                if (child == null || IsEntityDisposed(child)) continue;
                if (savePanel == null &&
                    ((_savePanelType != null && _savePanelType.IsInstanceOfType(child)) ||
                     (_savePanelAltType != null && _savePanelAltType.IsInstanceOfType(child))))
                {
                    savePanel = child;
                }
                else if (startPanel == null && _startPanelType != null && _startPanelType.IsInstanceOfType(child))
                {
                    startPanel = child;
                }

                if (savePanel != null && startPanel != null) break;
            }
        }

        private static bool IsQuickVsLobby(object lobby)
        {
            if (lobby == null || _lobbyGetModeMethod == null) return false;
            try
            {
                object mode = _lobbyGetModeMethod.Invoke(lobby, null);
                string name = mode?.ToString();
                return string.Equals(name, "QuickVS", StringComparison.Ordinal) ||
                       string.Equals(name, "QuickVSMerged", StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsEntityDisposed(object entity)
        {
            if (entity == null) return false;
            try
            {
                if (_entityDisposedProp != null) return (bool)_entityDisposedProp.GetValue(entity, null);
                if (_entityDisposedField != null) return (bool)_entityDisposedField.GetValue(entity);
            }
            catch { }
            return false;
        }

        private static object GetEntityPosition(object entity)
        {
            if (entity == null) return null;
            if (_entityPosProp != null) return _entityPosProp.GetValue(entity, null);
            return _entityPosField?.GetValue(entity);
        }

        private static object GetEntitySize(object entity)
        {
            if (entity == null || _entityGetSizeMethod == null) return null;
            try { return _entityGetSizeMethod.Invoke(entity, null); }
            catch { return null; }
        }

        private static void GetVec3XY(object vec3, out float x, out float y)
        {
            x = 0f;
            y = 0f;
            if (vec3 == null) return;
            if (_vec3XField != null) x = (float)_vec3XField.GetValue(vec3);
            if (_vec3YField != null) y = (float)_vec3YField.GetValue(vec3);
        }

        private static object MakeVec3(float x, float y, float z)
        {
            return _vec3Ctor.Invoke(new object[] { x, y, z });
        }
    }
}
