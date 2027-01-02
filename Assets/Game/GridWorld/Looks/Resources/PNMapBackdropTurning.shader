// EN: The sky of a backdrop that turns (PNMapBackdrop `turning`, PNMapBackdropView): deep space lying level far below the floor, turning slowly round the floor's middle with the star trails of a long exposure; the trails keep outside
//     the floor's circle. Now and then a shooting star. A full-screen quad at the far plane, like PN/MapBackdrop; every ray is followed down to those levels, so it moves with the camera as something deep does.
// VI: Trời sao xoay chậm quanh tâm sàn, có vệt sao như ảnh phơi sáng lâu và sao băng thỉnh thoảng; trong vòng sàn vệt rất nhạt.
Shader "PN/MapBackdropTurning"
{
    Properties { _Nebula("Nebula",2D)="black"{} _Stars("Stars",2D)="black"{} _Clock("Seconds",Float)=0 _About("Middle x z, clear, floor height",Vector)=(0,0,1,0) }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off Blend One Zero
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_Nebula); TEXTURE2D(_Stars);
            CBUFFER_START(UnityPerMaterial) float4 _About; float _Clock; CBUFFER_END
            struct V { float4 p:SV_POSITION; float3 ray:TEXCOORD0; float4 s:TEXCOORD1; };
            V vert(float3 p:POSITION)
            {
                V o; o.p = float4(p.xy, UNITY_RAW_FAR_CLIP_VALUE, 1); o.s = o.p;
                float4 v = mul(UNITY_MATRIX_I_P, o.p); o.ray = mul((float3x3)UNITY_MATRIX_I_V, v.xyz / v.w); return o;      // on the far plane, so it is flat across the screen
            }
            float H(float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }
            float2 Under(float3 ray, float deep) { return _WorldSpaceCameraPos.xz + ray.xz * ((deep + _WorldSpaceCameraPos.y - _About.w) / max(.05, -ray.y)) - _About.xy; }
            float Trails(float2 p, float gap, float speed, float seed, float share)
            {
                float r = length(p), a = atan2(p.y, p.x) / 6.2831853, soft = fwidth(r) + .012; float ring = floor(r / gap);
                float n = 2 + floor(ring * .4), phase = H(float2(ring, seed)), q = frac(a + phase + speed * _Clock) * n, k = floor(q), u = frac(q);
                float h = H(float2(ring * 7.1 + seed, k + 3)), on = step(1 - share, h), len = lerp(.25, .85, H(float2(k, ring + seed * 3)));
                float line_ = (ring + lerp(.2, .8, H(float2(ring + 9, k + seed)))) * gap, thick = lerp(.014, .034, h * h);
                float body = saturate(1 - (abs(r - line_) - thick) / soft); float tail = u < len ? pow(saturate(1 - u / len), 1.6) * smoothstep(0, .03, u) : 0;      // the sky goes toward smaller angles, so the bright end is the low one: it leads, the rest fades behind
                return body * tail * on * lerp(.35, 1, H(float2(k + 5, ring)));
            }
            half4 frag(V i) : SV_Target
            {
                float2 s = i.s.xy / i.s.w * .5; s.x *= _ScreenParams.x / _ScreenParams.y;
                #if UNITY_UV_STARTS_AT_TOP
                if (_ProjectionParams.x < 0) s.y = -s.y;
                #endif
                float3 ray = normalize(i.ray); float t = _Clock, beyond = lerp(.10, 1, smoothstep(_About.z * .94, _About.z * 1.32, length(Under(ray, 0))));
                float2 far_ = Under(ray, 20); float turn = t * .012; float2 swing = float2(cos(turn) * far_.x - sin(turn) * far_.y, sin(turn) * far_.x + cos(turn) * far_.y);
                float3 c = SAMPLE_TEXTURE2D_GRAD(_Nebula, sampler_LinearRepeat, swing / 46 + .3, ddx(far_) / 46, ddy(far_) / 46).rgb * .95;
                float star = SAMPLE_TEXTURE2D_GRAD(_Stars, sampler_LinearRepeat, swing / 26, ddx(far_) / 26, ddy(far_) / 26).r; c += star * star * float3(.5, .58, .8) * .8;
                float haze = exp(-max(0, length(far_) - 14) * .050);
                c += (Trails(far_, .85, .0062, 3, .55) * float3(.62, .74, 1) + Trails(far_ * 1.03, 1.35, .0062, 11, .42) * float3(1, .84, .66)) * .62 * haze * beyond;
                float every = 9, n = floor((t + 6) / every), u = frac((t + 6) / every) * every / .9; if (u < 1)
                {
                    float2 from = float2(lerp(-.75, .1, H(float2(n, 2))), lerp(.30, .48, H(float2(n, 5)))), way = normalize(float2(1, -.42)); float2 d = s - from - way * u * .85; float along = dot(d, -way), off = abs(dot(d, float2(way.y, -way.x)));
                    c += step(0, along) * saturate(1 - along / .30) * smoothstep(.0030, 0, off - .0012 * saturate(1 - along / .3)) * sin(u * 3.14159) * float3(.85, .92, 1);
                }
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
}
