Shader "PN/StarreaperPierce" {
Properties { _MainTex("Echo atlas",2D)="white"{} _EchoMode("Echo",Float)=0 _EchoOpacity("Opacity of the coat or the dark silhouette",Float)=1 _EchoDissolve("Echo dissolve",Float)=0 _EchoGlow("Echo bow glow",Float)=0 _EchoVein("Violet veins on the dark silhouette",Float)=0 _EchoHeight("Echo height",Float)=.7 _RainNoiseTex("Rain organic noise",2D)="gray"{} _RainImpactTex("Rain impact sheet",2D)="black"{} _RainDarkTex("Rain dark sheet",2D)="black"{} _RainSmokeTex("Rain smoke sheet",2D)="black"{} _NoiseTex("Flow",2D)="gray"{} _BeamTex("Namu beam",2D)="black"{} _FlowTex("Namu flowing wake",2D)="black"{} _CoverTex("Hovl fan cover",2D)="black"{} _GlobalOpacity("Owned batch fade",Float)=1 _FxTime("Projectile or entity age",Float)=0 _DstBlend("Destination",Float)=1 }
SubShader {
Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" }
HLSLINCLUDE
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
float _EchoVein,_EchoOpacity,_EchoMode,_EchoDissolve,_EchoGlow,_EchoHeight; sampler2D _MainTex; float4 _MainTex_TexelSize; sampler2D _RainNoiseTex,_RainImpactTex,_RainDarkTex,_RainSmokeTex, _NoiseTex,_BeamTex,_FlowTex,_CoverTex; float _FxTime,_GlobalOpacity;
struct A { float4 positionOS:POSITION; float2 uv:TEXCOORD0; float2 kind:TEXCOORD1; float4 color:COLOR; };
struct V { float4 positionCS:SV_POSITION; float2 uv:TEXCOORD0; float2 kind:TEXCOORD1; float4 color:COLOR; float2 localXY:TEXCOORD2; };
V vert(A i) { V o;o.positionCS=TransformObjectToHClip(i.positionOS.xyz);o.uv=i.uv;o.kind=i.kind;o.color=i.color;o.localXY=i.positionOS.xy;return o; }
float sheetMask(sampler2D sheet,float2 uv,float frame,float rows) {
 float f=clamp(frame,0,rows*4-1),a=floor(f),b=min(a+1,rows*4-1);
 float2 cellA=float2(fmod(a,4),rows-1-floor(a/4));
 float2 cellB=float2(fmod(b,4),rows-1-floor(b/4));
 float2 local=clamp(uv,.003,.997);
 float4 x=tex2D(sheet,(local+cellA)/float2(4,rows));
 float4 y=tex2D(sheet,(local+cellB)/float2(4,rows));
 return lerp(x.r*x.a,y.r*y.a,frac(f));
}
// ---- energy (modes 39 to 43): each is composed in one pass, layer over layer, in the Starreaper's black and violet. `kind.y` = its seed.
static const float3 Pale=float3(.86,.46,1.52),Lilac=float3(.50,.13,1.10),Violet=float3(.20,.04,.52),Dusk=float3(.050,.011,.125),Night=float3(.007,.002,.018);
float hash21(float2 p){return frac(sin(dot(p,float2(127.1,311.7)))*43758.5453);}
float soft(float2 p){float2 i=floor(p),f=frac(p);f=f*f*f*(f*(f*6-15)+10);return lerp(lerp(hash21(i),hash21(i+float2(1,0)),f.x),lerp(hash21(i+float2(0,1)),hash21(i+float2(1,1)),f.x),f.y);}
void over(inout float3 c,inout float a,float3 top,float cover){cover=saturate(cover);c=top*cover+c*(1-cover);a=cover+a*(1-cover);}
float thread(float m,float fine){return pow(saturate(1-abs(m*2-1)),fine);}
// The blade that flies toward +x round side first (39, its light 40): the thick black crescent with a bright edge and strands wrapped round it that Gura's flying slash has, in the Starreaper's colours, and without her tail:
// what streams behind it is the band of darkness (41). p in half breadths / 1.17.
float4 blade(float2 p,float t,float gone,bool glow) {
 float2 swell=float2(soft(p*1.7+float2(t*2.6,0)),soft(p*1.7+float2(t*2.6+5.2,1.7)))-.5;
 float2 ripple=float2(soft(p*4.3+float2(t*7,t*.7)),soft(p*4.3+float2(t*7+9.1,3.3-t*.7)))-.5;
 float2 q=p+swell*.30+ripple*.08;
 float2 cap=float2(p.x+.6,p.y),radii=float2(1.52,1.17);
 float ahead=cap.x>0?(length(cap/radii)-1)*radii.y:abs(cap.y)-radii.y;
 ahead+=(soft(float2(p.x*2.6+t*6,p.y*2.6))-.5)*.09*smoothstep(.75,-.5,p.x);
 float hold=soft(float2(p.x*1.5+t*2,p.y*5.2+swell.x*1.5))*.42+soft(float2(p.x*3.1+t*3,p.y*13))*.28+saturate((p.x+2.4)/3.3)*.30,g=saturate(gone)*1.24-.12,cut=smoothstep(g-.12,g+.12,hold)*(1-smoothstep(.75,1,gone));
 if(glow) {
  float away=max(0,ahead);float lit=(exp(-away*9)*.62+exp(-away*3)*.26)*smoothstep(-.02,.016,ahead);
  lit*=smoothstep(-1.2,.45,p.x)*(1-smoothstep(1.3,1.64,abs(p.y)))*(1-smoothstep(1.15,1.5,p.x));
  return float4(lerp(Violet,Lilac,exp(-away*5)),lit*cut*.85);
 }
 float3 c=0;float a=0;
 {
  float depth=saturate((.92-p.x)/2.7),fray=soft(float2(q.x*1.3+t*5,q.y*3.2))*.67+soft(float2(q.x*2.7+t*10+7.3,q.y*6.7+7.3))*.33;
  float whole=1-smoothstep(-.18,.22,smoothstep(.15,-1.15,p.x)-fray),inside=(1-smoothstep(-.04,.01,ahead))*whole*smoothstep(-1.5,-.8,p.x);
  over(c,a,lerp(Night,Dusk,smoothstep(.15,.6,depth)),inside*lerp(.96,.55,smoothstep(.3,.80,depth)));
  float sheet=soft(q*float2(1.5,2.2)+float2(t*3.2,4));
  over(c,a,Violet,smoothstep(.45,.85,sheet)*smoothstep(.08,.30,depth)*inside*(1-depth*.5)*.85);
  over(c,a,Night,smoothstep(.45,.18,sheet)*inside*.8);
  // Strands wrapped round the front and streaming back.
  float bend=q.x+q.y*q.y*.45,fade=1-smoothstep(.62,.98,depth);
  float m=soft(float2(bend*.95+t*2.9,q.y*2.9+swell.x*1.8)),m2=soft(float2(bend*1.7+t*4.4+11,q.y*5.6+ripple.x*1.5));
  over(c,a,Lilac,(thread(m,7)*.75+thread(m2,9)*.55)*inside*fade);
  over(c,a,Pale,pow(thread(m,22),1)*inside*fade*(1-depth)*.9);
 }
 {
  float behind=max(0,-ahead),along=smoothstep(-.75,.30,p.x),thick=lerp(.05,.50,smoothstep(-.55,.88,p.x))*(.82+.36*soft(float2(p.y*3.4+swell.x*2,t*5))),inside=(1-smoothstep(-.014,.018,ahead))*along;
  over(c,a,Violet,(1-smoothstep(thick*1.0,thick*2.0,behind))*inside*.85);
  float line_=(behind-thick*1.06)/(.028+.09*thick);over(c,a,Lilac,exp(-line_*line_)*inside*.9);
  over(c,a,Night,(1-smoothstep(thick*.78,thick*1.02,behind))*inside);
  over(c,a,Lilac,(1-smoothstep(.02,.15,behind))*inside*.9);
  over(c,a,Pale,(1-smoothstep(.022,.062,behind))*inside);
 }
 return float4(c/max(a,.001),a*cut);
}
// Darkness that hangs all along an edge that runs (41). uv.x along the edge, uv.y 0 at its torn end to 1 where it hangs; r = its length in metres, g = gone; its mesh gives its breadth.
float4 veil(float2 uv,float4 k,float seed,float t) {
 float s=1-uv.y,x=s*k.r,y=(uv.x-.5)*2;
 y+=(sin(x*4.4-t*17+seed)*.13+(soft(float2(x*1.7-t*5.5,seed))-.5)*.42)*saturate(s*1.6)*.45;
 float tooth=soft(float2(y*1.9+seed*3,t*1.1))*.62+soft(float2(y*4.6+4,t*2.1))*.38,far=(.50+.72*tooth)*(1-.62*y*y),end=1-smoothstep(far-.07,far,s);
 float wide=.88+(soft(float2(x*3.4-t*7,y>0?2.0:9.0))-.5)*.16,in_=wide-abs(y),body=smoothstep(0,.05,in_)*end;
 float f=soft(float2(x*.75-t*3.4,y*3.3+seed)),f2=soft(float2(x*1.4-t*5.2+9,y*7.5)),g=saturate(k.g)*1.2-.10,cut=smoothstep(g-.08,g+.08,f*.45+f2*.25+tooth*.30);
 float3 c=0;float a=0;
 over(c,a,Night,body*.97);
 over(c,a,Dusk,smoothstep(.52,.84,f)*body*.9);
 over(c,a,Violet,thread(f,15)*body*.80);over(c,a,Violet,thread(f2,20)*body*(1-.5*s)*.45);
 float hem=min(in_/.13,max(0,far-s)/.10);over(c,a,Violet,exp(-hem*hem*2.2)*body*.95);over(c,a,Lilac,exp(-hem*hem*9)*body*.9);
 return float4(c/max(a,.001),a*cut*(1-.55*smoothstep(.40,1,s)));
}
// The moment something strikes (43), on the floor: r = how far its soft closed ring has run (of the quad's half), g = the light inside, b = the ring.
float4 flash(float2 p,float4 k,float seed) {
 float d=length(p),n=soft(p*2.6+seed)*.6+soft(p*6.5+seed+4)*.4,front=k.r,fill=exp(-d*d*2.4)*(1-smoothstep(front*.70,front+.03,d))*k.g*(.45+1.1*n),band=(d-front*.90)/(d<front*.90?.26:.07),ring=exp(-band*band)*k.b*(.45+1.1*n);
 return float4(lerp(Violet*1.2,Pale,saturate(fill*.9+ring*.25)),saturate(fill*.85+ring*.60));
}
// What a blade leaves when it is swung with power, like the water of Gura's strikes: long brush strokes that run along the way. uv.x along it, uv.y from the inner side to the blade's point; r = length over breadth, g = gone, b = how much of its breadth is there.
float4 brush(float2 uv,float4 k,float seed,float t) {
 float x=uv.x*k.r+seed*5.3,y=1-(1-uv.y)/max(.012,k.b);
 float s1=soft(float2(x*.60-t*.8,uv.y*6.5+seed)),s2=soft(float2(x*1.35-t*1.4+4,uv.y*17)),s3=soft(float2(x*2.1+9,uv.y*31)),s=s1*.50+s2*.32+s3*.18;
 float edge=y-.50*s2*(1-uv.y*.6)-.10*s3,body=smoothstep(0,.05,edge)*(1-smoothstep(.985,1,uv.y))*smoothstep(.02,.22,k.b);
 float g=saturate(k.g)*1.16-.08,hold=s*.80+uv.y*.20,cut=smoothstep(g-.035,g+.035,hold);
 float3 c=0;float a=0;
 over(c,a,Night,body*.96);
 over(c,a,Violet,smoothstep(.58,.72,s1)*body*.88);
 over(c,a,Lilac,smoothstep(.70,.80,s2)*smoothstep(.30,.75,uv.y)*body*.85);
 float rim=1-uv.y;over(c,a,Violet,(1-smoothstep(.05,.15,rim))*body*.9);over(c,a,Lilac,(1-smoothstep(.045,.10,rim))*body);over(c,a,Pale,(1-smoothstep(.025,.055,rim))*body*(1-saturate(k.g*1.4)));
 return float4(c/max(a,.001),a*cut);
}
half4 frag(V i):SV_Target {
 if(_EchoMode>.5) {
  float4 tex=(_EchoMode>1.5&&_EchoMode<2.5)?float4(i.color.rgb,1):tex2D(_MainTex,i.uv);
  if(_EchoMode>2.5) {
   float n=tex2D(_RainNoiseTex,i.localXY*2.2+float2(-_FxTime*1.5,_FxTime*.35)).r;
   float bands=.5+.5*sin(i.localXY.x*28-_FxTime*28+i.localXY.y*8);
   float3 coat=lerp(float3(.012,.003,.030),float3(.34,.07,.72),smoothstep(.28,.82,n)*(.25+bands*.75));
   return half4(coat,tex.a*i.color.a*i.kind.y*_EchoOpacity*(.45+n*.40));
  }
  float light=max(tex.r,max(tex.g,tex.b));
  float n=tex2D(_RainNoiseTex,i.localXY*8+float2(_FxTime*.12,0)).r;
  float h=saturate(i.localXY.y/max(.1,_EchoHeight));
  float keep=h*.65+light*.20+n*.15;
  float cut=smoothstep(_EchoDissolve-.025,_EchoDissolve+.025,keep);
  if(_EchoDissolve<.001)cut=1;
  float edge=exp(-pow((keep-_EchoDissolve)*32,2))*step(.001,_EchoDissolve);
  float3 ink=lerp(float3(.012,.004,.030),float3(.32,.22,.49),pow(light,5));
  // A blade: with `_EchoVein` black, and only its edges carry the violet.
  if(_EchoMode>1.5)ink=float3(.06,.015,.13)*(1-.7*_EchoVein)+_EchoGlow*float3(.30,.07,.58)*lerp(1,2.2*(i.uv.x<-.5||_EchoMode>2.5?smoothstep(.57,.70,light):saturate(1-smoothstep(.05,.24,i.uv.x)+.75*smoothstep(.86,.98,i.uv.x))),_EchoVein);   // uv.x: across the scythe's blade (PNStarreaperBowGeometry)
  else if(_EchoVein>.001) {
   // The arrow's violet rim on the dark copy: along the edge of every part, and running through it.
   float2 e=_MainTex_TexelSize.xy*3.0;
   float inside=min(min(tex2Dlod(_MainTex,float4(i.uv+float2(e.x,0),0,0)).a,tex2Dlod(_MainTex,float4(i.uv-float2(e.x,0),0,0)).a),min(tex2Dlod(_MainTex,float4(i.uv+float2(0,e.y),0,0)).a,tex2Dlod(_MainTex,float4(i.uv-float2(0,e.y),0,0)).a));
   float rim=saturate(tex.a-inside);
   float m=tex2D(_NoiseTex,i.localXY*2.3+float2(_FxTime*.10,-_FxTime*.22)).r;
   float vein=pow(saturate(1-abs(m*2-1)),16);
   ink+=_EchoVein*(rim*(.35+n*.65)*float3(.50,.11,1.05)+vein*float3(.30,.05,.70));
  }
  return half4(ink+edge*float3(.28,.06,.55),tex.a*i.color.a*cut*(1-smoothstep(.97,1,_EchoDissolve))*_EchoOpacity);
 }
 float2 p=(i.uv-.5)*2;float mode=i.kind.x;float alpha=0;float3 rgb=i.color.rgb;
 // The disc of 32/33 cut in two, both halves waning like the moon (37 its ink, 38 its light). x along the cut. r = how fine the disc's grain is, g = how far it has waned, b = how strongly the inner edge shines, kind.y = the angle of the cut.
 float left=1,shine=0,sliver=0;
 if(mode>36.5&&mode<38.5) {
  float2 h=p*1.1;float sn,cs;sincos(i.kind.y,sn,cs);float g=saturate(i.color.g),limit=sqrt(saturate(1-h.x*h.x));
  // It goes unevenly, here sooner and there later, and its inner edge is no line but comes apart into dust that streams off the way the blade went. The points draw in as it thins, so that two crescents are left and never one ring.
  float on=saturate(g*7);
  float slow=sqrt(tex2D(_NoiseTex,h*.16+float2(.31,.17)).r)*.65+sqrt(tex2D(_NoiseTex,h*.47+float2(.77,.05)).r)*.35;
  float fine=sqrt(tex2D(_NoiseTex,h*5.6+float2(_FxTime*.8,.63)).r)*.55+sqrt(tex2D(_NoiseTex,h*float2(10.5,12.5)+float2(_FxTime*1.9,.21)).r)*.45;
  float d=abs(h.y)-g*limit+(slow-.42)*.48*on*(1-.45*g),inside=1-smoothstep(.965,1.0,length(h)),points=smoothstep(0,.30,abs(h.y)-.62*g*g*g+.30*(1-saturate(g*1.5)));
  float band=lerp(.02,.40,on),near=saturate(d/band),grain=smoothstep(-.09,.09,near*1.18-.09-saturate((fine-.16)/.62));
  left=lerp(1,grain*points,saturate(g*200));
  if(mode>37.5){shine=pow(1-near,1.4)*left*inside*i.color.b+exp(-max(0,d)*42)*left*inside*i.color.b*(1-on);sliver=smoothstep(.65,1,g)*left*inside*.8;}
  p=float2(h.x*cs-h.y*sn,h.x*sn+h.y*cs)/1.03;i.uv=p*.5+.5;i.color=float4(1,1,i.color.r,i.color.a);i.kind.y=0;mode-=5;
 }
 if(mode>38.5) {
  float4 e;if(mode<40.5)e=blade(float2(i.uv.x,(i.uv.y-.5)*3.3),_FxTime+i.kind.y,i.color.g,mode>39.5);else if(mode<41.5)e=veil(i.uv,i.color,i.kind.y,_FxTime);else if(mode<42.5)e=brush(i.uv,i.color,i.kind.y,_FxTime);
  else e=flash(p,i.color,i.kind.y);rgb=e.rgb;alpha=e.a;
 } else if(mode>35.5) {
  // The light of a covered moon: a crescent outside the dark disc, broadest toward +x. r = the disc's radius, g = how far the light stands out, both as parts of this square's half; b = how strong.
  float r=length(p),light=1-smoothstep(i.color.r-.010,i.color.r+.002,length(p-float2(i.color.g,0))),outside=smoothstep(i.color.r-.012,i.color.r+.002,r),toward=saturate(p.x/max(.001,r));
  float n=tex2D(_NoiseTex,p*1.7+float2(_FxTime*.05,-_FxTime*.03)).r;
  float sliver=light*outside*(.78+.22*n),halo=exp(-abs(r-i.color.r-i.color.g*.5*toward)*17)*pow(toward,1.6)*(1-smoothstep(.72,.97,r));
  alpha=saturate((sliver*.95+halo*.42)*min(1.25,i.color.b));
  rgb=lerp(float3(.46,.11,1.05),float3(1.05,.72,1.62),sliver*smoothstep(.0,.5,toward)*saturate(i.color.b*1.2))*lerp(.85,1.15,saturate(i.color.b-.5));
 } else if(mode>33.5) {
  // What a blade leaves in the air, in the same look: 34 its ink and 35 its light. uv.x along the whole way of the blade, uv.y from the inner side to the blade's point; r = length over width, g = how far it has come apart, b = how much of its breadth is there (it narrows toward the outer side), a = opacity.
  float gone=saturate(i.color.g)*1.12-.06;
  float2 q=float2(i.uv.x*i.color.r,i.uv.y);
  float y=1-(1-i.uv.y)/max(.012,i.color.b);
  float run=tex2D(_NoiseTex,float2(q.x*.13-_FxTime*.22,i.uv.y*1.10)).r;
  float n=tex2D(_RainNoiseTex,q*float2(.45,1.2)+float2(-_FxTime*.10,0)).r;
  float inside=smoothstep(.04,.40,y+(run-.5)*.30)*smoothstep(0,.16,y)*(1-smoothstep(.975,1,i.uv.y))*smoothstep(0,.05,i.color.b);
  float hold=run*.45+n*.25+i.uv.y*.30;
  float cut=gone<-.05?1:smoothstep(gone-.05,gone+.05,hold);
  if(mode<34.5) {
   alpha=inside*cut*(.88+.09*i.uv.y);
   rgb=lerp(float3(.026,.005,.064),float3(.005,.001,.014),smoothstep(.25,.70,run));
  } else {
   float rim=exp(-pow((i.uv.y-.955)*34,2))*smoothstep(0,.25,i.color.b)*smoothstep(-.1,.2,y);
   float vein=pow(saturate(1-abs(run*2-1)),10)*smoothstep(.10,.55,n)*inside;
   float torn=exp(-pow((hold-gone-.03)*16,2))*step(-.05,gone)*inside;
   alpha=saturate(rim*.95+vein*.85+torn*.75)*cut;
   rgb=lerp(float3(.36,.075,.86),float3(.74,.27,1.40),rim*(1-saturate(gone*1.6)));
  }
 } else if(mode>29.5) {
  // Darkness on the floor in the arrow's own look: 30 its ink and 31 its veins, along a band (uv.x along it, uv.y from the inner edge to the outer) that runs out to a point at both ends; 32 and 33 the same as a round pool.
  // The colour is not a colour here: r = length over width, g = how far it has gathered (0..1), b = the share of the length in which an end runs to its point, a = opacity.
  float grow=saturate(i.color.g);
  bool pool=mode>31.5;
  float fine=pool?max(1,i.color.b):1;                  // a wide pool keeps the grain, the ragged edge and the thin rim of a small one
  float2 q=float2(i.uv.x*i.color.r,i.uv.y)*fine;
  float n=tex2D(_NoiseTex,q*.50+float2(_FxTime*.05,-_FxTime*.035)).r;
  float n2=tex2D(_RainNoiseTex,q*1.15+float2(-_FxTime*.06,_FxTime*.03)).r;
  float ends=saturate(min(i.uv.x,1-i.uv.x)/max(.001,i.color.b));
  // The ends run out along the outer edge, like the blade that sweeps it: a crescent, not a band with round ends.
  float thin=1-lerp(ends,sqrt(saturate(ends*(2-ends))),.5);
  float cross=(pool?length(p):abs(p.y-(i.kind.y>.5?0:thin*.70))/max(.02,1-thin))+(n-.5)*.13/fine;   // kind.y 1: a straight band, whose ends run out in its middle
  float body=1-smoothstep(.90,1.0,cross);
  if(fmod(floor(mode+.5),2)<.5) {
   // Violet darkness, not grey: on a pale floor what shows through it is mixed with this colour. It drifts along the band too.
   float drift=pool?lerp(n2,n,saturate(fine-1)):tex2D(_NoiseTex,float2(q.x*.12-_FxTime*.05,i.uv.y*.9)).r;
   alpha=body*(.44+.42*saturate(fine-1)+.32*step(.5,i.kind.y)*(pool?0:1)+.20*grow+(.20+.10*grow)*smoothstep(.25,.95,cross)+.14*(drift-.5));
   rgb=lerp(float3(.070,.015,.155),float3(.022,.005,.060),smoothstep(.45,.95,cross));
  } else {
   float edge=lerp(.90,.955,saturate(fine-1));float rim=exp(-pow((cross-edge)*20*sqrt(fine),2))*(.30+.70*smoothstep(.25,.75,n2));
   // Long strands that run with the band, like the ones around the arrow, not cells: the noise is drawn out along it.
   float m=tex2D(_NoiseTex,pool?p*.26*fine+float2(_FxTime*.04,-_FxTime*.03):float2(q.x*.16-_FxTime*.10,i.uv.y*.62+(n2-.5)*.07)).r;
   float vein=pow(saturate(1-abs(m*2-1)),pool?9:11)*smoothstep(.05,.50,n2);
   if(!pool){float m2=tex2D(_NoiseTex,float2(q.x*.21-_FxTime*.14+.37,i.uv.y*.85+.41+(n-.5)*.06)).r;vein+=.75*pow(saturate(1-abs(m2*2-1)),13);}
   float reach=lerp(.92,.02,grow);
   float light=smoothstep(.72,1,grow);
   alpha=saturate(rim*(.75+.45*grow)+vein*smoothstep(reach,reach+.35,cross)*(.55+.45*grow))*(1-smoothstep(.96,1.04,cross));
   rgb=lerp(float3(.36,.075,.86),float3(.76,.27,1.42),light*(.35+.65*saturate(rim+vein*.6)));
  }
 } else if(mode>19.5) {
  float f=i.kind.y;
  if(mode<20.5) {
   float mask=sheetMask(_RainImpactTex,i.uv,f,4);
   float n=tex2D(_RainNoiseTex,i.uv*1.7+float2(_FxTime*.22,-_FxTime*.31)).r;
   alpha=mask*(.55+n*.45);
   rgb*=.25+n*.95;
  }
  else if(mode<22.5) {
   float mask=sheetMask(_RainDarkTex,i.uv,f,4);
   alpha=mode>21.5?pow(mask,.65):mask;
  } else {
   float mask=sheetMask(_RainSmokeTex,i.uv,f,3);
   float n=tex2D(_RainNoiseTex,i.uv*1.8+float2(-_FxTime*.2,0)).r;
   alpha=mask*(.55+n*.45);
   if(mode>23.5)alpha*=.35+n*.35;
  }
 } else if(mode>17.5) {
  // Dense angular blast fragments: black interior, light only at the torn rim.
  float a=atan2(p.y,p.x),r=length(p);
  float n=tex2D(_NoiseTex,p*.7+float2(_FxTime*.12,0)).r;
  float sector=(a+3.141593)*1.432394;
  float k=floor(sector),f=frac(sector);
  float r0=.48+.35*frac(sin(k*12.9898+4.1)*43758.5453);
  float r1=.48+.35*frac(sin(fmod(k+1,9)*12.9898+4.1)*43758.5453);
  float boundary=lerp(r0,r1,f)+(n-.5)*.035;
  float d=r-boundary;
  alpha=mode>18.5?exp(-pow(d*42,2))*(.20+n*.60):1-smoothstep(-.045,.025,d);
 } else if(mode>15.5) {
  // Ground-only astral scar. Soft noise erodes the edge, with a quiet centre;
  // impact mode17 is a broken ink deposit, never an expanding ring.
  float r=length(p);
  float n=tex2D(_NoiseTex,p*.46+float2(_FxTime*.035,-_FxTime*.024)).r;
  float n2=tex2D(_NoiseTex,p*1.8+float2(-_FxTime*.07,.2)).r;
  float edge=1-smoothstep(.78,.98,r+(n-.5)*.10);
  if(mode<16.5) {
   float rim=exp(-pow((r-.82+(n-.5)*.055)*22,2));
   alpha=(rim*(.48+n*.52)+(1-smoothstep(.15,.76,r))*.055)*edge;
  } else {
   alpha=edge*(1-smoothstep(.1,.91,r))*(.22+n*.48+n2*.30);
  }
 } else if(mode>13.5) {
  // Small five-point black stars, with only a fine violet silhouette rim.
  float angle=abs(fmod(atan2(p.y,p.x)+6.911504,1.256637)-.628319);
  float boundary=.16388/(.19985*cos(angle)+.54494*sin(angle));
  float distance=length(p)-boundary;
  alpha=mode>14.5?exp(-pow(distance*45,2))*.65:1-smoothstep(-.025,.02,distance);
 } else if(mode>9.5) {
  // Even modes are opaque ink bodies; odd modes only light narrow shoulders.
  // Keeping light off the centre lets the black mass remain visible.
  float n=tex2D(_NoiseTex,float2(i.uv.x*1.6-_FxTime*.55,i.uv.y*1.1)).r;
  float ends=saturate(sin(i.uv.x*3.141593));
  float taper=pow(ends,.38);
  float cross=abs(p.y+(n-.5)*.15)/max(.06,taper);
  float boundary=.62+(n-.5)*.30;
  if(fmod(floor(mode+.5),2)>.5) {   // rounded: across a strip that goes into the depth the interpolated 10 is also 9.99999, and half of the ink's pixels took the rim's branch
   float rim=exp(-pow((cross-boundary)*11,2));
   alpha=rim*ends*(.5+n*.5);
  } else {
   alpha=(1-smoothstep(.20,boundary+.18,cross))*ends*(.78+n*.22);
   rgb*=.5+n*.5;
  }
 } else if(mode>8.5) {
  // Broad velvet-like energy with a continuous soft silhouette. The texture is
  // detail inside the plume, never a set of isolated white lightning contours.
  float n=tex2D(_NoiseTex,float2(i.uv.x*1.8-_FxTime*.65,i.uv.y*1.4)).r;
  float flow=tex2D(_FlowTex,float2(i.uv.x-_FxTime*.8,i.uv.y*.7+.15)).r;
  float ends=pow(saturate(sin(i.uv.x*3.141593)),.55);
  float cross=abs(p.y+(n-.5)*.16)/max(.08,ends);          // a lens, not a box: its square front showed on a pale floor
  alpha=(1-smoothstep(.12,.92,cross))*(.48+n*.36+flow*.16)*ends;
  rgb*=.35+.4*saturate(1-cross)+flow*.25;
 } else if(mode>4.5) {
  float noise=tex2D(_NoiseTex,float2(i.uv.x*2-_FxTime*.6,i.uv.y*.8)).r;
  if(mode<5.5) {
   float taper=.9*pow(saturate(sin(i.uv.x*3.141593)),.8);
   float2 uv=float2(i.uv.x,.5+(i.uv.y-.5)/max(taper,.015));
   float4 beam=tex2D(_BeamTex,uv);
   alpha=beam.r*beam.a*smoothstep(0,.10,i.uv.x)*(1-smoothstep(.98,1,i.uv.x));
   rgb*=.8+noise*.25;
  } else if(mode<6.5) {
   float2 uv=float2(i.uv.x*1.1-_FxTime*.9,i.uv.y+(noise-.5)*.10);
   float4 flow=tex2D(_FlowTex,uv);float ends=smoothstep(0,.07,i.uv.x)*(1-smoothstep(.88,1,i.uv.x));
   alpha=flow.r*flow.a*ends*(1-smoothstep(.82,1,abs(p.y)));
   rgb*=.65+noise*.55;
  } else {
   // Trail48's authored tip is on the left. Flip only U so the fan trails behind.
   float2 uv=float2(1-i.uv.x,i.uv.y+(noise-.5)*.045);
   float4 fan=tex2D(_CoverTex,uv);alpha=fan.r*fan.a*(.55+noise*.45)*(1-smoothstep(.50,.95,abs(p.y)))*smoothstep(0,.14,i.uv.x)*(1-smoothstep(.93,1,i.uv.x));
   if(mode>7.5)alpha*=.4+.6*tex2D(_FlowTex,float2(i.uv.x-_FxTime*2,i.uv.y)).r;
   rgb*=.7+noise*.4;
  }
 } else if(mode<.5) {
  float n=tex2D(_NoiseTex,float2(i.uv.x*.7-_FxTime*.55,i.uv.y*.65)).r;
  float n2=tex2D(_NoiseTex,float2(i.uv.x*1.4+_FxTime*.22,i.uv.y*.8)).r;
  float envelope=pow(saturate(sin(i.uv.x*3.141593)),.7);
  float width=envelope*(.58+(n-.5)*.42);
  alpha=(1-smoothstep(width*.35,width,abs(p.y)))*(.55+.45*smoothstep(.05,.85,n2))*envelope;
  rgb*=.42+n*.85;
 } else if(mode<1.5) {
  float n=tex2D(_NoiseTex,float2(i.uv.x*3-_FxTime*1.6,.4)).r;
  float edge=exp(-pow((p.y+(n-.5)*.10)*10,2));
  alpha=edge*pow(saturate(sin(i.uv.x*3.141593)),.5);
 } else if(mode<2.5) {
  float r=dot(p,p);alpha=exp(-r*5)*(1-smoothstep(.75,1,r));
  rgb*=.5+exp(-r*55)*1.8;
 } else if(mode>3.5) {
  float n=tex2D(_NoiseTex,float2(i.uv.x*2-_FxTime*.8,i.uv.y*2+_FxTime*.12)).r;
  float radius=length(p);
  float shell=exp(-pow((radius-.88+(n-.5)*.07)*16,2));
  float haze=(1-smoothstep(.25,1,radius))*(.035+n*.07);
  float broken=smoothstep(.18,.8,n);
  alpha=(haze+shell*(.045+broken*.16))*(1-smoothstep(.96,1.04,radius));
  rgb*=.6+n*.6;
 } else {
  float r=dot(p,p);float core=exp(-r*60);
  float rays=exp(-p.y*p.y*200-p.x*p.x*12)+exp(-p.x*p.x*200-p.y*p.y*12);
  alpha=saturate(core+rays*.30+exp(-r*8)*.1);
 }
 rgb=lerp(rgb,float3(.78,.36,1.40),saturate(shine+sliver*.85));alpha=max(alpha,saturate(shine+sliver*.9))*left;
 return half4(rgb,saturate(alpha*i.color.a*_GlobalOpacity));
}
ENDHLSL
Pass { Tags { "LightMode"="UniversalForward" } Blend SrcAlpha [_DstBlend] ZWrite Off Cull Off
HLSLPROGRAM
#pragma vertex vert
#pragma fragment frag
ENDHLSL
}
Pass { Tags { "LightMode"="Universal2D" } Blend SrcAlpha [_DstBlend] ZWrite Off Cull Off
HLSLPROGRAM
#pragma vertex vert
#pragma fragment frag
ENDHLSL
}
}}
