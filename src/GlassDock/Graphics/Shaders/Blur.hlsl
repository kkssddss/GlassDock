// Blur passes used to frost the backdrop: a 2x box downsample and a separable
// 9-tap Gaussian (5 bilinear fetches per pass).

cbuffer BlurParams : register(b0)
{
    float2 SourceTexel;  // 1 / source size
    float2 Direction;    // (1, 0) horizontal or (0, 1) vertical
};

Texture2D Source : register(t0);
SamplerState LinearClamp : register(s0);

struct VSOut
{
    float4 Position : SV_Position;
    float2 Uv : TEXCOORD0;
};

VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.Position = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
    o.Uv = uv;
    return o;
}

float4 PSDownsample(VSOut input) : SV_Target
{
    float2 o = SourceTexel * 0.5;
    return 0.25 * (Source.SampleLevel(LinearClamp, input.Uv + float2(-o.x, -o.y), 0)
                 + Source.SampleLevel(LinearClamp, input.Uv + float2(o.x, -o.y), 0)
                 + Source.SampleLevel(LinearClamp, input.Uv + float2(-o.x, o.y), 0)
                 + Source.SampleLevel(LinearClamp, input.Uv + float2(o.x, o.y), 0));
}

float4 PSGaussian(VSOut input) : SV_Target
{
    const float weight0 = 0.2270270270;
    const float weight1 = 0.3162162162;
    const float weight2 = 0.0702702703;
    float2 step1 = Direction * SourceTexel * 1.3846153846;
    float2 step2 = Direction * SourceTexel * 3.2307692308;
    return Source.SampleLevel(LinearClamp, input.Uv, 0) * weight0
         + (Source.SampleLevel(LinearClamp, input.Uv + step1, 0) + Source.SampleLevel(LinearClamp, input.Uv - step1, 0)) * weight1
         + (Source.SampleLevel(LinearClamp, input.Uv + step2, 0) + Source.SampleLevel(LinearClamp, input.Uv - step2, 0)) * weight2;
}
