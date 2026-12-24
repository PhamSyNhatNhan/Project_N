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
    // the pattern of the hatching (PNInkBake.Preset): (0 = lines, else 1 + layer of the picture; direction x, y; art pixels per mark), (half width, waver, one in N on bright paint, wear), colour
    float4 Pattern, Shape; float3 PatternColour;
    float4 Cross;        // a second layer of lines: direction x, y, the brightness it starts under (0 = none)
    float Pressure;      // how unevenly the hand presses along the contour (0 = not at all)
    float PatternPixel;   // art pixels per pixel of what is drawn into (`footprint` of a bake is that of the game's screen): which mip of a pattern picture is read
};
Texture2DArray _PNInkPatterns; SamplerState sampler_PNInkPatterns;   // PNInkPatternImages: 256 x 256, red = ink on dark paint, green = on bright paint

float PNInkHash(float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }
// The same from whole-number arithmetic, as random for a cell a hundred thousand cells away as for the first one.
float PNInkCell(float2 cell) { uint2 q = uint2(int2(cell)) * uint2(1597334673u, 3812015801u); uint n = (q.x ^ q.y) * 1597334673u; return float(n >> 8) / 16777216.0; }
// Which of the two: on a phone the first one draws a regular grid instead of blotches (seen on an Adreno 740, Docs/PlaceablePagesPlan.md 11), and far from the origin of a world it runs out of digits and draws
// streaks (the ground a kilometre away, 17). So a phone always takes the second one, and so does an includer that says so: PN_INK_FAR, a number above .5 (the ground bake, _ArtOrigin.z). The rest of a PC's pictures
// (puppets, placeables, 3D models) keep the first one and so their marks; those lie elsewhere on a phone than on a PC.
float PNInkNoise(float2 p)
{
    float2 cell = floor(p), f = frac(p); f = f * f * (3 - 2 * f);
    float4 n;   // of the cell, the one beside it, the two above
#if defined(SHADER_API_MOBILE) || defined(SHADER_API_GLES3)
    n = float4(PNInkCell(cell), PNInkCell(cell + float2(1,0)), PNInkCell(cell + float2(0,1)), PNInkCell(cell + 1));
#elif defined(PN_INK_FAR)
    [branch] if (PN_INK_FAR > .5) n = float4(PNInkCell(cell), PNInkCell(cell + float2(1,0)), PNInkCell(cell + float2(0,1)), PNInkCell(cell + 1));
    else n = float4(PNInkHash(cell), PNInkHash(cell + float2(1,0)), PNInkHash(cell + float2(0,1)), PNInkHash(cell + 1));
#else
    n = float4(PNInkHash(cell), PNInkHash(cell + float2(1,0)), PNInkHash(cell + float2(0,1)), PNInkHash(cell + 1));
#endif
    return lerp(lerp(n.x, n.y, f.x), lerp(n.z, n.w, f.x), f.y);
}
float PNInkLum(float4 c) { return dot(c.rgb, float3(.2126, .7152, .0722)) * c.a; }

// How much ink the pattern puts at `art`: x on dark paint, y on bright paint.
float2 PNInkMarks(float2 art, float footprint, PNInkParams p)
{
    float along = (art.x * p.Pattern.y + art.y * p.Pattern.z) / p.Pattern.w;
    [branch] if (p.Pattern.x > .5)
    {
        float2 at = float2(along, (art.y * p.Pattern.y - art.x * p.Pattern.z) / p.Pattern.w);
        return _PNInkPatterns.SampleLevel(sampler_PNInkPatterns, float3(at, round(p.Pattern.x) - 1), max(0, log2(max(p.PatternPixel / p.Pattern.w * 256, 1e-4)))).rg;
    }
    float strokeCoord = along + p.Shape.y * PNInkNoise(art / 26);
    float dist = abs(frac(strokeCoord) - .5);
    float aa = max(footprint * (abs(p.Pattern.y) + abs(p.Pattern.z)) / p.Pattern.w * p.AaScale, .008);   // fwidth(strokeCoord): the dynamic shader softens the strokes by one screen pixel
    float stroke = 1 - smoothstep(p.Shape.x, p.Shape.x + aa, dist);
    return float2(stroke, stroke * (1 - step(.5, fmod(abs(floor(strokeCoord)), p.Shape.z))));
}

// The second layer of lines (kind lines only): the spacing, width and waver of the first, in its own direction.
float PNInkCross(float2 art, float footprint, PNInkParams p)
{
    float dist = abs(frac((art.x * p.Cross.x + art.y * p.Cross.y) / p.Pattern.w + p.Shape.y * PNInkNoise(art / 26 + 53)) - .5);
    float aa = max(footprint * (abs(p.Cross.x) + abs(p.Cross.y)) / p.Pattern.w * p.AaScale, .008);
    return 1 - smoothstep(p.Shape.x, p.Shape.x + aa, dist);
}
// How wide the hand draws a contour at `art`, against an even line: from `light` to `hard` times as wide. The contour of a picture is a third as wide as that of a 3D model, so the same hand (about a
// screen pixel between light and hard) is a larger share of it.
float PNInkHand(float2 art, float pressure, float light, float hard) { return lerp(1, lerp(light, hard, PNInkNoise(art / 60 + 5)), pressure); }
float2 PNInkTurn(float2 way, float2 turn) { return float2(way.x * turn.x - way.y * turn.y, way.x * turn.y + way.y * turn.x); }      // turn: cosine, sine

float4 PNInkShade(float2 uv, float2 dx, float2 dy, float2 art, float footprint, float2 maxStep, PNInkParams p)
{
    float2 wobble = float2(PNInkNoise(art / 17), PNInkNoise(art / 19 + 31)) - .5;
    float2 drawUv = uv + (dx * wobble.x + dy * wobble.y) * (p.Wobble * p.Drawn * 2);
    float4 texel = PNInkSample(drawUv);
    float hand = p.Outline * PNInkHand(art, p.Pressure, .4, 2.2);
    float2 ex = clamp(dx * hand, -maxStep, maxStep), ey = clamp(dy * hand, -maxStep, maxStep);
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
        float2 marks = PNInkMarks(art, footprint, p);
        [branch] if (p.Cross.z > 0) marks = max(marks, PNInkCross(art, footprint, p) * (1 - smoothstep(p.Cross.z * .5, p.Cross.z, lum)));
        float broken = lerp(1, smoothstep(.23, .42, PNInkNoise(art / 12 + 3)), p.Shape.w);
        float brightness = smoothstep(.18, .82, lum);
        float allTonal = lerp(.95, .30, brightness) * smoothstep(.008, .035, lum);
        float allPatch = .35 + .65 * patch;
        float minNeighbour = min(min(dot(n0.rgb, float3(.2126,.7152,.0722)), dot(n1.rgb, float3(.2126,.7152,.0722))), min(dot(n2.rgb, float3(.2126,.7152,.0722)), dot(n3.rgb, float3(.2126,.7152,.0722))));
        float nearFineInk = brightness * (1 - smoothstep(.025, .08, minNeighbour));
        float allHatch = allTonal * allPatch * lerp(marks.x, marks.y, brightness) * (1 - nearFineInk * .85);
        float hatch = lerp(tonal * patch * marks.x, allHatch, p.HatchCoverage);
        rgb *= 1 - hatch * broken * p.Hatch * p.Drawn * (1 - p.PatternColour);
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
