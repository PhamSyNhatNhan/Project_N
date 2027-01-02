// The ink and the paper of the puppets on a solid 3D thing, worked out on the thing itself (no pass over the screen): what Kronii's clock (PN/VisualWorn) and a 3D body (PN/VisualModel) share. The marks are PNInkCore.hlsl's with the
// numbers of an ink (PNInkBake.ApplyLive); the contour is a dark hull pushed out of the same mesh by the shader that includes this. Include after Core.hlsl and the UnityPerMaterial buffer, which must hold PN_SOLID_INK_NUMBERS.
#ifndef PN_SOLID_INK
#define PN_SOLID_INK
static float3 gPaint; float4 PNInkSample(float2 uv) { return float4(gPaint, 1); }      // one flat paint: the marks find no edges in it, those are the hull's
#include "PNInkCore.hlsl"
static const float ArtPerMetre = 1630;
void PNSolidThin(float2 pixel, float shown) { if (shown < .999) clip(shown - frac(52.9829189*frac(dot(floor(pixel),float2(.06711056,.00583715)))) - .002); }
half4 PNSolidLine() { return half4(_OutlineColor.rgb * .6, 1); }
// How ragged a brush edge is at a place of the art, -.5 to .5.
float PNSolidEdge(float2 art) { return PNInkNoise(art / 24) - .5; }
// The two tones of the flat paint, the darker one away from the light; the border is that of a stroke.
float3 PNSolidTone(float3 normal, float edge, float from, float to) { float lit = dot(normalize(normal), normalize(float3(-.35,.75,-.55))); return lerp(float3(.50,.52,.70), 1, smoothstep(from,to,lit + edge*.16)); }
// The paper, the wash and the drawn marks over a paint. `art`: the place on the thing in art pixels, with its derivatives.
half4 PNSolidMarks(float3 paint, float2 art, float2 dx, float2 dy)
{
    gPaint = paint; float footprint = max(length(dx), length(dy));
    PNInkParams p; p.Paper = _PaperStrength; p.PaperScale = _PaperScale; p.Outline = 0; p.Sketch = 0; p.Drawn = _DrawnAmount; p.DryInk = 0; p.Hatch = _HatchStrength; p.HatchCoverage = _HatchCoverage; p.Pigment = _PigmentStrength; p.Wobble = 0; p.Loose = 0; p.DryFiber = _DryFiber;
    p.AaScale = 1; p.OutlineColor = _OutlineColor; p.Pattern = _HatchPattern; p.Shape = _HatchShape; p.PatternColour = _HatchColour.rgb; p.Cross = _HatchCross; p.Pressure = 0; p.PatternPixel = footprint;
    return half4(PNInkShade(art, dx * _InkScale, dy * _InkScale, art / _InkScale, footprint, 10, p).rgb, 1);
}
#endif
