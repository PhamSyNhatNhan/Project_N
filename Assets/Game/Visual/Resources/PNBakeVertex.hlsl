// The vertex stage of every pass that draws one picture into another (Graphics.Blit): PNInkBake, PNShadeBake, PNGroundBake. Include it after UnityCG.cginc.
// NOT Unity's own vert_img: its v2f_img carries `half2 uv`, which a phone really keeps in 16 bits. The place read is then off by a quarter of a texel in a picture 368 wide and by 3.5 texels in one
// 4112 wide (measured on an Adreno 740, Docs/PlaceablePagesPlan.md 11); a PC keeps 32 bits either way and never shows it.
#ifndef PN_BAKE_VERTEX_INCLUDED
#define PN_BAKE_VERTEX_INCLUDED
struct PNBakeVarying { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
PNBakeVarying PNBakeVertex(float4 vertex : POSITION, float2 uv : TEXCOORD0) { PNBakeVarying o; o.pos = UnityObjectToClipPos(vertex); o.uv = uv; return o; }
#endif
