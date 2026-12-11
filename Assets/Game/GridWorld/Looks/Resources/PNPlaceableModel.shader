// The 3D models of placed things (Docs/PlaceablePlan.md 3.16, PL4c). Drawn instanced (one draw per model part and batch); per thing the matrix and _Bob (amplitude, period, phase) and _Box
// (world half width and height, for the fade). The ink that a texture can hold is baked into the base colour texture when the model is loaded; the rest is live here:
//   - pass "Model" (UniversalForward): base colour x texture, a soft fixed light (paper look, no real lights), hatching in world space where the surface turns from the light, alpha cut;
//   - pass "Outline" (SRPDefaultUnlit): the inverted hull, pushed out along the smoothed normal (uv3) by _OutlineWidth screen pixels, in the ink colour. _OutlineWidth 0 (no ink) draws nothing.
// Both cut by the same dot grid as the pictures when the thing stands nearer the camera than the followed character and covers it on screen (_PNLookFade*, set by PNPlaceableLookView).
// A custom shader, not VFX (the All In 1 default for VFX does not apply).
Shader "PN/PlaceableModel"
{
    Properties
    {
        _MainTex ("Base colour", 2D) = "white" {}
        _BaseColor ("Colour", Color) = (1, 1, 1, 1)
        _Cutoff ("Alpha cut (0 = opaque)", Range(0, 1)) = 0
        _InkColor ("Ink", Color) = (.16, .12, .2, 1)
        _OutlineWidth ("Outline (screen pixels)", Float) = 2
        _HatchStrength ("Hatching", Range(0, 1)) = .8
        _BottomCentre ("Bottom centre (object space)", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "Queue"="AlphaTest" "RenderType"="TransparentCutout" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
        CBUFFER_START(UnityPerMaterial)
        float4 _MainTex_ST;
        float4 _BaseColor;
        float _Cutoff;
        float4 _InkColor;
        float _OutlineWidth;
        float _HatchStrength;
        float4 _BottomCentre;
        CBUFFER_END
        UNITY_INSTANCING_BUFFER_START(PerThing)
            UNITY_DEFINE_INSTANCED_PROP(float4, _Bob)
            UNITY_DEFINE_INSTANCED_PROP(float4, _Box)
        UNITY_INSTANCING_BUFFER_END(PerThing)
        float4 _PNLookFacing;      // x = cos(pitch), y = sin(pitch), z = display time
        float4 _PNLookFade;        // the followed character's rectangle (NDC)
        float4 _PNLookFadeDepth;   // x = its distance along the view, y = 1 when on

        float3 Bobbed(float3 world)
        {
            float4 bob = UNITY_ACCESS_INSTANCED_PROP(PerThing, _Bob);
            if (bob.y > 0) world.y += bob.x * sin(6.2831853 * (_PNLookFacing.z / bob.y + bob.z));
            return world;
        }
        // 1 when the thing covers the followed character on screen and stands nearer the camera
        float Fade()
        {
            if (_PNLookFadeDepth.y < .5) return 0;
            float4 box = UNITY_ACCESS_INSTANCED_PROP(PerThing, _Box);
            float3 anchor = Bobbed(TransformObjectToWorld(_BottomCentre.xyz));
            float4 a = TransformWorldToHClip(anchor - float3(box.x, 0, 0));
            float4 b = TransformWorldToHClip(anchor + float3(box.x, box.y, 0));
            float2 p0 = a.xy / a.w, p1 = b.xy / b.w;
            p0.y *= _ProjectionParams.x; p1.y *= _ProjectionParams.x;
            float2 lo = min(p0, p1), hi = max(p0, p1);
            float depth = -TransformWorldToView(anchor).z;
            bool overlaps = lo.x < _PNLookFade.z && hi.x > _PNLookFade.x && lo.y < _PNLookFade.w && hi.y > _PNLookFade.y;
            return overlaps && depth < _PNLookFadeDepth.x - .05 ? 1 : 0;
        }
        void DotGrid(float fade, float4 screen)
        {
            if (fade > .5)
            {
                float2 pixel = floor(screen.xy / screen.w * _ScreenParams.xy);
                if (fmod(pixel.x + pixel.y, 2) < 1) discard;
            }
        }
        ENDHLSL

        Pass
        {
            Name "Model"
            Tags { "LightMode"="UniversalForward" }
            Cull Back
            ZWrite On
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            struct Attributes { float3 position : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float3 normal : TEXCOORD1; float3 world : TEXCOORD2; float4 screen : TEXCOORD3; float fade : TEXCOORD4; };
            Varyings vert(Attributes input)
            {
                Varyings o; UNITY_SETUP_INSTANCE_ID(input);
                float3 world = Bobbed(TransformObjectToWorld(input.position));
                o.positionCS = TransformWorldToHClip(world);
                o.uv = input.uv; o.normal = TransformObjectToWorldNormal(input.normal); o.world = world;
                o.screen = ComputeScreenPos(o.positionCS); o.fade = Fade();
                return o;
            }
            half4 frag(Varyings input) : SV_Target
            {
                half4 colour = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv) * _BaseColor;
                if (_Cutoff > 0) clip(colour.a - _Cutoff);
                DotGrid(input.fade, input.screen);
                float3 n = normalize(input.normal);
                float light = saturate(dot(n, normalize(float3(-.45, .8, -.4))));   // from above, the camera's side, a little left (a fixed paper light)
                colour.rgb *= lerp(.62, 1.0, light);
                // live hatching: diagonal world-space strokes where the surface turns from the light (on the paper it would be drawn in)
                float shade = saturate((.55 - light) / .55) * _HatchStrength;
                float stroke = frac(dot(input.world, float3(1, .7, .6)) / .07);
                float line_ = 1 - smoothstep(.1, .22, abs(stroke - .5));
                colour.rgb = lerp(colour.rgb, _InkColor.rgb, saturate(shade * line_ * .55));
                colour.a = 1;
                return colour;
            }
            ENDHLSL
        }

        Pass
        {
            Name "Outline"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Front
            ZWrite On
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            struct Attributes { float3 position : POSITION; float3 smooth : TEXCOORD3; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float4 screen : TEXCOORD1; float fade : TEXCOORD2; };
            Varyings vert(Attributes input)
            {
                Varyings o; UNITY_SETUP_INSTANCE_ID(input);
                float3 world = Bobbed(TransformObjectToWorld(input.position));
                float4 clip = TransformWorldToHClip(world);
                float3 normalWorld = TransformObjectToWorldNormal(input.smooth);
                float2 dir = mul((float3x3)UNITY_MATRIX_VP, normalWorld).xy;
                float len = length(dir);
                if (len > 1e-5 && _OutlineWidth > 0) clip.xy += dir / len * _OutlineWidth * 2 / _ScreenParams.xy * clip.w;
                if (_OutlineWidth <= 0) clip = float4(0, 0, -2, 1);   // no ink: nothing (outside the clip volume)
                o.positionCS = clip; o.uv = input.uv;
                o.screen = ComputeScreenPos(clip); o.fade = Fade();
                return o;
            }
            half4 frag(Varyings input) : SV_Target
            {
                if (_Cutoff > 0) clip((SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv) * _BaseColor).a - _Cutoff);
                DotGrid(input.fade, input.screen);
                return half4(_InkColor.rgb, 1);
            }
            ENDHLSL
        }
    }
}
