using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using OnRailed.Api;

namespace OnRailed.Runtime.Assets
{
    public readonly struct MeshVertex
    {
        public float X { get; }
        public float Y { get; }
        public float Z { get; }
        public float Nx { get; }
        public float Ny { get; }
        public float Nz { get; }
        public byte R { get; }
        public byte G { get; }
        public byte B { get; }
        public byte A { get; }

        public MeshVertex(float x, float y, float z, float nx, float ny, float nz, byte r, byte g, byte b, byte a)
        {
            X = x;
            Y = y;
            Z = z;
            Nx = nx;
            Ny = ny;
            Nz = nz;
            R = r;
            G = g;
            B = b;
            A = a;
        }
    }

    public sealed class MeshFrameData
    {
        public string Name { get; }
        public List<MeshVertex> Vertices { get; }
        public List<int> Indices { get; }

        public MeshFrameData(string name, List<MeshVertex> vertices, List<int> indices)
        {
            Name = name ?? string.Empty;
            Vertices = vertices ?? new List<MeshVertex>();
            Indices = indices ?? new List<int>();
        }
    }

    public sealed class ParsedModelData
    {
        public ResourceId Id { get; }
        public string ModelKey { get; }
        public string VanillaOverrideKey { get; }
        public string Group { get; }
        public Dictionary<string, List<MeshFrameData>> Animations { get; }

        public ParsedModelData(
            ResourceId id,
            string modelKey,
            string vanillaOverrideKey,
            string group,
            Dictionary<string, List<MeshFrameData>> animations)
        {
            Id = id;
            ModelKey = modelKey ?? id.ToString();
            VanillaOverrideKey = vanillaOverrideKey;
            Group = group ?? string.Empty;
            Animations = animations ?? new Dictionary<string, List<MeshFrameData>>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public sealed class ModelMetadataDescriptor
    {
        [JsonProperty("source")]
        public string Source { get; set; }

        [JsonProperty("scale")]
        public float? Scale { get; set; }

        [JsonProperty("offset")]
        public float[] Offset { get; set; }

        [JsonProperty("flipWinding")]
        public bool FlipWinding { get; set; }

        [JsonProperty("overrideVanilla")]
        public string OverrideVanilla { get; set; }

        [JsonProperty("group")]
        public string Group { get; set; }

        [JsonProperty("animations")]
        public Dictionary<string, List<string>> Animations { get; set; }
    }

    public sealed class SpriteMetadataDescriptor
    {
        [JsonProperty("scale")]
        public float Scale { get; set; } = 1.0f;

        [JsonProperty("offsetX")]
        public int OffsetX { get; set; }

        [JsonProperty("offsetY")]
        public int OffsetY { get; set; }

        [JsonProperty("overrideVanilla")]
        public string OverrideVanilla { get; set; }
    }
}
