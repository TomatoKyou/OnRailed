using System;
using System.IO;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using OnRailed.Api;
using OnRailed.Api.LowLevel;

namespace OnRailed.Mods.TimeRewindWagon
{
    /// <summary>
    /// Pure-GPU FNA post-processing renderer for the Time Rewind Wagon:
    /// 1. Redirects backbuffer rendering into an offscreen RenderTarget2D (_sceneRt) ONLY while the effect is active (0 overhead in Idle).
    /// 2. During the 0-5s Solving phase (and brief Rewind expansion start), renders a crisp pure-white silhouette of the 27 Rubik's Cube
    ///    cubies into _maskRt so TimeRewindPost.fxb preserves 100% exact native Unrailed pixels (orig.rgb) on the cube with ZERO color shift.
    /// 3. Applies compiled fx_2_0 pixel shader (time_rewind_post.fxb) for grayscale (0-5s) and aspect-corrected circular original-color
    ///    inversion expansion (5s) / contraction (10s, synced to rewind_end.ogg 1.045s) centered on the 3D-projected Rubik's Cube.
    /// </summary>
    internal sealed class PostProcessRenderer : IDisposable
    {
        private static readonly VertexPositionTexture[] FullscreenQuadVerts =
        {
            new VertexPositionTexture(new Vector3(-1f,  1f, 0f), new Vector2(0f, 0f)),
            new VertexPositionTexture(new Vector3( 1f,  1f, 0f), new Vector2(1f, 0f)),
            new VertexPositionTexture(new Vector3(-1f, -1f, 0f), new Vector2(0f, 1f)),
            new VertexPositionTexture(new Vector3( 1f, -1f, 0f), new Vector2(1f, 1f))
        };

        private static readonly short[] FullscreenQuadIndices = { 0, 1, 2, 2, 1, 3 };

        // Unit cubie half-extent matching cubie_00..26.vox (0.252 tile cube + raised stickers -> 0.130 half-extent)
        private const float CubieHalfExtent = 0.130f;

        private static readonly Vector3[] UnitBoxCorners =
        {
            new Vector3(-CubieHalfExtent, -CubieHalfExtent, -CubieHalfExtent),
            new Vector3( CubieHalfExtent, -CubieHalfExtent, -CubieHalfExtent),
            new Vector3( CubieHalfExtent,  CubieHalfExtent, -CubieHalfExtent),
            new Vector3(-CubieHalfExtent,  CubieHalfExtent, -CubieHalfExtent),
            new Vector3(-CubieHalfExtent, -CubieHalfExtent,  CubieHalfExtent),
            new Vector3( CubieHalfExtent, -CubieHalfExtent,  CubieHalfExtent),
            new Vector3( CubieHalfExtent,  CubieHalfExtent,  CubieHalfExtent),
            new Vector3(-CubieHalfExtent,  CubieHalfExtent,  CubieHalfExtent)
        };

        private static readonly short[] UnitBoxIndices =
        {
            0, 2, 1, 0, 3, 2, // -Z
            4, 5, 6, 4, 6, 7, // +Z
            0, 1, 5, 0, 5, 4, // -Y
            2, 3, 7, 2, 7, 6, // +Y
            0, 4, 7, 0, 7, 3, // -X
            1, 2, 6, 1, 6, 5  // +X
        };

        private readonly GameReflectionBridge _bridge;
        private readonly IModLogger _logger;
        private readonly string _shaderFilePath;

        private Effect _postEffect;
        private BasicEffect _maskEffect;
        private RenderTarget2D _sceneRt;
        private RenderTarget2D _maskRt;
        private int _rtWidth;
        private int _rtHeight;
        private bool _shaderLoadAttempted;
        private bool _shaderAvailable;
        private bool _capturingBackbuffer;

        // Single batched dynamic buffer for all 27 cubies' silhouette boxes (27 * 8 = 216 verts, 27 * 36 = 972 indices)
        private readonly VertexPositionColor[] _maskVerts = new VertexPositionColor[27 * 8];
        private readonly short[] _maskIndices = new short[27 * 36];

        public bool IsCapturingBackbuffer => _capturingBackbuffer;
        public RenderTarget2D CaptureTarget => _sceneRt;

        public PostProcessRenderer(GameReflectionBridge bridge, string modRootDirectory, IModLogger logger)
        {
            _bridge = bridge;
            _logger = logger;
            _shaderFilePath = !string.IsNullOrEmpty(modRootDirectory)
                ? Path.Combine(modRootDirectory, "assets", "shaders", "time_rewind_post.fxb")
                : null;
            BuildMaskIndices();
        }

