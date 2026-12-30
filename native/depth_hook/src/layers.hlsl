// Layer captures for a flat game: one tile per layer, premultiplied, in an atlas.

cbuffer LayerParams : register(b0)
{
    uint area_width;
    uint area_height;
    uint tile_x;
    uint tile_y;
    uint layer;
    uint veil;
    uint pad0;
    uint pad1;
};

Texture2D<float4> before_texture : register(t0);
Texture2D<float4> after_texture : register(t1);
RWTexture2D<unorm float4> atlas : register(u0);
RWTexture2D<uint> changed : register(u0);

static const float kUnchanged = 1.5 / 255.0;

float4 composite_pixel(float4 before, float4 after)
{
    float3 relative = after.rgb < before.rgb ? 1.0 - after.rgb / max(before.rgb, 1e-6) : 0.0;
    float least = max(relative.r, max(relative.g, relative.b));
    float3 difference = abs(after.rgb - before.rgb);
    float biggest = max(difference.r, max(difference.g, difference.b));
    float solid = veil != 0 ? 0.0 : smoothstep(0.04, 0.20, biggest);
    float alpha = max(least, solid);
    float3 colour = saturate(after.rgb - before.rgb * (1.0 - alpha));
    return float4(colour, alpha);
}

// The difference between before and after, OVER the layer's tile.
[numthreads(8, 8, 1)]
void cs_composite(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= area_width || id.y >= area_height)
        return;
    int2 at = int2(id.xy);
    float4 before = before_texture.Load(int3(at, 0));
    float4 after = after_texture.Load(int3(at, 0));
    float3 difference = abs(after.rgb - before.rgb);
    float biggest = max(difference.r, max(difference.g, difference.b));
    if (biggest < kUnchanged)
        return;
    uint2 destination = uint2(tile_x + id.x, tile_y + id.y);
    if (layer == 0)
    {
        atlas[destination] = float4(after.rgb, 1.0);
        return;
    }
    float4 captured = composite_pixel(before, after);
    float4 tile = atlas[destination];
    tile = float4(captured.rgb + tile.rgb * (1.0 - captured.a), captured.a + tile.a * (1.0 - captured.a));
    atlas[destination] = tile;
}

// Layer 0 starts as what the target held before the frame.
[numthreads(8, 8, 1)]
void cs_fill(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= area_width || id.y >= area_height)
        return;
    float4 before = before_texture.Load(int3(int2(id.xy), 0));
    atlas[uint2(tile_x + id.x, tile_y + id.y)] = float4(before.rgb, 1.0);
}

// Changed pixels per half and per occurrence of the probed signature in the frame.
[numthreads(8, 8, 1)]
void cs_count(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= area_width || id.y >= area_height)
        return;
    float4 before = before_texture.Load(int3(int2(id.xy), 0));
    float4 after = after_texture.Load(int3(int2(id.xy), 0));
    float3 difference = abs(after.rgb - before.rgb);
    if (max(difference.r, max(difference.g, difference.b)) >= kUnchanged)
        InterlockedAdd(changed[uint2(id.x < area_width / 2 ? 0 : 1, layer)], 1);
}
