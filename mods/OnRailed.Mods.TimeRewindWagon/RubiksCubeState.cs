using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using OnRailed.Api;
using OnRailed.Api.Content;

namespace OnRailed.Mods.TimeRewindWagon
{
    public enum RewindPhase : byte
    {
        Idle = 0,
        Armed = 1,
        Solving = 2,
        Rewinding = 3,
        Finishing = 4
    }

    /// <summary>
    /// Exact integer 3x3 rotation matrix (det = +1) for drift-free 90-degree Rubik's Cube face turns.
    /// </summary>
    internal struct Mat3Int
    {
        public int M11, M12, M13;
        public int M21, M22, M23;
        public int M31, M32, M33;

        public static readonly Mat3Int Identity = new Mat3Int
        {
            M11 = 1, M22 = 1, M33 = 1
        };

        /// <summary>
        /// Row-vector multiplication: v' = v * R (matches XNA/FNA Matrix convention).
        /// </summary>
        public static Mat3Int Multiply(Mat3Int a, Mat3Int b)
        {
            return new Mat3Int
            {
                M11 = a.M11 * b.M11 + a.M12 * b.M21 + a.M13 * b.M31,
                M12 = a.M11 * b.M12 + a.M12 * b.M22 + a.M13 * b.M32,
                M13 = a.M11 * b.M13 + a.M12 * b.M23 + a.M13 * b.M33,

                M21 = a.M21 * b.M11 + a.M22 * b.M21 + a.M23 * b.M31,
                M22 = a.M21 * b.M12 + a.M22 * b.M22 + a.M23 * b.M32,
                M23 = a.M21 * b.M13 + a.M22 * b.M23 + a.M23 * b.M33,

                M31 = a.M31 * b.M11 + a.M32 * b.M21 + a.M33 * b.M31,
                M32 = a.M31 * b.M12 + a.M32 * b.M22 + a.M33 * b.M32,
                M33 = a.M31 * b.M13 + a.M32 * b.M23 + a.M33 * b.M33,
            };
        }

        /// <summary>
        /// Exact 90-degree rotation matrix matching XNA Matrix.CreateRotation{X,Y,Z}(dir * PI/2).
        /// </summary>
        public static Mat3Int Rotation90(int axis, int dir)
        {
            // dir = +1 => +90 deg (sin=+1, cos=0), dir = -1 => -90 deg (sin=-1, cos=0)
            int s = dir >= 0 ? 1 : -1;
            if (axis == 0)
            {
                // XNA CreateRotationX(theta): [1,0,0; 0,c,s; 0,-s,c]
                return new Mat3Int { M11 = 1, M23 = s, M32 = -s };
            }
            if (axis == 1)
            {
                // XNA CreateRotationY(theta): [c,0,-s; 0,1,0; s,0,c]
                return new Mat3Int { M13 = -s, M22 = 1, M31 = s };
            }
            // XNA CreateRotationZ(theta): [c,s,0; -s,c,0; 0,0,1]
            return new Mat3Int { M12 = s, M21 = -s, M33 = 1 };
        }

        public void TransformCoord(int x, int y, int z, out int rx, out int ry, out int rz)
        {
            rx = x * M11 + y * M21 + z * M31;
            ry = x * M12 + y * M22 + z * M32;
            rz = x * M13 + y * M23 + z * M33;
        }

        public Matrix ToXnaMatrix()
        {
            return new Matrix(
                M11, M12, M13, 0f,
                M21, M22, M23, 0f,
                M31, M32, M33, 0f,
                0f, 0f, 0f, 1f);
        }
    }

    internal struct RubiksMove
    {
        public int Axis;  // 0=X, 1=Y, 2=Z
        public int Layer; // -1 or +1
        public int Dir;   // -1 (-90 deg) or +1 (+90 deg)

        public RubiksMove Inverse()
        {
            return new RubiksMove { Axis = Axis, Layer = Layer, Dir = -Dir };
        }
    }

    internal struct CubieRenderTransform
    {
        public int ModelIndex;       // 0..26 matching cubie_00..cubie_26
        public Vector3 LocalOffset;  // Wagon-local position
        public Matrix LocalRotation; // Exact 3D rotation matrix in wagon-local space
        public Float3 EulerPitchYawRoll; // Exact (rot.X=pitch, rot.Y=yaw, rot.Z=roll) for IModelRenderer
    }

