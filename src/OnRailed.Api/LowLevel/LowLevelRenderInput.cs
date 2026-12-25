using System;
using System.Collections.Generic;

namespace OnRailed.Api.LowLevel
{
    /// <summary>
    /// Render pipeline stages exposed to Low-Level FNA rendering hooks.
    /// </summary>
    public enum LowLevelRenderStage
    {
        /// <summary>Invoked immediately after the 3D world renderer finishes drawing to the scene render target.</summary>
        AfterWorld3D = 0,

        /// <summary>Invoked on the backbuffer once per frame immediately before the UI overlay pass renders.</summary>
        BeforeUi = 1,

        /// <summary>Invoked at the end of <c>Game.Draw</c> after world and UI composition completes.</summary>
        PostProcess = 2
    }

    /// <summary>
    /// Frame metadata passed to Low-Level render hooks.
    /// Framework saves and restores <c>GraphicsDevice</c> states around each callback invocation.
    /// </summary>
    public sealed class LowLevelRenderContext
    {
        /// <summary>Gets the active render pipeline stage.</summary>
        public LowLevelRenderStage Stage { get; }

        /// <summary>Gets the FNA <c>GraphicsDevice</c> instance (typed as <see cref="object"/> to keep <c>OnRailed.Api</c> BCL-only).</summary>
        public object GraphicsDevice { get; }

        /// <summary>Gets the active FNA <c>RenderTarget2D</c> instance, or <c>null</c> when drawing to the backbuffer.</summary>
        public object ActiveRenderTarget { get; }

        /// <summary>Gets the active viewport width in pixels.</summary>
        public int ViewportWidth { get; }

        /// <summary>Gets the active viewport height in pixels.</summary>
        public int ViewportHeight { get; }

        /// <summary>Gets elapsed time since the previous frame in seconds.</summary>
        public float DeltaSeconds { get; }

        /// <summary>Gets total elapsed game time in seconds.</summary>
        public double TotalSeconds { get; }

        /// <summary>Initializes a new <see cref="LowLevelRenderContext"/> instance.</summary>
        /// <param name="stage">Render pipeline stage.</param>
        /// <param name="graphicsDevice">FNA <c>GraphicsDevice</c> object.</param>
        /// <param name="activeRenderTarget">Active render target object or <c>null</c>.</param>
        /// <param name="viewportWidth">Viewport width in pixels.</param>
        /// <param name="viewportHeight">Viewport height in pixels.</param>
        /// <param name="deltaSeconds">Frame delta time in seconds.</param>
        /// <param name="totalSeconds">Total game time in seconds.</param>
        public LowLevelRenderContext(
            LowLevelRenderStage stage,
            object graphicsDevice,
            object activeRenderTarget,
            int viewportWidth,
            int viewportHeight,
            float deltaSeconds,
            double totalSeconds)
        {
            Stage = stage;
            GraphicsDevice = graphicsDevice;
            ActiveRenderTarget = activeRenderTarget;
            ViewportWidth = viewportWidth;
            ViewportHeight = viewportHeight;
            DeltaSeconds = deltaSeconds;
            TotalSeconds = totalSeconds;
        }
    }

    /// <summary>
    /// Mutable per-frame input interception context invoked at the start of <c>Game.Update</c>.
    /// Calling <c>Consume*</c> suppresses the matching FNA <c>Keyboard</c>, <c>Mouse</c>, or <c>GamePad.GetState</c> outputs for the current frame.
    /// </summary>
    public interface ILowLevelInputFrameContext
    {
        /// <summary>Gets elapsed time since the previous update in seconds.</summary>
        float DeltaSeconds { get; }

        /// <summary>Gets total elapsed game time in seconds.</summary>
        double TotalSeconds { get; }

        /// <summary>Gets the integer XNA/FNA <c>Keys</c> values currently pressed.</summary>
        IReadOnlyList<int> PressedKeys { get; }

        /// <summary>Gets the current cursor X coordinate in client pixels.</summary>
        int MouseX { get; }

        /// <summary>Gets the current cursor Y coordinate in client pixels.</summary>
        int MouseY { get; }

        /// <summary>Gets the current mouse scroll wheel value.</summary>
        int ScrollWheelValue { get; }

        /// <summary>Gets whether the left mouse button is currently down.</summary>
        bool LeftMouseDown { get; }

        /// <summary>Gets whether the right mouse button is currently down.</summary>
        bool RightMouseDown { get; }

        /// <summary>Gets whether the middle mouse button is currently down.</summary>
        bool MiddleMouseDown { get; }

        /// <summary>Checks whether the specified integer XNA/FNA <c>Keys</c> code is currently pressed.</summary>
        /// <param name="keyCode">Integer value of <c>Microsoft.Xna.Framework.Input.Keys</c>.</param>
        /// <returns><c>true</c> if pressed; otherwise <c>false</c>.</returns>
        bool IsKeyDown(int keyCode);

