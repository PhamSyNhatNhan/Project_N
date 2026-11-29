// EN: The shallow pool of Gura's tide (drawn by PNGuraTidePool): a see-through sheet of water on a flat disc, thin in the middle (the fight shows through) and deeper toward its edge, with slow
//     glints, two bright uneven rings on the radius turning against each other, small glowing points lying in it as a reflected night sky (with a little faint dust; a passing wave bends and breaks them), and up to 40 rings spreading from whatever disturbs it - each drawn as a raised wave (a lit side and a shaded side), not as an outline.
//     uv = metres from the centre on the floor (x, z). Everything arrives from the script: the shader keeps no time of its own.
// VI: Vung nuoc nong cua Burst Gura: mat nuoc trong, giua mong, mep dam, bot song vo o ria, va toi da 40 gon song noi khoi (mot ben sang, mot ben toi).
Shader "Project_N/VFX/GuraTidePool"
{
    Properties
    {
        [HideInInspector] _Age ("Age", Float) = 0
        [HideInInspector] _Radius ("Radius", Float) = 6
        [HideInInspector] _Fade ("Fade", Float) = 1
    }
    SubShader
    {
        // Under the water strands, the characters and the effects.
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-30" "RenderType"="Transparent" }
        Cull Off
        ZWrite Off
        Blend One OneMinusSrcAlpha

        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            #define MAX_RIPPLES 40
            #define MAX_WAKES 6

            CBUFFER_START(UnityPerMaterial)
            float _Age;
            float _Radius;
            float _Fade;
            CBUFFER_END
            // x, z: where (metres from the centre); z: seconds since it began; w: strength. Set per renderer.
            float4 _Ripples[MAX_RIPPLES];
            float _RippleCount;
            // A rush through the water: _WakeLines = from (x, z) to (x, z); _WakeStates = seconds since it was last pushed on, strength.
            float4 _WakeLines[MAX_WAKES];
            float4 _WakeStates[MAX_WAKES];
            float _WakeCount;

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                return output;
            }

            float Hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }

            float Noise(float2 p)
            {
                float2 i = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x), lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), f.x), f.y);
            }

            // One sheet of stars: at most one in each cell of `size` metres. x: its light; y: its soft halo.
            float2 Field(float2 p, float size, float share, float t, float seed)
            {
                float2 cell = floor(p / size);
                float h = Hash(cell + seed);
                if (h > share) return 0;
                float2 at = (cell + .22 + .56 * float2(Hash(cell + seed + 17.3), Hash(cell + seed + 41.7))) * size;
                float2 d = p - at;
                float far = length(d);
                float pace = Hash(cell + seed + 3.1);
                float twinkle = .35 + .65 * pow(.5 + .5 * sin(t * (1.1 + 2.2 * pace) + pace * 37.0), 2.0);
                float big = .7 + .55 * Hash(cell + seed + 9.9);
                // A small point of light with a soft glow round it: no outline, so it never reads as a bubble.
                float light_ = 1.0 - smoothstep(.01 * big, .032 * big, far);
                return float2(light_, exp(-far * far / (.0085 * big * big)) * (1.0 - smoothstep(size * .11, size * .22, far))) * twinkle;
            }

            void Over(inout float3 colour, inout float alpha, float3 top, float cover)
            {
                colour = top * cover + colour * (1.0 - cover);
                alpha = cover + alpha * (1.0 - cover);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 p = input.uv;
                float t = _Age;
                float far = length(p);
                float angle = atan2(p.y, p.x);
                float2 around = float2(cos(angle), sin(angle));

                // The shore is two uneven rings turning against each other (25 and 18 degrees a second), one mostly two-lobed and one mostly three-lobed so they never lie on each other: they cross in a few places that run round. Whole harmonics only: no seam.
                float turn1 = angle - t * .44, turn2 = angle + t * .31;
                float ring1 = _Radius - .07 + .27 * (.78 * sin(turn1 * 2.0) + .22 * sin(turn1 * 3.0 + 1.7));
                float ring2 = _Radius - .07 + .27 * (.78 * sin(turn2 * 3.0 + 2.1) + .22 * sin(turn2 * 2.0 + .4));
                // A little life on each, and the water reaches whichever lies further out.
                ring1 += (Noise(around * 6.0 + t * .6) - .5) * .05;
                ring2 += (Noise(around * 6.0 - t * .7 + 11.0) - .5) * .05;
                float shore = max(ring1, ring2);
                float inside = 1.0 - smoothstep(shore - .03, shore + .03, far);
                // Past the shore only the glow of the rings remains.
                if (far > shore + .35) return half4(0, 0, 0, 0);

                // The rings: height-slope of every wave passing here.
                float2 slope = 0;
                float crest = 0, skin = 0;
                int count = min((int)_RippleCount, MAX_RIPPLES);
                for (int i = 0; i < count; i++)
                {
                    float4 r = _Ripples[i];
                    float2 d = p - r.xy;
                    float dist = length(d);
                    float life = .75 + .55 * r.w;
                    float p01 = r.z / life;
                    float reach = .08 + r.z * (1.05 + .5 * r.w) * (1.0 - .35 * p01);
                    float x = dist - reach;
                    float width = .055 + .04 * r.w + .05 * p01;
                    if (abs(x) > width * 2.6) continue;
                    float k = x / width;
                    float power = saturate(r.w) * (1.0 - p01) * (1.0 - p01);
                    float bell = exp(-k * k);
                    // One crest with a shallow trough on each side.
                    float rise = -2.0 * k * bell * 1.35;
                    // Never a whole clean circle: parts of each ring are strong, parts nearly gone.
                    float2 dir = d / max(dist, .001);
                    power *= .25 + 1.1 * smoothstep(.25, .75, Noise(dir * 1.7 + r.xy * 5.3 + r.w * 11.0));
                    slope += dir * rise * power;
                    crest += bell * power;
                    // The thin bright skin on the crest keeps it crisp.
                    skin += exp(-k * k * 4.0) * power;
                }

                int wakes = min((int)_WakeCount, MAX_WAKES);
                for (int i = 0; i < wakes; i++)
                {
                    float4 l = _WakeLines[i];
                    float2 along = l.zw - l.xy;
                    float len = max(length(along), .001);
                    float2 axis = along / len, side = float2(-axis.y, axis.x), d = p - l.xy;
                    float u = dot(d, axis) / len, v = dot(d, side);
                    // The crests wander, so no edge runs straight.
                    v += (Noise(p * 2.6 + t * 1.3) - .5) * .26 + (Noise(p * 6.0 - t * 2.0) - .5) * .09;
                    if (u < -.15 || u > 1.08 || abs(v) > 2.0) continue;
                    float old = _WakeStates[i].x, p01 = saturate(old / 1.1);
                    float part = (.1 + old * .9) + (1.0 - saturate(u)) * min(len, 2.5) * .22;
                    float x = abs(v) - part;
                    float k = x / (.07 + .06 * p01);
                    float ends = smoothstep(-.15, .12, u) * (1.0 - smoothstep(.92, 1.08, u));
                    float power = saturate(_WakeStates[i].y) * (1.0 - p01) * (1.0 - p01) * ends * (.55 + .7 * Noise(p * 3.5 + i * 7.0));
                    float bell = exp(-k * k);
                    slope += side * (v >= 0.0 ? 1.0 : -1.0) * (-2.7 * k * bell) * power;
                    crest += bell * power;
                    skin += exp(-k * k * 4.0) * power;
                }

                // Long slow swells, so the still water is not flat.
                float2 q = p + float2(Noise(p * .55 + t * .17), Noise(p * .55 - t * .21 + 7.0)) * .9;
                float2 swell = float2(sin(q.x * 1.9 + q.y * .7 + t * .9), sin(q.y * 2.3 - q.x * .5 - t * 1.1)) * .022;
                slope += swell;

                const float3 deep = float3(.0, .12, .55), mid = float3(.0, .40, .86), shallow = float3(.05, .72, .92), pale = float3(.55, .96, 1.0);

                float rim = saturate(far / max(shore, .01));
                float3 colour = 0;
                float alpha = 0;
                // The body: a few flat, softly stepping colours - nearly clear in the middle, night deep toward the edge, where the sky lies best.
                float3 water = lerp(mid, deep, smoothstep(.38, .8, rim));
                water = lerp(water, mid, smoothstep(.95, 1.02, rim) * .6);
                Over(colour, alpha, water, inside * lerp(.155, .4, smoothstep(.3, .92, rim)));

                // Light on the relief: the side of a wave that faces the light is bright, the other dark.
                float lit = dot(slope, float2(-.45, .89));
                Over(colour, alpha, deep, saturate(-lit * .85) * inside * .7);
                Over(colour, alpha, pale, saturate(lit * .85) * inside * .72);
                Over(colour, alpha, shallow, saturate(crest * .55) * inside * .3);
                Over(colour, alpha, float3(.9, .99, 1.0), saturate(skin) * inside * .5);

                // Glints: a few short bright dashes lying across the water, swelling and dying.
                float2 g = float2(q.x * 2.1 + t * .12, (q.y + sin(q.x * 3.4 + t * 1.3) * .13) * 5.5) + slope * .9;
                float glint = smoothstep(.8, .95, Noise(g)) * smoothstep(.6, .85, Noise(p * .8 + float2(t * .35, -t * .2)));
                Over(colour, alpha, pale, glint * inside * .42);

                // The stars lying in the water. Where it moves they are bent aside, and break up on a strong wave.
                float2 bent = p + slope * .16 + float2(sin(p.y * 5.0 + t * 1.6), sin(p.x * 4.3 - t * 1.3)) * .012;
                float calm = 1.0 - saturate(crest * 1.1 + length(slope) * .35 - .15);
                float2 near_ = Field(bent, .86, .42, t, 0.0);
                float2 dust = Field(bent + 31.7, .52, .22, t * .8, 5.0);
                float sky = inside * lerp(.45, 1.0, smoothstep(.18, .62, rim)) * (1.0 - smoothstep(.9, .98, rim)) * (.35 + .65 * calm);
                Over(colour, alpha, float3(.45, .85, 1.0), near_.y * sky * .42);
                Over(colour, alpha, float3(.93, .99, 1.0), saturate(near_.x) * sky * .95);
                Over(colour, alpha, float3(.75, .94, 1.0), saturate(dust.x) * sky * .35);
                // The two rings: a white one and a sea-green one, each a bright core with a soft light of its own (fuller toward the inside); where they cross the light adds up.
                float back = shore - far;
                Over(colour, alpha, shallow, (1.0 - smoothstep(.02, .5, back)) * inside * .1);
                float off1 = far - ring1, off2 = far - ring2;
                float glow1 = exp(-abs(off1) / (off1 < 0.0 ? .17 : .08));
                float glow2 = exp(-abs(off2) / (off2 < 0.0 ? .15 : .07));
                // Added light (premultiplied: no cover), so it brightens whatever floor lies under it.
                colour += float3(.12, .62, .95) * glow1 * .42 + float3(.04, .78, .72) * glow2 * .34;
                Over(colour, alpha, float3(.35, 1.0, .93), (1.0 - smoothstep(.022, .052, abs(off2))) * .95);
                Over(colour, alpha, float3(.97, 1.0, 1.0), 1.0 - smoothstep(.03, .062, abs(off1)));
                colour += float3(.7, .95, 1.0) * exp(-(off1 * off1 + off2 * off2) / .012) * .55;

                return half4(colour, alpha) * _Fade;
            }
            ENDHLSL
        }
    }
}
