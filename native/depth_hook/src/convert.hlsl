// Depth to nearness: the nearest texel of each block of divisor x divisor and of the blocks around it, as a
// 24-bit number in RGB. The soft edge of a note has the depth of what is behind it: without the blocks around,
// an outline of the note stays behind when the picture is seen from the side.

cbuffer Params : register(b0)
{
    uint source_width;
    uint source_height;
    uint divisor;
    uint reversed;
};

Texture2D<float> depth_texture : register(t0);
RWTexture2D<unorm float4> output : register(u0);

[numthreads(8, 8, 1)]
void cs_main(uint3 id : SV_DispatchThreadID)
{
    uint2 size = uint2(source_width, source_height);
    uint2 block = id.xy * divisor;
    if (any(block >= size))
        return;
    uint2 from = block - min(block, divisor);
    uint2 to = min(block + 2 * divisor, size);
    float nearness = 0.0;
    for (uint y = from.y; y < to.y; ++y)
    {
        for (uint x = from.x; x < to.x; ++x)
        {
            float stored = depth_texture.Load(int3(x, y, 0));
            nearness = max(nearness, reversed ? stored : 1.0 - stored);
        }
    }
    uint value = (uint)round(saturate(nearness) * 16777215.0);
    output[id.xy] = float4(uint3(value >> 16, value >> 8, value) & 255u, 255.0) / 255.0;
}
