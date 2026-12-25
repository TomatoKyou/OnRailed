// FNA MojoShader-compatible (fx_2_0) full-screen post-process shader for Time Rewind Wagon.
// - GrayscaleAmount (0..1): smoothly desaturates scene outside the Rubik's Cube mask & inverted region (0-5s solving phase).
// - CubeMaskTexture / CubeExcludeGrayscale: masks out the 27 Rubik's Cube cubies so they retain 100% exact native Unrailed pixels (orig.rgb) with zero color shift.
// - InvertRadius: aspect-corrected circular radius around CenterUV inside which ORIGINAL color is inverted (1 - orig.rgb).
// - ShockwaveGlow (0..1): subtle glowing cyan/white ring along the expanding/contracting wave edge.

texture SceneTexture;
sampler2D SceneSampler = sampler_state
{
    Texture = <SceneTexture>;
    MinFilter = Linear;
    MagFilter = Linear;
    MipFilter = None;
    AddressU = Clamp;
    AddressV = Clamp;
};

texture CubeMaskTexture;
sampler2D CubeMaskSampler = sampler_state
{
    Texture = <CubeMaskTexture>;
    MinFilter = Linear;
    MagFilter = Linear;
    MipFilter = None;
    AddressU = Clamp;
    AddressV = Clamp;
};

float GrayscaleAmount = 0.0;
float CubeExcludeGrayscale = 0.0;
float2 CenterUV = float2(0.5, 0.5);
float AspectRatio = 1.777778;
float InvertRadius = -0.1;
float EdgeSoftness = 0.025;
float ShockwaveGlow = 0.0;

struct VertexInput
{
    float3 Position : POSITION0;
    float2 TexCoord : TEXCOORD0;
};

struct VertexOutput
{
    float4 Position : POSITION0;
    float2 TexCoord : TEXCOORD0;
};

VertexOutput MainVS(VertexInput input)
{
    VertexOutput output;
    output.Position = float4(input.Position.xy, 0.0, 1.0);
    output.TexCoord = input.TexCoord;
    return output;
}

float4 MainPS(VertexOutput input) : COLOR0
{
    float2 uv = input.TexCoord;
    float4 orig = tex2D(SceneSampler, uv);

    float luma = dot(orig.rgb, float3(0.299, 0.587, 0.114));
    float3 grayCol = float3(luma, luma, luma);

    // Preserve 100% exact native Unrailed pixels on the Rubik's Cube while desaturating the rest of the world
    float cubeMask = saturate(tex2D(CubeMaskSampler, uv).r) * saturate(CubeExcludeGrayscale);
    float effectiveGray = saturate(GrayscaleAmount) * (1.0 - cubeMask);
    float3 baseCol = lerp(orig.rgb, grayCol, effectiveGray);
    float3 invCol = float3(1.0, 1.0, 1.0) - orig.rgb;

    float2 delta = uv - CenterUV;
    delta.x *= AspectRatio;
    float dist = length(delta);

    float soft = max(EdgeSoftness, 0.002);
    float insideMask = 1.0 - smoothstep(InvertRadius - soft, InvertRadius + soft, dist);

    float3 col = lerp(baseCol, invCol, insideMask);

    float ringWidth = max(soft * 1.4, 0.006);
    float ringDist = (dist - InvertRadius) / ringWidth;
    float ring = exp(-ringDist * ringDist) * saturate(ShockwaveGlow);
    col = saturate(col + float3(0.35, 0.85, 1.0) * (ring * 0.55));

    return float4(col, orig.a);
}

technique TimeRewindPost
{
    pass P0
    {
        VertexShader = compile vs_2_0 MainVS();
        PixelShader = compile ps_2_0 MainPS();
    }
}