        /// <summary>Checks whether the specified gamepad button bitmask is down for a player slot (<c>0..3</c>).</summary>
        /// <param name="playerIndex">Zero-based player index (<c>0..3</c>).</param>
        /// <param name="buttonsMask">Bitmask matching <c>Microsoft.Xna.Framework.Input.Buttons</c>.</param>
        /// <returns><c>true</c> if all bits in <paramref name="buttonsMask"/> are pressed; otherwise <c>false</c>.</returns>
        bool IsGamePadButtonDown(int playerIndex, int buttonsMask);

        /// <summary>Suppresses a single XNA/FNA key code from <c>Keyboard.GetState</c> for this frame.</summary>
        /// <param name="keyCode">Integer value of <c>Keys</c>.</param>
        void ConsumeKey(int keyCode);

        /// <summary>Suppresses all pressed keys from <c>Keyboard.GetState</c> for this frame.</summary>
        void ConsumeAllKeyboard();

        /// <summary>Suppresses all mouse button presses from <c>Mouse.GetState</c> for this frame.</summary>
        void ConsumeMouseButtons();

        /// <summary>Freezes the reported scroll wheel value in <c>Mouse.GetState</c> for this frame.</summary>
        void ConsumeMouseWheel();

        /// <summary>Suppresses all button, trigger, and thumbstick inputs on the specified gamepad slot (<c>0..3</c>).</summary>
        /// <param name="playerIndex">Zero-based player index (<c>0..3</c>).</param>
        void ConsumeGamePad(int playerIndex);

        /// <summary>Suppresses keyboard, mouse buttons, mouse wheel, and all gamepad inputs for this frame.</summary>
        void ConsumeAll();
    }

    /// <summary>
    /// Concrete low-level input snapshot type passed to registered input hook callbacks.
    /// </summary>
    public sealed class LowLevelInputFrameContext : ILowLevelInputFrameContext
    {
        private readonly ILowLevelInputFrameContext _inner;

        /// <summary>Initializes a new <see cref="LowLevelInputFrameContext"/> forwarding to an implementation backend.</summary>
        /// <param name="inner">Backend input frame state.</param>
        public LowLevelInputFrameContext(ILowLevelInputFrameContext inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        /// <inheritdoc />
        public float DeltaSeconds { get { return _inner.DeltaSeconds; } }

        /// <inheritdoc />
        public double TotalSeconds { get { return _inner.TotalSeconds; } }

        /// <inheritdoc />
        public IReadOnlyList<int> PressedKeys { get { return _inner.PressedKeys; } }

        /// <inheritdoc />
        public int MouseX { get { return _inner.MouseX; } }

        /// <inheritdoc />
        public int MouseY { get { return _inner.MouseY; } }

        /// <inheritdoc />
        public int ScrollWheelValue { get { return _inner.ScrollWheelValue; } }

        /// <inheritdoc />
        public bool LeftMouseDown { get { return _inner.LeftMouseDown; } }

        /// <inheritdoc />
        public bool RightMouseDown { get { return _inner.RightMouseDown; } }

        /// <inheritdoc />
        public bool MiddleMouseDown { get { return _inner.MiddleMouseDown; } }

        /// <inheritdoc />
        public bool IsKeyDown(int keyCode) { return _inner.IsKeyDown(keyCode); }

        /// <inheritdoc />
        public bool IsGamePadButtonDown(int playerIndex, int buttonsMask) { return _inner.IsGamePadButtonDown(playerIndex, buttonsMask); }

        /// <inheritdoc />
        public void ConsumeKey(int keyCode) { _inner.ConsumeKey(keyCode); }

        /// <inheritdoc />
        public void ConsumeAllKeyboard() { _inner.ConsumeAllKeyboard(); }

        /// <inheritdoc />
        public void ConsumeMouseButtons() { _inner.ConsumeMouseButtons(); }

        /// <inheritdoc />
        public void ConsumeMouseWheel() { _inner.ConsumeMouseWheel(); }

        /// <inheritdoc />
        public void ConsumeGamePad(int playerIndex) { _inner.ConsumeGamePad(playerIndex); }

        /// <inheritdoc />
        public void ConsumeAll() { _inner.ConsumeAll(); }
    }

    /// <summary>
    /// Low-level FNA rendering pipeline and input polling hook service.
    /// </summary>
    public interface ILowLevelRenderInputService
    {
        /// <summary>Gets the active FNA <c>GraphicsDevice</c> instance (or <c>null</c> before game initialization).</summary>
        object GraphicsDevice { get; }

        /// <summary>Registers a render callback for the specified pipeline stage wrapped in a state save/restore guard.</summary>
        /// <param name="stage">Pipeline stage to observe.</param>
        /// <param name="callback">Callback invoked on the render thread.</param>
        /// <returns>Disposable registration token.</returns>
        IDisposable RegisterRenderHook(LowLevelRenderStage stage, Action<LowLevelRenderContext> callback);

        /// <summary>Registers a per-frame input inspection and consumption callback invoked before game update logic.</summary>
        /// <param name="callback">Callback invoked on the main game thread.</param>
        /// <returns>Disposable registration token.</returns>
        IDisposable RegisterInputHook(Action<LowLevelInputFrameContext> callback);
    }
}
