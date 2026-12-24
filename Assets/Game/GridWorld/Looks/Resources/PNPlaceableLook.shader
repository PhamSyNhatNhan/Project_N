// The 2D pictures of placed things (Docs/PlaceablePlan.md 3.6-3.7, PL4; Docs/PlaceablePagesPlan.md). One quad per tile of the picture, a thing of a metre or so being one tile (PNPlaceablePages.hlsl finds
// it); all corners of a thing's quads share its anchor (POSITION, object space = the grid world's local metres)
// and carry their offset in the picture plane, so the shader stands the picture up toward the camera (the PNCameraFacing pitch, global _PNLookFacing), bobs it, and stands a thing on a top
// in its support's picture plane at the height of the top, just nearer the camera (so a cup sits on the drawn table top at every pitch). Alpha cut (no sorting, no second pass): the depth buffer orders things by
// where they really are, like a 3D game. A thing whose screen rectangle covers the followed character and that stands nearer the camera than it is cut by a dot grid (_PNLookFade*).
// _Flat (rugs): the picture lies on the ground, see-through, no depth write, sorting order just after the ground (-99), before the puppets.
// _Shade (Docs/PlaceablePlan.md 10.12, PNDrawnShadows): the same chunk meshes drawn twice more after the ground surface: 1 = the slanted shadow (the picture laid on the ground at the thing's ground
// height, leaned by _PNShade.xy per metre of height, its alpha cut softly; multiplies toward _PNShadeTint, stencil: once per pixel), 2 = the foot patch (a soft ellipse over the footprint, TEXCOORD3).
// TW3 (Docs/ToolWorkPlan.md 5): a half worked thing shows cracks (TEXCOORD4.zw = stage and seed, PNPlaceableCrack.hlsl); _Ghost 2 draws the picture's shape in one colour: first with no colour, marking a
// stencil bit, then eight copies shifted a little where the bit is not set (the outline of what a tool points at, as PNPlaceableModelOutline does for a model); _Ghost 3 draws only the cracks (the card
// over a thing that has no picture; it looks up no tile).
// A custom shader, not VFX (the All In 1 default for VFX does not apply): it draws world things with depth.
Shader "PN/PlaceableLook"
{
    Properties
    {
        _Cutoff ("Alpha cut", Range(0, 1)) = .5
        [Toggle(_PN_LOOK_FLAT)] _Flat ("Lies flat", Float) = 0
        _SrcBlend ("Src blend", Float) = 1
        _DstBlend ("Dst blend", Float) = 0
        _ZWrite ("Depth write", Float) = 1
        _ZTest ("Depth test", Float) = 4
        _Fringe ("Edge pass (1: only the smoothed edge, after the ground)", Float) = 0
        _Shade ("Shadow (0 picture, 1 slanted shadow, 2 foot patch)", Float) = 0
        _StencilRef ("Stencil bit", Float) = 0
        _StencilComp ("Stencil compare", Float) = 8
        _StencilPass ("Stencil pass", Float) = 0
        _ColorMask ("Colour mask", Float) = 15
        _Ghost ("1: hand preview, see-through; 2: outline; 3: cracks only", Float) = 0
        _GhostTint ("Preview tint", Color) = (1, 1, 1, .6)
    }
    SubShader
    {
        Tags { "Queue"="AlphaTest" "RenderType"="TransparentCutout" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        Cull Off
        ZWrite [_ZWrite]
        ZTest [_ZTest]
        Blend [_SrcBlend] [_DstBlend]
        ColorMask [_ColorMask]
        Stencil { Ref [_StencilRef] ReadMask [_StencilRef] WriteMask [_StencilRef] Comp [_StencilComp] Pass [_StencilPass] }
        Pass
        {
            Name "Look"
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local _PN_LOOK_FLAT
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "PNPlaceableCrack.hlsl"
            #include "PNPlaceablePages.hlsl"
            CBUFFER_START(UnityPerMaterial)
            float _Cutoff;
            float _Fringe;
            float _Shade;
            float _Ghost;
            float4 _GhostTint;
            CBUFFER_END
            // PNDrawnShadows: x, z = lean along the ground per metre of height; z: shadow strength; w: foot patch strength
            float4 _PNShade;
            float4 _PNShadeTint;
            // x = cos(pitch), y = sin(pitch), z = display time (seconds), w unused
            float4 _PNLookFacing;
            // the followed character's rectangle in normalized device coordinates (x0, y0, x1, y1)
            float4 _PNLookFade;
            // x = its distance along the view direction, y = 1 when fading is on
            float4 _PNLookFadeDepth;

            struct Attributes
            {
                float3 anchor : POSITION;      // the anchor (bottom centre of the picture) in the world's local metres
                float4 uv : TEXCOORD0;         // xy: baked pixels inside the tile; z: height of the anchor above the ground under it (a thing on a top: the support's top plus its lift); w: 1 on a top
                float4 corner : TEXCOORD1;     // x, y: offset in the picture plane (metres); z: bob amplitude; w: bob period
                float4 extra : TEXCOORD2;      // x: bob phase 0..1; y: support picture depth - anchor depth (on a top); z: half width; w: height
                float4 foot : TEXCOORD3;       // the foot patch: x, y = its middle from the anchor (x, z); z, w = half size (x, z); z = 0: no shadow (hanging, flat)
                float4 shadow : TEXCOORD4;     // the look's `shadow`: x = slanted shadow multiplier, y = foot patch multiplier (0 = none); z = crack stage, w = its seed. Only the first quad of a thing carries y: one foot patch each
                float3 tile : TEXCOORD5;       // x: the tile's number; y, z: which corner of the quad this is (-1 or 1)
            };
            struct Varyings { float4 positionCS : SV_POSITION; float3 uv : TEXCOORD0; float fade : TEXCOORD1; float4 screen : TEXCOORD2; float4 shade : TEXCOORD3; };   // shade: the shadow's numbers; a picture: x, y = metres in its plane, z, w as `shadow`
            // A thing on a top (10.15) casts like a lifted thing: from where it is drawn (its x, the support's picture plane), at the top's height, onto the ground (TEXCOORD0.z holds that height), so its
            // shadow continues the support's own (the stencil keeps the overlap from darkening twice); it has no foot patch (the top is seen nearly edge-on in the support's picture).

            // The shadow parts (_Shade 1, 2): where the corner lies on the ground; shade = (ellipse x, y, share of the height, strength).
            Varyings Shadow(Attributes input, float bob)
            {
                Varyings o = (Varyings)0;
                float3 anchor = TransformObjectToWorld(input.anchor);
                float ground = anchor.y - input.uv.z;
                float lift = input.uv.z + bob;
                if (input.uv.w > .5) anchor.z += input.extra.y;   // on a top: from the support's picture plane, where it is drawn, so its shadow starts on the support's top shadow
                bool none = input.foot.z <= 0;   // hanging, flat: no shadow (outside the clip box)
                bool drawn = PlaceableTile(input.tile.x, input.uv.xy, o.uv);
                float3 position = anchor;
                if (_Shade < 1.5)
                {
                    float height = lift + input.corner.y;
                    position = float3(anchor.x + input.corner.x + _PNShade.x * height, ground + .02, anchor.z + _PNShade.y * height);
                    o.shade = float4(0, 0, saturate(input.corner.y / max(input.extra.w, .01)), _PNShade.z * input.shadow.x);
                    none = none || input.shadow.x <= 0 || !drawn;
                }
                else
                {
                    float2 e = input.tile.yz;
                    float grow = 1 + lift * .4;   // a lifted thing's patch spreads and fades
                    position = float3(anchor.x + input.foot.x + e.x * input.foot.z * grow, ground + .015, anchor.z + input.foot.y + e.y * input.foot.w * grow);
                    o.shade = float4(e, 0, _PNShade.w * input.shadow.y / (1 + lift * 2.5));
                    none = none || input.shadow.y <= 0 || input.uv.w > .5;   // on a top: no foot patch
                }
                o.positionCS = none ? float4(2, 2, 2, 1) : TransformWorldToHClip(position);
                return o;
            }

            Varyings vert(Attributes input)
            {
                Varyings o = (Varyings)0;
                float c = _PNLookFacing.x, s = _PNLookFacing.y;
                if (c == 0 && s == 0) c = 1;   // not set yet: stand straight up
                float3 anchor = TransformObjectToWorld(input.anchor);
                float bob = input.corner.w > 0 ? input.corner.z * sin(6.2831853 * (_PNLookFacing.z / input.corner.w + input.extra.x)) : 0;
                #if !defined(_PN_LOOK_FLAT)
                if (_Shade > .5) return Shadow(input, bob);
                #endif
                float3 forward = float3(0, -s, c);   // the view direction with no yaw (the paper-sprite look turns only with the pitch)
                #if defined(_PN_LOOK_FLAT)
                float3 position = anchor + float3(input.corner.x, .002, input.corner.y);
                float3 top = anchor + float3(input.extra.z, 0, input.extra.w);
                #else
                float3 up = float3(0, c, s);
                if (input.uv.w > .5)
                {
                    // On a top: stand in the support's picture plane at the height of its top (where the top is drawn in its picture, whatever the pitch), a little nearer the camera than it.
                    float3 support = float3(anchor.x, anchor.y - input.uv.z, anchor.z + input.extra.y);
                    anchor = support + up * input.uv.z - forward * .02;
                }
                anchor.y += bob;
                float3 position = anchor + float3(input.corner.x, 0, 0) + up * input.corner.y;
                float3 top = anchor + float3(input.extra.z, 0, 0) + up * input.extra.w;
                #endif
                if (_Ghost < 2.5 && !PlaceableTile(input.tile.x, input.uv.xy, o.uv)) { o.positionCS = float4(2, 2, 2, 1); return o; }   // nothing there, or not loaded
                o.positionCS = TransformWorldToHClip(position);
                o.shade = float4(input.corner.xy, input.shadow.zw);
                o.screen = ComputeScreenPos(o.positionCS);
                // Fade: the thing's rectangle on screen (its anchor's left foot to its top right) against the character's; only a thing nearer the camera than the character.
                o.fade = 0;
                if (_PNLookFadeDepth.y > .5)
                {
                    float4 a = TransformWorldToHClip(anchor - float3(input.extra.z, 0, 0));
                    float4 b = TransformWorldToHClip(top);
                    float2 p0 = a.xy / a.w, p1 = b.xy / b.w;
                    p0.y *= _ProjectionParams.x; p1.y *= _ProjectionParams.x;   // a flipped projection (drawing into a texture) turns y over; the character's rectangle is not flipped
                    float2 lo = min(p0, p1), hi = max(p0, p1);
                    float depth = -TransformWorldToView(anchor).z;   // distance along the camera's forward, as the C# side measures the character
                    bool overlaps = lo.x < _PNLookFade.z && hi.x > _PNLookFade.x && lo.y < _PNLookFade.w && hi.y > _PNLookFade.y;
                    if (overlaps && depth < _PNLookFadeDepth.x - .05) o.fade = 1;
                }
                return o;
            }

            half4 frag(Varyings input) : SV_Target
            {
                #if !defined(_PN_LOOK_FLAT)
                if (_Shade > .5)
                {
                    float amount;
                    if (_Shade < 1.5)
                    {
                        // the picture's alpha, a little blurred (four taps 1.5 texels apart: inside the tile's gutter), cut softly; a little lighter toward the far end
                        float3 t = float3(_PNLookPageTexel * 1.5, -_PNLookPageTexel * 1.5, 0);
                        float a = PlaceablePixel(input.uv + t.xxz).a + PlaceablePixel(input.uv + t.yxz).a + PlaceablePixel(input.uv + t.xyz).a + PlaceablePixel(input.uv + t.yyz).a;
                        a *= .25;
                        float slope = max(fwidth(a), 1e-4);
                        amount = saturate((a - .5) / slope + .5) * (1 - .3 * input.shade.z);
                    }
                    else
                    {
                        float r = length(input.shade.xy);
                        amount = 1 - smoothstep(.35, 1, r);
                    }
                    amount *= input.shade.w;
                    if (amount <= .004) discard;
                    return half4(lerp(1, _PNShadeTint.rgb, amount), 1);
                }
                #endif
                if (_Ghost > 2.5)
                {
                    float crack = PlaceableCrack(input.shade.xy, input.shade.z, input.shade.w); if (crack <= .02) discard;
                    return half4(.08, .06, .1, crack * .85);
                }
                half4 colour = PlaceablePixel(input.uv);
                if (_Ghost > 1.5)
                {
                    if (colour.a <= .5) discard;
                    return half4(_GhostTint.rgb, 1);
                }
                // the hand's preview (PL5): the picture see-through, tinted (white = allowed, red = refused), no cut, no fade
                if (_Ghost > .5) { if (colour.a <= .02) discard; return half4(colour.rgb * _GhostTint.rgb, colour.a * _GhostTint.a); }
                #if defined(_PN_LOOK_FLAT)
                if (colour.a <= .01) discard;
                #else
                // a smoothed cut (PL4c2 follow-up): instead of a hard step at _Cutoff, the edge fades over about one screen pixel (the slope of the alpha on the screen). Two materials
                // on the same mesh: the core (soft = 1) is opaque and writes depth as before; the edge (0 < soft < 1) is drawn by the fringe material after the ground surface (which is in the
                // transparent queue), blended, without depth, so it mixes with the ground actually under it. Without it the cut traces the texels of a coarse picture in steps.
                float slope = max(fwidth(colour.a), 1e-4);
                float soft = saturate((colour.a - _Cutoff) / slope + .5);
                if (_Fringe > .5) { if (soft <= .02 || soft >= .98) discard; colour.a = soft; }
                else { clip(soft - .98); colour.a = 1; }
                #endif
                if (input.shade.z > .5) colour.rgb *= 1 - .78 * PlaceableCrack(input.shade.xy, input.shade.z, input.shade.w);
                if (input.fade > .5)
                {
                    // a dot grid: every other pixel on a 2 x 2 checker (half the picture shows, the character shows through the rest)
                    float2 pixel = floor(input.screen.xy / input.screen.w * _ScaledScreenParams.xy);
                    if (fmod(pixel.x + pixel.y, 2) < 1) discard;
                }
                return colour;
            }
            ENDHLSL
        }
    }
}
