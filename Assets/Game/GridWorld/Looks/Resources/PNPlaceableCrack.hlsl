// The cracks of a half worked thing (Docs/ToolWorkPlan.md 5, TW3), one pattern for pictures, 3D models and the card over a thing that has no picture yet. Drawn by numbers, a stand-in for art.
// `p`: metres in the picture plane from the thing's foot; `stage`: 0 (none) to 3 (PNWorkShare.Crack); `seed`: differs per thing. Returns how dark the crack is here, 0 to 1.
#ifndef PN_PLACEABLE_CRACK_INCLUDED
#define PN_PLACEABLE_CRACK_INCLUDED
float2 CrackHash(float2 p)
{
    float3 q = frac(float3(p.xyx) * float3(.1031, .1030, .0973)); q += dot(q, q.yzx + 33.33);
    return frac((q.xx + q.yz) * q.zy);
}
// The borders of a cell pattern are the lines; more cells open with every stage, and the lines get a little wider.
float CrackLines(float2 p, float width)
{
    float2 cell = floor(p), f = p - cell; float first = 8, second = 8; float2 owner = 0;
    for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
    {
        float2 o = float2(x, y), at = o + CrackHash(cell + o) * .9 - f; float d = dot(at, at);
        if (d < first) { second = first; first = d; owner = cell + o; } else if (d < second) second = d;
    }
    return 1 - smoothstep(width * .45, width, sqrt(second) - sqrt(first));
}
float PlaceableCrack(float2 p, float stage, float seed)
{
    if (stage < .5) return 0;
    float2 q = p * 3.2 + seed * float2(17.13, 5.71);
    q += (CrackHash(floor(q * 3)) - .5) * .12;                       // a slightly broken line instead of a ruled one
    float open = stage < 1.5 ? .42 : stage < 2.5 ? .68 : 1;          // how much of the thing has cracks at all
    float2 part = p * 1.6 + seed * float2(3.7, 9.1), c = floor(part), f = part - c; f = f * f * (3 - 2 * f);
    float here = lerp(lerp(CrackHash(c).x, CrackHash(c + float2(1, 0)).x, f.x), lerp(CrackHash(c + float2(0, 1)).x, CrackHash(c + 1).x, f.x), f.y);
    float mask = smoothstep(here - .06, here + .06, open * 1.1 - .05);
    float lines = CrackLines(q, .05 + .022 * stage);
    if (stage > 2.5) lines = max(lines, CrackLines(q * 1.9 + 7.3, .09) * .8);
    return lines * mask;
}
#endif
