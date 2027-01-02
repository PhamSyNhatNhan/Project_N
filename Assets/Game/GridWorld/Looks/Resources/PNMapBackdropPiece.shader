// EN: One picture hung in the space of a map's backdrop (PNMapBackdropPiece, PNMapBackdropView): lying, standing toward the camera, or a strip bent into a ring (which may face the camera all the way round).
//     Scenery in the world behind the play, not an effect; the order comes from the renderer, so no depth unless the piece stands among the things (PNMapBackdropView sets the test, and a second material writes the depth of a solid one). Custom because the picture turns to the camera and dims outside the floor's circle.
// VI: Một hình trong cảnh ngoài sàn. Thứ tự vẽ do renderer quyết, không dùng độ sâu.
Shader "PN/MapBackdropPiece"
{
    Properties { _Picture("Picture",2D)="white"{} _Tint("Colour",Color)=(1,1,1,1) _Light("Adds light",Float)=0 _Facing("0 as built, 1 picture, 2 strip",Float)=0 _About("Middle x z, clear, floor height",Vector)=(0,0,1,0) _Beyond("Brightness outside the circle",Float)=1
        _Pearl("Pearl",Float)=0 _Veil("Falling light",Float)=0 _Clock("Seconds",Float)=0 _Swing("Swing, radians",Float)=0 _Fade("Fade",Float)=1 _Cut("Least cover",Float)=0 _Foot("Where the thing of a solid piece stands",Vector)=(0,0,0,0) _ZTest("Depth test",Float)=8 _ZWrite("Depth write",Float)=0 _ColorMask("Colour mask",Float)=15 }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite [_ZWrite] ZTest [_ZTest] ColorMask [_ColorMask] Blend One OneMinusSrcAlpha
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_Picture); SAMPLER(sampler_Picture);
            CBUFFER_START(UnityPerMaterial) float4 _Tint, _About, _Foot; float _Light, _Facing, _Beyond, _Pearl, _Veil, _Clock, _Swing, _Fade, _Cut; CBUFFER_END
            struct A { float3 p:POSITION; float3 along:NORMAL; float2 uv:TEXCOORD0; float2 off:TEXCOORD1; };   // off: metres from p, in the picture's plane (1) or across the strip (2, x)
            struct V { float4 p:SV_POSITION; float2 uv:TEXCOORD0; float3 w:TEXCOORD1; };
            V vert(A i)
            {
                V o; o.w = TransformObjectToWorld(i.p); float3 right = UNITY_MATRIX_V[0].xyz, up = UNITY_MATRIX_V[1].xyz, toward = UNITY_MATRIX_V[2].xyz;
                if (_Facing > 1.5)
                {
                    float3 side = normalize(cross(toward, TransformObjectToWorldDir(i.along))), out_ = o.w - TransformObjectToWorld(float3(0, 0, 0)); if (dot(side, out_) < 0) side = -side; o.w += side * i.off.x;   // outward, all the way round
                }
                else if (_Facing > .5) { float s, k; sincos(_Swing, s, k); o.w += right * (i.off.x * k - i.off.y * s) + up * (i.off.x * s + i.off.y * k); }
                o.p = TransformWorldToHClip(o.w);
                // A solid piece writes ONE depth, that of the floor where its thing stands, as a body drawn standing there does: whoever stands before the middle of the thing is drawn whole over it, whoever stands behind is hidden by it, and nobody is cut across
                if (_Cut > .25) { float4 under = TransformWorldToHClip(_Foot.xyz); o.p.z = under.z / under.w * o.p.w; }
                o.uv = i.uv; return o;
            }
            half4 frag(V i) : SV_Target
            {
                if (_Veil > .5)
                {
                    float x = i.uv.x * 40, thread = .5 + .22 * sin(x * 1.7 + _Clock * .35) + .18 * sin(x * 4.1 - _Clock * .5) + .10 * sin(x * 9.3 + _Clock * .8), ends = smoothstep(0, .14, i.uv.x) * smoothstep(1, .86, i.uv.x);
                    return half4(_Tint.rgb * (_Tint.a * ends * saturate(thread) * i.uv.y * i.uv.y), 0);
                }
                float4 c = SAMPLE_TEXTURE2D(_Picture, sampler_Picture, i.uv) * _Tint;
                // What lies under a glass floor: dimmer where no glass lies over it, so the floor's edge stays the clearest thing
                if (_Beyond < .999) { float3 eye = _WorldSpaceCameraPos, ray = i.w - eye; c.rgb *= lerp(1, _Beyond, smoothstep(_About.z * .94, _About.z * 1.08, length(eye.xz + ray.xz * ((_About.w - eye.y) / min(ray.y, -.001)) - _About.xy))); }
                if (_Pearl > .5)
                {
                    // A light of its own: the colour drifts between ice, lilac and rose round the middle and a slow gleam runs round it
                    float2 d = i.uv - .5; float a = atan2(d.x, -d.y), light = smoothstep(.25, .7, dot(c.rgb, float3(.3, .5, .2))); float3 drift = .5 + .5 * cos(a * 2 + _Clock * .25 + float3(0, 1.5, 3.4));
                    c.rgb *= lerp(1, lerp(float3(.84, .84, .90), float3(1.02, 1.00, 1.04), drift), light * .9); c.rgb += float3(.16, .19, .24) * pow(saturate(.5 + .5 * cos(a - _Clock * .6 + length(d) * 5)), 26) * light;
                }
                clip(c.a - _Cut); c.a *= _Fade;
                return half4(c.rgb * c.a, c.a * (1 - _Light));
            }
            ENDHLSL
        }
    }
}
