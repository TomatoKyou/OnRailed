using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using OnRailed.Api;
using OnRailed.Api.LowLevel;
using OnRailed.GameBridge.Symbols;

namespace OnRailed.GameBridge.LowLevel
{
    internal sealed class LowLevelRenderInputHooks
    {
        private const int MaxConsecutiveExceptions = 5;

        private static readonly object Sync = new object();
        private static readonly List<HookRegistration<Action<LowLevelRenderContext>>> AfterWorldHooks =
            new List<HookRegistration<Action<LowLevelRenderContext>>>();
        private static readonly List<HookRegistration<Action<LowLevelRenderContext>>> BeforeUiHooks =
            new List<HookRegistration<Action<LowLevelRenderContext>>>();
        private static readonly List<HookRegistration<Action<LowLevelRenderContext>>> PostProcessHooks =
            new List<HookRegistration<Action<LowLevelRenderContext>>>();
        private static readonly List<HookRegistration<Action<LowLevelInputFrameContext>>> InputHooks =
            new List<HookRegistration<Action<LowLevelInputFrameContext>>>();

        private static IModLogger _logger;
        private static volatile Game _activeGame;
        private static volatile float _lastDeltaSeconds;
        private static double _lastTotalSeconds;
        private static volatile bool _beforeUiFiredThisFrame;
        private static volatile bool _hasAnyRenderOrBeforeUi;
        private static volatile bool _hasActiveInputHooks;
        private static volatile bool _hasActiveConsumption;

        [ThreadStatic]
        private static bool _readingRawInput;

        private static bool _consumeAllKeyboard;
        private static bool _consumeMouseButtons;
        private static bool _consumeMouseWheel;
        private static bool _hasReportedWheelValue;
        private static int _lastReportedWheelValue;
        private static int _frozenWheelValue;
        private static readonly HashSet<int> ConsumedKeys = new HashSet<int>();
        private static readonly bool[] ConsumedGamePads = new bool[4];

        public static GraphicsDevice ActiveGraphicsDevice
        {
            get
            {
                Game g = _activeGame;
                try { return g != null ? g.GraphicsDevice : null; }
                catch { return null; }
            }
        }

