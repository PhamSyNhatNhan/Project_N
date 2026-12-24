// Clone trial: the marks of the PN/VisualActor ink look that are FIXED TO THE IMAGE (grain, wash, dry ink, hatching, ghost trace, broken second contour, cut-edge ink),
// computed once per image when its page is built. A port of the fragment code of PN/VisualActor with the screen-pixel terms replaced by _Scale art pixels per screen pixel
// (the reference game scale), so the baked image looks like the dynamic shader at that scale. The source image is surrounded by a transparent border so the marks can leave the silhouette.
// Output: straight colour + alpha, no part tint, no flash/fade, no overlap shadow (those stay at run time).
// The ground bake (Docs/GroundSurfacePlan.md GS4) runs the same pass GPU to GPU on a layer of a chunk; `_ArtPerTexel` (1 for actors) scales the art-space pattern sizes for its coarser texels.
Shader "Hidden/PN/VisualInkBake"
{
    Properties
    {
        _MainTex ("Source", 2D) = "white" {}
        _Scale ("Art pixels per screen pixel", Float) = 6.17
        _PaperStrength ("Paper grain", Float) = 0.025
        _PaperScale ("Paper fibre scale", Float) = 3
        _OutlineWidth ("Cut edge (screen px)", Float) = 0.55
        _OutlineColor ("Cut edge ink", Color) = (0.16, 0.12, 0.20, 1)
        _SketchStrength ("Static ink irregularity", Float) = 0.12
        _DrawnAmount ("Drawn ink overlay", Float) = 1
        _DryInk ("Dry ink breaks", Float) = 0.9
        _HatchStrength ("Hatching", Float) = 0.95
        _HatchCoverage ("Hatch coverage", Float) = 1
        _PigmentStrength ("Colour wash", Float) = 0.30
        _LineWobble ("Line waviness", Float) = 0.7
        _LooseOutline ("Broken second contour", Float) = 0.32
        _DryFiber ("Dry colour flecks", Float) = 0.12
        _AaScale ("Hatch stroke softness multiplier", Float) = 1
        _ArtPerTexel ("Art pixels per texel (pattern sizes)", Float) = 1
        [NoScaleOffset] _PNInkPatterns ("Ink pattern pictures", 2DArray) = "" {}
        _HatchPattern ("Pattern: picture, direction, spacing", Vector) = (0, .8, .6, 30)
        _HatchShape ("Pattern: width, waver, one in N, wear", Vector) = (.018, .12, 3, 1)
        _HatchColour ("Pattern colour (linear)", Vector) = (0, 0, 0, 0)
        _HatchCross ("Pattern: second lines: direction, below", Vector) = (0, 0, 0, 0)
        _Pressure ("Uneven pressure of the hand", Float) = 0
        _ArtOrigin ("Texel position of the source origin (world-anchored patterns); z: 1 where that may be far", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always Blend Off
        Pass
        {
            CGPROGRAM
            #pragma vertex PNBakeVertex
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"
            #include "PNBakeVertex.hlsl"
            sampler2D _MainTex; float4 _MainTex_TexelSize;
            float _AaScale, _ArtPerTexel, _Scale, _PaperStrength, _PaperScale, _OutlineWidth, _SketchStrength, _DrawnAmount, _DryInk, _HatchStrength, _HatchCoverage, _PigmentStrength, _LineWobble, _LooseOutline, _DryFiber, _Pressure;
            float4 _OutlineColor; float4 _ArtOrigin, _HatchPattern, _HatchShape, _HatchColour, _HatchCross;
            float4 PNInkSample(float2 uv)
            {
                float2 lo = _MainTex_TexelSize.xy * .5, hi = 1 - lo;
                float4 c = tex2Dlod(_MainTex, float4(clamp(uv, lo, hi), 0, 0));
                c.a *= step(0, uv.x) * step(0, uv.y) * step(uv.x, 1) * step(uv.y, 1);
                return c;
            }
            #define PN_INK_FAR _ArtOrigin.z
            #include "PNInkCore.hlsl"   // the marks themselves, shared with the screen-space ink of 3D placed things (Hidden/PN/PlaceableModelInk)
            float4 frag(PNBakeVarying input) : SV_Target
            {
                float2 uv = input.uv;
                float2 dx = float2(_Scale * _MainTex_TexelSize.x, 0), dy = float2(0, _Scale * _MainTex_TexelSize.y);
                float2 art = (uv * _MainTex_TexelSize.zw + _ArtOrigin.xy) * _ArtPerTexel;   // the ground bake (GS4) maps its coarse texels to actor art pixels so patterns keep their size against the outline
                PNInkParams p;
                p.Paper = _PaperStrength; p.PaperScale = _PaperScale; p.Outline = _OutlineWidth; p.Sketch = _SketchStrength; p.Drawn = _DrawnAmount; p.DryInk = _DryInk;
                p.Hatch = _HatchStrength; p.HatchCoverage = _HatchCoverage; p.Pigment = _PigmentStrength; p.Wobble = _LineWobble; p.Loose = _LooseOutline; p.DryFiber = _DryFiber;
                p.AaScale = _AaScale; p.OutlineColor = _OutlineColor; p.Pattern = _HatchPattern; p.Shape = _HatchShape; p.PatternColour = _HatchColour.rgb; p.PatternPixel = _ArtPerTexel; p.Cross = _HatchCross; p.Pressure = _Pressure;
                return PNInkShade(uv, dx, dy, art, _Scale * _ArtPerTexel, _MainTex_TexelSize.xy * 10, p);
            }
            ENDCG
        }
        // A plain copy, for cards that cannot copy between textures (PNInkBake.Place).
        Pass
        {
            CGPROGRAM
            #pragma vertex PNBakeVertex
            #pragma fragment copy
            #pragma target 3.5
            #include "UnityCG.cginc"
            #include "PNBakeVertex.hlsl"
            Texture2D _MainTex; float4 _MainTex_TexelSize; float _Level;
            // texel by number, not by filtering: a filter that is off by 1/256 lifts black beside white by 13 steps of sRGB
            float4 copy(PNBakeVarying input) : SV_Target { return _MainTex.Load(int3(input.uv * _MainTex_TexelSize.zw / exp2(_Level), _Level)); }
            ENDCG
        }
        // Half the size (PNInkBake.PlaceChain): 2 x 2 texels, the colour weighted by alpha. A clear texel takes the colour of its drawn neighbours, so filtering at an edge does not pull in black.
        Pass
        {
            CGPROGRAM
            #pragma vertex PNBakeVertex
            #pragma fragment halve
            #pragma target 3.5
            #include "UnityCG.cginc"
            #include "PNBakeVertex.hlsl"
            Texture2D _MainTex; float4 _MainTex_TexelSize;
            float4 at(int2 texel) { return _MainTex.Load(int3(clamp(texel, 0, int2(_MainTex_TexelSize.zw) - 1), 0)); }
            float4 halve(PNBakeVarying input) : SV_Target
            {
                float4 sum = 0; int2 corner = int2(round(input.uv * _MainTex_TexelSize.zw)) - 1;
                for (int i = 0; i < 4; i++) { float4 c = at(corner + int2(i & 1, i >> 1)); sum += float4(c.rgb * c.a, c.a); }
                float alpha = sum.a / 4;
                if (sum.a <= 0)
                    for (int k = 0; k < 16; k++) { float4 c = at(corner - 1 + int2(k & 3, k >> 2)); sum += float4(c.rgb * c.a, c.a); }
                return float4(sum.a > 0 ? sum.rgb / sum.a : 0, alpha);
            }
            ENDCG
        }
        // A window of a picture drawn larger, for baking it tile by tile (PNInkBake.Window; Docs/PlaceablePagesPlan.md 4.8). _Canvas: x, y = where the window begins in the large picture with its border;
        // z = how many times larger; w = the border. _Size: the window. Bilinear by hand between the source's texels, clear outside it.
        Pass
        {
            CGPROGRAM
            #pragma vertex PNBakeVertex
            #pragma fragment window
            #pragma target 3.5
            #include "UnityCG.cginc"
            #include "PNBakeVertex.hlsl"
            Texture2D _MainTex; float4 _MainTex_TexelSize; float4 _Canvas, _Size;
            float4 at(int2 texel) { int2 size = int2(_MainTex_TexelSize.zw); return all(texel >= 0) && all(texel < size) ? _MainTex.Load(int3(texel, 0)) : float4(0, 0, 0, 0); }
            float4 window(PNBakeVarying input) : SV_Target
            {
                float2 p = (floor(input.uv * _Size.xy) + _Canvas.xy - _Canvas.w + .5) / _Canvas.z - .5; int2 corner = int2(floor(p)); float2 f = p - corner;
                return lerp(lerp(at(corner), at(corner + int2(1, 0)), f.x), lerp(at(corner + int2(0, 1)), at(corner + int2(1, 1)), f.x), f.y);
            }
            ENDCG
        }
        // Colour bleed (PNInkBake.Bleed): a clear texel takes the colour of the drawn ones around it (5 x 5, the nearer the more), its alpha stays 0, so filtering at an edge does not pull in black.
        Pass
        {
            CGPROGRAM
            #pragma vertex PNBakeVertex
            #pragma fragment bleed
            #pragma target 3.5
            #include "UnityCG.cginc"
            #include "PNBakeVertex.hlsl"
            Texture2D _MainTex; float4 _MainTex_TexelSize;
            float4 bleed(PNBakeVarying input) : SV_Target
            {
                int2 texel = int2(input.uv * _MainTex_TexelSize.zw), most = int2(_MainTex_TexelSize.zw) - 1; float4 c = _MainTex.Load(int3(texel, 0));
                if (c.a > 0) return c;
                float4 sum = 0;
                for (int y = -2; y <= 2; y++) for (int x = -2; x <= 2; x++)
                {
                    float4 n = _MainTex.Load(int3(clamp(texel + int2(x, y), 0, most), 0)); float weight = n.a > 0 ? 1.0 / (x * x + y * y) : 0; sum += float4(n.rgb * weight, weight);
                }
                return float4(sum.w > 0 ? sum.rgb / sum.w : 0, 0);
            }
            ENDCG
        }
    }
}
