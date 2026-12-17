// EN: The fragments of the "Ink" pass of Hidden/PN/PlaceableModelInk and of Hidden/PN/PlaceableModelInkRim (PL4c2 B): the marks inside the models (the 2D ink bake, PNInkCore.hlsl, per screen pixel over the
//     surface colour mask) and the contour around them (PN_INK_RIM), a thin line; both on the full-resolution masks.
// VI: Phần tô của hai lượt mực mô hình: nét trong lòng vật và đường viền mảnh quanh vật.
#ifndef PN_PLACEABLE_MODEL_INK_PASS
#define PN_PLACEABLE_MODEL_INK_PASS
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
TEXTURE2D(_PNModelReach); SAMPLER(sampler_linear_clamp);
#define PN_INK_ROWS 8
#define PN_INK_MAX 24            // PNPlaceableModelInk.MaxInks + 1
float4 _PNInkRows[PN_INK_MAX * PN_INK_ROWS];          // per ink i: rows 8i..8i+7 = (paper, paperScale, outline, sketch), (drawn, dryInk, hatch, hatchCoverage), (pigment, wobble, loose, dryFiber), (ink rgb, scale), the pattern's two vectors (PNInkBake.Preset), (pattern colour,
                                  // width of the contour in reference pixels: PNPlaceableModelInk.WidthOf, 0 = none), (second lines: direction, below; pressure)
float _PNModelInkPixels;          // screen pixels per reference pixel at eye depth 1
#ifdef PN_INK_RIM
float4 _PNModelLine;              // the widest of them, the width of the ordinary ink, the margin of the reach, eye depth of the camera's focus (PNPlaceableModelInk.shader declares it for its own passes)
#endif
float _PNInkReferenceScale;       // art pixels per screen pixel at the reference zoom (PNInkBake.ReferenceScale)
// the surface the bake marks: never empty (the edge marks are the contour pass's, and a hole at the silhouette or past the screen's edge would be inked as an edge); where the mask holds no
// model the pixel's own colour goes on
static float3 PNInkOwnColour;
float4 PNInkSample(float2 uv)
{
    float4 c = SAMPLE_TEXTURE2D_LOD(_PNModelMaskD, sampler_linear_clamp, uv, 0);
    return float4(c.a > .01 ? c.rgb / c.a : PNInkOwnColour, 1);
}
#include "../../../Visual/Resources/PNInkCore.hlsl"
PNInkParams InkOf(int ink, out float scale)
{
    ink *= PN_INK_ROWS; float4 r0 = _PNInkRows[ink], r1 = _PNInkRows[ink + 1], r2 = _PNInkRows[ink + 2], r3 = _PNInkRows[ink + 3];
    PNInkParams p;
    p.Paper = r0.x; p.PaperScale = r0.y; p.Outline = r0.z; p.Sketch = r0.w;
    p.Drawn = r1.x; p.DryInk = r1.y; p.Hatch = r1.z; p.HatchCoverage = r1.w;
    p.Pigment = r2.x; p.Wobble = r2.y; p.Loose = r2.z; p.DryFiber = r2.w;
    p.AaScale = .75; p.OutlineColor = float4(r3.rgb, 1); scale = r3.w;
    p.Pattern = _PNInkRows[ink + 4]; p.Shape = _PNInkRows[ink + 5]; p.PatternColour = _PNInkRows[ink + 6].rgb;
    p.Cross = _PNInkRows[ink + 7]; p.Pressure = p.Cross.w;
    return p;
}
// The contour of a model was always drawn by an uneven hand: an ink that says nothing about the pressure (0) keeps that, another number replaces it.
float HandOf(PNInkParams p) { return p.Pressure > 0 ? p.Pressure : 1; }
// an orthographic camera: depth buffer linear between the planes, and one scale at every depth (carried at depth 1, see InkPass)
float SceneEyeDepth(int2 pixel)
{
    float raw = LOAD_TEXTURE2D_X(_CameraDepthTexture, pixel).r;
    if (unity_OrthoParams.w < .5) return LinearEyeDepth(raw, _ZBufferParams);
    #if UNITY_REVERSED_Z
    raw = 1 - raw;
    #endif
    return lerp(_ProjectionParams.y, _ProjectionParams.z, raw);
}
float PixelsPerReference(float depth) { return unity_OrthoParams.w < .5 ? _PNModelInkPixels / max(depth, .01) : _PNModelInkPixels; }
int2 ClampPixel(int2 q) { return clamp(q, 0, int2(_PNModelMaskSize.xy) - 1); }
int InkIndex(half4 c) { return (int)round(c.x * 255); }
bool Dotted(half4 c, int2 pixel) { return c.y > .5 && fmod(pixel.x + pixel.y, 2) < 1; }   // the pictures' dot grid

