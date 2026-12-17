// NOTE: two passes, because the project has two renderers and a camera picks one: the default is the URP 2D Renderer (index 0, draws `Universal2D`) and the Hall's camera uses the
//       3D renderer (index 1, draws `UniversalForward`). A pass tagged for only one of them is silently not drawn by the other (an invisible puppet, no error).
// Visual actor: every part of one puppet is a quad of one mesh. Part colours (skin, eye, ...) and the part alpha live in the vertex colour; the effects that apply to the
// WHOLE actor travel in the second UV set so the shared material keeps batching: x = flash towards white (0..1), y = fade (alpha multiplier), z = grey,
// w = dissolve threshold per vertex (PNVisualActor.SetDissolve; > 1.5 = whole, no dissolve): the puppet breaks into noise pieces with a bright edge, top first.
// A glow (PNVisualGlow) travels per part in uv4..uv7, present only on actors that were asked to glow: uv4 = amount, spill, key tolerance, keyed; uv5 = key paint, bleed width;
// uv6 = light; uv7 = hot middle. Amount 0 (the normal case) costs one branch.
Shader "PN/VisualActor"
{
    Properties
    {
        _MainTex ("Atlas", 2D) = "white" {}
        _ShadeTex ("Pre-baked shade tiles", 2D) = "white" {}
        _PaperStrength ("Paper grain", Range(0, 0.3)) = 0.025
        _PaperScale ("Paper fibre scale (art pixels)", Range(1, 16)) = 3
        _OutlineWidth ("Cut edge (screen pixels)", Range(0, 2)) = 0.85
        _OutlineColor ("Cut edge ink", Color) = (0.16, 0.12, 0.20, 1)
        _SketchStrength ("Static ink irregularity", Range(0, 0.5)) = 0.12
        _DrawnAmount ("Drawn ink overlay", Range(0, 1)) = 0.7
        _DryInk ("Dry ink breaks", Range(0, 1)) = 0.35
        _HatchStrength ("Sparse pen hatching", Range(0, 1)) = 0.38
        _HatchCoverage ("Whole drawing hatch coverage", Range(0, 1)) = 1
        _PigmentStrength ("Uneven colour wash", Range(0, 0.6)) = 0.135
        _LineWobble ("Static line waviness (screen px)", Range(0, 1)) = 0.35
        _LooseOutline ("Broken offset sketch contour", Range(0, 0.7)) = 0.32
        _DryFiber ("Dry colour flecks", Range(0, 0.3)) = 0.12
        _ArtPerTexel ("Art pixels under one texel of the page (PNVisualPage)", Float) = 1
        _InkScale ("Stroke width multiplier (the ink's scale)", Float) = 1
        _OverlapShadow ("Overlap-only paper shadow", Range(0, 0.6)) = 0.34
        [NoScaleOffset] _PNInkPatterns ("Ink pattern pictures", 2DArray) = "" {}
        _HatchPattern ("Pattern: picture, direction, spacing", Vector) = (0, .8, .6, 30)
        _HatchShape ("Pattern: width, waver, one in N, wear", Vector) = (.018, .12, 3, 1)
        _HatchColour ("Pattern colour (linear)", Vector) = (0, 0, 0, 0)
        _HatchCross ("Pattern: second lines: direction, below", Vector) = (0, 0, 0, 0)
        _Pressure ("Uneven pressure of the hand", Range(0, 1)) = 0
        _OverlapOffset ("Overlap shadow (screen px)", Vector) = (2,-3.6,0,0)
        _OverlapSoftness ("Overlap shadow softness (screen px)", Range(0,2)) = 0.8
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
        float4 _MainTex_TexelSize;
        TEXTURE2D(_ShadeTex); SAMPLER(sampler_ShadeTex); float4 _ShadeTex_TexelSize;
        CBUFFER_START(UnityPerMaterial)
        float _PaperStrength, _PaperScale, _OutlineWidth, _SketchStrength, _InkScale, _ArtPerTexel;
        float _DrawnAmount, _DryInk, _HatchStrength, _PigmentStrength, _LineWobble, _HatchCoverage;
        float _LooseOutline, _DryFiber, _Pressure;
        float _OverlapShadow,_OverlapSoftness;float4 _OverlapOffset;
        float4 _OutlineColor, _HatchPattern, _HatchShape, _HatchColour, _HatchCross;
        CBUFFER_END
        // A block of its own (10 KB; the least a card must take is 16): as loose uniforms they were 640 vectors, and a phone on OpenGL ES may allow only 224.
        CBUFFER_START(PNPaperCasters)
        float4 _PaperCasterA[128],_PaperCasterB[128],_PaperCasterC[128],_PaperCasterBounds[128],_PaperCasterMeta[128];
        float _PaperCasterCount;
        CBUFFER_END
        struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; float4 effect : TEXCOORD1; float4 bounds : TEXCOORD2; float4 layer : TEXCOORD3; half4 color : COLOR; float4 glow : TEXCOORD4; float4 glowKey : TEXCOORD5; float4 glowColor : TEXCOORD6; float4 glowCore : TEXCOORD7; };
        struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float4 effect : TEXCOORD1; float4 bounds : TEXCOORD2; float3 layer : TEXCOORD3;float2 localXY:TEXCOORD4; half4 color : COLOR; float4 glow : TEXCOORD5; half4 glowKey : TEXCOORD6; half4 glowColor : TEXCOORD7; half4 glowCore : TEXCOORD8; };
        Varyings vert(Attributes input)
        {
            Varyings output;
            output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
            output.uv = input.uv; output.effect = input.effect; output.color = input.color; output.bounds = input.bounds;
            output.layer=input.layer.xyz;output.localXY=input.positionOS.xy;
            // A mesh without the glow channels does not read as 0 here: the card gets the channel before them (uv3). uv3.w says whether they are there.
            output.glow = input.layer.w > .5 ? input.glow : 0; output.glowKey = input.glowKey; output.glowColor = input.glowColor; output.glowCore = input.glowCore;
#if !defined(UNITY_COLORSPACE_GAMMA)
            half3 c = input.color.rgb; output.color.rgb = c * (c * (c * 0.305306011 + 0.682171111) + 0.012522878);   // sRGB -> linear: part colours are authored as sRGB hex (#ffeddb), the framebuffer is linear
#endif
            return output;
        }
        // The marks themselves are the shared ones (PNInkCore.hlsl): the live look and a baked page come from the same arithmetic, anchored to the picture, not to its place on the page.
        // PNInkSample reads the part being drawn: its own tint first, so the marks see the colour on the screen.
        half4 samplePart(float2 uv, float4 bounds);
        static float4 gBounds; static float3 gTint;
        float4 PNInkSample(float2 uv) { float4 c = samplePart(uv, gBounds); return float4(c.rgb * gTint, c.a); }
        #include "PNInkCore.hlsl"
        // Dissolve (Docs/EnemyEntranceExitPlan.md 3.7, star dust / a star becoming a body): a fragment stays while its noise is under the vertex threshold (w);
        // the threshold falls with height on the CPU side, so the top goes first and the feet last (and come back first). Pieces near the border glow.
        static const half3 DissolveEdge = half3(.74, .82, 1);
        half dissolveKeep(float threshold, float2 xy, out half edge)
        {
            edge = 0;
            if (threshold > 1.5) return 1;
            float n = .55 * (PNInkNoise(xy * 26) * .7 + PNInkNoise(xy * 71 + 7) * .3);
            half keep = step(n, threshold);
            edge = keep * (1 - smoothstep(0, .07, threshold - n));
            return keep;
        }
        // Sample only this sprite. Expanded gutters must never borrow another atlas tile.
        // gShaded: this fragment's part is drawn from its pre-baked shaded copy (layer.y), so the LIVE ink path reads the shade tiles instead of the atlas (set once per fragment in fragDynamic).
        static float gShaded;
        half4 samplePart(float2 uv, float4 bounds)
        {
            float4 texel4 = gShaded > .5 ? _ShadeTex_TexelSize : _MainTex_TexelSize;
            float2 lo = bounds.xy + texel4.xy * .5;
            float2 hi = bounds.zw - texel4.xy * .5;
            half4 c = gShaded > .5 ? SAMPLE_TEXTURE2D(_ShadeTex, sampler_ShadeTex, clamp(uv, lo, hi)) : SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, clamp(uv, lo, hi));   // with the derivatives: the top quality levels force anisotropic filtering
            c.a *= step(bounds.x, uv.x) * step(bounds.y, uv.y) * step(uv.x, bounds.z) * step(uv.y, bounds.w);
            return c;
        }
        // The same as samplePart, on the pre-baked shade tiles (layer.y = 1 marks a vertex whose uv points into them).
        half4 sampleShade(float2 uv, float4 bounds)
        {
            float2 lo = bounds.xy + _ShadeTex_TexelSize.xy * .5, hi = bounds.zw - _ShadeTex_TexelSize.xy * .5;
            half4 c = SAMPLE_TEXTURE2D(_ShadeTex, sampler_ShadeTex, clamp(uv, lo, hi));
            c.a *= step(bounds.x, uv.x) * step(bounds.y, uv.y) * step(uv.x, bounds.z) * step(uv.y, bounds.w);
            return c;
        }
        // The mip level for lookups that have no derivatives of their own (shadow casters): the one this fragment's own picture has. Parts are drawn at about one scale.
        static float gLod; static float2 gPixel;      // gPixel: the size of one screen pixel in uv
        void findLod(Varyings input)
        {
            float4 size = input.layer.y > .5 ? _ShadeTex_TexelSize : _MainTex_TexelSize; float2 dx = ddx(input.uv) * size.zw, dy = ddy(input.uv) * size.zw;
            gLod = .5 * log2(max(max(dot(dx, dx), dot(dy, dy)), 1)); gPixel = float2(length(float2(dx.x, dy.x)), length(float2(dx.y, dy.y))) * size.xy;
        }
        float paperCasterAlpha(float2 uv,float4 bounds)
        {
            float2 lo=bounds.xy+_MainTex_TexelSize.xy*.5,hi=bounds.zw-_MainTex_TexelSize.xy*.5;
            float alpha=SAMPLE_TEXTURE2D_LOD(_MainTex,sampler_MainTex,clamp(uv,lo,hi),gLod).a;
            return alpha*step(bounds.x,uv.x)*step(bounds.y,uv.y)*step(uv.x,bounds.z)*step(uv.y,bounds.w);
        }
        float paperOverlap(float2 queryXY,float2 px,float2 py,float receiverLayer)
        {
            float coverage=0;
            [loop]for(int k=0;k<(int)_PaperCasterCount;k++)
            {
                if(_PaperCasterMeta[k].x<=receiverLayer||_PaperCasterMeta[k].y<=0)continue;
                float4 a=_PaperCasterA[k],b=_PaperCasterB[k],c=_PaperCasterC[k];
                float2 e=b.xy-a.xy,f=c.xy-a.xy,q=queryXY-a.xy;
                float det=e.x*f.y-e.y*f.x;if(abs(det)<1e-12)continue;
                float u=(q.x*f.y-q.y*f.x)/det,v=(e.x*q.y-e.y*q.x)/det;
                if(u<0||v<0||u+v>1)continue;
                float2 uv=a.zw+u*(b.zw-a.zw)+v*(c.zw-a.zw);
                float2 soft=(px+py)*_OverlapSoftness;
                float du=(soft.x*f.y-soft.y*f.x)/det,dv=(e.x*soft.y-e.y*soft.x)/det;
                float2 uvSoft=du*(b.zw-a.zw)+dv*(c.zw-a.zw);
                float alpha=paperCasterAlpha(uv,_PaperCasterBounds[k])*.5;
                alpha+=paperCasterAlpha(uv+uvSoft,_PaperCasterBounds[k])*.25;
                alpha+=paperCasterAlpha(uv-uvSoft,_PaperCasterBounds[k])*.25;
                coverage=max(coverage,alpha*_PaperCasterMeta[k].y);
                if(coverage>.999)break;
            }
            return coverage;
        }
        // How much a paint takes the glow: never the black ink; with a key, only paint of that hue (brightness does not matter, so shades of it follow).
        half glowKeyed(half3 paint, Varyings input)
        {
            half high = max(paint.r, max(paint.g, paint.b));
            half takes = smoothstep(.006, .03, high);
            if (input.glow.w > .5)
            {
                half3 key = input.glowKey.rgb;
                half away = distance(paint / max(high, .001), key / max(max(key.r, max(key.g, key.b)), .001));
                takes *= 1 - smoothstep(input.glow.z * .7, input.glow.z * 1.3, away);
            }
            return takes;
        }
        half tapGlow(float2 uv, bool shadedTile, Varyings input)
        {
            float4 size = shadedTile ? _ShadeTex_TexelSize : _MainTex_TexelSize;
            float2 at = clamp(uv, input.bounds.xy + size.xy * .5, input.bounds.zw - size.xy * .5);
            half4 c = shadedTile ? SAMPLE_TEXTURE2D_LOD(_ShadeTex, sampler_ShadeTex, at, 0) : SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, at, 0);      // the sharpest level: in a smaller one the ink lines are mixed with paint and would take the glow
            return glowKeyed(c.rgb * input.color.rgb, input) * c.a;
        }
        half bright(float2 uv, bool shadedTile, Varyings input)
        {
            float4 size = shadedTile ? _ShadeTex_TexelSize : _MainTex_TexelSize;
            float2 at = clamp(uv, input.bounds.xy + size.xy * .5, input.bounds.zw - size.xy * .5);
            half4 c = shadedTile ? SAMPLE_TEXTURE2D_LOD(_ShadeTex, sampler_ShadeTex, at, 0) : SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, at, 0);
            return max(c.r, max(c.g, c.b)) * c.a;
        }
        half3 paintGlow(half3 rgb, Varyings input)
        {
            [branch] if (input.glow.x > 0)
            {
                bool shadedTile = input.layer.y > .5;
                float2 texel = (shadedTile ? _ShadeTex_TexelSize.xy : _MainTex_TexelSize.xy) / _ArtPerTexel;      // one art pixel: the widths below count in those
                half close = 0, wide = 0;
                [unroll] for (int k = 0; k < 8; k++)
                {
                    float2 way; sincos(k * .785398, way.y, way.x);
                    close += tapGlow(input.uv + way * texel * 11, shadedTile, input);
                    wide += tapGlow(input.uv + way * texel * 26, shadedTile, input);
                }
                close /= 8; wide /= 8;
                // The rings above shape the hot middle; the bleed has its own width, sampled again only when it differs.
                half bleedClose = close, bleedWide = wide;
                [branch] if (abs(input.glowKey.w - 1) > .01)
                {
                    bleedClose = 0; bleedWide = 0;
                    [unroll] for (int k = 0; k < 8; k++)
                    {
                        float2 way; sincos(k * .785398, way.y, way.x);
                        bleedClose += tapGlow(input.uv + way * texel * (11 * input.glowKey.w), shadedTile, input);
                        bleedWide += tapGlow(input.uv + way * texel * (26 * input.glowKey.w), shadedTile, input);
                    }
                    bleedClose /= 8; bleedWide /= 8;
                }
                // This pixel's own paint, asked at four places of the sharpest level for the same reason. Seen from afar: the share of the pixel that is paint; close up: only where all four are.
                float2 spread = max(gPixel * .25, texel * _ArtPerTexel * .6);
                half4 four = half4(tapGlow(input.uv + spread, shadedTile, input), tapGlow(input.uv - spread, shadedTile, input),
                    tapGlow(input.uv + spread * float2(1, -1), shadedTile, input), tapGlow(input.uv + spread * float2(-1, 1), shadedTile, input));
                half own = lerp(min(min(four.x, four.y), min(four.z, four.w)), dot(four, .25), saturate(gLod));
                // A quarter page (phones): an ink line is about one texel wide and no longer black there, so a spot much darker than what is right beside it counts as ink too.
                [branch] if (_ArtPerTexel > 3)
                {
                    float2 step2 = texel * _ArtPerTexel * 2;
                    half beside = max(max(bright(input.uv + float2(step2.x, 0), shadedTile, input), bright(input.uv - float2(step2.x, 0), shadedTile, input)),
                        max(bright(input.uv + float2(0, step2.y), shadedTile, input), bright(input.uv - float2(0, step2.y), shadedTile, input)));
                    own *= smoothstep(.15, .5, bright(input.uv, shadedTile, input) / max(beside, .01));
                }
                // The lit paint itself: hotter the further it is from its own edge.
                half3 lit = lerp(input.glowColor.rgb, input.glowCore.rgb, smoothstep(.40, .95, (close + wide) * .5));
                rgb = lerp(rgb, lit, own * input.glow.x);
                // The bleed: only onto light paint, so the ink lines stay dark.
                half lum = dot(rgb, half3(.2126, .7152, .0722));
                half halo = saturate((bleedClose * .65 + bleedWide * .55) * 2) * (1 - own) * smoothstep(.08, .35, lum);
                rgb = lerp(rgb, lerp(input.glowColor.rgb, input.glowCore.rgb, .3), halo * input.glow.y * input.glow.x * .8);
            }
            return rgb;
        }
        half4 fragDynamic(Varyings input)
        {
            gShaded = input.layer.y > .5 ? 1 : 0; gBounds = input.bounds; gTint = input.color.rgb;
            float4 size = gShaded > .5 ? _ShadeTex_TexelSize : _MainTex_TexelSize;
            // Derivatives keep the strokes in screen pixels; the patterns are counted from the corner of this part's tile, so they sit where a baked page has them.
            float2 dx = ddx(input.uv), dy = ddy(input.uv);
            PNInkParams p;
            p.Paper = _PaperStrength; p.PaperScale = _PaperScale; p.Outline = _OutlineWidth; p.Sketch = _SketchStrength; p.Drawn = _DrawnAmount; p.DryInk = _DryInk;
            p.Hatch = _HatchStrength; p.HatchCoverage = _HatchCoverage; p.Pigment = _PigmentStrength; p.Wobble = _LineWobble; p.Loose = _LooseOutline; p.DryFiber = _DryFiber;
            p.AaScale = 1; p.OutlineColor = _OutlineColor; p.Pattern = _HatchPattern; p.Shape = _HatchShape; p.PatternColour = _HatchColour.rgb; p.Cross = _HatchCross; p.Pressure = _Pressure;
            [branch] if (input.layer.z != 0) { float2 turn; sincos(input.layer.z, turn.y, turn.x); p.Pattern.yz = PNInkTurn(p.Pattern.yz, turn); p.Cross.xy = PNInkTurn(p.Cross.xy, turn); }      // the part's own angle (PNVisualPartDefinition.InkAngle); a baked page has it in the picture
            p.PatternPixel = max(length(dx * size.zw), length(dy * size.zw)) * _ArtPerTexel;
            half4 inked = PNInkShade(input.uv, dx * _InkScale, dy * _InkScale, (input.uv - input.bounds.xy) * size.zw * _ArtPerTexel / _InkScale,
                max(length(dx * size.zw), length(dy * size.zw)) * _ArtPerTexel, size.xy * 10 / _ArtPerTexel, p);
            half3 rgb = inked.rgb;
            if (_OverlapShadow > 0 && inked.a > .001)
            {
                float2 px = ddx(input.localXY), py = ddy(input.localXY);
                float2 queryXY = input.localXY - px * _OverlapOffset.x - py * _OverlapOffset.y;
                float overlap = paperOverlap(queryXY, px, py, input.layer.x);
                rgb = lerp(rgb, rgb * half3(.48, .43, .58), overlap * _OverlapShadow);
            }
            rgb = paintGlow(rgb, input);
            rgb = lerp(rgb, dot(rgb, half3(.299, .587, .114)).xxx, saturate(input.effect.z));   // grey: a lifeless puppet (entrance, Lorica break, death)
            rgb = lerp(rgb, half3(1, 1, 1), saturate(input.effect.x));
            half border; half keep = dissolveKeep(input.effect.w, input.localXY, border);
            rgb = lerp(rgb, DissolveEdge, border);
            return half4(rgb, inked.a * input.color.a * saturate(input.effect.y) * keep);
        }
        // PN_BAKED: the page was baked with the ink marks (PNInkBake), so only what must stay dynamic is done here: part tint, overlap shadow, flash and fade.
        half4 frag(Varyings input) : SV_Target
        {
            findLod(input);
#if defined(PN_BAKED)
            half4 texel = input.layer.y > .5 ? sampleShade(input.uv, input.bounds) : samplePart(input.uv, input.bounds);
            half3 rgb = texel.rgb * input.color.rgb;
            if (_OverlapShadow > 0 && texel.a > .001)
            {
                float2 px = ddx(input.localXY), py = ddy(input.localXY);
                float2 queryXY = input.localXY - px * _OverlapOffset.x - py * _OverlapOffset.y;
                float overlap = paperOverlap(queryXY, px, py, input.layer.x);
                rgb = lerp(rgb, rgb * half3(.48,.43,.58), overlap * _OverlapShadow);
            }
            rgb = paintGlow(rgb, input);
            rgb = lerp(rgb, dot(rgb, half3(.299, .587, .114)).xxx, saturate(input.effect.z));
            rgb = lerp(rgb, half3(1, 1, 1), saturate(input.effect.x));
            half border; half keep = dissolveKeep(input.effect.w, input.localXY, border);
            rgb = lerp(rgb, DissolveEdge, border);
            return half4(rgb, texel.a * input.color.a * saturate(input.effect.y) * keep);
#else
            return fragDynamic(input);
#endif
        }
        ENDHLSL
        Pass
        {
            Name "VisualActor2D"
            Tags { "LightMode"="Universal2D" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_local_fragment _ PN_BAKED
            ENDHLSL
        }
        Pass
        {
            Name "VisualActor3D"
            Tags { "LightMode"="UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_local_fragment _ PN_BAKED
            ENDHLSL
        }
        Pass
        {
            Name "LoricaSnapshot"
            Tags { "LightMode"="PNLoricaSnapshot" }
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            ZTest Always
            Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_local_fragment _ PN_BAKED
            ENDHLSL
        }
    }
}
