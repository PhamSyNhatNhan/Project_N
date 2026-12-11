// The ink-on-paper marks fixed to an image (grain, wash, dry ink, hatching, ghost trace, broken second contour, cut-edge ink), shared by:
//   - Hidden/PN/VisualInkBake (PNInkBake.shader): baked once into puppet atlases, ground layers and placeable pictures, in texture space;
//   - Hidden/PN/PlaceableModelInk: every frame on the screen for 3D placed things (Docs/PlaceablePlan.md 3.16b, PL4c2 B), over a coarse "picture" of the models built from screen masks,
//     so a model and a picture of the same ink come from the same arithmetic.
// The includer defines `float4 PNInkSample(float2 uv)` (straight colour + alpha of the image, transparent outside) BEFORE including this file.
// Units: `uv` is the position in the sampled image; `dx`/`dy` are one reference screen pixel in uv; `art` is the art-pixel position (1630 per metre on a puppet) that anchors every
// pattern; `footprint` is art pixels per output pixel; `maxStep` caps the outline/loose lookups (10 texels of the image).
#ifndef PN_INK_CORE_INCLUDED
#define PN_INK_CORE_INCLUDED

struct PNInkParams
{
    float Paper, PaperScale, Outline, Sketch, Drawn, DryInk, Hatch, HatchCoverage, Pigment, Wobble, Loose, DryFiber, AaScale;
    float4 OutlineColor;
};

float PNInkHash(float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }
float PNInkNoise(float2 p)
{
    float2 cell = floor(p), f = frac(p); f = f * f * (3 - 2 * f);
    return lerp(lerp(PNInkHash(cell), PNInkHash(cell + float2(1,0)), f.x), lerp(PNInkHash(cell + float2(0,1)), PNInkHash(cell + 1), f.x), f.y);
}
float PNInkLum(float4 c) { return dot(c.rgb, float3(.2126, .7152, .0722)) * c.a; }