// both passes blend One OneMinusSrcAlpha, so returning 0 draws nothing; a real branch and not `discard`, after which the card still runs the lookups below (2 to 3 ms on an empty screen)
#ifndef PN_INK_RIM
#include "PNPlaceableModelSolid.hlsl"
#define PN_CREASE_TAPS 8
static const float2 CreaseTaps[PN_CREASE_TAPS] = { float2(1, 0), float2(.707, .707), float2(0, 1), float2(-.707, .707), float2(-1, 0), float2(-.707, -.707), float2(0, -1), float2(.707, -.707) };
float3 FaceNormal(half4 c) { float2 n = c.zw * 2 - 1; return float3(n, sqrt(saturate(1 - dot(n, n)))); }
// The pixel q shows another face of the same thing than `centre` does: it points another way, or lies off the centre face's plane (a step, one part in front of another). Smooth round shapes
// change too little from pixel to pixel to count.
bool OtherFace(int2 q, float4 centre, float3 normal)
{
    q = ClampPixel(q); float4 a = LOAD_TEXTURE2D(_PNModelMaskA, q);
    if (abs(a.x - centre.x) > .5) return false;
    if (dot(FaceNormal(LOAD_TEXTURE2D(_PNModelMaskC, q)), normal) < .85) return true;
    return abs(dot(normal, float3((a.zw - centre.zw) / 1630, centre.y - a.y))) > .03;
}
// the line where two faces of one thing meet, thinner and lighter than the contour, drawn by the same unsteady hand
float CreaseCover(float2 at, float2 art, float thing, float pixelsPerReference, float scale, PNInkParams p)
{
    at += (float2(PNInkNoise(art / 17), PNInkNoise(art / 19 + 31)) - .5) * (p.Wobble * p.Drawn * 2 * pixelsPerReference * scale);
    int2 pixel = ClampPixel(int2(floor(at))); float4 centre = LOAD_TEXTURE2D(_PNModelMaskA, pixel);
    if (abs(centre.x - thing) > .5) return 0;
    float3 normal = FaceNormal(LOAD_TEXTURE2D(_PNModelMaskC, pixel));
    float wide = _PNModelSolid.z * .5 * pixelsPerReference * PNInkHand(art, HandOf(p), .6, 1.35), radius = max(.6, wide), cover = 0;
    [loop] for (int ring = 2; ring >= 0; ring--)
    {
        float r = max(.35, radius + (ring - 1) * .4); bool other = false;
        [unroll] for (int k = 0; k < PN_CREASE_TAPS; k++) other = other || OtherFace(int2(floor(at + CreaseTaps[k] * r)), centre, normal);
        [branch] if (!other) break;   // no other face within the widest ring: none within the smaller ones
        cover += 1;
    }
    return cover / 3 * saturate(wide / .6) * (1 - p.Sketch * PNInkNoise(art / 28)) * .85;   // far away the line thins out instead of filling the thing
}
half4 frag(Varyings input) : SV_Target
{
    float2 uv = input.texcoord; int2 pixel = int2(uv * _PNModelMaskSize.xy);
    half4 c = LOAD_TEXTURE2D(_PNModelMaskC, pixel); int ink = InkIndex(c);
    [branch] if (ink <= 0 || ink >= PN_INK_MAX || Dotted(c, pixel)) return 0;
    float4 here = LOAD_TEXTURE2D(_PNModelMaskA, pixel);
    float scene = SceneEyeDepth(pixel);
    [branch] if (scene < here.y - .05) return 0;   // something stands in front (a picture, a wall)
    float scale; PNInkParams p = InkOf(ink, scale);
    p.Outline = 0; p.Loose = 0;   // the edge marks are the contour pass's
    float pixelsPerReference = PixelsPerReference(here.y);         // screen pixels per reference pixel at this depth
    float2 dx = float2(pixelsPerReference * scale / _PNModelMaskSize.x, 0), dy = float2(0, pixelsPerReference * scale / _PNModelMaskSize.y);
    float footprint = _PNInkReferenceScale / pixelsPerReference;             // art pixels per screen pixel (6.17 at the reference zoom)
    PNInkOwnColour = LOAD_TEXTURE2D(_PNModelMaskD, pixel).rgb;
    p.PatternPixel = footprint; float4 marked = PNInkShade(uv, dx, dy, here.zw, footprint, 1, p);
    [branch] if (_PNModelSolid.z > 0)
        marked.rgb = lerp(marked.rgb, lerp(PNInkOwnColour * .35, p.OutlineColor.rgb, .7), CreaseCover(pixel + .5, here.zw, here.x, pixelsPerReference, scale, p));
    return half4(marked.rgb, 1);
}
#else
#define PN_LINE_TAPS 12
static const float2 LineTaps[PN_LINE_TAPS] = {
    float2(1, 0), float2(.866, .5), float2(.5, .866), float2(0, 1), float2(-.5, .866), float2(-.866, .5),
    float2(-1, 0), float2(-.866, -.5), float2(-.5, -.866), float2(0, -1), float2(.5, -.866), float2(.866, -.5) };