    /// <summary>
    /// Deterministic 3x3x3 Rubik's Cube puzzle and procedural animation evaluator.
    /// Scramble moves are generated solely from an integer seed so host and all clients animate identically.
    /// </summary>
    internal sealed class RubiksCubeAnimator
    {
        public const float CubieStride = 0.260f;
        public const float RestCenterZ = 1.00f;
        public const float HoverCenterZ = 2.25f;
        public const float SolveDurationSeconds = 2.0f;
        public const float RewindDurationSeconds = 5.0f;
        // Exact duration of rewind_end.ogg (nc179081 mp3cut.net = 1.045s) so circular contraction syncs with SE
        public const float FinishDurationSeconds = 1.045f;
        public const int DefaultScrambleMoves = 26;

        private struct CubieState
        {
            public int ModelIndex;
            public int X, Y, Z;
            public Mat3Int Rot;
        }

        private readonly CubieState[] _baseScrambled = new CubieState[27];
        private readonly CubieState[] _workStates = new CubieState[27];
        private RubiksMove[] _solveMoves = new RubiksMove[0];
        private int _currentSeed = int.MinValue;

        public int CurrentSeed => _currentSeed;
        public int TotalSolveMoves => _solveMoves.Length;

        public RubiksCubeAnimator(int initialSeed)
        {
            SetScrambleSeed(initialSeed);
        }

        public void SetScrambleSeed(int seed)
        {
            if (_currentSeed == seed && _solveMoves.Length > 0) return;
            _currentSeed = seed;

            // Initialize solved 3x3x3 grid
            for (int sz = -1; sz <= 1; sz++)
            {
                for (int sy = -1; sy <= 1; sy++)
                {
                    for (int sx = -1; sx <= 1; sx++)
                    {
                        int idx = (sx + 1) + (sy + 1) * 3 + (sz + 1) * 9;
                        _baseScrambled[idx] = new CubieState
                        {
                            ModelIndex = idx,
                            X = sx,
                            Y = sy,
                            Z = sz,
                            Rot = Mat3Int.Identity
                        };
                    }
                }
            }

            // Generate deterministic non-redundant scramble moves with lively 3D axis alternation
            var rng = new Random(seed);
            var scramble = new RubiksMove[DefaultScrambleMoves];
            int prevAxis = -1;
            int prevPrevAxis = -1;
            int prevLayer = 0;

            for (int i = 0; i < DefaultScrambleMoves; i++)
            {
                int axis;
                int layer;
                int dir;
                int guard = 0;
                do
                {
                    axis = rng.Next(0, 3);
                    layer = rng.Next(0, 2) == 0 ? -1 : 1;
                    dir = rng.Next(0, 2) == 0 ? -1 : 1;
                    guard++;
                }
                while (guard < 30 &&
                       ((axis == prevAxis && layer == prevLayer) ||
                        (axis == prevAxis && axis == prevPrevAxis)));

                prevPrevAxis = prevAxis;
                prevAxis = axis;
                prevLayer = layer;
                scramble[i] = new RubiksMove { Axis = axis, Layer = layer, Dir = dir };
                ApplyDiscreteMove(_baseScrambled, scramble[i]);
            }

            // Reverse order + invert direction => guaranteed 100% solve in DefaultScrambleMoves steps
            _solveMoves = new RubiksMove[DefaultScrambleMoves];
            for (int i = 0; i < DefaultScrambleMoves; i++)
            {
                _solveMoves[i] = scramble[DefaultScrambleMoves - 1 - i].Inverse();
            }
        }

        private static void ApplyDiscreteMove(CubieState[] cubies, RubiksMove move)
        {
            Mat3Int rot = Mat3Int.Rotation90(move.Axis, move.Dir);
            for (int i = 0; i < 27; i++)
            {
                if (!IsInLayer(cubies[i], move.Axis, move.Layer)) continue;
                rot.TransformCoord(cubies[i].X, cubies[i].Y, cubies[i].Z, out int nx, out int ny, out int nz);
                cubies[i].X = nx;
                cubies[i].Y = ny;
                cubies[i].Z = nz;
                cubies[i].Rot = Mat3Int.Multiply(cubies[i].Rot, rot);
            }
        }

        private static bool IsInLayer(CubieState c, int axis, int layer)
        {
            if (axis == 0) return c.X == layer;
            if (axis == 1) return c.Y == layer;
            return c.Z == layer;
        }

        private static Matrix CreateAxisRotation(int axis, float radians)
        {
            if (axis == 0) return Matrix.CreateRotationX(radians);
            if (axis == 1) return Matrix.CreateRotationY(radians);
            return Matrix.CreateRotationZ(radians);
        }