        internal static int Install(Harmony harmony, SymbolBindingManager symbols, IModLogger logger)
        {
            _logger = logger;
            lock (Sync)
            {
                AfterWorldHooks.Clear();
                BeforeUiHooks.Clear();
                PostProcessHooks.Clear();
                InputHooks.Clear();
                _hasReportedWheelValue = false;
                _lastReportedWheelValue = 0;
                _frozenWheelValue = 0;
                _beforeUiFiredThisFrame = false;
                RefreshFlagsLocked();
            }
            int patched = 0;

            // 1. Game.Draw Prefix/Postfix (frame reset + PostProcess + BeforeUi fallback)
            Type gameType = symbols.ResolveType(SymbolKeys.Types.Game);
            MethodInfo gameDraw = gameType?.GetMethod("Draw", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, new[] { typeof(GameTime) }, null);
            if (gameDraw != null && MethodLookup.TryPatch(
                harmony,
                gameDraw,
                prefix: new HarmonyMethod(typeof(LowLevelRenderInputHooks), nameof(OnGameDrawPrefix)),
                postfix: new HarmonyMethod(typeof(LowLevelRenderInputHooks), nameof(OnGameDrawPostfix)),
                logger,
                "LowLevelRender: " + gameType.FullName + "::Draw(GameTime) [PostProcess & frame reset]"))
            {
                patched++;
            }

            // 2. Game.Update Prefix (input polling & consumption dispatch)
            MethodInfo gameUpdate = symbols.ResolveMethod(SymbolKeys.Methods.GameUpdate);
            if (gameUpdate != null)
            {
                var inputPrefix = new HarmonyMethod(typeof(LowLevelRenderInputHooks), nameof(OnGameUpdatePrefix));
                inputPrefix.priority = Priority.First;
                if (MethodLookup.TryPatch(
                    harmony,
                    gameUpdate,
                    prefix: inputPrefix,
                    postfix: null,
                    logger,
                    "LowLevelInput: " + symbols.DescribeMethod(SymbolKeys.Methods.GameUpdate) + " [input hook poll]"))
                {
                    patched++;
                }
            }

            // 3. AfterWorld3D: N.Ne::A(RenderTarget2D, g.gr, GameTime, GameTime) Postfix
            MethodInfo worldRenderMethod = FindWorldRenderSystemMethod(symbols, out Type grType);
            if (worldRenderMethod != null && MethodLookup.TryPatch(
                harmony,
                worldRenderMethod,
                prefix: null,
                postfix: new HarmonyMethod(typeof(LowLevelRenderInputHooks), nameof(OnAfterWorld3DPostfix)),
                logger,
                "LowLevelRender: " + worldRenderMethod.DeclaringType.FullName + "::" + worldRenderMethod.Name + " [AfterWorld3D]"))
            {
                patched++;
            }

            // 4. BeforeUi: fire exclusively on g.gr::p() backbuffer flush (fall back to screen draw only if gr::p is missing)
            MethodInfo grFlush = grType?.GetMethod("p", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
            if (grFlush != null && grFlush.ReturnType == typeof(void) && MethodLookup.TryPatch(
                harmony,
                grFlush,
                prefix: new HarmonyMethod(typeof(LowLevelRenderInputHooks), nameof(OnBeforeUiPrefix)),
                postfix: null,
                logger,
                "LowLevelRender: " + grType.FullName + "::p() [BeforeUi flush]"))
            {
                patched++;
            }
            else
            {
                MethodInfo uiScreenDraw = FindBeforeUiScreenMethod(symbols);
                if (uiScreenDraw != null && MethodLookup.TryPatch(
                    harmony,
                    uiScreenDraw,
                    prefix: new HarmonyMethod(typeof(LowLevelRenderInputHooks), nameof(OnBeforeUiScreenFallbackPrefix)),
                    postfix: null,
                    logger,
                    "LowLevelRender: " + uiScreenDraw.DeclaringType.FullName + "::" + uiScreenDraw.Name + " [BeforeUi fallback]"))
                {
                    patched++;
                }
            }

            // 5. FNA Keyboard / Mouse / GamePad GetState Postfixes for Consume*()
            patched += PatchInputGetters(harmony, logger);

            logger?.Info("LowLevelRenderInputHooks: Installed " + patched + " render/input hook(s).");
            return patched;
        }

        private static MethodInfo FindWorldRenderSystemMethod(SymbolBindingManager symbols, out Type grType)
        {
            grType = null;
            Type renderCtxType = symbols.ResolveType(SymbolKeys.Types.RenderContext);
            Type gameType = symbols.ResolveType(SymbolKeys.Types.Game);
            if (renderCtxType == null || gameType == null) return null;

            foreach (Type t in gameType.Assembly.GetTypes())
            {
                if (!t.IsClass || t.IsAbstract) continue;
                bool hasRenderCtxField = false;
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.FieldType == renderCtxType)
                    {
                        hasRenderCtxField = true;
                        break;
                    }
                }
                if (!hasRenderCtxField) continue;

                foreach (MethodInfo m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    if (m.ReturnType != typeof(void)) continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length == 4 &&
                        ps[0].ParameterType == typeof(RenderTarget2D) &&
                        ps[2].ParameterType == typeof(GameTime) &&
                        ps[3].ParameterType == typeof(GameTime))
                    {
                        grType = ps[1].ParameterType;
                        return m;
                    }
                }
            }
            return null;
        }

        private static MethodInfo FindBeforeUiScreenMethod(SymbolBindingManager symbols)
        {
            Type menuWrapper = symbols.ResolveType(SymbolKeys.Types.MenuWrapperScreen);
            Type cur = menuWrapper;
            while (cur != null && cur != typeof(object))
            {
                foreach (MethodInfo m in cur.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    if (m.ReturnType != typeof(void)) continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length == 3 &&
                        ps[0].ParameterType == typeof(RenderTarget2D) &&
                        ps[2].ParameterType == typeof(GameTime))
                    {
                        return m;
                    }
                }
                cur = cur.BaseType;
            }
            return null;
        }

        private static int PatchInputGetters(Harmony harmony, IModLogger logger)
        {
            int count = 0;

            MethodInfo kb0 = typeof(Keyboard).GetMethod("GetState", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
            if (kb0 != null && MethodLookup.TryPatch(harmony, kb0, null, new HarmonyMethod(typeof(LowLevelRenderInputHooks), nameof(OnKeyboardGetStatePostfix)), logger, "LowLevelInput: Keyboard.GetState()"))
                count++;

            MethodInfo kb1 = typeof(Keyboard).GetMethod("GetState", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(PlayerIndex) }, null);
            if (kb1 != null && MethodLookup.TryPatch(harmony, kb1, null, new HarmonyMethod(typeof(LowLevelRenderInputHooks), nameof(OnKeyboardGetStatePostfix)), logger, "LowLevelInput: Keyboard.GetState(PlayerIndex)"))
                count++;

            MethodInfo mouse0 = typeof(Mouse).GetMethod("GetState", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
            if (mouse0 != null && MethodLookup.TryPatch(harmony, mouse0, null, new HarmonyMethod(typeof(LowLevelRenderInputHooks), nameof(OnMouseGetStatePostfix)), logger, "LowLevelInput: Mouse.GetState()"))
                count++;

            MethodInfo gp1 = typeof(GamePad).GetMethod("GetState", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(PlayerIndex) }, null);
            if (gp1 != null && MethodLookup.TryPatch(harmony, gp1, null, new HarmonyMethod(typeof(LowLevelRenderInputHooks), nameof(OnGamePadGetStatePostfix)), logger, "LowLevelInput: GamePad.GetState(PlayerIndex)"))
                count++;

            MethodInfo gp2 = typeof(GamePad).GetMethod("GetState", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(PlayerIndex), typeof(GamePadDeadZone) }, null);
            if (gp2 != null && MethodLookup.TryPatch(harmony, gp2, null, new HarmonyMethod(typeof(LowLevelRenderInputHooks), nameof(OnGamePadGetStatePostfix)), logger, "LowLevelInput: GamePad.GetState(PlayerIndex, DeadZone)"))
                count++;

            return count;
        }

        public ILowLevelRenderInputService CreateScopedService(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId))
            {
                throw new ArgumentException("modId must be non-empty.", nameof(modId));
            }
            return new ScopedRenderInputService(modId);
        }

        public void UnregisterAllForMod(string modId)
        {
            if (string.IsNullOrEmpty(modId)) return;
            lock (Sync)
            {
                RemoveForMod(AfterWorldHooks, modId);
                RemoveForMod(BeforeUiHooks, modId);
                RemoveForMod(PostProcessHooks, modId);
                RemoveForMod(InputHooks, modId);
                RefreshFlagsLocked();
            }
        }

        public void ClearAll()
        {
            lock (Sync)
            {
                AfterWorldHooks.Clear();
                BeforeUiHooks.Clear();
                PostProcessHooks.Clear();
                InputHooks.Clear();
                RefreshFlagsLocked();
            }
        }

        private static void RemoveForMod<T>(List<HookRegistration<T>> list, string modId)
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (string.Equals(list[i].ModId, modId, StringComparison.Ordinal))
                {
                    list.RemoveAt(i);
                }
            }
        }

        private static void RefreshFlagsLocked()
        {
            _hasAnyRenderOrBeforeUi = AfterWorldHooks.Count > 0 || BeforeUiHooks.Count > 0 || PostProcessHooks.Count > 0;
            _hasActiveInputHooks = InputHooks.Count > 0;
            if (!_hasActiveInputHooks)
            {
                _hasActiveConsumption = false;
                _consumeAllKeyboard = false;
                _consumeMouseButtons = false;
                _consumeMouseWheel = false;
                ConsumedKeys.Clear();
                Array.Clear(ConsumedGamePads, 0, ConsumedGamePads.Length);
            }
        }

        private static void OnGameDrawPrefix(object __instance, GameTime __0)
        {
            if (__instance is Game g) _activeGame = g;
            _beforeUiFiredThisFrame = false;
            if (__0 != null)
            {
                _lastDeltaSeconds = Math.Max(0f, (float)__0.ElapsedGameTime.TotalSeconds);
                _lastTotalSeconds = __0.TotalGameTime.TotalSeconds;
            }
        }

        private static void OnAfterWorld3DPostfix(RenderTarget2D __0)
        {
            if (!_hasAnyRenderOrBeforeUi) return;
            DispatchRenderHooks(LowLevelRenderStage.AfterWorld3D, AfterWorldHooks, __0);
        }

        private static void OnBeforeUiPrefix()
        {
            if (_beforeUiFiredThisFrame || !_hasAnyRenderOrBeforeUi) return;
            _beforeUiFiredThisFrame = true;
            DispatchRenderHooks(LowLevelRenderStage.BeforeUi, BeforeUiHooks, null);
        }

        private static void OnBeforeUiScreenFallbackPrefix(RenderTarget2D __0)
        {
            if (_beforeUiFiredThisFrame || !_hasAnyRenderOrBeforeUi) return;
            _beforeUiFiredThisFrame = true;
            DispatchRenderHooks(LowLevelRenderStage.BeforeUi, BeforeUiHooks, __0);
        }

        private static void OnGameDrawPostfix()
        {
            if (!_hasAnyRenderOrBeforeUi) return;
            DispatchRenderHooks(LowLevelRenderStage.PostProcess, PostProcessHooks, null);
        }

        private static void DispatchRenderHooks(
            LowLevelRenderStage stage,
            List<HookRegistration<Action<LowLevelRenderContext>>> source,
            RenderTarget2D activeTarget)
        {
            HookRegistration<Action<LowLevelRenderContext>>[] snapshot;
            lock (Sync)
            {
                if (source.Count == 0) return;
                snapshot = source.ToArray();
            }

            GraphicsDevice gd = ActiveGraphicsDevice;
            int width = gd != null ? gd.Viewport.Width : 0;
            int height = gd != null ? gd.Viewport.Height : 0;
            var ctx = new LowLevelRenderContext(stage, gd, activeTarget, width, height, _lastDeltaSeconds, _lastTotalSeconds);

            for (int i = 0; i < snapshot.Length; i++)
            {
                HookRegistration<Action<LowLevelRenderContext>> reg = snapshot[i];
                if (reg.Disabled) continue;

                BlendState prevBlend = null;
                DepthStencilState prevDepth = null;
                RasterizerState prevRaster = null;
                Color prevBlendFactor = default(Color);
                int prevRefStencil = 0;
                Rectangle prevScissor = default(Rectangle);
                Viewport prevViewport = default(Viewport);
                RenderTargetBinding[] prevTargets = null;
                var prevSamplers = new SamplerState[4];
                var prevTextures = new Texture[4];
                bool savedBlend = false, savedDepth = false, savedRaster = false, savedBlendFactor = false;
                bool savedRefStencil = false, savedScissor = false, savedViewport = false, savedTargets = false;
                var savedSamplers = new bool[4];
                var savedTextures = new bool[4];

                if (gd != null)
                {
                    try { prevBlend = gd.BlendState; savedBlend = prevBlend != null; } catch (Exception ex) { _logger?.Debug("LowLevelRender: Save BlendState failed: " + ex.Message); }
                    try { prevDepth = gd.DepthStencilState; savedDepth = prevDepth != null; } catch (Exception ex) { _logger?.Debug("LowLevelRender: Save DepthStencilState failed: " + ex.Message); }
                    try { prevRaster = gd.RasterizerState; savedRaster = prevRaster != null; } catch (Exception ex) { _logger?.Debug("LowLevelRender: Save RasterizerState failed: " + ex.Message); }
                    try { prevBlendFactor = gd.BlendFactor; savedBlendFactor = true; } catch { }
                    try { prevRefStencil = gd.ReferenceStencil; savedRefStencil = true; } catch { }
                    try { prevScissor = gd.ScissorRectangle; savedScissor = true; } catch { }
                    try { prevViewport = gd.Viewport; savedViewport = true; } catch (Exception ex) { _logger?.Debug("LowLevelRender: Save Viewport failed: " + ex.Message); }
                    try { prevTargets = gd.GetRenderTargets(); savedTargets = true; } catch (Exception ex) { _logger?.Debug("LowLevelRender: Save RenderTargets failed: " + ex.Message); }
                    for (int s = 0; s < 4; s++)
                    {
                        try { prevSamplers[s] = gd.SamplerStates[s]; savedSamplers[s] = prevSamplers[s] != null; } catch { }
                        try { prevTextures[s] = gd.Textures[s]; savedTextures[s] = true; } catch { }
                    }
                }

                try
                {
                    reg.Callback(ctx);
                    reg.ConsecutiveErrors = 0;
                }
                catch (Exception ex)
                {
                    reg.ConsecutiveErrors++;
                    _logger?.Error("LowLevelRender: Hook threw for mod '" + reg.ModId + "' at stage " + stage + " (streak=" + reg.ConsecutiveErrors + ").", ex);
                    if (reg.ConsecutiveErrors >= MaxConsecutiveExceptions)
                    {
                        reg.Disabled = true;
                        _logger?.Warn("LowLevelRender: Circuit breaker disabled failing render hook for mod '" + reg.ModId + "' at stage " + stage + ".");
                    }
                }
                finally
                {
                    if (gd != null)
                    {
                        if (savedTargets)
                        {
                            try
                            {
                                RenderTargetBinding[] curTargets = gd.GetRenderTargets();
                                if (!TargetsEqual(prevTargets, curTargets))
                                {
                                    gd.SetRenderTargets(prevTargets);
                                }
                            }
                            catch (Exception ex) { _logger?.Warn("LowLevelRender: Restore RenderTargets failed: " + ex.Message); }
                        }
                        if (savedBlend) { try { gd.BlendState = prevBlend; } catch (Exception ex) { _logger?.Debug("LowLevelRender: Restore BlendState failed: " + ex.Message); } }
                        if (savedDepth) { try { gd.DepthStencilState = prevDepth; } catch (Exception ex) { _logger?.Debug("LowLevelRender: Restore DepthStencilState failed: " + ex.Message); } }
                        if (savedRaster) { try { gd.RasterizerState = prevRaster; } catch (Exception ex) { _logger?.Debug("LowLevelRender: Restore RasterizerState failed: " + ex.Message); } }
                        if (savedBlendFactor) { try { gd.BlendFactor = prevBlendFactor; } catch { } }
                        if (savedRefStencil) { try { gd.ReferenceStencil = prevRefStencil; } catch { } }
                        if (savedScissor) { try { gd.ScissorRectangle = prevScissor; } catch { } }
                        for (int s = 0; s < 4; s++)
                        {
                            if (savedSamplers[s]) { try { gd.SamplerStates[s] = prevSamplers[s]; } catch { } }
                            if (savedTextures[s]) { try { gd.Textures[s] = prevTextures[s]; } catch { } }
                        }
                        if (savedViewport) { try { gd.Viewport = prevViewport; } catch (Exception ex) { _logger?.Debug("LowLevelRender: Restore Viewport failed: " + ex.Message); } }
                    }
                }
            }
        }

        private static bool TargetsEqual(RenderTargetBinding[] a, RenderTargetBinding[] b)
        {
            int lenA = a != null ? a.Length : 0;
            int lenB = b != null ? b.Length : 0;
            if (lenA != lenB) return false;
            for (int i = 0; i < lenA; i++)
            {
                if (!ReferenceEquals(a[i].RenderTarget, b[i].RenderTarget) || a[i].CubeMapFace != b[i].CubeMapFace)
                {
                    return false;
                }
            }
            return true;
        }

        private static void OnGameUpdatePrefix(object __instance, GameTime __0)
        {
            if (__instance is Game g) _activeGame = g;

            HookRegistration<Action<LowLevelInputFrameContext>>[] snapshot;
            lock (Sync)
            {
                _consumeAllKeyboard = false;
                _consumeMouseButtons = false;
                _consumeMouseWheel = false;
                ConsumedKeys.Clear();
                Array.Clear(ConsumedGamePads, 0, ConsumedGamePads.Length);
                _hasActiveConsumption = false;

                if (!_hasActiveInputHooks || InputHooks.Count == 0) return;
                snapshot = InputHooks.ToArray();
            }

            float dt = __0 != null ? Math.Max(0f, (float)__0.ElapsedGameTime.TotalSeconds) : 0f;
            double total = __0 != null ? __0.TotalGameTime.TotalSeconds : 0.0;

            KeyboardState kb;
            MouseState ms;
            var gpStates = new GamePadState[4];

            _readingRawInput = true;
            try
            {
                kb = Keyboard.GetState();
                ms = Mouse.GetState();
                for (int p = 0; p < 4; p++)
                {
                    gpStates[p] = GamePad.GetState((PlayerIndex)p);
                }
            }
            finally
            {
                _readingRawInput = false;
            }

            var frameImpl = new FrameInputState(dt, total, kb, ms, gpStates);
            var ctx = new LowLevelInputFrameContext(frameImpl);

            for (int i = 0; i < snapshot.Length; i++)
            {
                HookRegistration<Action<LowLevelInputFrameContext>> reg = snapshot[i];
                if (reg.Disabled) continue;
                try
                {
                    reg.Callback(ctx);
                    reg.ConsecutiveErrors = 0;
                }
                catch (Exception ex)
                {
                    reg.ConsecutiveErrors++;
                    _logger?.Error("LowLevelInput: Hook threw for mod '" + reg.ModId + "' (streak=" + reg.ConsecutiveErrors + ").", ex);
                    if (reg.ConsecutiveErrors >= MaxConsecutiveExceptions)
                    {
                        reg.Disabled = true;
                        _logger?.Warn("LowLevelInput: Circuit breaker disabled failing input hook for mod '" + reg.ModId + "'.");
                    }
                }
            }

            if (frameImpl.AnyConsumed)
            {
                lock (Sync)
                {
                    _consumeAllKeyboard = frameImpl.ConsumeAllKeyboardFlag;
                    _consumeMouseButtons = frameImpl.ConsumeMouseButtonsFlag;
                    _consumeMouseWheel = frameImpl.ConsumeMouseWheelFlag;
                    if (_consumeMouseWheel)
                    {
                        _frozenWheelValue = _hasReportedWheelValue ? _lastReportedWheelValue : ms.ScrollWheelValue;
                    }
                    else
                    {
                        _lastReportedWheelValue = ms.ScrollWheelValue;
                        _hasReportedWheelValue = true;
                    }
                    foreach (int k in frameImpl.ConsumedKeyCodes) ConsumedKeys.Add(k);
                    for (int p = 0; p < 4; p++) ConsumedGamePads[p] = frameImpl.ConsumedGamePadFlags[p];
                    _hasActiveConsumption = true;
                }
            }
            else
            {
                lock (Sync)
                {
                    _lastReportedWheelValue = ms.ScrollWheelValue;
                    _hasReportedWheelValue = true;
                }
            }
        }

        private static void OnKeyboardGetStatePostfix(ref KeyboardState __result)
        {
            if (!_hasActiveConsumption || _readingRawInput) return;

            bool consumeAll;
            HashSet<int> keysCopy = null;
            lock (Sync)
            {
                consumeAll = _consumeAllKeyboard;
                if (!consumeAll && ConsumedKeys.Count > 0)
                {
                    keysCopy = new HashSet<int>(ConsumedKeys);
                }
            }

            if (consumeAll)
            {
                __result = new KeyboardState(new Keys[0]);
                return;
            }
            if (keysCopy == null) return;

            Keys[] pressed = __result.GetPressedKeys();
            if (pressed.Length == 0) return;

            bool changed = false;
            var kept = new List<Keys>(pressed.Length);
            for (int i = 0; i < pressed.Length; i++)
            {
                if (keysCopy.Contains((int)pressed[i])) changed = true;
                else kept.Add(pressed[i]);
            }
            if (changed)
            {
                __result = new KeyboardState(kept.ToArray());
            }
        }

        private static void OnMouseGetStatePostfix(ref MouseState __result)
        {
            if (!_hasActiveConsumption || _readingRawInput) return;

            bool hideButtons;
            bool hideWheel;
            int frozenWheel;
            lock (Sync)
            {
                hideButtons = _consumeMouseButtons;
                hideWheel = _consumeMouseWheel;
                frozenWheel = _frozenWheelValue;
            }

            if (!hideButtons && !hideWheel) return;

            __result = new MouseState(
                __result.X,
                __result.Y,
                hideWheel ? frozenWheel : __result.ScrollWheelValue,
                hideButtons ? ButtonState.Released : __result.LeftButton,
                hideButtons ? ButtonState.Released : __result.MiddleButton,
                hideButtons ? ButtonState.Released : __result.RightButton,
                hideButtons ? ButtonState.Released : __result.XButton1,
                hideButtons ? ButtonState.Released : __result.XButton2);
        }

        private static void OnGamePadGetStatePostfix(PlayerIndex __0, ref GamePadState __result)
        {
            if (!_hasActiveConsumption || _readingRawInput) return;
            int idx = (int)__0;
            if (idx < 0 || idx >= 4) return;

            bool consumed;
            lock (Sync) { consumed = ConsumedGamePads[idx]; }
            if (consumed && __result.IsConnected)
            {
                __result = new GamePadState(Vector2.Zero, Vector2.Zero, 0f, 0f, new Buttons[0]);
            }
        }

        private sealed class FrameInputState : ILowLevelInputFrameContext
        {
            private readonly KeyboardState _kb;
            private readonly MouseState _ms;
            private readonly GamePadState[] _gps;

            public float DeltaSeconds { get; }
            public double TotalSeconds { get; }
            public IReadOnlyList<int> PressedKeys { get; }
            public int MouseX { get { return _ms.X; } }
            public int MouseY { get { return _ms.Y; } }
            public int ScrollWheelValue { get { return _ms.ScrollWheelValue; } }
            public bool LeftMouseDown { get { return _ms.LeftButton == ButtonState.Pressed; } }
            public bool RightMouseDown { get { return _ms.RightButton == ButtonState.Pressed; } }
            public bool MiddleMouseDown { get { return _ms.MiddleButton == ButtonState.Pressed; } }

            public bool ConsumeAllKeyboardFlag;
            public bool ConsumeMouseButtonsFlag;
            public bool ConsumeMouseWheelFlag;
            public readonly HashSet<int> ConsumedKeyCodes = new HashSet<int>();
            public readonly bool[] ConsumedGamePadFlags = new bool[4];

            public bool AnyConsumed
            {
                get
                {
                    if (ConsumeAllKeyboardFlag || ConsumeMouseButtonsFlag || ConsumeMouseWheelFlag || ConsumedKeyCodes.Count > 0)
                        return true;
                    for (int i = 0; i < 4; i++)
                    {
                        if (ConsumedGamePadFlags[i]) return true;
                    }
                    return false;
                }
            }

            public FrameInputState(float dt, double total, KeyboardState kb, MouseState ms, GamePadState[] gps)
            {
                DeltaSeconds = dt;
                TotalSeconds = total;
                _kb = kb;
                _ms = ms;
                _gps = gps;

                Keys[] keys = kb.GetPressedKeys();
                var list = new int[keys.Length];
                for (int i = 0; i < keys.Length; i++) list[i] = (int)keys[i];
                PressedKeys = new ReadOnlyCollection<int>(list);
            }

            public bool IsKeyDown(int keyCode)
            {
                return _kb.IsKeyDown((Keys)keyCode);
            }

            public bool IsGamePadButtonDown(int playerIndex, int buttonsMask)
            {
                if (playerIndex < 0 || playerIndex >= 4) return false;
                if (!_gps[playerIndex].IsConnected) return false;
                return _gps[playerIndex].IsButtonDown((Buttons)buttonsMask);
            }

            public void ConsumeKey(int keyCode)
            {
                ConsumedKeyCodes.Add(keyCode);
            }

            public void ConsumeAllKeyboard()
            {
                ConsumeAllKeyboardFlag = true;
            }

            public void ConsumeMouseButtons()
            {
                ConsumeMouseButtonsFlag = true;
            }

            public void ConsumeMouseWheel()
            {
                ConsumeMouseWheelFlag = true;
            }

            public void ConsumeGamePad(int playerIndex)
            {
                if (playerIndex < 0 || playerIndex >= 4)
                    throw new ArgumentOutOfRangeException(nameof(playerIndex), "playerIndex must be between 0 and 3.");
                ConsumedGamePadFlags[playerIndex] = true;
            }

            public void ConsumeAll()
            {
                ConsumeAllKeyboardFlag = true;
                ConsumeMouseButtonsFlag = true;
                ConsumeMouseWheelFlag = true;
                for (int i = 0; i < 4; i++) ConsumedGamePadFlags[i] = true;
            }
        }

        private sealed class HookRegistration<T>
        {
            public string ModId { get; }
            public T Callback { get; }
            public int ConsecutiveErrors;
            public volatile bool Disabled;

            public HookRegistration(string modId, T callback)
            {
                ModId = modId;
                Callback = callback;
            }
        }

        private sealed class RemovalToken<T> : IDisposable
        {
            private List<HookRegistration<T>> _list;
            private HookRegistration<T> _entry;

            public RemovalToken(List<HookRegistration<T>> list, HookRegistration<T> entry)
            {
                _list = list;
                _entry = entry;
            }

            public void Dispose()
            {
                List<HookRegistration<T>> list = Interlocked.Exchange(ref _list, null);
                HookRegistration<T> entry = Interlocked.Exchange(ref _entry, null);
                if (list == null || entry == null) return;
                lock (Sync)
                {
                    list.Remove(entry);
                    RefreshFlagsLocked();
                }
            }
        }

        private sealed class ScopedRenderInputService : ILowLevelRenderInputService
        {
            private readonly string _modId;

            public object GraphicsDevice { get { return ActiveGraphicsDevice; } }

            public ScopedRenderInputService(string modId)
            {
                _modId = modId;
            }

            public IDisposable RegisterRenderHook(LowLevelRenderStage stage, Action<LowLevelRenderContext> callback)
            {
                if (callback == null) throw new ArgumentNullException(nameof(callback));
                List<HookRegistration<Action<LowLevelRenderContext>>> targetList;
                switch (stage)
                {
                    case LowLevelRenderStage.AfterWorld3D: targetList = AfterWorldHooks; break;
                    case LowLevelRenderStage.BeforeUi: targetList = BeforeUiHooks; break;
                    case LowLevelRenderStage.PostProcess: targetList = PostProcessHooks; break;
                    default: throw new ArgumentOutOfRangeException(nameof(stage));
                }

                var reg = new HookRegistration<Action<LowLevelRenderContext>>(_modId, callback);
                lock (Sync)
                {
                    targetList.Add(reg);
                    RefreshFlagsLocked();
                }
                return new RemovalToken<Action<LowLevelRenderContext>>(targetList, reg);
            }

            public IDisposable RegisterInputHook(Action<LowLevelInputFrameContext> callback)
            {
                if (callback == null) throw new ArgumentNullException(nameof(callback));
                var reg = new HookRegistration<Action<LowLevelInputFrameContext>>(_modId, callback);
                lock (Sync)
                {
                    InputHooks.Add(reg);
                    RefreshFlagsLocked();
                }
                return new RemovalToken<Action<LowLevelInputFrameContext>>(InputHooks, reg);
            }
        }
    }
}