// how much the edge of the thing `owner` runs within `radius` pixels of `at`: a disc that meets both the thing and something behind it (the ground, a farther model) lies on the edge, so the
// line is centred on the silhouette and its wobble goes both ways (three rings .4 of a pixel apart, so the line is smoothed over one pixel)
float LineCover(float2 at, float radius, float4 owner)
{
    float cover = 0;
    float4 centre = LOAD_TEXTURE2D(_PNModelMaskA, ClampPixel(int2(floor(at)))); bool own = abs(centre.x - owner.x) < .5, behind = !own && (centre.x < .5 || centre.y > owner.y + .01);
    [unroll] for (int ring = 0; ring < 3; ring++)
    {
        float r = max(.3, radius + (ring - 1) * .4); bool inside = own, outside = behind;
        [unroll] for (int k = 0; k < PN_LINE_TAPS; k++)
        {
            float4 n = LOAD_TEXTURE2D(_PNModelMaskA, ClampPixel(int2(floor(at + LineTaps[k] * r))));
            if (abs(n.x - owner.x) < .5) inside = true; else if (n.x < .5 || n.y > owner.y + .01) outside = true;
        }
        cover += inside && outside ? 1 : 0;
    }
    return cover / 3;
}
// the raw depth of an eye depth, the opposite of SceneEyeDepth
float RawDepth(float eye)
{
    if (unity_OrthoParams.w < .5) return (1 / eye - _ZBufferParams.w) / _ZBufferParams.z;
    float raw = (eye - _ProjectionParams.y) / (_ProjectionParams.z - _ProjectionParams.y);
    #if UNITY_REVERSED_Z
    raw = 1 - raw;
    #endif
    return raw;
}
// nothing is drawn here; the return ends the work (a discard alone would still run the lookups below)
#define PN_NO_LINE { discard; return 0; }
half4 frag(RimVaryings input, out float depth : SV_Depth) : SV_Target
{
    depth = 0;
    float2 at = input.positionCS.xy, uv = at / _PNModelMaskSize.xy; int2 pixel = int2(at);
    // away from the inked models there is nothing to draw: the rest of the screen ends here
    [branch] if (LOAD_TEXTURE2D(_PNModelReach, min(int2(uv * _PNModelReachSize.xy), int2(_PNModelReachSize.xy) - 1)).r < .5) PN_NO_LINE
    float4 here = LOAD_TEXTURE2D(_PNModelMaskA, pixel);
    float selfDepth = here.x > .5 ? here.y : 1e9;   // any model (inked or not) hides the line of a model behind it
    float scene = SceneEyeDepth(pixel);
    // the line belongs to the nearest inked thing within reach, this pixel's own included; no edge within reach = no line
    // (the ground surface is not in the depth texture: beside a thing `scene` can be the far plane, so the focus bounds it, or a wide line is cut three pixels outside the thing)
    float reach = max(.75, _PNModelLine.x * .5 * PixelsPerReference(min(min(selfDepth, scene + .3), _PNModelLine.w))) * 2 + 1.5;
    bool inked = LOAD_TEXTURE2D(_PNModelMaskC, pixel).x > 0, edge = false;
    float4 owner = inked ? here : 0; int2 ownerAt = pixel; float ownerDepth = here.x > .5 ? here.y - .01 : 1e9;
    [unroll] for (int k = 0; k < PN_LINE_TAPS; k++)
    {
        int2 q = ClampPixel(int2(floor(at + LineTaps[k] * ((k & 1) == 0 ? reach : reach * .5))));
        float4 n = LOAD_TEXTURE2D(_PNModelMaskA, q);
        if (abs(n.x - here.x) < .5) continue;
        edge = true;
        if (n.x < .5 || n.y >= ownerDepth || LOAD_TEXTURE2D(_PNModelMaskC, q).x <= 0) continue;
        owner = n; ownerAt = q; ownerDepth = n.y;
    }
    [branch] if (!edge || owner.x < .5) PN_NO_LINE
    half4 c = LOAD_TEXTURE2D(_PNModelMaskC, ownerAt);
    [branch] if (Dotted(c, pixel)) PN_NO_LINE
    // hidden where something stands in front; the ground just in front of the thing's foot is nearer than the thing by a few centimetres, and the line is drawn over it there, as a
    // picture's drawn edge runs along its foot too (.3 m of slack)
    [branch] if (scene < owner.y - .3) PN_NO_LINE
    // and where the thing itself is hidden at the pixel the line is carried from: there the models' own depth is in the scene, so no slack is needed. Without this, something standing less
    // than the slack in front of the thing let its whole contour through.
    [branch] if (SceneEyeDepth(ownerAt) < owner.y - .05) PN_NO_LINE
    int ink = min(InkIndex(c), PN_INK_MAX - 1); float lineWidth = _PNInkRows[ink * PN_INK_ROWS + 6].w;
    [branch] if (lineWidth <= 0) PN_NO_LINE
    float scale; PNInkParams p = InkOf(ink, scale);
    float pixelsPerReference = PixelsPerReference(owner.y);
    float2 art = owner.zw + (at - ownerAt - .5) * (_PNInkReferenceScale / pixelsPerReference);   // carried from the owner's pixel: 1630 art pixels per metre
    // the hand: the line moves (the bake's wobble) and presses harder or lighter along its way
    float2 wobble = (float2(PNInkNoise(art / 17), PNInkNoise(art / 19 + 31)) - .5) * (p.Wobble * p.Drawn * 2 * pixelsPerReference * scale);
    float wide = lineWidth * .5 * pixelsPerReference, radius = max(.75, wide) * PNInkHand(art, HandOf(p), .75, 1.3);
    float alpha = LineCover(at + wobble, radius, owner) * (1 - p.Sketch * (.5 + PNInkNoise(art / 28) - .5));
    float faint = saturate(max(wide / .75, lineWidth / _PNModelLine.y));   // a line thinner than the ordinary one and than the thinnest drawn fades instead of stopping there
    // the broken second contour of the bake: the same edge drawn once more, shifted, in dashes
    float dash = smoothstep(.42, .62, PNInkNoise(art / 19 + 37)) * p.Loose * p.Drawn;
    [branch] if (dash > .01 && alpha < .99)
    {
        float2 shift = (float2(PNInkNoise(art / 83 + 13), PNInkNoise(art / 79 + 47)) - .5) * (4 * pixelsPerReference * scale);
        alpha = max(alpha, LineCover(at + wobble + shift, radius, owner) * dash);
    }
    alpha *= faint;
    [branch] if (alpha < .01) PN_NO_LINE
    // the line's body takes the thing's depth, its soft edge leaves the depth as it is; never farther than what is there (the ground at the foot)
    float there = LOAD_TEXTURE2D_X(_CameraDepthTexture, pixel).r, own = RawDepth(owner.y);
    #if UNITY_REVERSED_Z
    depth = alpha < .5 ? there : max(there, own);
    #else
    depth = alpha < .5 ? there : min(there, own);
    #endif
    half3 rgb = lerp(LOAD_TEXTURE2D(_PNModelMaskD, ownerAt).rgb * .35, p.OutlineColor.rgb, .8);   // the ink's colour with a little of the thing's own
    return half4(rgb * alpha, alpha);
}
#endif
#endif
