cbuffer TestParams : register(b0)
{
    float z_base;
    float z_slope;
    float4 color;
    float4 rect;
    float4 tint;
};

struct PositionOut
{
    float4 position : SV_Position;
};

struct SceneOut
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
};

PositionOut depth_vs(uint vertex_id : SV_VertexID)
{
    float2 corners[4] =
    {
        float2(-1.0, -1.0),
        float2( 1.0, -1.0),
        float2(-1.0,  1.0),
        float2( 1.0,  1.0)
    };
    float2 corner = corners[vertex_id];
    PositionOut output;
    // u runs from 0 at the left edge to 1 at the right edge; ortho depth is linear in it.
    float u = corner.x * 0.5 + 0.5;
    output.position = float4(corner, z_base + z_slope * u, 1.0);
    return output;
}

PositionOut color_vs(uint vertex_id : SV_VertexID)
{
    float2 corners[4] =
    {
        float2(-1.0, -1.0),
        float2( 1.0, -1.0),
        float2(-1.0,  1.0),
        float2( 1.0,  1.0)
    };
    PositionOut output;
    output.position = float4(corners[vertex_id], 0.5, 1.0);
    return output;
}

float4 color_ps(PositionOut input) : SV_Target
{
    return float4(200.0 / 255.0, 60.0 / 255.0, 30.0 / 255.0, 1.0);
}

// The flat test scene: one window-size target drawn in the order the layer capture expects.
SceneOut scene_vs(uint vertex_id : SV_VertexID)
{
    float2 corners[4] =
    {
        float2(0.0, 0.0),
        float2(1.0, 0.0),
        float2(0.0, 1.0),
        float2(1.0, 1.0)
    };
    float2 corner = corners[vertex_id];
    SceneOut output;
    output.position = float4(lerp(rect.x, rect.z, corner.x), lerp(rect.y, rect.w, corner.y), 0.5, 1.0);
    // v is 0 at the top of a texture; the quad's y is 0 at its bottom.
    output.uv = float2(corner.x, 1.0 - corner.y);
    return output;
}

float4 scene_bg_ps(SceneOut input) : SV_Target
{
    return tint;
}

float4 scene_veil_ps(SceneOut input) : SV_Target
{
    return float4(0.0, 0.0, 0.0, 0.5);
}

Texture2D scene_texture : register(t0);
SamplerState scene_sampler : register(s0);

float4 scene_sprite_ps(SceneOut input) : SV_Target
{
    return scene_texture.Sample(scene_sampler, input.uv);
}

float4 scene_add_ps(SceneOut input) : SV_Target
{
    return tint;
}

float4 scene_mask_ps(SceneOut input) : SV_Target
{
    return tint;
}

float4 scene_blit_ps(SceneOut input) : SV_Target
{
    return scene_texture.Sample(scene_sampler, input.uv);
}
