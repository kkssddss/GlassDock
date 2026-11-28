// Liquid glass material.
//
// One full-target draw. Every pixel walks the shape list and composites each
// glass shape over the result (premultiplied alpha). A shape is a rounded
// rectangle that:
//   * refracts the backdrop near its rim, like a convex lens edge,
//   * splits the refraction slightly per color channel (dispersion),
//   * optionally frosts the backdrop (mixes in blurred copies),
//   * catches a specular rim light from LightDir and a faint surface sheen,
//   * casts a soft drop shadow outside its edge,
//   * for glass that carries text, adapts like iOS's Liquid Glass: where the
//     backdrop is bright or busy it frosts more and its brightness is softly
//     capped, so white text on it keeps enough contrast (legibility 0..1).

cbuffer Frame : register(b0)
{
    float2 TargetSize;      // render target size in pixels
    float2 BackdropOrigin;  // backdrop pixel that maps to target pixel (0, 0)
    float2 BackdropSize;    // backdrop texture size in pixels
    float2 LightDir;        // direction the light comes from (unit vector, y points down)
    uint   ShapeCount;
    float3 FramePadding;

    // Per shape, five float4 registers:
    //   Rect     = x, y, width, height (target pixels)
    //   Geometry = corner radius, bezel width, refraction (pixels), dispersion (0..1)
    //   Surface  = frost (0 clear .. 1 heavy blur), rim light strength, shadow opacity, shadow size
    //   Tint     = rgb, amount
    //   Extra    = legibility (0..1), opacity (0..1), vividness (0: the default 1.2), unused
    float4 Shapes[32 * 5];
};

static const float3 LumaWeights = float3(0.299, 0.587, 0.114);

Texture2D Backdrop : register(t0);
Texture2D BackdropSoft : register(t1);   // light blur (a few pixels)
Texture2D BackdropHeavy : register(t2);  // heavy blur (frosted panels)
Texture2D BackdropDeep : register(t3);   // very wide blur (full-screen pages)
SamplerState LinearClamp : register(s0);

struct VSOut
{
    float4 Position : SV_Position;
    float2 Uv : TEXCOORD0;
};

// Full-screen triangle; no vertex buffer needed.
VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.Position = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
    o.Uv = uv;
    return o;
}

float RoundRectSdf(float2 p, float2 halfSize, float r)
{
    float2 q = abs(p) - halfSize + r;
    return length(max(q, 0)) + min(max(q.x, q.y), 0) - r;
}

// Outward unit normal of the nearest edge (analytic gradient of the SDF).
float2 RoundRectNormal(float2 p, float2 halfSize, float r)
{
    float2 q = abs(p) - halfSize + r;
    float2 n = (q.x > 0 && q.y > 0) ? normalize(q) : (q.x > q.y ? float2(1, 0) : float2(0, 1));
    float2 s = float2(p.x < 0 ? -1 : 1, p.y < 0 ? -1 : 1);
    return n * s;
}

float3 SampleBackdrop(float2 targetPx, float frost)
{
    float2 uv = (BackdropOrigin + targetPx) / BackdropSize;
    float3 sharp = Backdrop.SampleLevel(LinearClamp, uv, 0).rgb;
    float3 soft = BackdropSoft.SampleLevel(LinearClamp, uv, 0).rgb;
    float3 heavy = BackdropHeavy.SampleLevel(LinearClamp, uv, 0).rgb;
    // 0 -> sharp, 0.5 -> soft, 1 -> heavy, 2 -> deep
    if (frost > 1)
        return lerp(heavy, BackdropDeep.SampleLevel(LinearClamp, uv, 0).rgb, saturate(frost - 1));
    return frost < 0.5 ? lerp(sharp, soft, frost * 2) : lerp(soft, heavy, frost * 2 - 1);
}

