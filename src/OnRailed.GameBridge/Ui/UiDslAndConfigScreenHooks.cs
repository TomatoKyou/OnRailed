using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using OnRailed.Api;
using OnRailed.Api.Config;
using OnRailed.GameBridge.Symbols;
using OnRailed.Runtime;
using OnRailed.Runtime.Config;
using OnRailed.Runtime.Ui;

namespace OnRailed.GameBridge.Ui
{
    /// <summary>
    /// Mounts mod assets/ui/*.ui.json documents into L.Lg::D(string) and injects an auto-generated
    /// native "Mods" tab into Unrailed's Settings screen (H.Ha) backed by every loaded mod's IModConfig.
    /// </summary>
    internal static class UiDslAndConfigScreenHooks
    {
        private static RuntimeSession _session;
        private static IModLogger _logger;

        private static FieldInfo _settingsUiParserField;
        private static MethodInfo _registerWidgetMethod;
        private static Type _uiElementBaseType;

        private static ConstructorInfo _textLabelCtor;
        private static ConstructorInfo _toggleCtor;
        private static FieldInfo _toggleOnChangedField;
        private static ConstructorInfo _sliderCtor;
        private static FieldInfo _sliderOnChangedField;
        private static ConstructorInfo _selectCtor;
        private static MethodInfo _selectAddChildMethod;
        private static MethodInfo _selectGetIndexMethod;
        private static FieldInfo _selectOnChangedField;

        private static Delegate _cachedToggleDelegate;
        private static Delegate _cachedNumberDelegate;
        private static Delegate _cachedEnumDelegate;
        private static bool _hostEnforcedConfigEdited;

        internal static int Install(
            Harmony harmony,
            RuntimeSession session,
            SymbolBindingManager symbols,
            IModLogger logger,
            out bool essentialOk)
        {
            _session = session;
            _logger = logger;

            _settingsUiParserField = symbols.ResolveField(SymbolKeys.Fields.SettingsScreenUiParser);
            _registerWidgetMethod = symbols.ResolveMethod(SymbolKeys.Methods.UiParserRegisterWidget);
            _uiElementBaseType = symbols.ResolveType(SymbolKeys.Types.UiElementBase);

            _textLabelCtor = symbols.ResolveConstructor(SymbolKeys.Methods.UiTextLabelCtor);
            _toggleCtor = symbols.ResolveConstructor(SymbolKeys.Methods.UiToggleWidgetCtor);
            _toggleOnChangedField = symbols.ResolveField(SymbolKeys.Fields.UiToggleOnChanged);
            _sliderCtor = symbols.ResolveConstructor(SymbolKeys.Methods.UiSliderWidgetCtor);
            _sliderOnChangedField = symbols.ResolveField(SymbolKeys.Fields.UiSliderOnChanged);
            _selectCtor = symbols.ResolveConstructor(SymbolKeys.Methods.UiSelectWidgetCtor);
            _selectAddChildMethod = symbols.ResolveMethod(SymbolKeys.Methods.UiSelectWidgetAddChild);
            _selectGetIndexMethod = symbols.ResolveMethod(SymbolKeys.Methods.UiSelectWidgetGetIndex);
            _selectOnChangedField = symbols.ResolveField(SymbolKeys.Fields.UiSelectOnChanged);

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
                "UiConfig: " + symbols.DescribeMethod(SymbolKeys.Methods.SettingsScreenOnClose) + " [flush dirty mod configs]");
            if (closeOk) patched++;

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

        private static bool OnLoadUiJsonPrefix(string __0, ref string __result)
        {
            if (_session == null || string.IsNullOrWhiteSpace(__0))
            {
                return true;
            }

            if (string.Equals(__0, ModConfigUiGenerator.SettingsDocumentName, StringComparison.OrdinalIgnoreCase))
            {
                __result = ModConfigUiGenerator.GenerateSettingsUiJson(_session);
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
            if (_session == null || !_session.HasAnyActiveMods || __result == null)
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

                if (_cachedToggleDelegate == null) _cachedToggleDelegate = BuildTypedWidgetDelegate(CreateToggleWidget);
                if (_cachedNumberDelegate == null) _cachedNumberDelegate = BuildTypedWidgetDelegate(CreateNumberWidget);
                if (_cachedEnumDelegate == null) _cachedEnumDelegate = BuildTypedWidgetDelegate(CreateEnumWidget);

                _registerWidgetMethod.Invoke(uiParser, new object[] { ModConfigUiGenerator.WidgetToggle, _cachedToggleDelegate });
                _registerWidgetMethod.Invoke(uiParser, new object[] { ModConfigUiGenerator.WidgetNumber, _cachedNumberDelegate });
                _registerWidgetMethod.Invoke(uiParser, new object[] { ModConfigUiGenerator.WidgetEnum, _cachedEnumDelegate });
            }
            catch (Exception ex)
            {
                _logger?.Error("UiConfig: Failed registering OnRailed settings widgets.", ex);
            }
        }