        private void BuildMaskIndices()
        {
            int idx = 0;
            for (int c = 0; c < 27; c++)
            {
                short baseV = (short)(c * 8);
                for (int k = 0; k < UnitBoxIndices.Length; k++)
                {
                    _maskIndices[idx++] = (short)(baseV + UnitBoxIndices[k]);
                }
            }
        }

        /// <summary>
        /// Called from Game.Draw Prefix. When visual post-process is active, redirects backbuffer rendering
        /// into _sceneRt so the full rendered frame (3D world + UI) can be sampled cleanly in PostProcess.
        /// </summary>
        public void OnBeginFrame(GraphicsDevice gd, bool shouldBeActive)
        {
            _capturingBackbuffer = false;
            if (!shouldBeActive || gd == null || gd.IsDisposed) return;

            EnsureResources(gd);
            if (!_shaderAvailable || _sceneRt == null || _sceneRt.IsDisposed) return;

            try
            {
                gd.SetRenderTarget(_sceneRt);
                gd.Clear(ClearOptions.Target | ClearOptions.DepthBuffer | ClearOptions.Stencil, Color.Black, 1f, 0);
                _capturingBackbuffer = true;
            }
            catch (Exception ex)
            {
                _capturingBackbuffer = false;
                _logger?.Warn("TimeRewindPost: Failed binding capture RT: " + ex.Message);
            }
        }

        /// <summary>
        /// Called from LowLevelRenderStage.PostProcess (Game.Draw Postfix).
        /// Renders the exact 27-cubie silhouette mask into _maskRt when needed, then resolves _sceneRt through
        /// TimeRewindPost.fxb onto the backbuffer in a single pass.
        /// </summary>
        public void OnPostProcess(
            LowLevelRenderContext ctx,
            RewindPhase phase,
            float phaseElapsed,
            bool hasCubeTransform,
            Matrix wagonWorldMatrix,
            Vector3 cubeLocalCenter,
            CubieRenderTransform[] cubies27)
        {
            if (!_capturingBackbuffer) return;
            _capturingBackbuffer = false;

            if (!(ctx.GraphicsDevice is GraphicsDevice gd) || gd.IsDisposed) return;
            if (_sceneRt == null || _sceneRt.IsDisposed || _postEffect == null || _postEffect.IsDisposed) return;

            ComputeVisualParameters(
                phase,
                phaseElapsed,
                ctx.ViewportWidth,
                ctx.ViewportHeight,
                hasCubeTransform,
                wagonWorldMatrix,
                cubeLocalCenter,
                out float grayscale,
                out float cubeExcludeGrayscale,
                out Vector2 centerUv,
                out float aspect,
                out float invertRadius,
                out float edgeSoftness,
                out float shockwaveGlow);

            try
            {
                // 1. Render 27-cubie pure-white silhouette into _maskRt ONLY when excluding cube from grayscale
                bool maskReady = false;
                if (cubeExcludeGrayscale > 0.001f && hasCubeTransform && cubies27 != null &&
                    _maskRt != null && !_maskRt.IsDisposed &&
                    _maskEffect != null && !_maskEffect.IsDisposed &&
                    _bridge.TryGetViewProjectionMatrix(out Matrix viewProj))
                {
                    RenderCubeSilhouetteMask(gd, wagonWorldMatrix, viewProj, cubies27);
                    maskReady = true;
                }

                // 2. Bind actual backbuffer
                gd.SetRenderTarget(null);
                gd.Viewport = new Viewport(0, 0, Math.Max(1, ctx.ViewportWidth), Math.Max(1, ctx.ViewportHeight));

                // 3. Single-pass full-screen post-process quad with TimeRewindPost.fxb
                gd.BlendState = BlendState.Opaque;
                gd.DepthStencilState = DepthStencilState.None;
                gd.RasterizerState = RasterizerState.CullNone;
                gd.SamplerStates[0] = SamplerState.LinearClamp;
                gd.SamplerStates[1] = SamplerState.LinearClamp;

                _postEffect.Parameters["SceneTexture"]?.SetValue(_sceneRt);
                _postEffect.Parameters["CubeMaskTexture"]?.SetValue(maskReady ? _maskRt : _sceneRt);
                _postEffect.Parameters["GrayscaleAmount"]?.SetValue(grayscale);
                _postEffect.Parameters["CubeExcludeGrayscale"]?.SetValue(maskReady ? cubeExcludeGrayscale : 0f);
                _postEffect.Parameters["CenterUV"]?.SetValue(centerUv);
                _postEffect.Parameters["AspectRatio"]?.SetValue(aspect);
                _postEffect.Parameters["InvertRadius"]?.SetValue(invertRadius);
                _postEffect.Parameters["EdgeSoftness"]?.SetValue(edgeSoftness);
                _postEffect.Parameters["ShockwaveGlow"]?.SetValue(shockwaveGlow);

                foreach (EffectPass pass in _postEffect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    gd.DrawUserIndexedPrimitives(
                        PrimitiveType.TriangleList,
                        FullscreenQuadVerts,
                        0,
                        4,
                        FullscreenQuadIndices,
                        0,
                        2);
                }
            }
            catch (Exception ex)
            {
                _logger?.Error("TimeRewindPost: PostProcess pass threw: " + ex.Message);
            }
        }

