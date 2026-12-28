#if UNITY_5_3_OR_NEWER
using UnityEngine;
[DefaultExecutionOrder(200)]
public sealed class PNStarweaverPresentation:MonoBehaviour
{
    [SerializeField] private Transform weapon;
    [SerializeField, Min(0f)] private float hoverHeight=.025f, hoverWidth=.012f;
    [SerializeField, Min(.1f)] private float hoverPeriod=2.8f;
    [SerializeField, Min(0f)] private float rockDegrees=9f;
    private PNVisualBody body;
    private PNVisualActor owner;
    private float phase,castAge,castWindup;
    private bool casting,triangle,weaving;
    private float webInterval,webSnap,webGlow;private int webCount;
    private Vector3 castDirection;
    public bool HasWeapon=>weapon!=null;
    public Vector3 EyePosition=>weapon!=null?weapon.TransformPoint(new Vector3(0,.075f,0)):transform.position+Vector3.up*.3f;
    public Vector3 TipPosition=>weapon!=null?weapon.TransformPoint(new Vector3(0,-.16f,0)):EyePosition;
    public void SetCastVisual(bool constellation,float age,float windup,Vector3 direction)
    {casting=true;weaving=false;triangle=constellation;castAge=age;castWindup=windup;castDirection=direction;}
    // The web (Sidus): the needle is held up over the body like a spindle. It dips toward one side and the other as each needle of the web leaves, trembles while the threads tighten and is pulled down hard at the snap.
    public void SetWebVisual(float age,float windup,float interval,int count,float snapAt,float glow)
    {weaving=true;casting=false;castAge=age;castWindup=windup;webInterval=interval;webCount=count;webSnap=snapAt;webGlow=glow;}
    public void EndCastVisual(){casting=weaving=false;if(isActiveAndEnabled)TickWeapon(0);}
    private PNStarWeaponLight light;private float shine,clock;private readonly float[] blows=new float[12];
    private void Shining(float dt)
    {
        clock+=dt;int n=0;
        if(casting)blows[n++]=castWindup;
        else if(weaving){for(int i=0;i<webCount&&n<blows.Length-1;i++)blows[n++]=castWindup+i*webInterval;blows[n++]=webSnap;}
        shine=n>0?PNStarWeaponLight.Rhythm(castAge,blows,n):Mathf.Max(0f,shine-dt/PNStarWeaponLight.Out);
        if(light==null){if(shine<=0f)return;var mesh=weapon.GetComponent<MeshFilter>()?.sharedMesh;if(mesh==null)return;light=new PNStarWeaponLight(weapon,mesh,weapon.gameObject.layer,.05f,PNStarWeaponLight.Violet);}
        light.Set(shine,clock,PNViewCamera.Current);
    }
    private void OnDestroy(){light?.Dispose();light=null;}
    private void Awake(){body=GetComponent<PNVisualBody>();}
    private void LateUpdate()
    {
        if(body==null)body=GetComponent<PNVisualBody>();
        if(body!=null&&body.Actor!=null)TickWeapon(body.Actor.ClockDelta());
    }
    private void OnDisable(){owner=null;phase=0f;casting=weaving=false;shine=0f;light?.Set(0f,0f,null);}
    public static float WeaveThrust(float progress)
    {
        if(progress<.76f)return -.075f*Mathf.SmoothStep(0,1,Mathf.Clamp01(progress/.76f));
        if(progress<1)return Mathf.Lerp(-.075f,.10f,Mathf.Pow((progress-.76f)/.24f,.7f));
        return .10f*(1-Mathf.SmoothStep(0,1,Mathf.Clamp01((progress-1)/.55f)));
    }
    // Presentation only: use the same entity clock as the puppet; no wall-time drift on pause.
    public void TickWeapon(float dt)
    {
        if(body==null)body=GetComponent<PNVisualBody>();var actor=body!=null?body.Actor:null;
        if(weapon==null||actor==null)return;
        if(owner!=actor){owner=actor;phase=0f;}
        phase=Mathf.Repeat(phase+Mathf.Max(0f,dt)*Mathf.PI*2f/Mathf.Max(.1f,hoverPeriod),Mathf.PI*2f);
        float side=actor.FacingLeft?-1:1;
        float lift=Mathf.Sin(phase),drift=Mathf.Sin(phase*2f);
        weapon.position=actor.transform.TransformPoint(new Vector3(side*(.23f+hoverWidth*drift),.22f+hoverHeight*lift,-.025f));
        float angle=side*(-25f+rockDegrees*Mathf.Sin(phase+.45f));
        if(casting)
        {
            float progress=castAge/castWindup;var local=actor.transform.InverseTransformDirection(castDirection);
            float aim=triangle?-side*12:Mathf.Atan2(local.x,-local.y)*Mathf.Rad2Deg;
            float aimBlend=Mathf.SmoothStep(0,1,Mathf.Clamp01(progress/.85f));
            if(!triangle&&progress>1)aimBlend*=1-Mathf.SmoothStep(0,1,Mathf.Clamp01((progress-1)/.55f));
            angle=Mathf.LerpAngle(angle,aim,aimBlend);
            float twitch=0;if(triangle)for(int i=0;i<3;i++)if(progress>=.86f+i*.04f)twitch+=Mathf.Exp(-(progress-(.86f+i*.04f))*100);
            angle+=side*twitch*5;weapon.position+=actor.transform.up*twitch*.008f;
            if(!triangle)
            {
                // Cock backwards, then thrust to the release pose at exactly the registered windup.
                float thrust=WeaveThrust(progress);
                weapon.position+=castDirection.normalized*thrust;
            }
        }
        if(weaving)
        {
            float raised=Mathf.SmoothStep(0,1,Mathf.Clamp01(castAge/Mathf.Max(.01f,castWindup))),after=castAge-webSnap,pull=Mathf.SmoothStep(0,1,Mathf.Clamp01(1-(webSnap-castAge)/Mathf.Max(.01f,webGlow)));
            if(after>0)raised*=1-Mathf.SmoothStep(0,1,Mathf.Clamp01((after-.16f)/.24f));
            float dip=0;for(int i=0;i<webCount;i++){float since=castAge-castWindup-i*webInterval;if(since>=0&&since<.6f)dip+=(i%2==0?1:-1)*Mathf.Exp(-since*9)*Mathf.Sin(Mathf.Min(1,since/.05f)*Mathf.PI*.5f);}
            float yank=after>0?Mathf.Sin(Mathf.Clamp01(after/.07f)*Mathf.PI*.5f)*(1-Mathf.SmoothStep(0,1,Mathf.Clamp01((after-.10f)/.26f))):0;
            var held=actor.transform.TransformPoint(new Vector3(side*(.17f+.012f*drift)+dip*.03f,.47f+.016f*lift+.035f*pull-.20f*yank,-.03f));
            weapon.position=Vector3.Lerp(weapon.position,held,raised);
            angle=Mathf.LerpAngle(angle,dip*17+4*Mathf.Sin(phase*2)*(1-pull)+Mathf.Sin(castAge*70)*1.6f*pull+side*38*yank,raised);
        }
        weapon.rotation=actor.transform.rotation*Quaternion.Euler(0,0,angle);
        weapon.localScale=actor.transform.localScale;   // the weapon is as big as the body (body_scale)
        Shining(Mathf.Max(0f,dt));
    }
}
#endif
