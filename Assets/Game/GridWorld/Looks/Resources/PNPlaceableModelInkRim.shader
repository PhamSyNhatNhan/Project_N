// The contour of the 3D placed things (PNPlaceableModelInk): a thin drawn line like a puppet's, found on the full-resolution masks, around each model and over a farther model where two overlap.
// One triangle over the screen in the transparent queue (Transparent - 1), so it lies over the ground surface and the drawn shadows (both earlier in that queue) and UNDER what comes later and
// stands in front: characters and effects write no depth, so a pass after the transparents drew the line across them. Where the line is drawn it writes the thing's own depth: a character
// behind the thing stays behind its line.
Shader "Hidden/PN/PlaceableModelInkRim"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "IgnoreProjector"="True" }
        Pass
        {
            Name "InkRim"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend One OneMinusSrcAlpha
            ZWrite On ZTest Always Cull Off
            HLSLPROGRAM
            #pragma vertex RimVert
            #pragma fragment frag
            #pragma target 3.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D_FLOAT(_PNModelMaskA);   // thing id + 1, eye depth, art x, art y
            TEXTURE2D(_PNModelMaskC);         // ink index / 255, fade
            TEXTURE2D_HALF(_PNModelMaskD);    // surface colour
            float4 _PNModelMaskSize;          // full-resolution width, height
            float4 _PNModelReachSize;         // coverage width, height, 1 / width, 1 / height
            struct RimVaryings { float4 positionCS : SV_POSITION; };
            // the mesh holds the triangle in clip space
            RimVaryings RimVert(float3 position : POSITION) { RimVaryings o; o.positionCS = float4(position.xy, UNITY_NEAR_CLIP_VALUE, 1); return o; }
            #define PN_INK_RIM 1
            #include "PNPlaceableModelInkPass.hlsl"
            ENDHLSL
        }
    }
}
