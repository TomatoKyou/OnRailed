using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace OnRailed.Runtime.Assets
{
    /// <summary>
    /// Wavefront .obj (+ optional sibling .mtl Kd diffuse color and vertex color extensions) parser
    /// that outputs flat/smooth-normal vertex-colored triangle meshes for Unrailed's h.hU / K.Kc / h.hM pipeline.
    /// </summary>
    public static class ObjModelParser
    {
        private const int MaxFileSizeBytes = 16 * 1024 * 1024;
        private const int MaxVertices = 250000;
        private const int MaxIndices = 750000;

        private readonly struct Vec3
        {
            public readonly float X;
            public readonly float Y;
            public readonly float Z;

            public Vec3(float x, float y, float z) { X = x; Y = y; Z = z; }
        }

        private readonly struct ColorRgba
        {
            public readonly byte R;
            public readonly byte G;
            public readonly byte B;
            public readonly byte A;

            public ColorRgba(byte r, byte g, byte b, byte a = 255) { R = r; G = g; B = b; A = a; }
        }

        public static MeshFrameData ParseFile(
            string filePath,
            string frameName,
            float scale = 1.0f,
            float offsetX = 0f,
            float offsetY = 0f,
            float offsetZ = 0f,
            bool flipWinding = false)
        {
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentNullException(nameof(filePath));
            var info = new FileInfo(filePath);
            if (!info.Exists) throw new FileNotFoundException("OBJ file not found.", filePath);
            if (info.Length > MaxFileSizeBytes)
            {
                throw new InvalidDataException("OBJ file exceeds maximum allowed size (" + MaxFileSizeBytes + " bytes).");
            }

            string text = File.ReadAllText(filePath);
            string baseDir = Path.GetDirectoryName(filePath);
            return ParseText(text, frameName, baseDir, scale, offsetX, offsetY, offsetZ, flipWinding);
        }

        public static MeshFrameData ParseText(
            string objText,
            string frameName,
            string mtlBaseDirectory = null,
            float scale = 1.0f,
            float offsetX = 0f,
            float offsetY = 0f,
            float offsetZ = 0f,
            bool flipWinding = false)
        {
            if (objText == null) throw new ArgumentNullException(nameof(objText));
            if (scale <= 0f || float.IsNaN(scale) || float.IsInfinity(scale))
            {
                scale = 1.0f;
            }
            if (float.IsNaN(offsetX) || float.IsInfinity(offsetX)) offsetX = 0f;
            if (float.IsNaN(offsetY) || float.IsInfinity(offsetY)) offsetY = 0f;
            if (float.IsNaN(offsetZ) || float.IsInfinity(offsetZ)) offsetZ = 0f;

            var positions = new List<Vec3>();
            var vertexColors = new List<ColorRgba?>();
            var normals = new List<Vec3>();
            var materialColors = new Dictionary<string, ColorRgba>(StringComparer.OrdinalIgnoreCase);
            ColorRgba activeMaterialColor = new ColorRgba(255, 255, 255, 255);

            var outVerts = new List<MeshVertex>();
            var outIndices = new List<int>();

            using (var reader = new StringReader(objText))
            {
                string rawLine;
                while ((rawLine = reader.ReadLine()) != null)
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;

                    string[] tokens = SplitWhitespace(line);
                    if (tokens.Length == 0) continue;

                    string cmd = tokens[0];
                    if (cmd == "v" && tokens.Length >= 4)
                    {
                        if (positions.Count >= MaxVertices)
                        {
                            throw new InvalidDataException("OBJ vertex count exceeds limit (" + MaxVertices + ").");
                        }

                        float x = ParseFloat(tokens[1]) * scale + offsetX;
                        float y = ParseFloat(tokens[2]) * scale + offsetY;
                        float z = ParseFloat(tokens[3]) * scale + offsetZ;
                        positions.Add(new Vec3(x, y, z));

                        if (tokens.Length >= 7)
                        {
                            byte r = FloatColorToByte(ParseFloat(tokens[4]));
                            byte g = FloatColorToByte(ParseFloat(tokens[5]));
                            byte b = FloatColorToByte(ParseFloat(tokens[6]));
                            vertexColors.Add(new ColorRgba(r, g, b, 255));
                        }
                        else
                        {
                            vertexColors.Add(null);
                        }
                    }
                    else if (cmd == "vn" && tokens.Length >= 4)
                    {
                        normals.Add(Normalize(new Vec3(
                            ParseFloat(tokens[1]),
                            ParseFloat(tokens[2]),
                            ParseFloat(tokens[3]))));
                    }
                    else if (cmd == "mtllib" && tokens.Length >= 2 && !string.IsNullOrEmpty(mtlBaseDirectory))
                    {
                        string mtlRel = line.Substring(6).Trim();
                        TryLoadMtl(mtlBaseDirectory, mtlRel, materialColors);
                    }
                    else if (cmd == "usemtl" && tokens.Length >= 2)
                    {
                        string matName = line.Substring(6).Trim();
                        if (materialColors.TryGetValue(matName, out ColorRgba matColor))
                        {
                            activeMaterialColor = matColor;
                        }
                    }
                    else if (cmd == "f" && tokens.Length >= 4)
                    {
                        int faceVertCount = tokens.Length - 1;
                        int[] pIdx = new int[faceVertCount];
                        int[] nIdx = new int[faceVertCount];

                        for (int i = 0; i < faceVertCount; i++)
                        {
                            ParseFaceCorner(tokens[i + 1], positions.Count, normals.Count, out pIdx[i], out nIdx[i]);
                        }

                        // Fan triangulation for triangles and convex n-gons
                        for (int t = 1; t < faceVertCount - 1; t++)
                        {
                            if (outIndices.Count + 3 > MaxIndices)
                            {
                                throw new InvalidDataException("OBJ index count exceeds limit (" + MaxIndices + ").");
                            }

                            int i0 = 0;
                            int i1 = flipWinding ? t + 1 : t;
                            int i2 = flipWinding ? t : t + 1;

                            Vec3 p0 = positions[pIdx[i0]];
                            Vec3 p1 = positions[pIdx[i1]];
                            Vec3 p2 = positions[pIdx[i2]];

                            // Compute outward flat normal from canonical (0, t, t+1) winding so flipWinding does not invert lighting normals
                            Vec3 flatNormal = ComputeFaceNormal(positions[pIdx[0]], positions[pIdx[t]], positions[pIdx[t + 1]]);
                            Vec3 n0 = nIdx[i0] >= 0 ? normals[nIdx[i0]] : flatNormal;
                            Vec3 n1 = nIdx[i1] >= 0 ? normals[nIdx[i1]] : flatNormal;
                            Vec3 n2 = nIdx[i2] >= 0 ? normals[nIdx[i2]] : flatNormal;

                            ColorRgba c0 = vertexColors[pIdx[i0]] ?? activeMaterialColor;
                            ColorRgba c1 = vertexColors[pIdx[i1]] ?? activeMaterialColor;
                            ColorRgba c2 = vertexColors[pIdx[i2]] ?? activeMaterialColor;

                            int baseIndex = outVerts.Count;
                            outVerts.Add(new MeshVertex(p0.X, p0.Y, p0.Z, n0.X, n0.Y, n0.Z, c0.R, c0.G, c0.B, c0.A));
                            outVerts.Add(new MeshVertex(p1.X, p1.Y, p1.Z, n1.X, n1.Y, n1.Z, c1.R, c1.G, c1.B, c1.A));
                            outVerts.Add(new MeshVertex(p2.X, p2.Y, p2.Z, n2.X, n2.Y, n2.Z, c2.R, c2.G, c2.B, c2.A));

                            outIndices.Add(baseIndex);
                            outIndices.Add(baseIndex + 1);
                            outIndices.Add(baseIndex + 2);
                        }
                    }
                }
            }

            if (outVerts.Count == 0 || outIndices.Count == 0)
            {
                throw new InvalidDataException("OBJ file contains no valid triangles.");
            }

            return new MeshFrameData(frameName ?? "obj_0", outVerts, outIndices);
        }

        private static void TryLoadMtl(string baseDir, string mtlFileName, Dictionary<string, ColorRgba> materialColors)
        {
            if (string.IsNullOrWhiteSpace(mtlFileName)) return;
            try
            {
                string fullBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string fullMtl = Path.GetFullPath(Path.Combine(fullBase, mtlFileName));
                if (!fullMtl.StartsWith(fullBase + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    return; // Reject path traversal in mtllib
                }
                if (!File.Exists(fullMtl)) return;

                var mtlInfo = new FileInfo(fullMtl);
                if ((mtlInfo.Attributes & FileAttributes.ReparsePoint) != 0 || mtlInfo.Length > MaxFileSizeBytes)
                {
                    return;
                }

                string currentMat = null;
                foreach (string rawLine in File.ReadLines(fullMtl))
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;

                    string[] tokens = SplitWhitespace(line);
                    if (tokens.Length == 0) continue;

                    if (tokens[0] == "newmtl" && tokens.Length >= 2)
                    {
                        currentMat = line.Substring(6).Trim();
                    }
                    else if (tokens[0] == "Kd" && tokens.Length >= 4 && !string.IsNullOrEmpty(currentMat))
                    {
                        byte r = FloatColorToByte(ParseFloat(tokens[1]));
                        byte g = FloatColorToByte(ParseFloat(tokens[2]));
                        byte b = FloatColorToByte(ParseFloat(tokens[3]));
                        materialColors[currentMat] = new ColorRgba(r, g, b, 255);
                    }
                }
            }
            catch
            {
                // Non-fatal: fall back to white / vertex colors
            }
        }

        private static void ParseFaceCorner(string corner, int posCount, int normCount, out int posIndex, out int normIndex)
        {
            string[] parts = corner.Split('/');
            posIndex = ResolveObjIndex(parts[0], posCount, required: true);
            normIndex = parts.Length >= 3 && parts[2].Length > 0
                ? ResolveObjIndex(parts[2], normCount, required: false)
                : -1;
        }

        private static int ResolveObjIndex(string token, int count, bool required)
        {
            if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int raw) || raw == 0)
            {
                if (required) throw new InvalidDataException("Invalid OBJ face vertex index '" + token + "'.");
                return -1;
            }

            int idx = raw > 0 ? raw - 1 : count + raw;
            if (idx < 0 || idx >= count)
            {
                if (required) throw new InvalidDataException("OBJ face vertex index out of range: " + raw);
                return -1;
            }
            return idx;
        }

        private static Vec3 ComputeFaceNormal(Vec3 a, Vec3 b, Vec3 c)
        {
            float ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z;
            float vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
            float nx = uy * vz - uz * vy;
            float ny = uz * vx - ux * vz;
            float nz = ux * vy - uy * vx;
            return Normalize(new Vec3(nx, ny, nz));
        }

        private static Vec3 Normalize(Vec3 v)
        {
            float lenSq = v.X * v.X + v.Y * v.Y + v.Z * v.Z;
            if (lenSq < 1e-12f) return new Vec3(0f, 1f, 0f);
            float inv = 1f / (float)Math.Sqrt(lenSq);
            return new Vec3(v.X * inv, v.Y * inv, v.Z * inv);
        }

        private static float ParseFloat(string token)
        {
            if (!float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ||
                float.IsNaN(value) || float.IsInfinity(value))
            {
                throw new InvalidDataException("Invalid OBJ float value: '" + token + "'.");
            }
            return value;
        }

        private static byte FloatColorToByte(float f)
        {
            if (f <= 0f) return 0;
            if (f >= 1f) return 255;
            return (byte)Math.Round(f * 255f);
        }

        private static string[] SplitWhitespace(string line)
        {
            return line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        }
    }
}
