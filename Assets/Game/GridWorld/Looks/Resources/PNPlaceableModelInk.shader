// The ink of 3D placed things (Docs/PlaceablePlan.md 3.16b, PL4c2 B): the 2D ink bake itself (PNInkCore.hlsl, shared with Hidden/PN/VisualInkBake), run every frame on the screen
// over a coarse "picture" of the models, so a model reads exactly like a placeable picture of the same ink.
//   Pass "Picture" (into two low-resolution targets, about the density of the placeholder pictures): from the full-resolution masks of the "Mask" pass of PN/PlaceableModel, each texel
//     takes the surface colour of the model under its centre (coverage 1); the drawn edge is a band AROUND the model, outside its silhouette (_PNModelDrawnTexels wide, its colour x .35,
//     coverage 1, also over a farther model where two overlap), so the model's faces keep their full size and colour. Empty texels beyond the band take the nearest model's band colour
//     (alpha 0, so filtering never pulls a foreign colour into the edge), art coordinate, depth and ink, so the ink can leave the silhouette. Models without ink (`ink: null`, index 0) are left out: they keep their plain look.
//   Pass "Ink" (full screen, blended over the colour): per screen pixel, the nearest texel's owner gives the ink (table _PNInkTable, 4 rows per ink), the depth (screen pixels per reference
//     pixel = _PNModelInkPixels / depth, x the ink's scale) and the art coordinate; PNInkShade samples the picture with bilinear filtering exactly as the bake samples a picture's image,
//     then the result is cut like a picture is drawn (alpha .5, smoothed over one screen pixel), hidden where the scene is nearer than the owner, dotted when the owner is faded.
Shader "Hidden/PN/PlaceableModelInk"
{
    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
    TEXTURE2D_FLOAT(_PNModelMaskA);   // thing id + 1, eye depth, art x, art y
    TEXTURE2D_HALF(_PNModelMaskC);    // ink index, fade
    TEXTURE2D_HALF(_PNModelMaskD);    // surface colour
    float4 _PNModelMaskSize;          // full-resolution width, height
    float4 _PNModelPictureSize;       // picture width, height, 1 / width, 1 / height
    float _PNModelDrawnTexels;
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        ZWrite Off ZTest Always Cull Off

        Pass
        {
            Name "Picture"
            Blend Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag
            #pragma target 3.5
            struct Picture { half4 colour : SV_Target0; float4 owner : SV_Target1; };   // owner: art x, art y, depth, ink index x 2 + fade
            int2 FullPixel(int2 texel) { return clamp(int2((texel + .5) * _PNModelMaskSize.xy * _PNModelPictureSize.zw), 0, int2(_PNModelMaskSize.xy) - 1); }
            bool Inked(float4 a, half4 c) { return a.x > .5 && c.x > .5; }
            // the owner record of mask pixel q carried to the full-resolution position `at`: art along q's own gradient (a continuous field), depth, ink row x 2 + fade
            float4 OwnerFrom(int2 q, float4 na, half4 nc, int2 at)
            {
                int2 last = int2(_PNModelMaskSize.xy) - 1;
                float4 qx = LOAD_TEXTURE2D(_PNModelMaskA, min(q + int2(1, 0), last)), qy = LOAD_TEXTURE2D(_PNModelMaskA, min(q + int2(0, 1), last));
                float4 qx0 = LOAD_TEXTURE2D(_PNModelMaskA, max(q - int2(1, 0), 0)), qy0 = LOAD_TEXTURE2D(_PNModelMaskA, max(q - int2(0, 1), 0));
                float2 gx = abs(qx.x - na.x) < .5 ? qx.zw - na.zw : (abs(qx0.x - na.x) < .5 ? na.zw - qx0.zw : 0);
                float2 gy = abs(qy.x - na.x) < .5 ? qy.zw - na.zw : (abs(qy0.x - na.x) < .5 ? na.zw - qy0.zw : 0);
                float2 art = na.zw + gx * (at.x - q.x) + gy * (at.y - q.y);
                return float4(art, na.y, nc.x * 2 + (nc.y > .5 ? 1 : 0));
            }
            Picture frag(Varyings input)
            {
                int2 texel = int2(input.texcoord * _PNModelPictureSize.xy);
                int2 pixel = FullPixel(texel);
                float4 a = LOAD_TEXTURE2D(_PNModelMaskA, pixel);
                half4 c = LOAD_TEXTURE2D(_PNModelMaskC, pixel);
                bool covered = Inked(a, c);
                float selfDepth = a.x > .5 ? a.y : 1e9;   // any model (inked or not) hides the band of a model behind it
                // the drawn edge is a band AROUND each inked model (outside its silhouette, _PNModelDrawnTexels wide): a texel within reach of a nearer inked thing that is not itself
                // becomes that thing's edge (its colour x .35, fully covered, its owner record); over empty ground, and over a farther model where two overlap
                int reach = max(1, (int)round(_PNModelDrawnTexels));
                float bandBest = 1e9, bleedBest = 1e9;
                int2 bandQ = 0, bleedQ = 0;
                [loop] for (int y = -reach - 3; y <= reach + 3; y++)
                [loop] for (int x = -reach - 3; x <= reach + 3; x++)
                {
                    float d = x * x + y * y; if (d == 0) continue;
                    int2 q = FullPixel(texel + int2(x, y));
                    float4 na = LOAD_TEXTURE2D(_PNModelMaskA, q); half4 nc = LOAD_TEXTURE2D(_PNModelMaskC, q);
                    if (!Inked(na, nc) || abs(na.x - a.x) < .5) continue;
                    if (d <= reach * reach + .5 && na.y < selfDepth - .01 && d < bandBest) { bandBest = d; bandQ = q; }
                    if (d < bleedBest) { bleedBest = d; bleedQ = q; }
                }
                Picture o;
                if (bandBest < 1e8)
                {
                    float4 na = LOAD_TEXTURE2D(_PNModelMaskA, bandQ); half4 nc = LOAD_TEXTURE2D(_PNModelMaskC, bandQ);
                    o.colour = half4(LOAD_TEXTURE2D(_PNModelMaskD, bandQ).rgb * .35, 1);
                    o.owner = OwnerFrom(bandQ, na, nc, pixel);
                    return o;
                }
                if (covered)
                {
                    o.colour = half4(LOAD_TEXTURE2D(_PNModelMaskD, pixel).rgb, 1);
                    o.owner = float4(a.z, a.w, a.y, c.x * 2 + (c.y > .5 ? 1 : 0));
                    return o;
                }
                // empty and outside every band: borrow the nearest inked texel (colour of its band, alpha 0, its owner record) so the marks can leave the silhouette
                o.colour = 0; o.owner = 0;
                if (bleedBest < 1e8)
                {
                    float4 na = LOAD_TEXTURE2D(_PNModelMaskA, bleedQ); half4 nc = LOAD_TEXTURE2D(_PNModelMaskC, bleedQ);
                    o.colour = half4(LOAD_TEXTURE2D(_PNModelMaskD, bleedQ).rgb * .35, 0);
                    o.owner = OwnerFrom(bleedQ, na, nc, pixel);
                }
                return o;
            }
            ENDHLSL
        }

        Pass
        {
            Name "Ink"
            Blend One OneMinusSrcAlpha
            ZWrite On ZTest Always   // writes the owner's depth where it draws: the drawn band outside the silhouette must hide the ground surface (Transparent queue, drawn later)
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag
            #pragma target 3.5
            #include "PNPlaceableModelInkPass.hlsl"
            ENDHLSL
        }
        Pass
        {
            Name "InkRim"
            Blend One OneMinusSrcAlpha
            ZWrite Off ZTest Always Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag
            #pragma target 3.5
            #define PN_INK_RIM 1
            #include "PNPlaceableModelInkPass.hlsl"
            ENDHLSL
        }
    }
}
