// The slanted drawn shadow of a puppet (PNDrawnShadows, Docs/PlaceablePlan.md 10.13): the actor's own mesh drawn a second time by PNGroundShadow through a matrix that lays it on the ground
// (object x along the ground, object y = height leaned by the light direction; the mesh origin is the feet). The atlas alpha (clamped to each part's rect, like PN/VisualActor) times the part's
// vertex alpha and the actor's fade cut the silhouette, softly over a screen pixel; the colour multiplies toward _PNShadeTint by _PNShade.z x _Strength (the body's shadow opacity).
// Stencil bit 128: once per pixel, shared with the placed things' shadows, so overlaps do not stack. LightMode SRPDefaultUnlit is drawn by both the 2D and the 3D renderer. Not VFX.
Shader "Hidden/PN/VisualShade"
{
    Properties
    {
        _MainTex ("Atlas", 2D) = "white" {}
        _Strength ("Strength multiplier", Float) = 1
    }
    SubShader
    {
        Tags { "Queue"="Transparent-1" "RenderType"="Transparent" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        Cull Off
        ZWrite Off
        Blend DstColor Zero
        Stencil { Ref 128 ReadMask 128 WriteMask 128 Comp NotEqual Pass Replace }
        Pass
        {
            Name "Shade"
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
            float4 _MainTex_TexelSize;
            float _Strength;
            CBUFFER_END
            float4 _PNShade;        // z = slanted shadow strength
            float4 _PNShadeTint;

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; float4 effect : TEXCOORD1; float4 bounds : TEXCOORD2; half4 color : COLOR; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float4 bounds : TEXCOORD1; float alpha : TEXCOORD2; };

            Varyings vert(Attributes input)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.uv = input.uv; o.bounds = input.bounds;
                o.alpha = input.color.a * saturate(input.effect.y);   // part alpha x the actor's fade
                return o;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float2 lo = input.bounds.xy + _MainTex_TexelSize.xy * .5, hi = input.bounds.zw - _MainTex_TexelSize.xy * .5;
                float a = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, clamp(input.uv, lo, hi)).a * input.alpha;
                float slope = max(fwidth(a), 1e-4);
                float amount = saturate((a - .5) / slope + .5) * _PNShade.z * _Strength;
                if (amount <= .004) discard;
                return half4(lerp(1, _PNShadeTint.rgb, amount), 1);
            }
            ENDHLSL
        }
    }
}
