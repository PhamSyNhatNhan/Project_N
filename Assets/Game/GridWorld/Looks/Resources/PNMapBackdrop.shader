// EN: Deep space of a map without a floor everywhere (PNMapBackdropView, Docs/FirstMapRoomPlan.md): behind everything (_Rift 0, a full-screen quad at the far plane) and through the openings of the floor (_Rift 1, a quad lying on it).
//     Layers are laid on the screen, so stars stay round, and slide less than the floor when the camera moves. Custom because that depth comes from the camera's place in the world.
// VI: Trời sao ngoài sàn và trong khe nứt. Các lớp trải theo màn hình, trượt chậm hơn mặt sàn khi máy quay di chuyển.
Shader "PN/MapBackdrop"
{
    Properties { _Nebula("Nebula",2D)="black"{} _Stars("Stars",2D)="black"{} _Mask("Rifts",2D)="black"{} _Rift("Rift",Float)=0 _Clock("Seconds",Float)=0 }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_Nebula); TEXTURE2D(_Stars); TEXTURE2D(_Mask);
            CBUFFER_START(UnityPerMaterial) float _Rift, _Clock; CBUFFER_END
            struct A { float3 p:POSITION; float2 uv:TEXCOORD0; }; struct V { float4 p:SV_POSITION; float2 uv:TEXCOORD0; float4 s:TEXCOORD1; };
            V vert(A i) { V o; o.p = _Rift > .5 ? TransformObjectToHClip(i.p) : float4(i.p.xy, UNITY_RAW_FAR_CLIP_VALUE, 1); o.uv = i.uv; o.s = o.p; return o; }
            float2 Layer(float2 screen, float slide, float size, float2 drift) { float2 way = float2(_WorldSpaceCameraPos.x, _WorldSpaceCameraPos.z * .62) / 4.48; return (screen + way * slide) / size + drift * _Clock; }
            half4 frag(V i) : SV_Target
            {
                float2 s = i.s.xy / i.s.w * .5; s.x *= _ScreenParams.x / _ScreenParams.y;
                #if UNITY_UV_STARTS_AT_TOP
                if (_ProjectionParams.x < 0) s.y = -s.y;
                #endif
                float deep = _Rift > .5 ? 1 : 0;
                float3 n = SAMPLE_TEXTURE2D(_Nebula, sampler_LinearRepeat, Layer(s, lerp(.07, .30, deep), lerp(1.5, .5, deep), float2(.0045, .0018)) + deep * float2(.37, .61)).rgb;
                float distant = SAMPLE_TEXTURE2D(_Stars, sampler_LinearRepeat, Layer(s, lerp(.13, .42, deep), lerp(1.0, .62, deep), float2(.0060, .0022))).r;
                float close = SAMPLE_TEXTURE2D(_Stars, sampler_LinearRepeat, Layer(s, lerp(.24, .56, deep), lerp(1.15, .34, deep), float2(.0095, .0034)) + .3).g;
                float3 c = n * lerp(.85, 2.3, deep) + distant * distant * float3(.62, .70, .92) * lerp(.8, 3.2, deep) + close * close * float3(.80, .88, 1) * lerp(.9, 1.6, deep);
                if (deep < .5) return half4(c, 1);
                float3 m = SAMPLE_TEXTURE2D(_Mask, sampler_LinearClamp, i.uv).rgb; float inside = smoothstep(.35, .65, m.r), rim = saturate(m.g * 1.2);
                float3 pale = float3(.30, .52, .68); float a = max(inside, max(rim * .7, m.b * .22)); return half4(lerp(pale, c, inside * (1 - rim * .8)), a);
            }
            ENDHLSL
        }
    }
}