        /// <summary>
        /// Returns the active 0-based solve step index (0..TotalSolveMoves-1) for 1:1 click sound triggering.
        /// Uses a speedcuber acceleration curve so early turns read clearly and accelerate into a rapid flurry.
        /// </summary>
        public int GetActiveSolveStepIndex(float phaseElapsed)
        {
            if (_solveMoves.Length == 0 || phaseElapsed < 0f) return -1;
            float moveProgress = EvaluateSolveMoveProgress(phaseElapsed);
            int idx = (int)Math.Floor(moveProgress);
            return idx >= _solveMoves.Length ? _solveMoves.Length - 1 : idx;
        }

        private float EvaluateSolveMoveProgress(float phaseElapsed)
        {
            float tNorm = Clamp01(phaseElapsed / SolveDurationSeconds);
            // Smooth acceleration from crisp start (~107ms/move) to rapid-fire finish (~65ms/move)
            float curved = 0.72f * tNorm + 0.28f * (float)Math.Pow(tNorm, 1.65);
            return curved * _solveMoves.Length;
        }

        /// <summary>
        /// Snappy magnetic speedcube turn curve: fast flick with a tiny 4.5% mechanical detent overshoot and lock-in.
        /// </summary>
        private static float SnapDetent(float t)
        {
            t = Clamp01(t);
            if (t < 0.78f)
            {
                float u = t / 0.78f;
                float inv = 1f - u;
                return (1f - inv * inv * inv) * 1.045f;
            }
            float s = (t - 0.78f) / 0.22f;
            return 1.045f - 0.045f * SmoothStep(s);
        }

        /// <summary>
        /// Computes all 27 cubie transforms in wagon-local space plus the cube's local center Z height.
        /// </summary>
        public void Evaluate(
            RewindPhase phase,
            float phaseElapsed,
            float globalTime,
            float cooldownBoostBlend,
            float cooldownBoostSpinAngle,
            CubieRenderTransform[] output27,
            out Vector3 cubeLocalCenter)
        {
            Array.Copy(_baseScrambled, _workStates, 27);

            int activeMoveIndex = -1;
            float activeMoveAngle = 0f;
            float centerZ = RestCenterZ;
            Matrix wholeCubeRot = Matrix.Identity;

            if (phase == RewindPhase.Idle)
            {
                if (cooldownBoostBlend > 0.001f)
                {
                    // Float horizontally and spin horizontally around Z while 3x cooldown boost is active
                    float lift = SmoothStep(cooldownBoostBlend);
                    float bob = 0.035f * (float)Math.Sin(globalTime * 4.5f) * lift;
                    centerZ = RestCenterZ + 0.36f * lift + bob;
                    wholeCubeRot = Matrix.CreateRotationZ(cooldownBoostSpinAngle);
                }
                else
                {
                    centerZ = RestCenterZ;
                }
            }
            else if (phase == RewindPhase.Armed)
            {
                // Subtle excited levitation + tilt while armed for 5s
                centerZ = RestCenterZ + 0.08f + 0.04f * (float)Math.Sin(globalTime * 8.0f);
                wholeCubeRot = Matrix.CreateRotationZ((float)Math.Sin(globalTime * 4.5f) * 0.14f);
            }
            else if (phase == RewindPhase.Solving)
            {
                float tNorm = Clamp01(phaseElapsed / SolveDurationSeconds);
                int totalMoves = _solveMoves.Length;
                float moveProgress = EvaluateSolveMoveProgress(phaseElapsed);
                int completed = Math.Min(totalMoves, (int)Math.Floor(moveProgress));

                for (int m = 0; m < completed; m++)
                {
                    ApplyDiscreteMove(_workStates, _solveMoves[m]);
                }

                if (completed < totalMoves)
                {
                    activeMoveIndex = completed;
                    float frac = SnapDetent(moveProgress - completed);
                    activeMoveAngle = _solveMoves[completed].Dir * ((float)Math.PI * 0.5f) * frac;
                }

                // Swift levitation + stylish 3D showcase tilt so multiple solving faces are clearly visible
                float liftT = EaseOutCubic(Clamp01(phaseElapsed / 0.24f));
                centerZ = RestCenterZ + 0.26f * liftT;
                float tiltEnv = liftT * (1f - 0.35f * tNorm);
                wholeCubeRot = Matrix.CreateRotationX(0.26f * tiltEnv * (float)Math.Sin(phaseElapsed * 2.4f + 0.5f)) *
                               Matrix.CreateRotationY(0.22f * tiltEnv * (float)Math.Cos(phaseElapsed * 2.1f)) *
                               Matrix.CreateRotationZ(tNorm * (float)Math.PI * 0.85f);
            }
            else if (phase == RewindPhase.Rewinding)
            {
                // Apply ALL solve moves so the cube is 100% solved while floating during rewind
                for (int m = 0; m < _solveMoves.Length; m++)
                {
                    ApplyDiscreteMove(_workStates, _solveMoves[m]);
                }

                float riseT = EaseOutCubic(Clamp01(phaseElapsed / 0.45f));
                float bob = 0.14f * (float)Math.Sin(phaseElapsed * 4.8f);
                centerZ = Lerp(RestCenterZ + 0.26f, HoverCenterZ, riseT) + bob * riseT;

                // Smooth spin while hovering during rewind
                wholeCubeRot = Matrix.CreateRotationX(0.32f * (float)Math.Sin(phaseElapsed * 1.8f)) *
                               Matrix.CreateRotationY(0.26f * (float)Math.Cos(phaseElapsed * 1.5f)) *
                               Matrix.CreateRotationZ(-phaseElapsed * 2.2f);
            }
            else if (phase == RewindPhase.Finishing)
            {
                // Already switched to next scramble seed; smoothly descend back onto wagon pedestal
                float descT = SmoothStep(Clamp01(phaseElapsed / FinishDurationSeconds));
                centerZ = Lerp(HoverCenterZ, RestCenterZ, descT);
                float spinRem = (1f - descT) * (float)Math.PI * 1.25f;
                wholeCubeRot = Matrix.CreateRotationZ(spinRem);
            }

            cubeLocalCenter = new Vector3(0f, 0f, centerZ);

            Matrix activeSliceRot = activeMoveIndex >= 0
                ? CreateAxisRotation(_solveMoves[activeMoveIndex].Axis, activeMoveAngle)
                : Matrix.Identity;

            for (int i = 0; i < 27; i++)
            {
                CubieState c = _workStates[i];
                Vector3 localPos = new Vector3(c.X * CubieStride, c.Y * CubieStride, c.Z * CubieStride);
                Matrix cubieRot = c.Rot.ToXnaMatrix();

                if (activeMoveIndex >= 0 && IsInLayer(c, _solveMoves[activeMoveIndex].Axis, _solveMoves[activeMoveIndex].Layer))
                {
                    localPos = Vector3.Transform(localPos, activeSliceRot);
                    cubieRot = cubieRot * activeSliceRot;
                }

                localPos = Vector3.Transform(localPos, wholeCubeRot) + cubeLocalCenter;
                Matrix finalRot = cubieRot * wholeCubeRot;

                output27[i] = new CubieRenderTransform
                {
                    ModelIndex = c.ModelIndex,
                    LocalOffset = localPos,
                    LocalRotation = finalRot,
                    EulerPitchYawRoll = DecomposeForCreateFromYawPitchRoll(finalRot)
                };
            }
        }

