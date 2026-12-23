// How a shader finds a tile of a placeable picture (PNPlaceableLooks; Docs/PlaceablePagesPlan.md 4.3): the pages are one texture array, the table has one texel per tile number: xy = where the tile's bottom
// left pixel lies in its page, z = how far one of its baked pixels goes there, w = the page (below 0: see-through or not loaded). Bound for every shader at once (globals).
#ifndef PN_PLACEABLE_PAGES_INCLUDED
#define PN_PLACEABLE_PAGES_INCLUDED
TEXTURE2D_ARRAY(_PNLookPages); SAMPLER(sampler_PNLookPages);
Texture2D<float4> _PNLookTable;
float _PNLookPageTexel;   // one texel of a page, as a share of it

// Vertex stage. `pixel`: baked pixels from the tile's bottom left. False: there is nothing to draw, put the vertex outside the screen. uv.z is the page.
bool PlaceableTile(float number, float2 pixel, out float3 uv)
{
    uint n = uint(number + .5); float4 row = _PNLookTable.Load(int3(n % 256u, n / 256u, 0));
    uv = float3(row.xy + pixel * row.z, max(row.w, 0)); return row.w >= 0;
}
half4 PlaceablePixel(float3 uv) { return SAMPLE_TEXTURE2D_ARRAY(_PNLookPages, sampler_PNLookPages, uv.xy, uv.z); }
#endif