float4 PNInkShade(float2 uv, float2 dx, float2 dy, float2 art, float footprint, float2 maxStep, PNInkParams p)
{
    float2 wobble = float2(PNInkNoise(art / 17), PNInkNoise(art / 19 + 31)) - .5;
    float2 drawUv = uv + (dx * wobble.x + dy * wobble.y) * (p.Wobble * p.Drawn * 2);
    float4 texel = PNInkSample(drawUv);
    float2 ex = clamp(dx * p.Outline, -maxStep, maxStep), ey = clamp(dy * p.Outline, -maxStep, maxStep);
    float edge = 0;
    if (p.Outline > 0)
        edge = max(max(PNInkSample(drawUv + ex).a, PNInkSample(drawUv - ex).a), max(PNInkSample(drawUv + ey).a, PNInkSample(drawUv - ey).a));
    float fibreScale = max(1, p.PaperScale);
    float fine = (PNInkNoise(art / fibreScale) - .5) / (1 + footprint / fibreScale);
    float broad = PNInkNoise(art / 28) - .5;
    float3 rgb = texel.rgb;
    rgb *= 1 + p.Paper * (fine * 1.4 + broad * .6);
    if (p.Drawn > 0)
    {
        float lum = dot(rgb, float3(.2126, .7152, .0722));
        float4 n0 = PNInkSample(drawUv + dx * 1.6), n1 = PNInkSample(drawUv - dx * 1.6), n2 = PNInkSample(drawUv + dy * 1.6), n3 = PNInkSample(drawUv - dy * 1.6);
        float neighbour = max(max(PNInkLum(n0), PNInkLum(n1)), max(PNInkLum(n2), PNInkLum(n3)));
        float narrowInk = saturate((neighbour - lum) * 5) * (1 - smoothstep(.035, .13, lum));
        float wear = smoothstep(.52, .78, PNInkNoise(art / 4.5 + 71));
        rgb = lerp(rgb, float3(.18, .145, .12), narrowInk * wear * p.DryInk * p.Drawn * .7);
        float wash = PNInkNoise(art / 42 + 11) - .5;
        rgb *= 1 + wash * p.Pigment * p.Drawn;
        float tonal = smoothstep(.025, .07, lum) * (1 - smoothstep(.18, .45, lum));
        float patch = smoothstep(.43, .65, PNInkNoise(art / 95 + 19));
        float strokeCoord = (art.x * .8 + art.y * .6) / 30 + .12 * PNInkNoise(art / 26);
        float dist = abs(frac(strokeCoord) - .5);
        float aa = max(footprint * (.8 + .6) / 30 * p.AaScale, .008);   // fwidth(strokeCoord): the dynamic shader softens the strokes by one screen pixel
        float stroke = 1 - smoothstep(.018, .018 + aa, dist);
        float broken = smoothstep(.23, .42, PNInkNoise(art / 12 + 3));
        float brightness = smoothstep(.18, .82, lum);
        float oneInThree = 1 - step(.5, fmod(abs(floor(strokeCoord)), 3));
        float density = lerp(1, oneInThree, brightness);
        float allTonal = lerp(.95, .30, brightness) * smoothstep(.008, .035, lum);
        float allPatch = .35 + .65 * patch;
        float minNeighbour = min(min(dot(n0.rgb, float3(.2126,.7152,.0722)), dot(n1.rgb, float3(.2126,.7152,.0722))), min(dot(n2.rgb, float3(.2126,.7152,.0722)), dot(n3.rgb, float3(.2126,.7152,.0722))));
        float nearFineInk = brightness * (1 - smoothstep(.025, .08, minNeighbour));
        float allHatch = allTonal * allPatch * density * (1 - nearFineInk * .85);
        float hatch = lerp(tonal * patch, allHatch, p.HatchCoverage);
        rgb *= 1 - stroke * hatch * broken * p.Hatch * p.Drawn;
        float4 ghost = PNInkSample(drawUv + dx * .95 + dy * .55);
        float ghostLum = dot(ghost.rgb, float3(.2126, .7152, .0722));
        float trace = (1 - smoothstep(.025, .07, ghostLum)) * ghost.a * smoothstep(.08, .22, lum);
        rgb = lerp(rgb, p.OutlineColor.rgb, trace * .22 * p.Drawn);
        float flecks = smoothstep(.68, .85, PNInkNoise(float2(art.x * .3, art.y * 1.6) / 3.5 + 7));
        float paintOnly = smoothstep(.04, .12, lum) * (1 - smoothstep(.65, .95, lum));
        rgb = lerp(rgb, float3(.82, .79, .74), flecks * paintOnly * p.DryFiber * p.Drawn / (1 + footprint / 4));
    }
    float ink = saturate(edge - texel.a) * p.OutlineColor.a;
    ink *= 1 - p.Sketch * (.5 + broad);
    float faceAlpha = texel.a + ink * (1 - texel.a);
    float3 facePremul = rgb * texel.a + p.OutlineColor.rgb * ink * (1 - texel.a);
    float2 looseShift = clamp(dx * (PNInkNoise(art / 83 + 13) - .5) * 4 + dy * (PNInkNoise(art / 79 + 47) - .5) * 4, -maxStep, maxStep);
    float2 looseUv = drawUv + looseShift;
    float looseCentre = PNInkSample(looseUv).a;
    float looseEdge = max(max(PNInkSample(looseUv + dx * .55).a, PNInkSample(looseUv - dx * .55).a), max(PNInkSample(looseUv + dy * .55).a, PNInkSample(looseUv - dy * .55).a));
    float dash = smoothstep(.42, .62, PNInkNoise(art / 19 + 37));
    float loose = saturate(looseEdge - looseCentre) * dash * p.Loose * p.Drawn;
    float alpha = faceAlpha + loose * (1 - faceAlpha);
    float3 premul = facePremul + p.OutlineColor.rgb * loose * (1 - faceAlpha);
    return float4(alpha > .0001 ? premul / alpha : float3(0, 0, 0), alpha);
}
#endif