        private void ComputeVisualParameters(
            RewindPhase phase,
            float phaseElapsed,
            int vpWidth,
            int vpHeight,
            bool hasCubeTransform,
            Matrix wagonWorldMatrix,
            Vector3 cubeLocalCenter,
            out float grayscale,
            out float cubeExcludeGrayscale,
            out Vector2 centerUv,
            out float aspect,
            out float invertRadius,
            out float edgeSoftness,
            out float shockwaveGlow)
        {
            grayscale = 0f;
            cubeExcludeGrayscale = 0f;
            aspect = vpHeight > 0 ? (float)vpWidth / (float)vpHeight : 1.777778f;
            centerUv = new Vector2(0.5f, 0.5f);
            if (hasCubeTransform)
            {
                Vector3 cubeWorldPos = Vector3.Transform(cubeLocalCenter, wagonWorldMatrix);
                if (_bridge.TryProjectWorldToScreenUV(cubeWorldPos, out Vector2 projected))
                {
                    centerUv = new Vector2(
                        RubiksCubeAnimator.Clamp(projected.X, -0.25f, 1.25f),
                        RubiksCubeAnimator.Clamp(projected.Y, -0.25f, 1.25f));
                }
            }

            // Maximum distance in aspect-corrected UV space from centerUv to the farthest viewport corner
            float maxDx = Math.Max(Math.Abs(centerUv.X), Math.Abs(1f - centerUv.X)) * aspect;
            float maxDy = Math.Max(Math.Abs(centerUv.Y), Math.Abs(1f - centerUv.Y));
            float maxRadius = (float)Math.Sqrt(maxDx * maxDx + maxDy * maxDy) + 0.08f;

            invertRadius = -0.15f;
            edgeSoftness = 0.025f;
            shockwaveGlow = 0f;

            if (phase == RewindPhase.Solving)
            {
                // 0.0 - 0.35s: smoothly fade world to grayscale; 0.35 - 2.0s: hold grayscale while cube speed-solves.
                // Rubik's Cube is excluded via GPU silhouette mask -> retains 100% exact native Unrailed pixels!
                grayscale = RubiksCubeAnimator.SmoothStep(RubiksCubeAnimator.Clamp01(phaseElapsed / 0.35f));
                cubeExcludeGrayscale = grayscale > 0.001f ? 1f : 0f;
                invertRadius = -0.15f;
            }
            else if (phase == RewindPhase.Rewinding)
            {
                // 2.0s+: Dramatic, slower circular original-color inversion sweeps outward from cube center to beyond screen corners!
                // Keep cube excluded from grayscale briefly while the inversion ring sweeps past it so it never flashes gray.
                const float expandDuration = 1.45f;
                float t = RubiksCubeAnimator.Clamp01(phaseElapsed / expandDuration);
                float eased = 0.55f * RubiksCubeAnimator.EaseInOutCubic(t) + 0.45f * RubiksCubeAnimator.EaseOutQuad(t);

                grayscale = t < 1f ? 1f : 0f;
                cubeExcludeGrayscale = phaseElapsed < 0.32f ? 1f : 0f;
                invertRadius = eased * maxRadius;
                edgeSoftness = 0.042f;
                shockwaveGlow = t < 1f ? (float)Math.Sin(t * Math.PI) : 0f;
            }
            else if (phase == RewindPhase.Finishing)
            {
                // 10.0s+: Inverted region contracts smoothly from screen edges back into cube center over exact end SE length (1.045s)
                float t = RubiksCubeAnimator.Clamp01(phaseElapsed / RubiksCubeAnimator.FinishDurationSeconds);
                float eased = RubiksCubeAnimator.SmoothStep(t);

                grayscale = 0f;
                cubeExcludeGrayscale = 0f;
                invertRadius = (1f - eased) * maxRadius - 0.03f * eased;
                edgeSoftness = 0.028f;
                shockwaveGlow = (float)Math.Sin(t * Math.PI) * 0.85f;
            }
        }