float4 PSMain(VSOut input) : SV_Target
{
    float2 px = input.Position.xy;
    float4 result = 0;

    [loop]
    for (uint s = 0; s < ShapeCount; s++)
    {
        float4 rect = Shapes[s * 5 + 0];
        float4 geometry = Shapes[s * 5 + 1];
        float4 surface = Shapes[s * 5 + 2];
        float4 tint = Shapes[s * 5 + 3];
        float legibility = Shapes[s * 5 + 4].x;
        float opacity = Shapes[s * 5 + 4].y;

        float2 halfSize = rect.zw * 0.5;
        float2 p = px - (rect.xy + halfSize);
        float radius = min(geometry.x, min(halfSize.x, halfSize.y));
        float d = RoundRectSdf(p, halfSize, radius);

        // Drop shadow: soft, pushed down a little, only outside the glass.
        float shadowOpacity = surface.z;
        float shadowSize = max(surface.w, 1);
        if (shadowOpacity > 0 && d > -1)
        {
            float ds = RoundRectSdf(p - float2(0, shadowSize * 0.3), halfSize, radius);
            float a = shadowOpacity * opacity * (1 - smoothstep(-shadowSize * 0.25, shadowSize, ds)) * saturate(d + 0.5);
            result = float4(0, 0, 0, a) + result * (1 - a);
        }

        float coverage = saturate(0.5 - d);
        if (coverage <= 0 || opacity <= 0)
            continue;

        float depth = max(-d, 0);                 // distance inside the edge
        float bezel = max(geometry.y, 1);
        float2 n = RoundRectNormal(p, halfSize, radius);

        // Convex rim: the bend is strongest right at the edge and fades to zero
        // at the end of the bezel, so the middle of the glass stays undistorted.
        float bend = pow(1 - saturate(depth / bezel), 2.2);
        float2 offset = -n * bend * geometry.z;  // look inward, like a lens edge
        float dispersion = geometry.w;
        float frost = surface.x;

        if (legibility > 0)
        {
            // How bright the surroundings are (heavy blur) and how much detail sits right
            // here (light blur against heavy blur): both call for more frost. Both inputs
            // are blurred, so the frost changes smoothly across the glass.
            float2 uv = (BackdropOrigin + px) / BackdropSize;
            float heavyLuma = dot(BackdropHeavy.SampleLevel(LinearClamp, uv, 0).rgb, LumaWeights);
            float softLuma = dot(BackdropSoft.SampleLevel(LinearClamp, uv, 0).rgb, LumaWeights);
            float bright = saturate((heavyLuma - 0.3) / 0.4);
            float busy = saturate(abs(softLuma - heavyLuma) * 4);
            frost = max(frost, legibility * (0.12 + 0.33 * max(bright, busy)));   // stays clear glass, just calmer
        }

        float3 color;
        color.r = SampleBackdrop(px + offset * (1 + dispersion), frost).r;
        color.g = SampleBackdrop(px + offset, frost).g;
        color.b = SampleBackdrop(px + offset * (1 - dispersion), frost).b;

        // Glass makes what is behind it a touch more vivid (clear ice doesn't: it may ask for less).
        float vivid = Shapes[s * 5 + 4].z > 0 ? Shapes[s * 5 + 4].z : 1.2;
        float luma = dot(color, LumaWeights);
        color = lerp(luma.xxx, color, vivid);
        color = lerp(color, tint.rgb, tint.a);

        if (legibility > 0)
        {
            // Soft brightness cap: dark backdrops pass unchanged, bright ones roll off toward the cap,
            // keeping their hue. Text on still-bright glass turns dark instead (Canvas.DarkInk).
            float l = dot(color, LumaWeights);
            float cap = lerp(1.0, 0.66, legibility);
            float knee = cap * 0.6;
            float target = l <= knee ? l : knee + (cap - knee) * (1 - exp(-(l - knee) / (cap - knee)));
            color *= target / max(l, 1e-4);
        }

        // Reflections. The rim facing the light gets a bright thin line and a
        // wider glow; the opposite rim gets a weaker line (light bouncing inside).
        float rimStrength = surface.y;
        float facing = dot(n, LightDir);
        float rimLine = exp(-depth / 1.1);
        float rimGlow = exp(-depth / (bezel * 0.5));
        float specular = rimLine * (0.22 + 0.78 * pow(saturate(facing), 2.5) + 0.5 * pow(saturate(-facing), 3))
                       + rimGlow * 0.22 * pow(saturate(facing), 2);
        // Faint sheen across the surface on the side the light comes from.
        float2 shapeUv = p / halfSize;
        float sheen = 0.09 * saturate(1 - length(shapeUv - LightDir * 0.85) * 0.75);
        // A little shading on the rim away from the light gives thickness.
        float shade = 0.10 * rimGlow * saturate(-facing);

        color = color * (1 - shade) + (specular + sheen) * rimStrength;
        float4 glass = float4(saturate(color), 1) * coverage * opacity;
        result = glass + result * (1 - glass.a);
    }

    return result;
}
