using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.Api.Config;
using OnRailed.GameBridge.Persistence;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;
using OnRailed.Runtime.Config;
using OnRailed.Runtime.Ui;

namespace OnRailed.GameBridge.Ui
{
    /// <summary>
    /// Mounts mod assets/ui/*.ui.json documents into L.Lg::D(string) and injects an auto-generated
    /// native "Mods" tab into Unrailed's Settings screen (H.Ha) backed by every loaded mod's IModConfig,
    /// with non-focusable headers, clean decimal slider formatting, live description footer,
    /// per-save scope saving, and direct Lobby panel opening (read-only for non-host clients).
    /// </summary>
    internal static class UiDslAndConfigScreenHooks
    {
        private static readonly ConditionalWeakTable<object, object> NonFocusableElements =
            new ConditionalWeakTable<object, object>();
        private static readonly ConditionalWeakTable<object, string> RowHelpTexts =
            new ConditionalWeakTable<object, string>();
        private static readonly ConditionalWeakTable<object, object> ActiveHelpFooters =
            new ConditionalWeakTable<object, object>();

        private static RuntimeSession _session;
        private static IModLogger _logger;

        private static Type _settingsScreenType;
        private static ConstructorInfo _settingsScreenCtor;
        private static MethodInfo _settingsScreenShowMethod;
        private static FieldInfo _settingsUiParserField;
        private static MethodInfo _registerWidgetMethod;
        private static MethodInfo _uiParserFindByFormIdMethod;
        private static Type _uiElementBaseType;
        private static Type _uiLayoutBaseType;   // L.LJ (base of both m.ms and n.nJ "lr")
        private static Type _uiContainerType;
        private static Type _uiSwitchType;
        private static Type _uiTextLabelType;
        private static Type _uiSliderType;

        private static MethodInfo _uiLayoutChildrenMethod; // L.LJ::b() -> IList<If>

        private static ConstructorInfo _textLabelCtor;
        private static MethodInfo _textLabelSetTextMethod;
        private static MethodInfo _textLabelSetScaleMethod;
        private static MethodInfo _textLabelSetColorMethod;
        private static MethodInfo _textLabelSetAutoWidthMethod;

        private static ConstructorInfo _containerCtor;
        private static MethodInfo _containerAddChildMethod;
        private static MethodInfo _containerUpdateMethod;
        private static FieldInfo _containerChildrenField;
        private static FieldInfo _containerSelectedIdxField;
        private static FieldInfo _containerScrollOffsetField;
        private static FieldInfo _containerVisibleCountField;
        private static FieldInfo _containerStackingField;

        private static FieldInfo _elemFormIdField;
        private static FieldInfo _elemHasFocusField;
        private static FieldInfo _elemMinWidthField;
        private static FieldInfo _elemPaddingField;
        private static FieldInfo _elemMarginField;
        private static FieldInfo _elemBgColorField;
        private static FieldInfo _elemEnabledColorField;
        private static FieldInfo _elemAlignField;
        private static FieldInfo _elemAxisMatchField;
        private static FieldInfo _textLabelFontField;
        private static HashSet<char> _cachedSupportedFontChars;

        private static MethodInfo _switchSetIndexMethod;
        private static FieldInfo _sliderLabelField;

        private static ConstructorInfo _toggleCtor;
        private static FieldInfo _toggleOnChangedField;
        private static ConstructorInfo _sliderCtor;
        private static FieldInfo _sliderOnChangedField;
        private static ConstructorInfo _selectCtor;
        private static MethodInfo _selectAddChildMethod;
        private static MethodInfo _selectGetIndexMethod;
        private static FieldInfo _selectOnChangedField;

        private static Type _xnaColorType;
        private static ConstructorInfo _xnaColorRgbaCtor;
        private static Type _xnaVector4Type;
        private static ConstructorInfo _xnaVector4Ctor;

        private static Delegate _cachedModHeaderDelegate;
        private static Delegate _cachedSectionHeaderDelegate;
        private static Delegate _cachedNoticeBannerDelegate;
        private static Delegate _cachedToggleDelegate;
        private static Delegate _cachedNumberDelegate;
        private static Delegate _cachedEnumDelegate;
        private static Delegate _cachedReadOnlyRowDelegate;
        private static Delegate _cachedHelpFooterDelegate;

        private static bool _anyConfigEdited;
        private static bool _pendingForceReadOnly;
        private static bool _pendingLobbyDirectMode;
        private static object _currentHelpFooterLabel;
        private static string _lastDisplayedHelpText;

        internal static int Install(
            Harmony harmony,
            RuntimeSession session,
            SymbolBindingManager symbols,
            IModLogger logger,
            out bool essentialOk)
        {
            _session = session;
            _logger = logger;

            _settingsScreenType = symbols.ResolveType(SymbolKeys.Types.SettingsScreen);
            _settingsUiParserField = symbols.ResolveField(SymbolKeys.Fields.SettingsScreenUiParser);
            _registerWidgetMethod = symbols.ResolveMethod(SymbolKeys.Methods.UiParserRegisterWidget);
            _uiElementBaseType = symbols.ResolveType(SymbolKeys.Types.UiElementBase);
            _uiTextLabelType = symbols.ResolveType(SymbolKeys.Types.UiTextLabel);
            _uiSliderType = symbols.ResolveType(SymbolKeys.Types.UiSliderWidget);

            _textLabelCtor = symbols.ResolveConstructor(SymbolKeys.Methods.UiTextLabelCtor);
            _toggleCtor = symbols.ResolveConstructor(SymbolKeys.Methods.UiToggleWidgetCtor);
            _toggleOnChangedField = symbols.ResolveField(SymbolKeys.Fields.UiToggleOnChanged);
            _sliderCtor = symbols.ResolveConstructor(SymbolKeys.Methods.UiSliderWidgetCtor);
            _sliderOnChangedField = symbols.ResolveField(SymbolKeys.Fields.UiSliderOnChanged);
            _selectCtor = symbols.ResolveConstructor(SymbolKeys.Methods.UiSelectWidgetCtor);
            _selectAddChildMethod = symbols.ResolveMethod(SymbolKeys.Methods.UiSelectWidgetAddChild);
            _selectGetIndexMethod = symbols.ResolveMethod(SymbolKeys.Methods.UiSelectWidgetGetIndex);
            _selectOnChangedField = symbols.ResolveField(SymbolKeys.Fields.UiSelectOnChanged);

            ResolveExtendedUiReflection(symbols);

            int patched = 0;

            bool uiJsonOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.AssetLoadUiJson),
                prefix: new HarmonyMethod(typeof(UiDslAndConfigScreenHooks), nameof(OnLoadUiJsonPrefix)),
                postfix: null,
                logger,
                "UiDsl: " + symbols.DescribeMethod(SymbolKeys.Methods.AssetLoadUiJson) + " [serve mod *.ui.json & generated onrailed_mods.settings.json]");
            if (uiJsonOk) patched++;