        /// <summary>
        /// Exact inverse of XNA Matrix.CreateFromYawPitchRoll(rot.Y, rot.X, rot.Z) (row-vector Rz(roll)*Rx(pitch)*Ry(yaw)).
        /// Returns Float3(pitch, yaw, roll) matching GameModelRendererWrapper.DrawInternal.
        /// </summary>
        public static Float3 DecomposeForCreateFromYawPitchRoll(Matrix m)
        {
            float sinPitch = Clamp(-m.M32, -1f, 1f);
            float pitch = (float)Math.Asin(sinPitch);
            float cosPitch = (float)Math.Cos(pitch);

            float yaw;
            float roll;
            if (Math.Abs(cosPitch) > 1e-4f)
            {
                yaw = (float)Math.Atan2(m.M31, m.M33);
                roll = (float)Math.Atan2(m.M12, m.M22);
            }
            else
            {
                // Gimbal lock (pitch ~= +-PI/2): fix roll = 0 and solve yaw directly from row 0
                roll = 0f;
                yaw = (float)Math.Atan2(-m.M13, m.M11);
            }

            return new Float3(pitch, yaw, roll);
        }

        public static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
        public static float Clamp(float v, float min, float max) => v < min ? min : (v > max ? max : v);
        public static float Lerp(float a, float b, float t) => a + (b - a) * t;
        public static float SmoothStep(float t)
        {
            t = Clamp01(t);
            return t * t * (3f - 2f * t);
        }
        public static float EaseOutCubic(float t)
        {
            t = Clamp01(t);
            float u = 1f - t;
            return 1f - u * u * u;
        }
        public static float EaseOutQuad(float t)
        {
            t = Clamp01(t);
            float u = 1f - t;
            return 1f - u * u;
        }
        public static float EaseInOutCubic(float t)
        {
            t = Clamp01(t);
            return t < 0.5f
                ? 4f * t * t * t
                : 1f - (float)Math.Pow(-2f * t + 2f, 3.0) * 0.5f;
        }
    }
}
