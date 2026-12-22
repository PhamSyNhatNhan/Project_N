// The ground of a grid world in the game (Docs/GroundSurfacePlan.md 5.1, GS5). One material for every chunk; a chunk whose picture is baked gets it per renderer (MaterialPropertyBlock: _Baked,
// _BakedOn = 1), a chunk not baked yet (or released by the LRU) draws its cells in the placeholder colour of their material (`mapColor`, vertex colour). UV 0..1 across the chunk.
// Straight alpha: void cells are clear. Same queue and blending as the former Sprites/Default placeholder (transparent, no depth write, sorting order -100), so nothing else changes order.
// A custom shader, not VFX: it shows a baked chunk picture (the All In 1 default for VFX does not apply).
Shader "PN/GroundSurface"
{
    Properties
    {
        _Baked ("Baked chunk", 2D) = "white" {}
        _BakedOn ("Baked", Float) = 0
        _BakedPart ("The chunk inside its picture (scale, offset)", Vector) = (1, 0, 0, 0)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            Name "Ground"
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            TEXTURE2D(_Baked); SAMPLER(sampler_Baked);
            CBUFFER_START(UnityPerMaterial)
            float4 _Baked_ST;
            float _BakedOn;
            float4 _BakedPart;
            CBUFFER_END
            struct Attributes { float3 positionOS : POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };
            Varyings vert(Attributes input)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(input.positionOS);
                o.uv = input.uv;
                o.color = input.color;
                #if !defined(UNITY_COLORSPACE_GAMMA)
                o.color.rgb = SRGBToLinear(o.color.rgb);   // mapColor is an sRGB colour; the baked picture is an sRGB texture, so both read alike
                #endif
                return o;
            }
            half4 frag(Varyings input) : SV_Target
            {
                if (_BakedOn > .5)
                {
                    // The bake decides coverage on its own (polygon masks, soft edges): where nothing is drawn (void) the picture is clear. The per-cell vertex alpha is not used, it would cut soft edges by cell.
                    return SAMPLE_TEXTURE2D(_Baked, sampler_Baked, input.uv * _BakedPart.x + _BakedPart.y);
                }
                return input.color;
            }
            ENDHLSL
        }
    }
}
