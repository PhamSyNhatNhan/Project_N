// The ink of 3D placed things (Docs/PlaceablePlan.md 3.16b, 10.25, 10.27; PL4c2 B): the 2D ink bake itself (PNInkCore.hlsl, shared with Hidden/PN/VisualInkBake), run every frame on the
// screen over the full-resolution masks of the "Mask" pass of PN/PlaceableModel, so a model reads like a placeable picture of the same ink. Models without ink (`ink: null`, index 0) are left out.
//   Pass "Reach" (one low-resolution coverage target, about 64 texels per metre): 1 on the inked models and a margin of 2 to 8 texels around them (as wide as the widest contour needs), 0 elsewhere; the contour pass skips the rest of the
//     screen with one lookup of it.
//   Pass "Ink": inside the models, PNInkShade samples the surface colour as sharp as the screen shows it and adds the marks (grain, wash, hatching). The numbers are the ink's table rows.
//   The contour is a shader of its own, Hidden/PN/PlaceableModelInkRim: it is drawn inside the transparent queue.
Shader "Hidden/PN/PlaceableModelInk"
{
    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
    TEXTURE2D_FLOAT(_PNModelMaskA);   // thing id + 1, eye depth, art x, art y
    TEXTURE2D(_PNModelMaskC);         // ink index / 255, fade, view-space normal x, y (0..1)
    TEXTURE2D_HALF(_PNModelMaskD);    // surface colour
    float4 _PNModelMaskSize;          // full-resolution width, height
    float4 _PNModelReachSize;       // coverage width, height, 1 / width, 1 / height
    float4 _PNModelLine;            // z: the margin of the coverage in its texels (PNPlaceableModelInk.ReachTexels); x, y, w: PNPlaceableModelInkPass.hlsl
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        ZWrite Off ZTest Always Cull Off

        Pass
        {
            Name "Reach"
            Blend Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag
            #pragma target 3.5
            int2 FullPixel(int2 texel) { return clamp(int2((texel + .5) * _PNModelMaskSize.xy * _PNModelReachSize.zw), 0, int2(_PNModelMaskSize.xy) - 1); }
            bool Inked(int2 q) { return LOAD_TEXTURE2D(_PNModelMaskC, q).x > 0; }
            half4 frag(Varyings input) : SV_Target
            {
                int2 texel = int2(input.texcoord * _PNModelReachSize.xy);
                [branch] if (Inked(FullPixel(texel))) return 1;
                int margin = clamp((int)_PNModelLine.z, 2, 8);
                [loop] for (int y = -margin; y <= margin; y++)
                [loop] for (int x = -margin; x <= margin; x++)
                    [branch] if (Inked(FullPixel(texel + int2(x, y)))) return 1;
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "Ink"
            Blend One OneMinusSrcAlpha
            ZWrite Off ZTest Always   // only over the models' own pixels, whose depth the opaque pass already wrote
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag
            #pragma target 3.5
            #include "PNPlaceableModelInkPass.hlsl"
            ENDHLSL
        }
    }
}