        private static void OnSettingsClosePostfix()
        {
            if (_session == null) return;
            _session.SaveAllDirtyConfigs();

            if (_hostEnforcedConfigEdited)
            {
                _hostEnforcedConfigEdited = false;
                _session.Multiplayer.BroadcastUpdatedRegistrySync();
            }
        }

        private static Delegate BuildTypedWidgetDelegate(Func<List<string>, object> factory)
        {
            Type expectedDelegateType = typeof(Func<,>).MakeGenericType(typeof(List<string>), _uiElementBaseType);
            ParameterExpression argParam = Expression.Parameter(typeof(List<string>), "args");
            MethodCallExpression callFactory = Expression.Call(Expression.Constant(factory), typeof(Func<List<string>, object>).GetMethod("Invoke"), argParam);
            UnaryExpression castResult = Expression.Convert(callFactory, _uiElementBaseType);
            return Expression.Lambda(expectedDelegateType, castResult, argParam).Compile();
        }

        private static object CreateToggleWidget(List<string> args)
        {
            if (args == null || args.Count < 4 ||
                !_session.TryFindConfigEntry(args[0], args[1], args[2], out _, out IConfigEntry entry))
            {
                return CreateLabel("<missing toggle>");
            }

            string label = args[3];
            bool current = entry.BoxedValue is bool b && b;
            object widget = _toggleCtor.Invoke(new object[] { label, current, "✓", "×" });

            Action<bool> handler = newVal =>
            {
                if (entry.SyncPolicy == SyncPolicy.HostEnforced && _session.Multiplayer.IsClientSyncCompleted)
                {
                    return;
                }
                try
                {
                    entry.BoxedValue = newVal;
                    if (entry.SyncPolicy == SyncPolicy.HostEnforced) _hostEnforcedConfigEdited = true;
                }
                catch { }
            };
            _toggleOnChangedField.SetValue(widget, handler);
            return widget;
        }

        private static object CreateNumberWidget(List<string> args)
        {
            if (args == null || args.Count < 3 ||
                !_session.TryFindConfigEntry(args[0], args[1], args[2], out _, out IConfigEntry entry))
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
            Action<int> handler = newVal =>
            {
                if (entry.SyncPolicy == SyncPolicy.HostEnforced && _session.Multiplayer.IsClientSyncCompleted)
                {
                    return;
                }
                try
                {
                    if (vt == typeof(int)) entry.BoxedValue = newVal;
                    else if (vt == typeof(float)) entry.BoxedValue = newVal / 100f;
                    else if (vt == typeof(double)) entry.BoxedValue = newVal / 100.0;
                    if (entry.SyncPolicy == SyncPolicy.HostEnforced) _hostEnforcedConfigEdited = true;
                }
                catch { }
            };
            _sliderOnChangedField.SetValue(widget, handler);
            return widget;
        }

        private static object CreateEnumWidget(List<string> args)
        {
            if (args == null || args.Count < 3 ||
                !_session.TryFindConfigEntry(args[0], args[1], args[2], out _, out IConfigEntry entry) ||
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
                if (entry.SyncPolicy == SyncPolicy.HostEnforced && _session.Multiplayer.IsClientSyncCompleted)
                {
                    return;
                }
                try
                {
                    int idx = (int)_selectGetIndexMethod.Invoke(widget, null);
                    if (idx >= 0 && idx < values.Length)
                    {
                        entry.BoxedValue = values.GetValue(idx);
                        if (entry.SyncPolicy == SyncPolicy.HostEnforced) _hostEnforcedConfigEdited = true;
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

        private static object CreateLabel(string text)
        {
            return _textLabelCtor.Invoke(new object[] { text ?? string.Empty, false });
        }
    }
}
