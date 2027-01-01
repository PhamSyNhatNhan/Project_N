// EN: One picture hung in the space of a map's backdrop (PNMapBackdropPiece, PNMapBackdropView): lying, standing toward the camera, or a strip bent into a ring (which may face the camera all the way round).
//     Scenery in the world behind the play, not an effect; the order comes from the renderer, so no depth. Custom because the picture turns to the camera and dims outside the floor's circle.
// VI: Một hình trong cảnh ngoài sàn. Thứ tự vẽ do renderer quyết, không dùng độ sâu.
Shader "PN/MapBackdropPiece"
{
    Properties { _Picture("Picture",2D)="white"{} _Tint("Colour",Color)=(1,1,1,1) _Light("Adds light",Float)=0 _Facing("0 as built, 1 picture, 2 strip",Float)=0 _About("Middle x z, clear, floor height",Vector)=(0,0,1,0) _Beyond("Brightness outside the circle",Float)=1 }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always Blend One OneMinusSrcAlpha
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_Picture); SAMPLER(sampler_Picture);
            CBUFFER_START(UnityPerMaterial) float4 _Tint, _About; float _Light, _Facing, _Beyond; CBUFFER_END
            struct A { float3 p:POSITION; float3 along:NORMAL; float2 uv:TEXCOORD0; float2 off:TEXCOORD1; };   // off: metres from p, in the picture's plane (1) or across the strip (2, x)
            struct V { float4 p:SV_POSITION; float2 uv:TEXCOORD0; float3 w:TEXCOORD1; };
            V vert(A i)
            {
                V o; o.w = TransformObjectToWorld(i.p); float3 right = UNITY_MATRIX_V[0].xyz, up = UNITY_MATRIX_V[1].xyz, toward = UNITY_MATRIX_V[2].xyz;
                if (_Facing > 1.5)
                {
                    float3 side = normalize(cross(toward, TransformObjectToWorldDir(i.along))), out_ = o.w - TransformObjectToWorld(float3(0, 0, 0)); if (dot(side, out_) < 0) side = -side; o.w += side * i.off.x;   // outward, all the way round
                }
                else if (_Facing > .5) o.w += right * i.off.x + up * i.off.y;
                o.p = TransformWorldToHClip(o.w); o.uv = i.uv; return o;
            }
            half4 frag(V i) : SV_Target
            {
                float4 c = SAMPLE_TEXTURE2D(_Picture, sampler_Picture, i.uv) * _Tint;
                // What lies under a glass floor: dimmer where no glass lies over it, so the floor's edge stays the clearest thing
                if (_Beyond < .999) { float3 eye = _WorldSpaceCameraPos, ray = i.w - eye; c.rgb *= lerp(1, _Beyond, smoothstep(_About.z * .94, _About.z * 1.08, length(eye.xz + ray.xz * ((_About.w - eye.y) / min(ray.y, -.001)) - _About.xy))); }
                return half4(c.rgb * c.a, c.a * (1 - _Light));
            }
            ENDHLSL
        }
    }
}
