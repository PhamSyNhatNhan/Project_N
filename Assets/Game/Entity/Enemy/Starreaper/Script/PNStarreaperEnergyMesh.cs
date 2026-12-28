#if UNITY_5_3_OR_NEWER
using System;
using UnityEngine;
using UnityEngine.Rendering;

// Mob-owned analytic particles and textured ribbons, with explicit entity/projectile age.
// Two reusable batches (alpha ink and additive light); no Update clock or per-frame objects.
public sealed class PNStarreaperEnergyMesh : IDisposable
{
    private sealed class Layer
    {
        private readonly int Capacity;                                 // how many quads it can draw at once
        public readonly GameObject Object;public readonly Mesh Mesh;public readonly Material Material;
        private readonly Vector3[] v;private readonly Vector2[] uv,kind;
        private readonly Color[] colors;private readonly int[] tri;private int count;
        public Layer(Transform parent,string name,bool additive,int room)
        {
            Capacity=room;v=new Vector3[room*4];uv=new Vector2[room*4];kind=new Vector2[room*4];colors=new Color[room*4];tri=new int[room*6];
            var shader=Resources.Load<Shader>("PNStarreaperPierce");if(shader==null)throw new InvalidOperationException("Missing Starreaper pierce shader");
            var beam=Texture("BeamTrail");var flow=Texture("FlowTrail");var cover=Texture("CoverTrail");
            Object=new GameObject(name);Object.layer=parent.gameObject.layer;Object.transform.SetParent(parent,false);
            Material=new Material(shader){name="Starreaper pierce "+name,hideFlags=HideFlags.HideAndDontSave};Material.SetFloat("_DstBlend",additive?1:10);
            Material.SetTexture("_NoiseTex",Resources.Load<Texture2D>("StarweaverVfx/Noise"));
            Material.SetTexture("_RainNoiseTex",Texture("RainNoise"));Material.SetTexture("_RainImpactTex",Texture("RainImpactSheet"));Material.SetTexture("_RainDarkTex",Texture("RainDarkSheet"));Material.SetTexture("_RainSmokeTex",Texture("RainSmokeSheet"));
            Material.SetTexture("_BeamTex",beam);Material.SetTexture("_FlowTex",flow);Material.SetTexture("_CoverTex",cover);Material.renderQueue=additive?3012:3010;
            Mesh=new Mesh{name=name,hideFlags=HideFlags.HideAndDontSave};Mesh.MarkDynamic();Object.AddComponent<MeshFilter>().sharedMesh=Mesh;
            var r=Object.AddComponent<MeshRenderer>();r.sharedMaterial=Material;r.shadowCastingMode=ShadowCastingMode.Off;r.receiveShadows=false;
            for(int i=0;i<Capacity;i++){int k=i*4,j=i*6;tri[j]=k;tri[j+1]=k+1;tri[j+2]=k+2;tri[j+3]=k;tri[j+4]=k+2;tri[j+5]=k+3;uv[k]=Vector2.zero;uv[k+1]=Vector2.right;uv[k+2]=Vector2.one;uv[k+3]=Vector2.up;}
        }
        private static Texture2D Texture(string name)
        {
            var texture=Resources.Load<Texture2D>("StarreaperVfx/"+name);if(texture==null)throw new InvalidOperationException("Missing Starreaper texture "+name);return texture;
        }
        public void Begin(float age){count=0;Material.SetFloat("_FxTime",age);}
        public void Quad(Vector3 centre,Vector3 along,Vector3 up,float length,float width,Color color,int mode,float u0=0,float u1=1,float frame=0)
        {
            if(count==Capacity)throw new InvalidOperationException("Starreaper visual batch full");
            int k=count++*4;var x=along*(length*.5f);var y=up*(width*.5f);var t=Object.transform;
            v[k]=t.InverseTransformPoint(centre-x-y);v[k+1]=t.InverseTransformPoint(centre+x-y);v[k+2]=t.InverseTransformPoint(centre+x+y);v[k+3]=t.InverseTransformPoint(centre-x+y);
            uv[k]=new Vector2(u0,0);uv[k+1]=new Vector2(u1,0);uv[k+2]=new Vector2(u1,1);uv[k+3]=new Vector2(u0,1);
            for(int j=0;j<4;j++){colors[k+j]=color;kind[k+j]=new Vector2(mode,frame);}
        }
        public void Strip(Vector3 a,Vector3 b,Vector3 acrossA,Vector3 acrossB,float widthA,float widthB,Color color,int mode,float u0,float u1,Color? colorB=null,float frame=0,float low=0,float highA=1,float highB=1)
        {
            if(count==Capacity)throw new InvalidOperationException("Starreaper visual batch full");
            int k=count++*4;var t=Object.transform;var ya=acrossA*(widthA*.5f);var yb=acrossB*(widthB*.5f);
            v[k]=t.InverseTransformPoint(a-ya);v[k+1]=t.InverseTransformPoint(b-yb);v[k+2]=t.InverseTransformPoint(b+yb);v[k+3]=t.InverseTransformPoint(a+ya);
            uv[k]=new Vector2(u0,low);uv[k+1]=new Vector2(u1,low);uv[k+2]=new Vector2(u1,highB);uv[k+3]=new Vector2(u0,highA);
            var other=colorB??color;for(int j=0;j<4;j++){colors[k+j]=j==1||j==2?other:color;kind[k+j]=new Vector2(mode,frame);}
        }
        public void End(){Mesh.Clear();if(count==0)return;Mesh.SetVertices(v,0,count*4);Mesh.SetUVs(0,uv,0,count*4);Mesh.SetUVs(1,kind,0,count*4);Mesh.SetColors(colors,0,count*4);Mesh.SetTriangles(tri,0,count*6,0);Mesh.RecalculateBounds();}
        public void Dispose(){Destroy(Mesh);Destroy(Material);Destroy(Object);}
    }
    private readonly Layer ink,light;private bool disposed;
    public PNStarreaperEnergyMesh(Transform parent,string name,int room=128){ink=new Layer(parent,name+" ink",false,room);try{light=new Layer(parent,name+" light",true,128);}catch{ink.Dispose();throw;}}
    public void Opacity(float value){ink.Material.SetFloat("_GlobalOpacity",Mathf.Clamp01(value));light.Material.SetFloat("_GlobalOpacity",Mathf.Clamp01(value));}
    // Drawn after the other meshes of this kind at the same place (their order would else depend on which bounds are nearer).
    public void OnTop(){ink.Material.renderQueue+=4;light.Material.renderQueue+=4;}
    public void Begin(float age){ink.Begin(age);light.Begin(age);}
    public void Quad(bool additive,Vector3 c,Vector3 x,Vector3 y,float length,float width,Color color,int mode,float u0=0,float u1=1,float frame=0){(additive?light:ink).Quad(c,x,y,length,width,color,mode,u0,u1,frame);}
    public void Strip(bool additive,Vector3 a,Vector3 b,Vector3 acrossA,Vector3 acrossB,float width,Color color,int mode,float u0,float u1){(additive?light:ink).Strip(a,b,acrossA,acrossB,width,width,color,mode,u0,u1);}
    public void Strip(bool additive,Vector3 a,Vector3 b,Vector3 acrossA,Vector3 acrossB,float widthA,float widthB,Color color,int mode,float u0,float u1){(additive?light:ink).Strip(a,b,acrossA,acrossB,widthA,widthB,color,mode,u0,u1);}
    // On the floor: drawn before every character.
    public void OnFloor(){ink.Material.renderQueue=FloorQueue;light.Material.renderQueue=FloorQueue+1;}
    private const int FloorQueue=2900;
    // Darkness with veins of light on the floor (modes 30 and 31): the part of a ring from `from` to `to` degrees off `way`, `inner` to `outer` metres. Its bright edge lies on those two radii. `gather` 0..1: how far the veins have grown, a little earlier at `from` (where the blade comes in) than at `to`; `points`: the share of its length in which each end runs to a point; `cut`: the share of it, from `from` on, that is gone already, with a soft edge there.
    public void Omen(Vector3 centre,Vector3 way,float from,float to,float inner,float outer,float gather,float points,float opacity,float cut=0)
    {
        const int Parts=40;if(cut>=1)return;float middle=(inner+outer)*.5f,width=(outer-inner)/.90f;float ratio=middle*Mathf.Abs(to-from)*Mathf.Deg2Rad/width;if(ratio<.05f)return;
        for(int mode=30;mode<=31;mode++)for(int i=0;i<Parts;i++)
        {
            float u0=Mathf.Max(cut,i/(float)Parts),u1=(i+1)/(float)Parts;if(u1<=u0)continue;var a=Quaternion.AngleAxis(Mathf.Lerp(from,to,u0),Vector3.up)*way;var b=Quaternion.AngleAxis(Mathf.Lerp(from,to,u1),Vector3.up)*way;var lift=Vector3.up*(.002f*(mode-30));float soft0=cut>0?Mathf.SmoothStep(0,1,(u0-cut)/.13f):1,soft1=cut>0?Mathf.SmoothStep(0,1,(u1-cut)/.13f):1;var colour=new Color(ratio,Mathf.Clamp01(gather*1.35f-.35f*u0),points,opacity*soft0);var next=new Color(ratio,Mathf.Clamp01(gather*1.35f-.35f*u1),points,opacity*soft1);
            ink.Strip(centre+a*middle+lift,centre+b*middle+lift,a,b,width,width,colour,mode,u0,u1,next);
        }
    }
    // What a blade leaves in the air (modes 34 and 35): between the columns a (nearer its beginning) and b, each from its inner end to the blade's point. `u`: the place on the whole way 0..1, `gone` 0..1: how far it has come apart there, `broad` 0..1: how much of its breadth is there, `ratio`: length over width of the whole.
    public void Slash(bool lit,Vector3 innerA,Vector3 outerA,Vector3 innerB,Vector3 outerB,float ratio,float uA,float uB,float goneA,float goneB,float broadA,float broadB,float opacity)
    {
        ink.Strip((innerA+outerA)*.5f,(innerB+outerB)*.5f,outerA-innerA,outerB-innerB,1,1,new Color(ratio,goneA,broadA,opacity),lit?35:34,uA,uB,new Color(ratio,goneB,broadB,opacity));
    }
    // The blade that flies along `way` with its round side first (mode 39, its light mode 40): `half` metres to either side of `centre` along `across`, its foremost point 1.3 of that ahead of its widest part; `gone` 0..1: how far it has come apart.
    public void Blade(Vector3 centre,Vector3 way,Vector3 across,float half,float gone,float seed,float opacity,Vector3 front)
    {
        const float Behind=1.7f,Ahead=1.45f,Breadth=1.65f*2,Widest=1.17f;float one=half/Widest;
        for(int mode=39;mode<=40;mode++)Quad(mode==40,centre+front*(mode-39)+way*((Ahead-Behind)*.5f*one),way,across,(Ahead+Behind)*one,Breadth*one,new Color(0,gone,0,opacity),mode,-Behind,Ahead,seed);
    }
    // Darkness hanging all along an edge (mode 41): one column of it, from where it hangs to its end, on both sides; `u` 0..1 along the edge, `length`: how many metres it streams.
    public void Veil(Vector3 rootA,Vector3 endA,Vector3 rootB,Vector3 endB,float uA,float uB,float length,float gone,float opacity,float seed)
    { ink.Strip((rootA+endA)*.5f,(rootB+endB)*.5f,rootA-endA,rootB-endB,1,1,new Color(length,gone,0,opacity),41,uA,uB,null,seed); }
    // The moment of a strike on the floor (mode 43): a soft closed ring that runs out to `radius` (`front` 0..1) and the light inside it.
    public void Flash(Vector3 centre,float radius,float front,float fill,float ring,float opacity)
    { ink.Quad(centre,Vector3.right,Vector3.forward,radius*2.1f,radius*2.1f,new Color(front/1.05f,fill,ring,.55f*opacity),43);light.Quad(centre,Vector3.right,Vector3.forward,radius*2.1f,radius*2.1f,new Color(front/1.05f,fill,ring,.75f*opacity),43); }
    // What a blade swung with power leaves in the air (mode 42): the same columns as `Slash`, in long brush strokes. `highA`, `highB`: only that much of the breadth, from the inner side, is drawn there (the rest is under the floor).
    public void Brush(Vector3 innerA,Vector3 outerA,Vector3 innerB,Vector3 outerB,float ratio,float uA,float uB,float goneA,float goneB,float broadA,float broadB,float opacity,float seed,bool additive=false,float highA=1,float highB=1)
    {
        Vector3 topA=Vector3.LerpUnclamped(innerA,outerA,highA),topB=Vector3.LerpUnclamped(innerB,outerB,highB);
        (additive?light:ink).Strip((innerA+topA)*.5f,(innerB+topB)*.5f,topA-innerA,topB-innerB,1,1,new Color(ratio,goneA,broadA,opacity),42,uA,uB,new Color(ratio,goneB,broadB,opacity),seed,0,highA,highB);
    }
    // The same as a straight band from `a` to `b`, `half` metres to either side.
    public void Band(Vector3 a,Vector3 b,float half,float gather,float opacity)
    {
        const int Parts=12;var way=b-a;float length=way.magnitude;if(length<.05f||opacity<=0)return;way/=length;var across=Vector3.Cross(Vector3.up,way);float width=half*2/.95f;var colour=new Color(length/width,Mathf.Clamp01(gather),Mathf.Min(.45f,.45f*width/length),opacity);
        for(int mode=30;mode<=31;mode++)for(int i=0;i<Parts;i++){float u0=i/(float)Parts,u1=(i+1)/(float)Parts;var lift=Vector3.up*(.002f*(mode-30));ink.Strip(Vector3.Lerp(a,b,u0)+lift,Vector3.Lerp(a,b,u1)+lift,across,across,width,width,colour,mode,u0,u1,null,1);}
    }
    // A wide round pool whose edge is exactly `radius`: the grain of its darkness and its veins stay as fine as those of a small one.
    public void Disc(Vector3 centre,float radius,float gather,float opacity)
    {
        for(int mode=32;mode<=33;mode++)ink.Quad(centre+Vector3.up*(.002f*(mode-32)),Vector3.right,Vector3.forward,radius*2.06f,radius*2.06f,new Color(1,gather,Mathf.Max(1,radius/.9f),opacity),mode);
    }
    // The light of a moon that a disc of `radius` metres covers, all but a crescent `wide` metres broad toward `lit`: outside that disc.
    public void Crescent(Vector3 centre,Vector3 lit,float radius,float wide,float strength,float opacity)
    { float half=radius+wide+.35f;ink.Quad(centre,lit,Vector3.Cross(lit,Vector3.up),half*2,half*2,new Color(radius/half,wide/half,strength,opacity),36); }
    // The same disc cut in two along `chord` (modes 37 and 38), each half waning like the moon where it lies: the dark goes from the cut outward until only a thin bright crescent is left at the edge, its points at the two ends of the cut. `waned` 0..1; `cut` 0..1: how strongly the inner edge shines.
    public void Wane(Vector3 centre,Vector3 chord,float radius,float waned,float cut,float opacity)
    {
        float angle=Mathf.Atan2(chord.z,chord.x);var across=Vector3.Cross(chord,Vector3.up);for(int mode=37;mode<=38;mode++)ink.Quad(centre+Vector3.up*(.002f*(mode-37)),chord,across,radius*2.2f,radius*2.2f,new Color(Mathf.Max(1,radius/.9f),waned,cut,opacity),mode,0,1,angle);
    }
    // The same as a round pool of `radius` metres.
    public void Pool(Vector3 centre,float radius,float gather,float opacity)
    {
        for(int mode=32;mode<=33;mode++)ink.Quad(centre+Vector3.up*(.002f*(mode-32)),Vector3.right,Vector3.forward,radius*2.1f,radius*2.1f,new Color(1.3f,gather,1,opacity),mode);
    }
    // The tail of an arrow: strands of the sheath's own ink with its violet rims that come out of the sheath behind the arrow and run to points of their own. `length`: of the longest one; `whole` 1 while it flies, down to 0 as it goes out; `plain`: a shadow's small arrow, one strand without the rims.
    public void Tail(Vector3 centre,Vector3 x,Vector3 y,Vector3 front,float scale,float length,float age,float whole,bool plain)
    {
        const int Parts=14;int strands=plain?1:3;var normal=Vector3.Cross(x,y).normalized;
        for(int k=0;k<strands;k++)
        {
            float side=k==0?0:k==1?1:-1,own=length*(k==0?1:k==1?.74f:.58f)*Mathf.Lerp(.55f,1,whole),wide=(plain?.115f:k==0?.215f:.150f)*scale*(.35f+.65f*whole);
            Vector3 At(float s)
            {
                float back=1-s;                                     // s: 0 = the end of the strand, 1 = inside the sheath
                float aside=side*(.050f+.050f*Mathf.Sin(back*2.3f))*(1-back*.45f)+Mathf.Sin(back*(6.2f+k)-age*(11f+k*1.7f)+k*2.1f)*(plain?.022f:.040f)*back;
                return centre+x*(.05f*scale-back*own)+y*(aside*scale);
            }
            float Wide(float s)=>wide*(.10f+.90f*Mathf.Pow(s,.72f));
            for(int i=0;i<Parts;i++)
            {
                float s0=i/(float)Parts,s1=(i+1)/(float)Parts;var a=At(s0);var b=At(s1);
                var na=Vector3.Cross(normal,At(Mathf.Min(1,s0+.01f))-At(Mathf.Max(0,s0-.01f))).normalized;var nb=Vector3.Cross(normal,At(Mathf.Min(1,s1+.01f))-At(Mathf.Max(0,s1-.01f))).normalized;
                float u0=.03f+.97f*Mathf.Pow(s0,2.2f),u1=.03f+.97f*Mathf.Pow(s1,2.2f);             // full until shortly before its front end, which closes inside the sheath
                Strip(false,a+front,b+front,na,nb,Wide(s0)*1.1f,Wide(s1)*1.1f,new Color(.014f,.003f,.030f,.92f*whole),10,u0,u1);
                if(plain)continue;
                Strip(true,a+front*3,b+front*3,na,nb,Wide(s0)*1.1f,Wide(s1)*1.1f,new Color(.44f,.065f,1.02f,.62f*whole),11,u0,u1);
                Strip(false,a+front*2,b+front*2,na,nb,Wide(s0)*1.1f,Wide(s1)*1.1f,new Color(.42f,.085f,.90f,.60f*whole),11,u0,u1);          // additive light alone is lost on a pale floor
            }
        }
    }
    public void BlackStar(Vector3 centre,Vector3 x,Vector3 y,Vector3 front,float size,float opacity,float tilt)
    {
        var sx=x*Mathf.Cos(tilt)+y*Mathf.Sin(tilt);var sy=y*Mathf.Cos(tilt)-x*Mathf.Sin(tilt);
        Quad(false,centre+front*4,sx,sy,size,size,new Color(.006f,.002f,.012f,opacity*.98f),14);
        Quad(true,centre+front*5,sx,sy,size,size,new Color(.42f,.055f,.82f,opacity*.50f),15);
    }
    // The same connected body is used while nocked and flying. Core remains the
    // first light quad so shape and string alignment can be measured natively.
    public void Body(Vector3 centre,Vector3 x,Vector3 y,Vector3 front,float scale,float width,float age,float energy,float sheath=1)
    {
        Quad(true,centre+front*4,x,y,.34f*scale,.048f*scale,new Color(.92f,.40f,1.48f,.8f+energy*.2f),5);
        Quad(false,centre+front,x,y,.44f*scale,width*.78f,new Color(.014f,.003f,.032f,.94f),9);
        Quad(true,centre+front*2,x,y,.43f*scale,width*.64f*sheath,new Color(.36f,.05f,.82f,.18f*energy),9);
        Quad(true,centre+front*2,x,y,.46f*scale,width*sheath,new Color(.40f,.065f,.92f,.12f*energy),7);
        Quad(true,centre+front*3,x,y,.41f*scale,width*.46f*sheath,new Color(.50f,.11f,1.03f,.10f*energy),6);
        var normal=Vector3.Cross(x,y).normalized;
        for(int ribbon=0;ribbon<2;ribbon++)for(int i=0;i<10;i++)
        {
            float u0=i/10f,u1=(i+1)/10f;
            var a=BodyPoint(centre,x,y,scale,age,ribbon,u0);var b=BodyPoint(centre,x,y,scale,age,ribbon,u1);var d=b-a;
            var acrossA=BodyAcross(centre,x,y,normal,scale,age,ribbon,u0);var acrossB=BodyAcross(centre,x,y,normal,scale,age,ribbon,u1);
            float w=(ribbon==0?.105f:.078f)*scale;
            Strip(false,a+front,b+front,acrossA,acrossB,w*1.4f,new Color(.014f,.003f,.030f,.90f),10,u0,u1);
            Strip(true,a+front*3,b+front*3,acrossA,acrossB,w*1.4f*sheath,new Color(.44f,.065f,1.02f,.30f*energy),11,u0,u1);
        }
    }
    private static Vector3 BodyPoint(Vector3 centre,Vector3 x,Vector3 y,float scale,float age,int ribbon,float u)
    {
        float envelope=Mathf.Sin(u*Mathf.PI),sign=ribbon==0?1:-1;
        float side=sign*(.048f+Mathf.Sin(age*2.2f+u*4.8f+ribbon*1.7f)*.016f)*envelope;
        return centre+x*Mathf.Lerp(ribbon==0?-.24f:-.20f,ribbon==0?.12f:.17f,u)*scale+y*side*scale;
    }
    private static Vector3 BodyAcross(Vector3 centre,Vector3 x,Vector3 y,Vector3 normal,float scale,float age,int ribbon,float u)
    {
        var d=BodyPoint(centre,x,y,scale,age,ribbon,Mathf.Min(1,u+.001f))-BodyPoint(centre,x,y,scale,age,ribbon,Mathf.Max(0,u-.001f));
        return Vector3.Cross(normal,d).normalized;
    }
    public void End(){ink.End();light.End();}
    public void Clear(){if(disposed)return;Begin(0);End();}
    public void Dispose(){if(disposed)return;disposed=true;ink.Dispose();light.Dispose();}
    private static void Destroy(UnityEngine.Object o){if(o==null)return;if(Application.isPlaying)UnityEngine.Object.Destroy(o);else UnityEngine.Object.DestroyImmediate(o);}
}
#endif
