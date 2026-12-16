// The outline of a 3D placed thing a tool points at (Docs/ToolWorkPlan.md 5, TW3; PNPlaceableModelView.ShowOutline): first the model marks a stencil bit (_Mark 1, no colour), then it is drawn eight times,
// each moved a few pixels on the screen (_Shift), in one colour where that bit is not set. Over what stands in front, like the hand's preview. Squeezed by the same SolidClip as the model itself.
Shader "Hidden/PN/PlaceableModelOutline"
{
    Properties
    {
        _MainTex ("Base colour", 2D) = "white" {}
        _Cutoff ("Alpha cut (0 = opaque)", Range(0, 1)) = 0
        _ColorMask ("Colour mask", Float) = 15
        _StencilComp ("Stencil compare", Float) = 6
        _StencilPass ("Stencil pass", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent+4" "RenderType"="Transparent" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Name "Outline"
            Tags { "LightMode"="UniversalForward" }
            Cull Off
            ZWrite Off
            ZTest Always
            ColorMask [_ColorMask]
            Stencil { Ref 64 ReadMask 64 WriteMask 64 Comp [_StencilComp] Pass [_StencilPass] }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "PNPlaceableModelSolid.hlsl"
            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
            float4 _MainTex_ST;
            float _Cutoff;
            float _ColorMask;
            float _StencilComp;
            float _StencilPass;
            CBUFFER_END
            float4 _OutlineColour;
            float4 _Shift;          // xy: screen pixels
            float4 _GhostBottom;    // the model's bottom centre (object space); w = 1 keeps its own perspective
            float4 _Bob;
            float4 _PNLookFacing;   // z = display time
            struct Attributes { float3 position : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };
            Varyings vert(Attributes input)
            {
                Varyings o;
                float3 world = TransformObjectToWorld(input.position), origin = TransformObjectToWorld(_GhostBottom.xyz);
                float bob = _Bob.y > 0 ? _Bob.x * sin(6.2831853 * (_PNLookFacing.z / _Bob.y + _Bob.z)) : 0;
                world.y += bob; origin.y += bob;
                o.positionCS = SolidClip(world, origin, _GhostBottom.w);
                o.positionCS.xy += _Shift.xy * 2 / _ScreenParams.xy * o.positionCS.w;
                o.uv = input.uv;
                return o;
            }
            half4 frag(Varyings input) : SV_Target
            {
                if (_Cutoff > 0) clip(SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).a - _Cutoff);
                return half4(_OutlineColour.rgb, 1);
            }
            ENDHLSL
        }
    }
}