            bool menusOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.SettingsScreenGetMenus),
                prefix: null,
                postfix: new HarmonyMethod(typeof(UiDslAndConfigScreenHooks), nameof(OnGetSettingsMenusPostfix)),
                logger,
                "UiConfig: " + symbols.DescribeMethod(SymbolKeys.Methods.SettingsScreenGetMenus) + " [append native Mods tab to Settings.ui]");
            if (menusOk) patched++;

            bool widgetsOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.SettingsScreenRegisterAccessibility),
                prefix: null,
                postfix: new HarmonyMethod(typeof(UiDslAndConfigScreenHooks), nameof(OnRegisterSettingsWidgetsPostfix)),
                logger,
                "UiConfig: " + symbols.DescribeMethod(SymbolKeys.Methods.SettingsScreenRegisterAccessibility) + " [register OnRailed config widgets]");
            if (widgetsOk) patched++;

            bool closeOk = MethodLookup.TryPatch(
                harmony,
                symbols.ResolveMethod(SymbolKeys.Methods.SettingsScreenOnClose),
                prefix: null,
                postfix: new HarmonyMethod(typeof(UiDslAndConfigScreenHooks), nameof(OnSettingsClosePostfix)),
                logger,
                "UiConfig: " + symbols.DescribeMethod(SymbolKeys.Methods.SettingsScreenOnClose) + " [flush dirty/save-scoped mod configs]");
            if (closeOk) patched++;

            if (_containerUpdateMethod != null)
            {
                if (MethodLookup.TryPatch(
                    harmony,
                    _containerUpdateMethod,
                    prefix: new HarmonyMethod(typeof(UiDslAndConfigScreenHooks), nameof(OnContainerUpdatePrefix)),
                    postfix: new HarmonyMethod(typeof(UiDslAndConfigScreenHooks), nameof(OnContainerUpdatePostfix)),
                    logger,
                    "UiConfig: " + _containerUpdateMethod.DeclaringType.FullName + "::" + _containerUpdateMethod.Name + " [skip non-focusable Mod headers & update help footer]"))
                {
                    patched++;
                }
            }

            essentialOk = uiJsonOk &&
                          menusOk &&
                          widgetsOk &&
                          closeOk &&
                          _settingsUiParserField != null &&
                          _registerWidgetMethod != null &&
                          _uiElementBaseType != null &&
                          _textLabelCtor != null &&
                          _toggleCtor != null &&
                          _toggleOnChangedField != null &&
                          _sliderCtor != null &&
                          _sliderOnChangedField != null &&
                          _selectCtor != null &&
                          _selectAddChildMethod != null &&
                          _selectGetIndexMethod != null &&
                          _selectOnChangedField != null;

            return patched;
        }

        private static void ResolveExtendedUiReflection(SymbolBindingManager symbols)
        {
            try
            {
                Assembly gameAsm = _uiElementBaseType?.Assembly;
                if (gameAsm == null) return;

                if (_settingsScreenType != null)
                {
                    foreach (ConstructorInfo c in _settingsScreenType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    {
                        if (c.GetParameters().Length == 1)
                        {
                            _settingsScreenCtor = c;
                            break;
                        }
                    }
                    _settingsScreenShowMethod = _settingsScreenType.GetMethod("F", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                }

                Type uiParserType = symbols.ResolveType(SymbolKeys.Types.UiParser);
                if (uiParserType != null)
                {
                    _uiParserFindByFormIdMethod = uiParserType.GetMethod("c", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(string) }, null);
                }

                // m.ms is the base class of n.nx (UiSliderWidget); L.LJ is the base class of m.ms and n.nJ ("lr")
                _uiContainerType = _uiSliderType?.BaseType;
                _uiLayoutBaseType = _uiContainerType?.BaseType;
                if (_uiLayoutBaseType != null)
                {
                    _uiLayoutChildrenMethod = _uiLayoutBaseType.GetMethod("b", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                }
                _uiSwitchType = gameAsm.GetType("M.Mz", throwOnError: false);
                if (_uiSwitchType != null)
                {
                    _switchSetIndexMethod = _uiSwitchType.GetMethod("A", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(int) }, null);
                }

                // Resolve XNA Color & Vector4 from I.If field types (avoid hard assembly reference)
                if (_uiElementBaseType != null)
                {
                    _elemFormIdField = _uiElementBaseType.GetField("awr", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _elemHasFocusField = _uiElementBaseType.GetField("awv", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _elemMinWidthField = _uiElementBaseType.GetField("awQ", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _elemPaddingField = _uiElementBaseType.GetField("awN", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _elemMarginField = _uiElementBaseType.GetField("awn", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _elemBgColorField = _uiElementBaseType.GetField("awP", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _elemEnabledColorField = _uiElementBaseType.GetField("awp", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _elemAlignField = _uiElementBaseType.GetField("awO", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    _elemAxisMatchField = _uiElementBaseType.GetField("awo", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

                    _xnaColorType = _elemBgColorField?.FieldType;
                    if (_xnaColorType != null)
                    {
                        _xnaColorRgbaCtor = _xnaColorType.GetConstructor(new[] { typeof(int), typeof(int), typeof(int), typeof(int) });
                    }
                    _xnaVector4Type = _elemPaddingField?.FieldType;
                    if (_xnaVector4Type != null)
                    {
                        _xnaVector4Ctor = _xnaVector4Type.GetConstructor(new[] { typeof(float), typeof(float), typeof(float), typeof(float) });
                    }
                }

                if (_uiTextLabelType != null)
                {
                    _textLabelFontField = _uiTextLabelType.GetField("BWO", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                    _textLabelSetTextMethod = _uiTextLabelType.GetMethod("a", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(string) }, null)
                        ?? _uiTextLabelType.GetMethod("A", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(string) }, null);
                    _textLabelSetScaleMethod = _uiTextLabelType.GetMethod("B", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(float) }, null);
                    _textLabelSetAutoWidthMethod = _uiTextLabelType.GetMethod("A", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(bool) }, null);
                    if (_xnaColorType != null)
                    {
                        _textLabelSetColorMethod = _uiTextLabelType.GetMethod("A", BindingFlags.Public | BindingFlags.Instance, null, new[] { _xnaColorType }, null);
                    }
                }

                if (_uiContainerType != null)
                {
                    _containerCtor = _uiContainerType.GetConstructor(Type.EmptyTypes);
                    _containerAddChildMethod = _uiContainerType.GetMethod("A", BindingFlags.Public | BindingFlags.Instance, null, new[] { _uiElementBaseType }, null);
                    _containerChildrenField = _uiContainerType.GetField("CKh", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                    _containerSelectedIdxField = _uiContainerType.GetField("CKM", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                    _containerScrollOffsetField = _uiContainerType.GetField("CKL", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                    _containerVisibleCountField = _uiContainerType.GetField("CKl", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                    _containerStackingField = _uiContainerType.GetField("CKJ", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

                    // Find override bool A(GameTime, iZ)
                    foreach (MethodInfo m in _uiContainerType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    {
                        if (m.Name == "A" && m.ReturnType == typeof(bool) && m.GetParameters().Length == 2)
                        {
                            _containerUpdateMethod = m;
                            break;
                        }
                    }
                }

                if (_uiSliderType != null && _uiTextLabelType != null)
                {
                    foreach (FieldInfo f in _uiSliderType.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance))
                    {
                        if (f.FieldType == _uiTextLabelType)
                        {
                            _sliderLabelField = f;
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.Warn("UiConfig: Partial extended UI reflection resolution: " + ex.Message);
            }
        }

        /// <summary>
        /// Opens the Mod Settings screen directly from the Lobby ground panel,
        /// pre-selected on the Mods tab with focus directly on the first configurable item.
        /// Non-host clients open in read-only mode mirroring Host settings.
        /// </summary>
        internal static bool OpenLobbyModSettings(object playerInput, bool forceReadOnly)
        {
            if (_session == null || _settingsScreenCtor == null || _settingsScreenShowMethod == null)
            {
                _logger?.Warn("UiConfig: Cannot open Lobby Mod Settings (SettingsScreen ctor/show unresolved).");
                return false;
            }

            try
            {
                _pendingForceReadOnly = forceReadOnly || _session.Multiplayer.IsConnectedNonHostClient;
                _pendingLobbyDirectMode = true;
                _anyConfigEdited = false;

                object settingsScreen = _settingsScreenCtor.Invoke(new[] { playerInput });
                if (settingsScreen == null)
                {
                    _pendingForceReadOnly = false;
                    _pendingLobbyDirectMode = false;
                    return false;
                }

                // Pre-select the Mods tab (index 0 when lobbyDirectMode filters Menus to Mods only)
                // and move focus directly onto the Mod Settings list so the player can scroll/edit immediately!
                object uiParser = _settingsUiParserField?.GetValue(settingsScreen);
                if (uiParser != null && _uiParserFindByFormIdMethod != null)
                {
                    object menuDiv = _uiParserFindByFormIdMethod.Invoke(uiParser, new object[] { "menuDiv" });
                    object switchElem = _uiParserFindByFormIdMethod.Invoke(uiParser, new object[] { "switch" });
                    object contentDiv = _uiParserFindByFormIdMethod.Invoke(uiParser, new object[] { ModConfigUiGenerator.ContentFormId });

                    int tabIndex = 0;
                    if (menuDiv != null && _containerChildrenField != null)
                    {
                        var menuChildren = _containerChildrenField.GetValue(menuDiv) as IList;
                        if (menuChildren != null && menuChildren.Count > 0)
                        {
                            tabIndex = menuChildren.Count - 1;
                        }
                    }

                    if (menuDiv != null)
                    {
                        _containerSelectedIdxField?.SetValue(menuDiv, tabIndex);
                        _elemHasFocusField?.SetValue(menuDiv, false);
                    }
                    if (switchElem != null && _switchSetIndexMethod != null)
                    {
                        _switchSetIndexMethod.Invoke(switchElem, new object[] { tabIndex });
                    }
                    if (contentDiv != null)
                    {
                        SnapContainerToFirstFocusable(contentDiv);
                        _elemHasFocusField?.SetValue(contentDiv, true);
                    }
                }

                _settingsScreenShowMethod.Invoke(settingsScreen, null);
                return true;
            }
            catch (Exception ex)
            {
                _pendingForceReadOnly = false;
                _pendingLobbyDirectMode = false;
                _logger?.Error("UiConfig: Failed opening Lobby Mod Settings UI.", ex);
                return false;
            }
        }

        private static bool OnLoadUiJsonPrefix(string __0, ref string __result)
        {
            if (_session == null || string.IsNullOrWhiteSpace(__0))
            {
                return true;
            }

            if (string.Equals(__0, ModConfigUiGenerator.SettingsDocumentName, StringComparison.OrdinalIgnoreCase))
            {
                _currentHelpFooterLabel = null;
                _lastDisplayedHelpText = null;
                __result = ModConfigUiGenerator.GenerateSettingsUiJson(
                    _session,
                    forceReadOnly: _pendingForceReadOnly,
                    lobbyDirectMode: _pendingLobbyDirectMode);
                return false;
            }

            if (_session.Assets.TryGetUiJson(__0, out string modJson))
            {
                __result = modJson;
                return false;
            }

            return true;
        }

        private static void OnGetSettingsMenusPostfix(ref List<string[]> __result)
        {
            if (_session == null || __result == null)
            {
                return;
            }

            if (_pendingLobbyDirectMode)
            {
                // When opened from the dedicated Lobby "MOD設定" ground panel, show ONLY the Mod Settings tab
                __result = new List<string[]>
                {
                    new[]
                    {
                        ModConfigUiGenerator.SettingsMenuLabelKey,
                        ModConfigUiGenerator.SettingsMenuTabId
                    }
                };
                return;
            }

            if (!_session.HasAnyActiveMods)
            {
                return;
            }

            for (int i = 0; i < __result.Count; i++)
            {
                if (__result[i] != null && __result[i].Length >= 2 &&
                    string.Equals(__result[i][1], ModConfigUiGenerator.SettingsMenuTabId, StringComparison.Ordinal))
                {
                    return;
                }
            }

            __result.Add(new[]
            {
                ModConfigUiGenerator.SettingsMenuLabelKey,
                ModConfigUiGenerator.SettingsMenuTabId
            });
        }

        private static void OnRegisterSettingsWidgetsPostfix(object __instance)
        {
            if (__instance == null || _session == null || _settingsUiParserField == null ||
                _registerWidgetMethod == null || _uiElementBaseType == null)
            {
                return;
            }

            try
            {
                object uiParser = _settingsUiParserField.GetValue(__instance);
                if (uiParser == null) return;

                if (_cachedModHeaderDelegate == null) _cachedModHeaderDelegate = BuildTypedWidgetDelegate(CreateModHeaderWidget);
                if (_cachedSectionHeaderDelegate == null) _cachedSectionHeaderDelegate = BuildTypedWidgetDelegate(CreateSectionHeaderWidget);
                if (_cachedNoticeBannerDelegate == null) _cachedNoticeBannerDelegate = BuildTypedWidgetDelegate(CreateNoticeBannerWidget);
                if (_cachedToggleDelegate == null) _cachedToggleDelegate = BuildTypedWidgetDelegate(CreateToggleWidget);
                if (_cachedNumberDelegate == null) _cachedNumberDelegate = BuildTypedWidgetDelegate(CreateNumberWidget);
                if (_cachedEnumDelegate == null) _cachedEnumDelegate = BuildTypedWidgetDelegate(CreateEnumWidget);
                if (_cachedReadOnlyRowDelegate == null) _cachedReadOnlyRowDelegate = BuildTypedWidgetDelegate(CreateReadOnlyRowWidget);
                if (_cachedHelpFooterDelegate == null) _cachedHelpFooterDelegate = BuildTypedWidgetDelegate(CreateHelpFooterWidget);

                _registerWidgetMethod.Invoke(uiParser, new object[] { ModConfigUiGenerator.WidgetModHeader, _cachedModHeaderDelegate });
                _registerWidgetMethod.Invoke(uiParser, new object[] { ModConfigUiGenerator.WidgetSectionHeader, _cachedSectionHeaderDelegate });
                _registerWidgetMethod.Invoke(uiParser, new object[] { ModConfigUiGenerator.WidgetNoticeBanner, _cachedNoticeBannerDelegate });
                _registerWidgetMethod.Invoke(uiParser, new object[] { ModConfigUiGenerator.WidgetToggle, _cachedToggleDelegate });
                _registerWidgetMethod.Invoke(uiParser, new object[] { ModConfigUiGenerator.WidgetNumber, _cachedNumberDelegate });
                _registerWidgetMethod.Invoke(uiParser, new object[] { ModConfigUiGenerator.WidgetEnum, _cachedEnumDelegate });
                _registerWidgetMethod.Invoke(uiParser, new object[] { ModConfigUiGenerator.WidgetReadOnlyRow, _cachedReadOnlyRowDelegate });
                _registerWidgetMethod.Invoke(uiParser, new object[] { ModConfigUiGenerator.WidgetHelpFooter, _cachedHelpFooterDelegate });
            }
            catch (Exception ex)
            {
                _logger?.Error("UiConfig: Failed registering OnRailed settings widgets.", ex);
            }
        }

        private static void OnSettingsClosePostfix()
        {
            bool wasReadOnly = _pendingForceReadOnly;
            _pendingForceReadOnly = false;
            _pendingLobbyDirectMode = false;
            _currentHelpFooterLabel = null;
            _lastDisplayedHelpText = null;

            if (_session == null) return;

            if (!wasReadOnly && !_session.Multiplayer.IsConnectedNonHostClient)
            {
                if (_session.HasActiveSaveConfigScope)
                {
                    // World/save-scoped edits NEVER overwrite Main Menu global defaults.
                    if (_anyConfigEdited && SaveSidecarHooks.HasActiveLobbySaveSelection)
                    {
                        SaveSidecarHooks.PersistActiveLobbySaveConfigs();
                    }
                }
                else
                {
                    // Main Menu Settings: persist as global defaults for new worlds.
                    _session.SaveAllDirtyConfigs();
                }

                if (_anyConfigEdited)
                {
                    _anyConfigEdited = false;
                    _session.Multiplayer.BroadcastUpdatedRegistrySync();
                }
            }
            else
            {
                _anyConfigEdited = false;
            }
        }

        private static void OnContainerUpdatePrefix(object __instance, out int __state)
        {
            __state = -1;
            if (!IsOnRailedContentContainer(__instance)) return;

            try
            {
                var children = _containerChildrenField?.GetValue(__instance) as IList;
                if (children == null || children.Count == 0) return;

                int curIdx = (int)_containerSelectedIdxField.GetValue(__instance);
                int firstFocusable = FindNextFocusable(children, 0, +1);
                if (firstFocusable < 0) return;

                // If container currently points at a non-focusable header (e.g. initial index 0), snap to first setting row
                if (curIdx < 0 || curIdx >= children.Count || IsNonFocusable(children[curIdx]))
                {
                    _containerSelectedIdxField.SetValue(__instance, firstFocusable);
                    if (curIdx <= firstFocusable)
                    {
                        _containerScrollOffsetField?.SetValue(__instance, 0);
                    }
                    curIdx = firstFocusable;
                }

                __state = curIdx;
            }
            catch { }
        }

        private static void OnContainerUpdatePostfix(object __instance, int __state)
        {
            if (__state < 0 || !IsOnRailedContentContainer(__instance)) return;

            try
            {
                var children = _containerChildrenField?.GetValue(__instance) as IList;
                if (children == null || children.Count == 0) return;

                int newIdx = (int)_containerSelectedIdxField.GetValue(__instance);
                int firstFocusable = FindNextFocusable(children, 0, +1);
                if (firstFocusable < 0) return;

                if (newIdx >= 0 && newIdx < children.Count && IsNonFocusable(children[newIdx]))
                {
                    int dir = newIdx >= __state ? +1 : -1;
                    int next = FindNextFocusable(children, newIdx, dir);
                    if (next < 0)
                    {
                        // Hit top/bottom boundary of non-focusable headers; remain on previous valid item
                        next = __state;
                    }

                    _containerSelectedIdxField.SetValue(__instance, next);
                    newIdx = next;

                    // Keep scroll offset synced with the skipped target
                    if (_containerScrollOffsetField != null && _containerVisibleCountField != null)
                    {
                        int scroll = (int)_containerScrollOffsetField.GetValue(__instance);
                        int visible = Math.Max(1, (int)_containerVisibleCountField.GetValue(__instance));
                        if (newIdx == firstFocusable)
                        {
                            scroll = 0; // Reveal top Mod header cleanly
                        }
                        else if (newIdx < scroll)
                        {
                            scroll = newIdx;
                        }
                        else if (newIdx >= scroll + visible)
                        {
                            scroll = Math.Max(0, newIdx - visible + 1);
                        }
                        _containerScrollOffsetField.SetValue(__instance, scroll);
                    }
                }
                else if (newIdx == firstFocusable && _containerScrollOffsetField != null)
                {
                    // When returning to top setting, make sure top Mod header is visible
                    int scroll = (int)_containerScrollOffsetField.GetValue(__instance);
                    if (scroll > 0 && scroll <= firstFocusable)
                    {
                        _containerScrollOffsetField.SetValue(__instance, 0);
                    }
                }

                // Update live description footer for the focused setting row (also initialize on first visible frame)
                if (newIdx >= 0 && newIdx < children.Count)
                {
                    bool hasFocus = _elemHasFocusField != null && (bool)_elemHasFocusField.GetValue(__instance);
                    if (hasFocus || string.IsNullOrEmpty(_lastDisplayedHelpText))
                    {
                        string help = ResolveHelpTextRecursive(children[newIdx]);
                        if (!string.IsNullOrEmpty(help))
                        {
                            UpdateHelpFooter(help);
                        }
                    }
                }
            }
            catch { }
        }

        private static bool IsOnRailedContentContainer(object elem)
        {
            if (elem == null || _elemFormIdField == null || _containerSelectedIdxField == null || _containerChildrenField == null)
            {
                return false;
            }
            string formId = _elemFormIdField.GetValue(elem) as string;
            return string.Equals(formId, ModConfigUiGenerator.ContentFormId, StringComparison.Ordinal);
        }

        private static void SnapContainerToFirstFocusable(object container)
        {
            if (container == null || _containerChildrenField == null || _containerSelectedIdxField == null) return;
            try
            {
                var children = _containerChildrenField.GetValue(container) as IList;
                if (children == null || children.Count == 0) return;
                int first = FindNextFocusable(children, 0, +1);
                if (first >= 0)
                {
                    _containerSelectedIdxField.SetValue(container, first);
                    _containerScrollOffsetField?.SetValue(container, 0);
                    string help = ResolveHelpTextRecursive(children[first]);
                    UpdateHelpFooter(help);
                }
            }
            catch { }
        }

        private static bool IsNonFocusable(object elem)
        {
            return elem != null && NonFocusableElements.TryGetValue(elem, out _);
        }

        private static int FindNextFocusable(IList children, int startIdx, int direction)
        {
            if (children == null || children.Count == 0) return -1;
            int idx = startIdx;
            while (idx >= 0 && idx < children.Count)
            {
                if (!IsNonFocusable(children[idx]))
                {
                    return idx;
                }
                idx += direction;
            }
            return -1;
        }

        private static string ResolveHelpTextRecursive(object elem)
        {
            if (elem == null) return null;
            if (RowHelpTexts.TryGetValue(elem, out string direct))
            {
                return direct;
            }

            // Traverse ANY L.LJ layout subclass (both m.ms "div" AND n.nJ "lr"!) via L.LJ::b()
            IList children = null;
            if (_uiLayoutChildrenMethod != null && _uiLayoutBaseType != null && _uiLayoutBaseType.IsInstanceOfType(elem))
            {
                try { children = _uiLayoutChildrenMethod.Invoke(elem, null) as IList; } catch { }
            }
            if (children == null && _containerChildrenField != null && _uiContainerType != null && _uiContainerType.IsInstanceOfType(elem))
            {
                children = _containerChildrenField.GetValue(elem) as IList;
            }

            if (children != null)
            {
                for (int i = 0; i < children.Count; i++)
                {
                    string found = ResolveHelpTextRecursive(children[i]);
                    if (!string.IsNullOrEmpty(found))
                    {
                        return found;
                    }
                }
            }

            return null;
        }

        private static void UpdateHelpFooter(string text)
        {
            if (_currentHelpFooterLabel == null || _textLabelSetTextMethod == null) return;
            string safeText = SanitizeForSpriteFont(_currentHelpFooterLabel, text ?? string.Empty);
            if (safeText.Length > 62)
            {
                safeText = safeText.Substring(0, 59) + "...";
            }
            if (string.Equals(_lastDisplayedHelpText, safeText, StringComparison.Ordinal)) return;
            _lastDisplayedHelpText = safeText;
            try
            {
                _textLabelSetTextMethod.Invoke(_currentHelpFooterLabel, new object[] { safeText });
            }
            catch { }
        }

        private static Delegate BuildTypedWidgetDelegate(Func<List<string>, object> factory)
        {
            Type expectedDelegateType = typeof(Func<,>).MakeGenericType(typeof(List<string>), _uiElementBaseType);
            ParameterExpression argParam = Expression.Parameter(typeof(List<string>), "args");
            MethodCallExpression callFactory = Expression.Call(Expression.Constant(factory), typeof(Func<List<string>, object>).GetMethod("Invoke"), argParam);
            UnaryExpression castResult = Expression.Convert(callFactory, _uiElementBaseType);
            return Expression.Lambda(expectedDelegateType, castResult, argParam).Compile();
        }

        private static object CreateModHeaderWidget(List<string> args)
        {
            string title = args != null && args.Count > 0 ? args[0] : "Mod";

            object container = CreateHorizontalContainer();
            if (container == null)
            {
                object fallback = CreateStyledLabel(title, 0.95f, 255, 214, 102, 255);
                MarkNonFocusable(fallback);
                return fallback;
            }

            SetBgColor(container, 20, 32, 46, 235);
            SetPadding(container, 0.014f, 0.008f, 0.014f, 0.008f);
            SetMargin(container, 0f, 0.010f, 0f, 0.004f);
            SetAxisMatch(container, "Horizontal");

            object titleLbl = CreateStyledLabel(title, 0.92f, 255, 214, 102, 255);
            SetAxisMatch(titleLbl, "Horizontal");
            SetAlign(titleLbl, "Left,CenterV");
            AddContainerChild(container, titleLbl);

            MarkNonFocusable(container);
            return container;
        }

        private static object CreateSectionHeaderWidget(List<string> args)
        {
            string section = args != null && args.Count > 0 ? args[0] : string.Empty;
            object lbl = CreateStyledLabel("- " + section, 0.80f, 158, 197, 229, 255);
            SetPadding(lbl, 0.012f, 0.005f, 0.008f, 0.002f);
            SetMargin(lbl, 0f, 0.004f, 0f, 0.001f);
            SetAxisMatch(lbl, "Horizontal");
            MarkNonFocusable(lbl);
            return lbl;
        }

        private static object CreateNoticeBannerWidget(List<string> args)
        {
            string kind = args != null && args.Count > 0 ? args[0] : "default";
            string text = args != null && args.Count > 1 ? args[1] : string.Empty;
            bool isReadOnly = string.Equals(kind, "readonly", StringComparison.OrdinalIgnoreCase);
            bool isSave = string.Equals(kind, "save", StringComparison.OrdinalIgnoreCase);

            object container = CreateHorizontalContainer();
            if (container == null)
            {
                object fallback = CreateStyledLabel(text, 0.82f, 255, 200, 87, 255);
                MarkNonFocusable(fallback);
                return fallback;
            }

            if (isReadOnly)
            {
                SetBgColor(container, 78, 52, 16, 220);
            }
            else if (isSave)
            {
                SetBgColor(container, 18, 54, 72, 220);
            }
            else
            {
                SetBgColor(container, 32, 42, 56, 215);
            }
            SetPadding(container, 0.014f, 0.007f, 0.014f, 0.007f);
            SetMargin(container, 0f, 0.002f, 0f, 0.008f);
            SetAxisMatch(container, "Horizontal");

            object lbl = isReadOnly
                ? CreateStyledLabel(text, 0.82f, 255, 212, 110, 255)
                : (isSave
                    ? CreateStyledLabel(text, 0.82f, 128, 228, 255, 255)
                    : CreateStyledLabel(text, 0.82f, 195, 214, 232, 255));
            SetAxisMatch(lbl, "Horizontal");
            AddContainerChild(container, lbl);

            MarkNonFocusable(container);
            return container;
        }

        private static object CreateReadOnlyRowWidget(List<string> args)
        {
            string modId = args != null && args.Count > 0 ? args[0] : string.Empty;
            string section = args != null && args.Count > 1 ? args[1] : string.Empty;
            string key = args != null && args.Count > 2 ? args[2] : string.Empty;
            string valText = args != null && args.Count > 3 ? args[3] : string.Empty;
            bool locked = args != null && args.Count > 4 && args[4] == "1";

            object rightLbl = CreateStyledLabel(valText, 0.88f, locked ? 170 : 185, locked ? 205 : 215, locked ? 230 : 235, 255);
            SetAxisMatch(rightLbl, "None");
            SetAlign(rightLbl, "Right,CenterV");
            SetPadding(rightLbl, 0.015f, 0f, 0.004f, 0f);

            if (_session != null && _session.TryFindConfigEntry(modId, section, key, out _, out IConfigEntry entry))
            {
                RegisterRowHelp(rightLbl, ModConfigUiGenerator.BuildHelpText(_session, modId, entry, readOnly: true));
            }
            return rightLbl;
        }

        private static object CreateHelpFooterWidget(List<string> args)
        {
            object container = CreateHorizontalContainer();
            // Non-empty initial space guarantees exact 1-line layout height (AutoWidth=true would collapse to 0)
            object lbl = CreateStyledLabel(" ", 0.76f, 200, 215, 230, 255);
            SetAxisMatch(lbl, "Horizontal");
            SetAlign(lbl, "Left,CenterV");

            _currentHelpFooterLabel = lbl;
            _lastDisplayedHelpText = null;

            if (container == null) return lbl;

            SetBgColor(container, 18, 22, 28, 215);
            SetPadding(container, 0.012f, 0.008f, 0.012f, 0.008f);
            SetMargin(container, 0f, 0.008f, 0f, 0f);
            SetAxisMatch(container, "Horizontal");
            AddContainerChild(container, lbl);
            ActiveHelpFooters.Remove(container);
            ActiveHelpFooters.Add(container, lbl);
            return container;
        }

        private static object CreateToggleWidget(List<string> args)
        {
            if (args == null || args.Count < 4 ||
                !_session.TryFindConfigEntry(args[0], args[1], args[2], out JsonModConfig cfg, out IConfigEntry entry))
            {
                return CreateLabel("<missing toggle>");
            }

            string label = args[3];
            bool current = entry.BoxedValue is bool b && b;
            object widget = _toggleCtor.Invoke(new object[] { label, current, "✓", "×" });
            SetEnabledColor(widget, 45, 45, 45, 255);
            SetPadding(widget, 0.012f, 0.006f, 0.012f, 0.006f);
            RegisterRowHelp(widget, ModConfigUiGenerator.BuildHelpText(_session, args[0], entry, readOnly: false));

            Action<bool> handler = newVal =>
            {
                if (_pendingForceReadOnly || _session.Multiplayer.IsConnectedNonHostClient)
                {
                    return;
                }
                try
                {
                    cfg.TrySetValueRespectingSaveScope(entry, newVal);
                    _anyConfigEdited = true;
                }
                catch { }
            };
            _toggleOnChangedField.SetValue(widget, handler);
            return widget;
        }

        private static object CreateNumberWidget(List<string> args)
        {
            if (args == null || args.Count < 3 ||
                !_session.TryFindConfigEntry(args[0], args[1], args[2], out JsonModConfig cfg, out IConfigEntry entry))
            {
                return CreateLabel("<missing number>");
            }

            Type vt = entry.ValueType;
            bool isInt = vt == typeof(int);
            int maxSlider;
            int initialSlider;

            if (isInt)
            {
                long curL = entry.BoxedValue is int iv ? iv : 0L;
                long defL = entry.BoxedDefaultValue is int dv ? dv : 0L;
                long maxVal = Math.Max(100L, Math.Max(Math.Abs(curL) * 2L, Math.Abs(defL) * 2L));
                maxSlider = (int)Math.Min((long)ModConfigUiGenerator.MaxSliderRawValue, Math.Max(100L, maxVal));
                initialSlider = (int)Math.Max(0L, Math.Min(maxSlider, curL));
            }
            else
            {
                double curD = Convert.ToDouble(entry.BoxedValue ?? 0.0, CultureInfo.InvariantCulture);
                double defD = Convert.ToDouble(entry.BoxedDefaultValue ?? 1.0, CultureInfo.InvariantCulture);
                if (double.IsNaN(curD) || double.IsInfinity(curD)) curD = 0.0;
                if (double.IsNaN(defD) || double.IsInfinity(defD)) defD = 1.0;

                double maxScaled = Math.Ceiling(Math.Max(Math.Abs(curD), Math.Abs(defD)) * (ModConfigUiGenerator.FloatSliderScale * 2.0));
                maxSlider = (int)Math.Min((double)ModConfigUiGenerator.MaxSliderRawValue, Math.Max(200.0, maxScaled));
                initialSlider = (int)Math.Max(0.0, Math.Min(maxSlider, Math.Round(curD * ModConfigUiGenerator.FloatSliderScale)));
            }

            object widget = _sliderCtor.Invoke(new object[] { initialSlider, maxSlider });
            try { _elemMinWidthField?.SetValue(widget, 0.22f); } catch { }
            UpdateSliderDisplayLabel(widget, vt, initialSlider, maxSlider);
            RegisterRowHelp(widget, ModConfigUiGenerator.BuildHelpText(_session, args[0], entry, readOnly: false));

            Action<int> handler = newVal =>
            {
                if (_pendingForceReadOnly || _session.Multiplayer.IsConnectedNonHostClient)
                {
                    return;
                }
                try
                {
                    object typedVal = vt == typeof(int)
                        ? (object)newVal
                        : (vt == typeof(float) ? (object)(newVal / 100f) : (object)(newVal / 100.0));
                    cfg.TrySetValueRespectingSaveScope(entry, typedVal);
                    UpdateSliderDisplayLabel(widget, vt, newVal, maxSlider);
                    _anyConfigEdited = true;
                }
                catch { }
            };
            _sliderOnChangedField.SetValue(widget, handler);
            return widget;
        }

        private static void UpdateSliderDisplayLabel(object sliderWidget, Type valueType, int rawVal, int maxSlider)
        {
            if (sliderWidget == null || _sliderLabelField == null || _textLabelSetTextMethod == null || valueType == typeof(int))
            {
                return;
            }
            try
            {
                object lbl = _sliderLabelField.GetValue(sliderWidget);
                if (lbl == null) return;
                int padWidth = ModConfigUiGenerator.FormatSliderNumberDisplay(valueType, maxSlider).Length;
                string formatted = ModConfigUiGenerator.FormatSliderNumberDisplay(valueType, rawVal).PadLeft(padWidth, ' ');
                _textLabelSetTextMethod.Invoke(lbl, new object[] { formatted });
            }
            catch { }
        }

        private static object CreateEnumWidget(List<string> args)
        {
            if (args == null || args.Count < 3 ||
                !_session.TryFindConfigEntry(args[0], args[1], args[2], out JsonModConfig cfg, out IConfigEntry entry) ||
                entry.ValueType == null || !entry.ValueType.IsEnum)
            {
                return CreateLabel("<missing enum>");
            }

            Array values = Enum.GetValues(entry.ValueType);
            if (values.Length == 0)
            {
                return CreateLabel("<empty enum>");
            }
            int currentIdx = 0;
            for (int i = 0; i < values.Length; i++)
            {
                if (Equals(values.GetValue(i), entry.BoxedValue))
                {
                    currentIdx = i;
                    break;
                }
            }

            object widget = _selectCtor.Invoke(new object[] { currentIdx });
            for (int i = 0; i < values.Length; i++)
            {
                object childLabel = CreateLabel(values.GetValue(i).ToString());
                _selectAddChildMethod.Invoke(widget, new[] { childLabel });
            }
            RegisterRowHelp(widget, ModConfigUiGenerator.BuildHelpText(_session, args[0], entry, readOnly: false));

            // Build exact delegate matching m.ms+A (void(ms)) for UiSelectOnChanged (awk)
            Type delType = _selectOnChangedField.FieldType;
            MethodInfo invokeSig = delType.GetMethod("Invoke");
            ParameterInfo[] sigParams = invokeSig.GetParameters();
            var exprParams = new ParameterExpression[sigParams.Length];
            for (int i = 0; i < sigParams.Length; i++)
            {
                exprParams[i] = Expression.Parameter(sigParams[i].ParameterType, "p" + i);
            }

            Action onChangedAction = () =>
            {
                if (_pendingForceReadOnly || _session.Multiplayer.IsConnectedNonHostClient)
                {
                    return;
                }
                try
                {
                    int idx = (int)_selectGetIndexMethod.Invoke(widget, null);
                    if (idx >= 0 && idx < values.Length)
                    {
                        cfg.TrySetValueRespectingSaveScope(entry, values.GetValue(idx));
                        _anyConfigEdited = true;
                    }
                }
                catch { }
            };

            Delegate typedCallback = Expression.Lambda(
                delType,
                Expression.Call(Expression.Constant(onChangedAction), typeof(Action).GetMethod("Invoke")),
                exprParams).Compile();
            _selectOnChangedField.SetValue(widget, typedCallback);
            return widget;
        }

        private static object CreateHorizontalContainer()
        {
            if (_containerCtor == null || _containerAddChildMethod == null) return null;
            try
            {
                object c = _containerCtor.Invoke(null);
                if (_containerStackingField != null)
                {
                    object horiz = Enum.Parse(_containerStackingField.FieldType, "Horizontal");
                    _containerStackingField.SetValue(c, horiz);
                }
                return c;
            }
            catch
            {
                return null;
            }
        }

        private static void AddContainerChild(object container, object child)
        {
            if (container == null || child == null || _containerAddChildMethod == null) return;
            try { _containerAddChildMethod.Invoke(container, new[] { child }); } catch { }
        }

        private static object CreateLabel(string text)
        {
            object lbl = _textLabelCtor.Invoke(new object[] { text ?? string.Empty, false });
            string sanitized = SanitizeForSpriteFont(lbl, text ?? string.Empty);
            if (!string.Equals(sanitized, text ?? string.Empty, StringComparison.Ordinal))
            {
                try { _textLabelSetTextMethod?.Invoke(lbl, new object[] { sanitized }); } catch { }
            }
            return lbl;
        }

        private static string SanitizeForSpriteFont(object labelObj, string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
            EnsureSupportedFontChars(labelObj);
            if (_cachedSupportedFontChars == null || _cachedSupportedFontChars.Count == 0)
            {
                return text;
            }

            bool needsFix = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c != '\n' && c != '\r' && c != '\t' && !_cachedSupportedFontChars.Contains(c))
                {
                    needsFix = true;
                    break;
                }
            }
            if (!needsFix) return text;

            var sb = new System.Text.StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\n' || c == '\r' || c == '\t' || _cachedSupportedFontChars.Contains(c))
                {
                    sb.Append(c);
                }
                else
                {
                    switch (c)
                    {
                        case '（': sb.Append('('); break;
                        case '）': sb.Append(')'); break;
                        case '：': sb.Append(':'); break;
                        case '◆':
                        case '●':
                        case '■':
                        case '▸':
                            sb.Append('-');
                            break;
                        default:
                            sb.Append('?');
                            break;
                    }
                }
            }
            return sb.ToString();
        }

        private static void EnsureSupportedFontChars(object labelObj)
        {
            if (_cachedSupportedFontChars != null || labelObj == null || _textLabelFontField == null) return;
            try
            {
                object font = _textLabelFontField.GetValue(labelObj);
                if (font == null) return;
                PropertyInfo charsProp = font.GetType().GetProperty("Characters", BindingFlags.Public | BindingFlags.Instance);
                var chars = charsProp?.GetValue(font, null) as IEnumerable<char>;
                if (chars != null)
                {
                    _cachedSupportedFontChars = new HashSet<char>(chars);
                }
            }
            catch { }
        }

        private static object CreateStyledLabel(string text, float fontScale, int r, int g, int b, int a)
        {
            object lbl = CreateLabel(text);
            try
            {
                _textLabelSetScaleMethod?.Invoke(lbl, new object[] { fontScale });
                if (_textLabelSetColorMethod != null && _xnaColorRgbaCtor != null)
                {
                    object col = _xnaColorRgbaCtor.Invoke(new object[] { r, g, b, a });
                    _textLabelSetColorMethod.Invoke(lbl, new[] { col });
                }
            }
            catch { }
            return lbl;
        }

        private static void SetBgColor(object elem, int r, int g, int b, int a)
        {
            if (elem == null || _elemBgColorField == null || _xnaColorRgbaCtor == null) return;
            try { _elemBgColorField.SetValue(elem, _xnaColorRgbaCtor.Invoke(new object[] { r, g, b, a })); } catch { }
        }

        private static void SetEnabledColor(object elem, int r, int g, int b, int a)
        {
            if (elem == null || _elemEnabledColorField == null || _xnaColorRgbaCtor == null) return;
            try { _elemEnabledColorField.SetValue(elem, _xnaColorRgbaCtor.Invoke(new object[] { r, g, b, a })); } catch { }
        }

        private static void SetPadding(object elem, float left, float top, float right, float bottom)
        {
            if (elem == null || _elemPaddingField == null || _xnaVector4Ctor == null) return;
            try { _elemPaddingField.SetValue(elem, _xnaVector4Ctor.Invoke(new object[] { left, top, right, bottom })); } catch { }
        }

        private static void SetMargin(object elem, float left, float top, float right, float bottom)
        {
            if (elem == null || _elemMarginField == null || _xnaVector4Ctor == null) return;
            try { _elemMarginField.SetValue(elem, _xnaVector4Ctor.Invoke(new object[] { left, top, right, bottom })); } catch { }
        }

        private static void SetAlign(object elem, string enumValue)
        {
            if (elem == null || _elemAlignField == null) return;
            try { _elemAlignField.SetValue(elem, Enum.Parse(_elemAlignField.FieldType, enumValue)); } catch { }
        }

        private static void SetAxisMatch(object elem, string enumValue)
        {
            if (elem == null || _elemAxisMatchField == null) return;
            try { _elemAxisMatchField.SetValue(elem, Enum.Parse(_elemAxisMatchField.FieldType, enumValue)); } catch { }
        }

        private static void MarkNonFocusable(object elem)
        {
            if (elem == null) return;
            NonFocusableElements.Remove(elem);
            NonFocusableElements.Add(elem, new object());
        }

        private static void RegisterRowHelp(object elem, string helpText)
        {
            if (elem == null || string.IsNullOrEmpty(helpText)) return;
            RowHelpTexts.Remove(elem);
            RowHelpTexts.Add(elem, helpText);
        }
    }
}
