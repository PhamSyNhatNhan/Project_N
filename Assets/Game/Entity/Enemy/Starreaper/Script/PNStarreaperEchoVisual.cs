#if UNITY_5_3_OR_NEWER
using System;
using EveEngine;
using UnityEngine;
using UnityEngine.Rendering;

// A presentation-only puppet, with its own area clock. It never selects a
// target or launches a projectile. Atlas/actor mesh are borrowed, not copied.
// Two of them: Tan Anh's stays where the body just was and dissolves; the ring's are torn off the Starreaper's own shadow (`Torn`): a streak of darkness runs over the
// floor round the target, stops as a pool and rises out of it, its bow lights up when its turn comes, and after its arrow it falls back into the pool.
public sealed class PNStarreaperEchoVisual : IDisposable
{
    public const float DissolveSeconds=.65f;
    private readonly GameObject root,copy;
    private readonly PNVisualActor actor;
    private readonly PNStarreaperPresentation bow;
    private readonly Material ink,weapon;
    private readonly MeshFilter filter;private readonly MeshRenderer renderer;
    private readonly PNStarreaperEnergyMesh dust;private readonly Transform owner;private PNStarreaperEnergyMesh floor;
    private const float RiseSeconds=.24f,FallSeconds=.26f,Turn=.42f;                       // out of the pool, back into it, and how long before its arrow it lights up
    private bool torn;private Vector3 tornFrom,tornCentre;private float runs,size=1;private bool linesHidden;
    private MeshRenderer[] bowRenderers;
    private float age,delay,gap,shotAge=-10,tail;
    private bool running,dissolving,disposed;
    private Vector3 aim=Vector3.right;
    public PNVisualActor Actor=>actor;
    public PNStarreaperEchoVisual(Transform parent,EveRegistryHub hub,EveId appearance)
    {
        owner=parent;root=new GameObject("Starreaper echo");root.layer=parent.gameObject.layer;root.transform.SetParent(parent,false);
        try
        {
            actor=root.AddComponent<PNVisualActor>();actor.Bind(hub.Get<PNVisualAppearanceDefinition>().Get(appearance),hub,Vector3.zero);
            PNVisualSystem.Unregister(actor);actor.HideStrings();actor.SetRate(0);
            ink=Make("Starreaper echo ink",1);weapon=Make("Starreaper echo bow",2);
            copy=new GameObject("Echo atlas silhouette");copy.layer=root.layer;copy.transform.SetParent(root.transform,false);
            filter=copy.AddComponent<MeshFilter>();renderer=copy.AddComponent<MeshRenderer>();renderer.sharedMaterial=ink;renderer.shadowCastingMode=ShadowCastingMode.Off;renderer.receiveShadows=false;
            dust=new PNStarreaperEnergyMesh(root.transform,"Echo dust");
            bow=root.AddComponent<PNStarreaperPresentation>();bow.BindEchoActor(actor);
        }
        catch{Dispose();throw;}
    }
    private static Material Make(string name,float mode)
    {
        var m=new Material(Resources.Load<Shader>("PNStarreaperPierce")){name=name,hideFlags=HideFlags.HideAndDontSave,renderQueue=3011};
        m.SetFloat("_EchoMode",mode);m.SetFloat("_DstBlend",10);m.SetTexture("_RainNoiseTex",Resources.Load<Texture2D>("StarreaperVfx/RainNoise"));return m;
    }
    // Torn off the shadow of the Starreaper that stood at `from`, round `centre`, to where this one stands; it rises after `RunSeconds`, a later shooter a little later.
    public void Torn(Vector3 from,Vector3 centre)
    {
        if(disposed||shotAge>=0)return;torn=true;tornFrom=from;tornCentre=centre;runs=.26f+.30f*Mathf.Clamp(delay-1,0,1);if(delay<.8f)runs=Mathf.Min(runs,delay*.3f);
        if(floor==null){floor=new PNStarreaperEnergyMesh(owner,"Torn shadow");floor.OnFloor();}
        ink.SetTexture("_NoiseTex",Resources.Load<Texture2D>("StarweaverVfx/Noise"));bow.BeginDraw(delay,aim,true);bow.SetAge(age);bow.Tick(0);
    }
    public bool IsTorn=>torn;
    public float RunSeconds=>runs;
    public void Begin(bool left,float seconds,float interval)
    {
        torn=false;age=tail=0;shotAge=-10;delay=seconds;gap=interval;running=true;dissolving=false;
        root.SetActive(true);actor.SetFacingLeft(left);actor.Play("pierce_charge",true);actor.SetPhase(0);
        aim=left?Vector3.left:Vector3.right;bow.BeginDraw(delay,aim,false);bow.Tick(0);
        bowRenderers=root.GetComponentsInChildren<MeshRenderer>();
        foreach(var r in bowRenderers)if(r!=actor.Renderer&&r!=renderer&&r.transform.parent!=null&&(r.name.Contains("armour")||r.name=="Starreaper violet bow"))r.sharedMaterial=weapon;
        PNViewCamera.Updated+=OnView;Advance(0,0);
    }
    // As big as the shadow's body (body_scale, which it inherits from the Starreaper it is a copy of).
    public void SetSize(float value){size=value;if(!disposed&&root!=null)Stand();}
    // How much of its height stands above the pool.
    private float Tall=>!torn?1:dissolving?1-Mathf.SmoothStep(0,1,tail/FallSeconds):Mathf.Clamp01(age-runs>0?1+Mathf.Exp(-(age-runs)*13)*-Mathf.Cos((age-runs)*15):0);
    private void Stand(){float tall=Mathf.Max(.02f,Tall);root.transform.localScale=new Vector3(size*(1+.35f*(1-tall)),size*tall,size);}
    public static bool IsLeft(Vector3 look){var camera=PNViewCamera.Current;return Vector3.Dot(look,camera!=null?camera.transform.right:Vector3.right)<0;}
    // Told where it will shoot and when, before it does: it turns that way with its bow.
    public void Aim(Vector3 look,float seconds)
    {
        if(!running||disposed||shotAge>=0||look.sqrMagnitude<1e-6f)return;
        aim=look;delay=seconds;actor.SetFacingLeft(IsLeft(look));bow.BeginDraw(delay,aim,torn);bow.SetAge(age);bow.Tick(0);
    }
    // 0 = whole, 1 = gone (not there yet, or not any more).
    public float Gone=>!running?1:torn?(dissolving?Mathf.Clamp01((tail-.08f)/(FallSeconds-.06f)):age<runs?1:1-Mathf.Clamp01((age-runs)/(RiseSeconds*.6f))):dissolving?Mathf.Clamp01(tail/DissolveSeconds):0;
    // 0..1: its turn is coming.
    private float Coming=>!torn||shotAge>=0?0:Mathf.SmoothStep(0,1,Mathf.InverseLerp(delay-Turn,delay-.04f,age));
    public void Shot(Vector3 heading)
    {
        aim=heading;var camera=PNViewCamera.Current;
        actor.SetFacingLeft(Vector3.Dot(heading,camera!=null?camera.transform.right:Vector3.right)<0);
        bow.SetAim(heading);bow.SetAge(delay);bow.Tick(0);bow.Release();
        actor.Play("pierce_release",true);actor.SetPhase(0);shotAge=age;
    }
    public void Dissolve(){if(!running)return;dissolving=true;tail=0;bow.EndPose();}
    public void Advance(float seconds,float dt)
    {
        if(!running||disposed)return;age=seconds;if(dissolving)tail+=Mathf.Max(0,dt);
        float since=age-shotAge;
        if(shotAge<0){actor.SetPhase(Mathf.Clamp01(age/delay));bow.SetAge(age);}
        else if(since<gap){actor.SetPhase(Mathf.Clamp01(since/Mathf.Max(.01f,gap)));}
        actor.Tick(Mathf.Max(0,dt));bow.Tick(Mathf.Max(0,dt));OnView();
    }
    private void OnView(){Render(PNViewCamera.Current);}
    public void Render(Camera camera)
    {
        if(!running||disposed||camera==null)return;Stand();
        var facing=actor.GetComponent<PNCameraFacingTarget>();facing.ViewCamera=camera;facing.Align();bow.Tick(0);
        actor.Renderer.enabled=false;filter.sharedMesh=actor.Mesh;
        copy.transform.SetPositionAndRotation(actor.transform.position,actor.transform.rotation);copy.transform.localScale=Vector3.one;
        ink.SetTexture("_MainTex",actor.Renderer.sharedMaterial.GetTexture("_MainTex"));
        float dissolve=Gone;bool hide=torn&&dissolve>.35f;
        if(hide!=linesHidden){linesHidden=hide;foreach(var l in root.GetComponentsInChildren<LineRenderer>(true))l.forceRenderingOff=hide;foreach(var m in bowRenderers)if(m!=null&&m.name.StartsWith("Xuyen Tinh charge"))m.forceRenderingOff=hide;}
        ink.SetFloat("_EchoVein",torn?.55f+.95f*Coming:0);
        ink.SetFloat("_FxTime",age);ink.SetFloat("_EchoDissolve",dissolve);ink.SetFloat("_EchoHeight",Mathf.Max(.1f,actor.Mesh.bounds.max.y));
        weapon.SetFloat("_FxTime",age);weapon.SetFloat("_EchoDissolve",Mathf.SmoothStep(0,1,Mathf.InverseLerp(.65f,1,dissolve)));weapon.SetFloat("_EchoGlow",torn&&shotAge<0?.30f+1.30f*Coming:shotAge<0?Mathf.Clamp01(age/delay)*.35f:Mathf.Exp(-(age-shotAge)*18)*.65f);
        dust.Begin(age);
        var right=camera.transform.right;var up=camera.transform.up;var front=-camera.transform.forward*.004f;
        for(int i=0;i<14;i++)
        {
            float u=Mathf.Repeat(age*.5f+i*.618034f,1),a=i*2.39996f;
            float level=dissolving?dissolve*.48f:u*.45f;
            var at=root.transform.position+right*(Mathf.Sin(a)*(.11f+(dissolving?tail*.34f:0)))+Vector3.up*(level+u*.08f);
            float opacity=(dissolving?1-dissolve:torn?.40f*(1-dissolve):.40f)*Mathf.Sin(u*Mathf.PI);
            if(i%4==0)dust.BlackStar(at,right,up,front,.025f,opacity,a);
            else dust.Quad(true,at+front,right,up,.009f,.009f,new Color(.45f,.14f,.9f,opacity*.50f),3);
        }
        dust.End();if(torn)OnFloor();
        if(dissolving&&tail>=DissolveSeconds)Stop();
    }
    // The streak that runs to its place, and the pool it stands in.
    private void OnFloor()
    {
        floor.Begin(age);var at=root.transform.position;at.y=owner.position.y+.02f;
        float here=dissolving?1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(FallSeconds,DissolveSeconds,tail)):Mathf.Clamp01((age-runs+.10f)/.12f);
        float wide=dissolving?.19f+.15f*Mathf.SmoothStep(0,1,tail/FallSeconds):Mathf.Lerp(.10f,.19f,Mathf.Clamp01((age-runs+.10f)/.16f))+.11f*Mathf.Exp(-Mathf.Pow((age-runs-.06f)*13,2));
        if(here>0)floor.Pool(at,wide*size,dissolving?.55f:.25f+.40f*Coming,here*(dissolving?.9f:.75f));
        float head=Mathf.Clamp01(age/Mathf.Max(.01f,runs)),end=Mathf.Clamp01((age-.13f)/Mathf.Max(.01f,runs));
        if(end<1&&head>end&&!dissolving)
        {
            var a=tornFrom-tornCentre;var z=at-tornCentre;a.y=z.y=0;float ra=a.magnitude,rz=z.magnitude,turn=Vector3.SignedAngle(a,z,Vector3.up);if(turn<-172)turn+=360;
            Vector3 Along(float v){v=Mathf.SmoothStep(0,1,v);var way=Quaternion.AngleAxis(turn*v,Vector3.up)*(ra>1e-3f?a/ra:Vector3.forward)*Mathf.Lerp(ra,rz,v);return new Vector3(tornCentre.x+way.x,at.y,tornCentre.z+way.z);}
            const int Parts=20;for(int i=0;i<Parts;i++)
            {
                float s0=i/(float)Parts,s1=(i+1)/(float)Parts,v0=Mathf.Lerp(end,head,s0),v1=Mathf.Lerp(end,head,s1);var p0=Along(v0);var p1=Along(v1);
                var n0=Vector3.Cross(Vector3.up,Along(Mathf.Min(1,v0+.01f))-Along(Mathf.Max(0,v0-.01f))).normalized;var n1=Vector3.Cross(Vector3.up,Along(Mathf.Min(1,v1+.01f))-Along(Mathf.Max(0,v1-.01f))).normalized;
                float w0=.34f*size*(.12f+.88f*Mathf.Pow(s0,.7f)),w1=.34f*size*(.12f+.88f*Mathf.Pow(s1,.7f)),u0=.03f+.97f*Mathf.Pow(s0,2.2f),u1=.03f+.97f*Mathf.Pow(s1,2.2f);var lift=Vector3.up*.003f;
                floor.Strip(false,p0,p1,n0,n1,w0,w1,new Color(.014f,.003f,.030f,.92f),10,u0,u1);
                floor.Strip(false,p0+lift,p1+lift,n0,n1,w0,w1,new Color(.46f,.095f,.98f,.85f),11,u0,u1);
            }
        }
        floor.End();
    }
    public void Stop(){if(!running)return;running=false;PNViewCamera.Updated-=OnView;dust.Clear();floor?.Clear();root.SetActive(false);}
    public void Dispose()
    {
        if(disposed)return;Stop();disposed=true;bow?.Dispose();dust?.Dispose();floor?.Dispose();
        Destroy(ink);Destroy(weapon);Destroy(root);
    }
    private static void Destroy(UnityEngine.Object o){if(o==null)return;if(Application.isPlaying)UnityEngine.Object.Destroy(o);else UnityEngine.Object.DestroyImmediate(o);}
}
#endif
