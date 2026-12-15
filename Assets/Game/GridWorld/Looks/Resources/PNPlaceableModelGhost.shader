// The hand's preview of a 3D placed thing (Docs/PlaceablePlan.md 10.32; PNPlaceableModelView.ShowGhost): the model see-through with a tint, over whatever stands in front, like the preview of a
// picture. Two materials of this shader: first the depth alone (_ColorMask 0, _ZWrite 1), then the colour, so a see-through model does not show its own far parts. Both squeeze the depth toward the
// near plane: nothing of the scene hides the preview, while its own parts still hide each other. No ink, no shadow, no fade.
Shader "Hidden/PN/PlaceableModelGhost"
{
    Properties
    {
        _MainTex ("Base colour", 2D) = "white" {}
        _BaseColor ("Colour", Color) = (1, 1, 1, 1)
        _Cutoff ("Alpha cut (0 = opaque)", Range(0, 1)) = 0
        _ColorMask ("Colour mask", Float) = 15
        _ZWrite ("Depth write", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent+3" "RenderType"="Transparent" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Name "Ghost"
            Tags { "LightMode"="UniversalForward" }
            Cull Back
            ZWrite [_ZWrite]
            ZTest LEqual
            ColorMask [_ColorMask]
            Blend SrcAlpha OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "PNPlaceableModelSolid.hlsl"
            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
            float4 _MainTex_ST;
            float4 _BaseColor;
            float _Cutoff;
            float _ColorMask;
            float _ZWrite;
            CBUFFER_END
            float4 _GhostTint;
            float4 _GhostBottom;   // the model's bottom centre (object space); w = 1 keeps its own perspective
            float4 _Bob;
            float4 _PNLookFacing;  // z = display time

            struct Attributes { float3 position : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float3 normal : TEXCOORD1; };

            Varyings vert(Attributes input)
            {
                Varyings o;
                float3 world = TransformObjectToWorld(input.position), origin = TransformObjectToWorld(_GhostBottom.xyz);
                float bob = _Bob.y > 0 ? _Bob.x * sin(6.2831853 * (_PNLookFacing.z / _Bob.y + _Bob.z)) : 0;
                world.y += bob; origin.y += bob;
                o.positionCS = SolidClip(world, origin, _GhostBottom.w);
                o.positionCS.z = lerp(o.positionCS.z, UNITY_NEAR_CLIP_VALUE * o.positionCS.w, .9);
                o.uv = input.uv; o.normal = TransformObjectToWorldNormal(input.normal);
                return o;
            }
            half4 frag(Varyings input) : SV_Target
            {
                half4 colour = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv) * _BaseColor;
                if (_Cutoff > 0) clip(colour.a - _Cutoff);
                return half4(colour.rgb * SolidTone(input.normal) * _GhostTint.rgb, _GhostTint.a);
            }
            ENDHLSL
        }
    }
}
