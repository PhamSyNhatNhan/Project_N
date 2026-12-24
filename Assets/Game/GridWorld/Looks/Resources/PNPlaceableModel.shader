// The 3D models of placed things (Docs/PlaceablePlan.md 3.16, PL4c; ink PL4c2 B, 3.16b). Drawn instanced (one draw per model part and batch); per thing the matrix, _Bob (amplitude,
// period, phase), _Box (world half width and height, for the fade) and _Thing (x = thing id + 1, y = 1 keeps its own perspective, PNPlaceableModelSolid.hlsl; z = crack stage of a half worked thing, w = its seed, PNPlaceableCrack.hlsl). The ink that a texture can hold (paper, wash, dry ink) is baked into a copy of the
// base colour texture when the model is loaded; everything else comes from the 2D ink bake run on the screen:
//   - pass "Model" (UniversalForward): base colour x texture x the flat tone of the face (paper: three steps, no shading light, PNPlaceableModelSolid.hlsl), alpha cut, depth. It is what shows for `ink: null` and under the screen ink (whose contour is a thin line drawn over the silhouette);
//   - pass "Mask" (LightMode PNModelMask, drawn only by PNPlaceableModelInk): into three screen masks the thing id and eye depth with the art coordinate (view-space offset from the
//     thing's origin x the puppets' 1630 art pixels per metre: patterns at one screen angle, riding on the thing), the ink's table index and the fade, and the surface colour.
//     PNPlaceableModelInk runs PNInkCore.hlsl (the same code as the 2D bake) over these masks.
// The dot grid of the pictures cuts the "Model" pass when the thing covers the followed character from nearer the camera (_PNLookFade*, set by PNPlaceableLookView); the mask carries the
// fade so the ink is dotted the same way. A custom shader, not VFX (the All In 1 default for VFX does not apply).
// Its materials are made at run time, so a Player build saw no material with instancing and dropped the instanced variants: no model was drawn, without an error. PNPlaceableModelKeep.mat and
// PNPlaceableModelShadeKeep.mat (instancing on, used by nobody) keep them; do not delete them.
Shader "PN/PlaceableModel"
{
    Properties
    {
        _MainTex ("Base colour", 2D) = "white" {}
        _BaseColor ("Colour", Color) = (1, 1, 1, 1)
        _Cutoff ("Alpha cut (0 = opaque)", Range(0, 1)) = 0
        _InkColor ("Ink", Color) = (.16, .12, .2, 1)
        _InkIndex ("Ink table index (0 = no ink)", Float) = 0
        _BottomCentre ("Bottom centre (object space)", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "Queue"="AlphaTest" "RenderType"="TransparentCutout" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "PNPlaceableModelSolid.hlsl"
        #include "PNPlaceableCrack.hlsl"
        TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
        CBUFFER_START(UnityPerMaterial)
        float4 _MainTex_ST;
        float4 _BaseColor;
        float _Cutoff;
        float4 _InkColor;
        float _InkIndex;
        float4 _BottomCentre;
        CBUFFER_END
        UNITY_INSTANCING_BUFFER_START(PerThing)
            UNITY_DEFINE_INSTANCED_PROP(float4, _Bob)
            UNITY_DEFINE_INSTANCED_PROP(float4, _Box)
            UNITY_DEFINE_INSTANCED_PROP(float4, _Thing)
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
        float hashInk(float2 p) { p = frac(p * float2(.1031, .1030)); p += dot(p, p.yx + 33.33); return frac((p.x + p.y) * p.x); }
        float noiseInk(float2 p)
        {
            float2 cell = floor(p), f = frac(p); f = f * f * (3 - 2 * f);
            return lerp(lerp(hashInk(cell), hashInk(cell + float2(1,0)), f.x), lerp(hashInk(cell + float2(0,1)), hashInk(cell + 1), f.x), f.y);
        }
        void DotGrid(float fade, float4 screen)
        {
            if (fade > .5)
            {
                float2 pixel = floor(screen.xy / screen.w * _ScaledScreenParams.xy);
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
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float3 normal : TEXCOORD1; float3 art : TEXCOORD2; float4 screen : TEXCOORD3; float fade : TEXCOORD4; nointerpolation float2 crack : TEXCOORD5; };
            Varyings vert(Attributes input)
            {
                Varyings o; UNITY_SETUP_INSTANCE_ID(input);
                float3 world = Bobbed(TransformObjectToWorld(input.position));
                float3 origin = Bobbed(TransformObjectToWorld(_BottomCentre.xyz));
                o.positionCS = SolidClip(world, origin, UNITY_ACCESS_INSTANCED_PROP(PerThing, _Thing).y);
                o.uv = input.uv; o.normal = TransformObjectToWorldNormal(input.normal);
                o.art = (TransformWorldToView(world) - TransformWorldToView(origin)) * 1630;   // screen-aligned art pixels from the thing's origin
                o.screen = ComputeScreenPos(o.positionCS); o.fade = Fade(); o.crack = UNITY_ACCESS_INSTANCED_PROP(PerThing, _Thing).zw;
                return o;
            }
            half4 frag(Varyings input) : SV_Target
            {
                half4 colour = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv) * _BaseColor;
                if (_Cutoff > 0) clip(colour.a - _Cutoff);
                DotGrid(input.fade, input.screen);
                colour.rgb *= SolidTone(input.normal);
                if (input.crack.x > .5) colour.rgb *= 1 - .78 * PlaceableCrack(input.art.xy / 1630, input.crack.x, input.crack.y);
                colour.a = 1;
                return colour;
            }
            ENDHLSL
        }

        Pass
        {
            Name "Mask"
            Tags { "LightMode"="PNModelMask" }
            Cull Back
            ZWrite On
            ZTest LEqual
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            struct Attributes { float3 position : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float2 art : TEXCOORD1; float eye : TEXCOORD2; nointerpolation float2 thing : TEXCOORD3; float3 normal : TEXCOORD4; nointerpolation float2 crack : TEXCOORD5; };
            struct Masks { float4 a : SV_Target0; half4 c : SV_Target1; half4 d : SV_Target2; };
            Varyings vert(Attributes input)
            {
                Varyings o; UNITY_SETUP_INSTANCE_ID(input);
                float3 world = Bobbed(TransformObjectToWorld(input.position));
                float3 origin = Bobbed(TransformObjectToWorld(_BottomCentre.xyz));
                o.positionCS = SolidClip(world, origin, UNITY_ACCESS_INSTANCED_PROP(PerThing, _Thing).y);
                o.uv = input.uv;
                o.art = (TransformWorldToView(world).xy - TransformWorldToView(origin).xy) * 1630;   // screen-aligned art pixels from the thing's origin
                o.eye = -TransformWorldToView(world).z; o.normal = TransformObjectToWorldNormal(input.normal);
                o.thing = float2(UNITY_ACCESS_INSTANCED_PROP(PerThing, _Thing).x, Fade()); o.crack = UNITY_ACCESS_INSTANCED_PROP(PerThing, _Thing).zw;
                return o;
            }
            Masks frag(Varyings input)
            {
                half4 surface = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv) * _BaseColor;
                if (_Cutoff > 0) clip(surface.a - _Cutoff);
                Masks m;
                m.a = float4(input.thing.x, SolidEye(input.positionCS, input.eye), input.art);
                m.c = half4(_InkIndex / 255.0, input.thing.y > .5 ? 1 : 0, normalize(TransformWorldToViewNormal(input.normal)).xy * .5 + .5);   // z, w: the face's direction, for the line between faces
                m.d = half4(surface.rgb * SolidTone(input.normal), 1);
                if (input.crack.x > .5) m.d.rgb *= 1 - .78 * PlaceableCrack(input.art / 1630, input.crack.x, input.crack.y);
                return m;
            }
            ENDHLSL
        }
    }
}