        private void RenderCubeSilhouetteMask(
            GraphicsDevice gd,
            Matrix wagonWorldMatrix,
            Matrix viewProj,
            CubieRenderTransform[] cubies27)
        {
            int vIdx = 0;
            for (int c = 0; c < 27; c++)
            {
                CubieRenderTransform ct = cubies27[c];
                Matrix localToWorld = ct.LocalRotation * Matrix.CreateTranslation(ct.LocalOffset) * wagonWorldMatrix;
                for (int k = 0; k < 8; k++)
                {
                    _maskVerts[vIdx++] = new VertexPositionColor(
                        Vector3.Transform(UnitBoxCorners[k], localToWorld),
                        Color.White);
                }
            }

            gd.SetRenderTarget(_maskRt);
            gd.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Color.Black, 1f, 0);
            gd.BlendState = BlendState.Opaque;
            gd.DepthStencilState = DepthStencilState.Default;
            gd.RasterizerState = RasterizerState.CullNone;

            _maskEffect.World = Matrix.Identity;
            _maskEffect.View = Matrix.Identity;
            _maskEffect.Projection = viewProj;

            foreach (EffectPass pass in _maskEffect.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.DrawUserIndexedPrimitives(
                    PrimitiveType.TriangleList,
                    _maskVerts,
                    0,
                    _maskVerts.Length,
                    _maskIndices,
                    0,
                    _maskIndices.Length / 3);
            }
        }

        private void EnsureResources(GraphicsDevice gd)
        {
            int w = Math.Max(1, gd.PresentationParameters.BackBufferWidth);
            int h = Math.Max(1, gd.PresentationParameters.BackBufferHeight);

            if (_sceneRt == null || _sceneRt.IsDisposed || _maskRt == null || _maskRt.IsDisposed || _rtWidth != w || _rtHeight != h)
            {
                try { _sceneRt?.Dispose(); } catch { }
                try { _maskRt?.Dispose(); } catch { }

                _sceneRt = new RenderTarget2D(
                    gd,
                    w,
                    h,
                    mipMap: false,
                    preferredFormat: SurfaceFormat.Color,
                    preferredDepthFormat: DepthFormat.Depth24Stencil8,
                    preferredMultiSampleCount: 0,
                    usage: RenderTargetUsage.PreserveContents);

                _maskRt = new RenderTarget2D(
                    gd,
                    w,
                    h,
                    mipMap: false,
                    preferredFormat: SurfaceFormat.Color,
                    preferredDepthFormat: DepthFormat.Depth24,
                    preferredMultiSampleCount: 0,
                    usage: RenderTargetUsage.DiscardContents);

                _rtWidth = w;
                _rtHeight = h;
            }

            if (_maskEffect == null || _maskEffect.IsDisposed)
            {
                _maskEffect = new BasicEffect(gd)
                {
                    VertexColorEnabled = true,
                    LightingEnabled = false,
                    TextureEnabled = false,
                    FogEnabled = false
                };
            }

            if (!_shaderLoadAttempted)
            {
                _shaderLoadAttempted = true;
                byte[] bytecode = LoadShaderBytecode();
                if (bytecode != null && bytecode.Length > 0)
                {
                    try
                    {
                        _postEffect = new Effect(gd, bytecode);
                        _shaderAvailable = true;
                        _logger?.Info("TimeRewindPost: Loaded fx_2_0 post-process shader (" + bytecode.Length + " bytes).");
                    }
                    catch (Exception ex)
                    {
                        _shaderAvailable = false;
                        _logger?.Error("TimeRewindPost: Failed creating FNA Effect from time_rewind_post.fxb.", ex);
                    }
                }
                else
                {
                    _logger?.Error("TimeRewindPost: Could not locate time_rewind_post.fxb on disk or in embedded resources.");
                }
            }
        }

        private byte[] LoadShaderBytecode()
        {
            try
            {
                if (!string.IsNullOrEmpty(_shaderFilePath) && File.Exists(_shaderFilePath))
                {
                    return File.ReadAllBytes(_shaderFilePath);
                }
            }
            catch { }

            try
            {
                Assembly asm = typeof(PostProcessRenderer).Assembly;
                using (Stream s = asm.GetManifestResourceStream("OnRailed.Mods.TimeRewindWagon.time_rewind_post.fxb"))
                {
                    if (s != null)
                    {
                        using (var ms = new MemoryStream())
                        {
                            s.CopyTo(ms);
                            return ms.ToArray();
                        }
                    }
                }
            }
            catch { }

            return null;
        }

        public void Dispose()
        {
            _capturingBackbuffer = false;
            try { _sceneRt?.Dispose(); } catch { }
            try { _maskRt?.Dispose(); } catch { }
            try { _postEffect?.Dispose(); } catch { }
            try { _maskEffect?.Dispose(); } catch { }
            _sceneRt = null;
            _maskRt = null;
            _postEffect = null;
            _maskEffect = null;
        }
    }
}
