using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OnRailed.Runtime.Assets
{
    /// <summary>
    /// MagicaVoxel (.vox) binary format parser that converts voxel grids into face-culled
    /// triangle meshes (Position, Normal, RGBA Color) compatible with Unrailed's h.hU / K.Kc / h.hM pipeline.
    /// </summary>
    public static class VoxModelParser
    {
        public const float DefaultVoxelScale = 0.0625f;
        private const int MaxFileSizeBytes = 16 * 1024 * 1024;
        private const int MaxAxisSize = 256;
        private const int MaxVoxelsPerModel = 262144;
        private const int MaxModelsPerFile = 64;
        private const int MaxVerticesPerFrame = 250000;
        private const int MaxIndicesPerFrame = 750000;

        private sealed class RawVoxelModel
        {
            public int SizeX;
            public int SizeY;
            public int SizeZ;
            public byte[] Grid; // [x + y*SizeX + z*SizeX*SizeY], 0 = empty, 1..255 = palette index
        }

        // Official MagicaVoxel default 256-entry palette (0xAABBGGRR little-endian order as in .vox spec, index 1..255)
        private static readonly uint[] DefaultPalette =
        {
            0x00000000, 0xffffffff, 0xffccffff, 0xff99ffff, 0xff66ffff, 0xff33ffff, 0xff00ffff, 0xffffccff,
            0xffccccff, 0xff99ccff, 0xff66ccff, 0xff33ccff, 0xff00ccff, 0xffff99ff, 0xffcc99ff, 0xff9999ff,
            0xff6699ff, 0xff3399ff, 0xff0099ff, 0xffff66ff, 0xffcc66ff, 0xff9966ff, 0xff6666ff, 0xff3366ff,
            0xff0066ff, 0xffff33ff, 0xffcc33ff, 0xff9933ff, 0xff6633ff, 0xff3333ff, 0xff0033ff, 0xffff00ff,
            0xffcc00ff, 0xff9900ff, 0xff6600ff, 0xff3300ff, 0xff0000ff, 0xffffffcc, 0xffccffcc, 0xff99ffcc,
            0xff66ffcc, 0xff33ffcc, 0xff00ffcc, 0xffffcccc, 0xffcccccc, 0xff99cccc, 0xff66cccc, 0xff33cccc,
            0xff00cccc, 0xffff99cc, 0xffcc99cc, 0xff9999cc, 0xff6699cc, 0xff3399cc, 0xff0099cc, 0xffff66cc,
            0xffcc66cc, 0xff9966cc, 0xff6666cc, 0xff3366cc, 0xff0066cc, 0xffff33cc, 0xffcc33cc, 0xff9933cc,
            0xff6633cc, 0xff3333cc, 0xff0033cc, 0xffff00cc, 0xffcc00cc, 0xff9900cc, 0xff6600cc, 0xff3300cc,
            0xff0000cc, 0xffffff99, 0xffccff99, 0xff99ff99, 0xff66ff99, 0xff33ff99, 0xff00ff99, 0xffffcc99,
            0xffcccc99, 0xff99cc99, 0xff66cc99, 0xff33cc99, 0xff00cc99, 0xffff9999, 0xffcc9999, 0xff999999,
            0xff669999, 0xff339999, 0xff009999, 0xffff6699, 0xffcc6699, 0xff996699, 0xff666699, 0xff336699,
            0xff006699, 0xffff3399, 0xffcc3399, 0xff993399, 0xff663399, 0xff333399, 0xff003399, 0xffff0099,
            0xffcc0099, 0xff990099, 0xff660099, 0xff330099, 0xff000099, 0xffffff66, 0xffccff66, 0xff99ff66,
            0xff66ff66, 0xff33ff66, 0xff00ff66, 0xffffcc66, 0xffcccc66, 0xff99cc66, 0xff66cc66, 0xff33cc66,
            0xff00cc66, 0xffff9966, 0xffcc9966, 0xff999966, 0xff669966, 0xff339966, 0xff009966, 0xffff6666,
            0xffcc6666, 0xff996666, 0xff666666, 0xff336666, 0xff006666, 0xffff3366, 0xffcc3366, 0xff993366,
            0xff663366, 0xff333366, 0xff003366, 0xffff0066, 0xffcc0066, 0xff990066, 0xff660066, 0xff330066,
            0xff000066, 0xffffff33, 0xffccff33, 0xff99ff33, 0xff66ff33, 0xff33ff33, 0xff00ff33, 0xffffcc33,
            0xffcccc33, 0xff99cc33, 0xff66cc33, 0xff33cc33, 0xff00cc33, 0xffff9933, 0xffcc9933, 0xff999933,
            0xff669933, 0xff339933, 0xff009933, 0xffff6633, 0xffcc6633, 0xff996633, 0xff666633, 0xff336633,
            0xff006633, 0xffff3333, 0xffcc3333, 0xff993333, 0xff663333, 0xff333333, 0xff003333, 0xffff0033,
            0xffcc0033, 0xff990033, 0xff660033, 0xff330033, 0xff000033, 0xffffff00, 0xffccff00, 0xff99ff00,
            0xff66ff00, 0xff33ff00, 0xff00ff00, 0xffffcc00, 0xffcccc00, 0xff99cc00, 0xff66cc00, 0xff33cc00,
            0xff00cc00, 0xffff9900, 0xffcc9900, 0xff999900, 0xff669900, 0xff339900, 0xff009900, 0xffff6600,
            0xffcc6600, 0xff996600, 0xff666600, 0xff336600, 0xff006600, 0xffff3300, 0xffcc3300, 0xff993300,
            0xff663300, 0xff333300, 0xff003300, 0xffff0000, 0xffcc0000, 0xff990000, 0xff660000, 0xff330000,
            0xff0000ee, 0xff0000dd, 0xff0000bb, 0xff0000aa, 0xff000088, 0xff000077, 0xff000055, 0xff000044,
            0xff000022, 0xff000011, 0xff00ee00, 0xff00dd00, 0xff00bb00, 0xff00aa00, 0xff008800, 0xff007700,
            0xff005500, 0xff004400, 0xff002200, 0xff001100, 0xffee0000, 0xffdd0000, 0xffbb0000, 0xffaa0000,
            0xff880000, 0xff770000, 0xff550000, 0xff440000, 0xff220000, 0xff110000, 0xffeeeeee, 0xffdddddd,
            0xffbbbbbb, 0xffaaaaaa, 0xff888888, 0xff777777, 0xff555555, 0xff444444, 0xff222222, 0xff111111
        };

        public static List<MeshFrameData> ParseFile(
            string filePath,
            string baseName,
            float scale = DefaultVoxelScale,
            float offsetX = 0f,
            float offsetY = 0f,
            float offsetZ = 0f,
            bool flipWinding = false)
        {
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentNullException(nameof(filePath));
            var info = new FileInfo(filePath);
            if (!info.Exists) throw new FileNotFoundException("VOX file not found.", filePath);
            if (info.Length > MaxFileSizeBytes)
            {
                throw new InvalidDataException("VOX file exceeds maximum allowed size (" + MaxFileSizeBytes + " bytes).");
            }

            byte[] bytes = File.ReadAllBytes(filePath);
            return ParseBytes(bytes, baseName, scale, offsetX, offsetY, offsetZ, flipWinding);
        }

        public static List<MeshFrameData> ParseBytes(
            byte[] bytes,
            string baseName,
            float scale = DefaultVoxelScale,
            float offsetX = 0f,
            float offsetY = 0f,
            float offsetZ = 0f,
            bool flipWinding = false)
        {
            if (bytes == null || bytes.Length < 20)
            {
                throw new InvalidDataException("VOX payload is too short.");
            }
            if (bytes.Length > MaxFileSizeBytes)
            {
                throw new InvalidDataException("VOX payload exceeds maximum allowed size.");
            }
            if (scale <= 0f || float.IsNaN(scale) || float.IsInfinity(scale))
            {
                scale = DefaultVoxelScale;
            }
            if (float.IsNaN(offsetX) || float.IsInfinity(offsetX)) offsetX = 0f;
            if (float.IsNaN(offsetY) || float.IsInfinity(offsetY)) offsetY = 0f;
            if (float.IsNaN(offsetZ) || float.IsInfinity(offsetZ)) offsetZ = 0f;

            var models = new List<RawVoxelModel>();
            uint[] palette = (uint[])DefaultPalette.Clone();
            RawVoxelModel pendingSize = null;

            using (var ms = new MemoryStream(bytes, writable: false))
            using (var reader = new BinaryReader(ms, Encoding.ASCII))
            {
                string magic = ReadFourCC(reader);
                if (!string.Equals(magic, "VOX ", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("Invalid VOX magic header: '" + magic + "'.");
                }

                int version = reader.ReadInt32();
                if (version < 100 || version > 1000)
                {
                    throw new InvalidDataException("Unsupported VOX format version: " + version);
                }

                string mainId = ReadFourCC(reader);
                if (!string.Equals(mainId, "MAIN", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("Expected MAIN chunk in VOX file, found '" + mainId + "'.");
                }

                int mainContentSize = reader.ReadInt32();
                int mainChildrenSize = reader.ReadInt32();
                if (mainContentSize < 0 || mainChildrenSize < 0 || ms.Position + mainContentSize > ms.Length)
                {
                    throw new InvalidDataException("Corrupt MAIN chunk bounds in VOX file.");
                }

                ms.Position += mainContentSize;
                long endPos = Math.Min(ms.Length, ms.Position + mainChildrenSize);

                while (ms.Position + 12 <= endPos)
                {
                    string chunkId = ReadFourCC(reader);
                    int contentBytes = reader.ReadInt32();
                    int childrenBytes = reader.ReadInt32();
                    if (contentBytes < 0 || childrenBytes < 0)
                    {
                        throw new InvalidDataException("Negative chunk length in VOX chunk '" + chunkId + "'.");
                    }

                    long contentStart = ms.Position;
                    long nextChunkPos = contentStart + contentBytes + childrenBytes;
                    if (nextChunkPos > endPos)
                    {
                        throw new InvalidDataException("VOX chunk '" + chunkId + "' exceeds container bounds.");
                    }

                    if (string.Equals(chunkId, "SIZE", StringComparison.Ordinal) && contentBytes >= 12)
                    {
                        int sx = reader.ReadInt32();
                        int sy = reader.ReadInt32();
                        int sz = reader.ReadInt32();
                        if (sx <= 0 || sy <= 0 || sz <= 0 || sx > MaxAxisSize || sy > MaxAxisSize || sz > MaxAxisSize)
                        {
                            throw new InvalidDataException("VOX SIZE dimensions out of bounds: " + sx + "x" + sy + "x" + sz);
                        }
                        pendingSize = new RawVoxelModel { SizeX = sx, SizeY = sy, SizeZ = sz };
                    }
                    else if (string.Equals(chunkId, "XYZI", StringComparison.Ordinal) && contentBytes >= 4)
                    {
                        if (pendingSize == null)
                        {
                            throw new InvalidDataException("VOX XYZI chunk encountered without preceding SIZE chunk.");
                        }
                        if (models.Count >= MaxModelsPerFile)
                        {
                            throw new InvalidDataException("VOX file exceeds maximum model frame count (" + MaxModelsPerFile + ").");
                        }

                        int numVoxels = reader.ReadInt32();
                        if (numVoxels < 0 || numVoxels > MaxVoxelsPerModel || 4L + (long)numVoxels * 4L > contentBytes)
                        {
                            throw new InvalidDataException("Invalid voxel count in VOX XYZI chunk: " + numVoxels);
                        }

                        long totalCells = (long)pendingSize.SizeX * pendingSize.SizeY * pendingSize.SizeZ;
                        if (totalCells > MaxAxisSize * MaxAxisSize * MaxAxisSize)
                        {
                            throw new InvalidDataException("VOX volume exceeds memory limit.");
                        }

                        byte[] grid = new byte[(int)totalCells];
                        int sx = pendingSize.SizeX;
                        int sxy = sx * pendingSize.SizeY;
                        for (int i = 0; i < numVoxels; i++)
                        {
                            byte vx = reader.ReadByte();
                            byte vy = reader.ReadByte();
                            byte vz = reader.ReadByte();
                            byte colorIdx = reader.ReadByte();
                            if (vx < pendingSize.SizeX && vy < pendingSize.SizeY && vz < pendingSize.SizeZ && colorIdx != 0)
                            {
                                grid[vx + vy * sx + vz * sxy] = colorIdx;
                            }
                        }

                        pendingSize.Grid = grid;
                        models.Add(pendingSize);
                        pendingSize = null;
                    }
                    else if (string.Equals(chunkId, "RGBA", StringComparison.Ordinal) && contentBytes >= 1024)
                    {
                        // Spec: palette[i] stored in chunk corresponds to colorIndex i + 1 (1..255)
                        palette[0] = 0;
                        for (int i = 1; i <= 255; i++)
                        {
                            byte r = reader.ReadByte();
                            byte g = reader.ReadByte();
                            byte b = reader.ReadByte();
                            byte a = reader.ReadByte();
                            palette[i] = (uint)(r | (g << 8) | (b << 16) | (a << 24));
                        }
                        // Skip 256th unused entry (4 bytes) via nextChunkPos seek
                    }

                    ms.Position = nextChunkPos;
                }
            }

            if (models.Count == 0)
            {
                throw new InvalidDataException("VOX file contains no voxel models.");
            }

            var frames = new List<MeshFrameData>(models.Count);
            for (int m = 0; m < models.Count; m++)
            {
                frames.Add(BuildCulledMesh(
                    models[m],
                    palette,
                    (baseName ?? "vox") + "_" + m,
                    scale,
                    offsetX,
                    offsetY,
                    offsetZ,
                    flipWinding));
            }
            return frames;
        }

        private static MeshFrameData BuildCulledMesh(
            RawVoxelModel model,
            uint[] palette,
            string frameName,
            float scale,
            float offsetX,
            float offsetY,
            float offsetZ,
            bool flipWinding)
        {
            var verts = new List<MeshVertex>();
            var indices = new List<int>();

            int sx = model.SizeX;
            int sy = model.SizeY;
            int sz = model.SizeZ;
            int sxy = sx * sy;
            byte[] grid = model.Grid;

            // Preserve native Unrailed! Z-up coordinates (identical to MagicaVoxel):
            // center horizontally on X and Y, keep bottom at Z = 0.
            float halfX = sx * 0.5f;
            float halfY = sy * 0.5f;

            for (int vz = 0; vz < sz; vz++)
            {
                for (int vy = 0; vy < sy; vy++)
                {
                    for (int vx = 0; vx < sx; vx++)
                    {
                        byte colorIdx = grid[vx + vy * sx + vz * sxy];
                        if (colorIdx == 0) continue;

                        uint packed = palette[colorIdx];
                        byte r = (byte)(packed & 0xFF);
                        byte g = (byte)((packed >> 8) & 0xFF);
                        byte b = (byte)((packed >> 16) & 0xFF);
                        byte a = (byte)((packed >> 24) & 0xFF);
                        if (a == 0) a = 255;

                        // Native Z-up coordinates: MagicaVoxel (vx, vy, vz[up]) -> Unrailed (x, y, z[up])
                        float x0 = (vx - halfX) * scale + offsetX;
                        float x1 = (vx + 1 - halfX) * scale + offsetX;
                        float y0 = (vy - halfY) * scale + offsetY;
                        float y1 = (vy + 1 - halfY) * scale + offsetY;
                        float z0 = vz * scale + offsetZ;
                        float z1 = (vz + 1) * scale + offsetZ;

                        // +X face (neighbor vx+1): right-handed CCW -> cross(b-a, c-a) = (+1, 0, 0)
                        if (vx + 1 >= sx || grid[(vx + 1) + vy * sx + vz * sxy] == 0)
                        {
                            EmitQuad(verts, indices,
                                x1, y0, z0, x1, y1, z0, x1, y1, z1, x1, y0, z1,
                                1f, 0f, 0f, r, g, b, a, flipWinding);
                        }
                        // -X face (neighbor vx-1): right-handed CCW -> cross(b-a, c-a) = (-1, 0, 0)
                        if (vx - 1 < 0 || grid[(vx - 1) + vy * sx + vz * sxy] == 0)
                        {
                            EmitQuad(verts, indices,
                                x0, y1, z0, x0, y0, z0, x0, y0, z1, x0, y1, z1,
                                -1f, 0f, 0f, r, g, b, a, flipWinding);
                        }
                        // +Y face (neighbor vy+1): right-handed CCW -> cross(b-a, c-a) = (0, +1, 0)
                        if (vy + 1 >= sy || grid[vx + (vy + 1) * sx + vz * sxy] == 0)
                        {
                            EmitQuad(verts, indices,
                                x1, y1, z0, x0, y1, z0, x0, y1, z1, x1, y1, z1,
                                0f, 1f, 0f, r, g, b, a, flipWinding);
                        }
                        // -Y face (neighbor vy-1): right-handed CCW -> cross(b-a, c-a) = (0, -1, 0)
                        if (vy - 1 < 0 || grid[vx + (vy - 1) * sx + vz * sxy] == 0)
                        {
                            EmitQuad(verts, indices,
                                x0, y0, z0, x1, y0, z0, x1, y0, z1, x0, y0, z1,
                                0f, -1f, 0f, r, g, b, a, flipWinding);
                        }
                        // +Z face (top, neighbor vz+1): right-handed CCW -> cross(b-a, c-a) = (0, 0, +1)
                        if (vz + 1 >= sz || grid[vx + vy * sx + (vz + 1) * sxy] == 0)
                        {
                            EmitQuad(verts, indices,
                                x0, y0, z1, x1, y0, z1, x1, y1, z1, x0, y1, z1,
                                0f, 0f, 1f, r, g, b, a, flipWinding);
                        }
                        // -Z face (bottom, neighbor vz-1): right-handed CCW -> cross(b-a, c-a) = (0, 0, -1)
                        if (vz - 1 < 0 || grid[vx + vy * sx + (vz - 1) * sxy] == 0)
                        {
                            EmitQuad(verts, indices,
                                x0, y1, z0, x1, y1, z0, x1, y0, z0, x0, y0, z0,
                                0f, 0f, -1f, r, g, b, a, flipWinding);
                        }
                    }
                }
            }

            return new MeshFrameData(frameName, verts, indices);
        }

        private static void EmitQuad(
            List<MeshVertex> verts,
            List<int> indices,
            float ax, float ay, float az,
            float bx, float by, float bz,
            float cx, float cy, float cz,
            float dx, float dy, float dz,
            float nx, float ny, float nz,
            byte r, byte g, byte b, byte a,
            bool flipWinding)
        {
            if (verts.Count + 4 > MaxVerticesPerFrame || indices.Count + 6 > MaxIndicesPerFrame)
            {
                throw new InvalidDataException("VOX generated mesh exceeds maximum vertex/index safety limits.");
            }

            int baseIdx = verts.Count;
            verts.Add(new MeshVertex(ax, ay, az, nx, ny, nz, r, g, b, a));
            verts.Add(new MeshVertex(bx, by, bz, nx, ny, nz, r, g, b, a));
            verts.Add(new MeshVertex(cx, cy, cz, nx, ny, nz, r, g, b, a));
            verts.Add(new MeshVertex(dx, dy, dz, nx, ny, nz, r, g, b, a));

            if (!flipWinding)
            {
                indices.Add(baseIdx);
                indices.Add(baseIdx + 1);
                indices.Add(baseIdx + 2);
                indices.Add(baseIdx);
                indices.Add(baseIdx + 2);
                indices.Add(baseIdx + 3);
            }
            else
            {
                indices.Add(baseIdx);
                indices.Add(baseIdx + 2);
                indices.Add(baseIdx + 1);
                indices.Add(baseIdx);
                indices.Add(baseIdx + 3);
                indices.Add(baseIdx + 2);
            }
        }

        private static string ReadFourCC(BinaryReader reader)
        {
            byte[] idBytes = reader.ReadBytes(4);
            if (idBytes.Length != 4)
            {
                throw new EndOfStreamException("Unexpected EOF while reading VOX chunk ID.");
            }
            return Encoding.ASCII.GetString(idBytes);
        }
    }
}
