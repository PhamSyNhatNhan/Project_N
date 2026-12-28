#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;

// A Starforger star as a summon (Docs/StrikeBlastPlan.md U2; the character `project_n:starforger_star`, its timing in the character's `star` block, schema PNStarforgerCombatContent.ValidateStarInput).
// It is an entity of its own: a PNBehaviorSkill runs this behavior on the star's entity clock and only the authority runs it (the runner's CanThink); the star has no health and cannot be hit, lives the summon's
// `lifetime` (the skill's registered number) and every `interval` seconds shoots one bolt at the nearest hostile within `range` (first shot `firstDelay` + slot * `stagger` after it appeared; the slot is the number
// in its group name). The shot itself is the star's registered skill `starforger_star_bolt` (a projectile_action over create_projectile): the damage is read from the star's own attack power, which the star
// inherits from the Starforger when it is made (PNSummonInherit). DEPENDENT: no KeepWhenOwnerGone, so the owner's death, unload or leaving the world retires it. The slam asks every star for one extra bolt
// toward its landing (FireToward), which ignores `range` and does not move the rhythm. What it looks like is PNStarforgerStarLook, on every machine; this behavior only moves it.
[DisallowMultipleComponent]
public sealed class PNStarforgerStarSummon : PNEnemyBehavior
{
    private PNSummon summon; private PNStat stat; private PNProjectileManager projectiles; private PNCombatSource source; private PNTargetRule rule; private EveEntityId ownerId;
    private float interval, range, age, nextShot; private int slot = -1; private bool started; private Vector3 position;
    private PNStarforgerStarLook look;
    public override IEnumerable<EveId> SkillIds => new[] { PNStarforgerCombatContent.StarBolt };
    public int Slot => slot;
    public float Age => age;
    public void Release() => Reset();                         // an Edit Mode fixture calls it itself (Edit Mode runs neither OnDisable nor OnDestroy)
    public bool IsRunning => started && summon != null && summon.IsActive && !summon.IsRetiring;
    public bool Started => started;
    public int Shots { get; private set; }
    public void RenderVisual(Camera camera) { if (look != null) look.Render(camera); }
    protected override void OnDisable() { try { base.OnDisable(); } finally { Reset(); } }
    private void OnDestroy() => Reset();
    private void Reset()
    {
        if (look != null) look.Clear(); look = null; summon = null; stat = null; source = null; projectiles = null; rule = default; slot = -1; started = false; age = 0; Shots = 0;
    }

    // First tick of the runner: read the character's block and the owner. No owner at all (unloaded before the star existed) or a group that is no slot: nothing to shoot for, retire.
    public override void Enter()
    {
        summon = GetComponent<PNSummon>(); stat = GetComponent<PNStat>(); source = summon != null ? summon.OwnerSource : null; var owner = source?.LoadedSource;
        if (summon == null || !summon.IsActive || summon.IsRetiring || owner == null || stat == null || !PNStarforgerCombatContent.TrySlot(summon.Group, out slot)) { summon?.Retire(); return; }
        var registry = EveRegistrySession.Context.Registry;
        var block = (registry.Characters.Get(stat.CharacterId).Data as JObject)?["star"] ?? throw new InvalidOperationException("Character " + stat.CharacterId + " has no star block.");
        PNStarforgerCombatContent.ValidateStarInput(block); var o = (JObject)block;
        interval = o["interval"].Value<float>(); range = o["range"].Value<float>();
        ownerId = owner.EntityId; rule = PNTargetRules.For(stat); position = transform.position;
        nextShot = PNStarforgerPlanner.FirstShot(o["firstDelay"].Value<float>(), o["stagger"].Value<float>(), slot);
        projectiles = PNProjectileManager.Resolve(EveRegistrySession.Context, gameObject.scene);
        age = 0; Shots = 0;
        var forge = owner.GetComponent<PNStarforgerPresentation>(); look = GetComponent<PNStarforgerStarLook>(); if (look != null) look.Drive(position, forge != null ? forge.ForgePosition : position + Vector3.up * .2f);
        started = true;
    }
    // One step of `delta` seconds of the star's entity time (the runner calls it; a fixture calls PNBehaviorSkill.Advance).
    public override void Tick(float delta)
    {
        if (!started || summon == null || !summon.IsActive || summon.IsRetiring) return;
        age += delta;
        while (age >= nextShot)
        {
            nextShot += interval;
            var toward = NearestHostile();
            if (toward.HasValue) Fire(toward.Value);          // no target in range: the shot is skipped, the rhythm goes on
        }
        float lead = nextShot - age;
        float charge = lead >= 0 && lead < .15f && NearestHostile().HasValue ? 1 - lead / .15f : 0;
        if (look != null) look.Step(age, charge);
    }
    public override void Exit(PNEnemyBehaviorExit reason) { }
    // The planar direction to the nearest living hostile (the star's target rule: Aggro within its target layers) within `range`, or null.
    private Vector3? NearestHostile()
    {
        var target = PNTargetSelector.Select(projectiles.Targets.Acquire(GetComponent<EveEntityIdentity>().World), new PNTargetQuery
        { Origin = position, Range = range, LayerMask = stat.TargetLayers.Mask, Rule = rule, Exclude = ownerId, Planar = true });
        if (target == null) return null;
        var d = target.transform.position - position; d.y = 0;
        return d.sqrMagnitude > 1e-8f ? d.normalized : (Vector3?)null;
    }
    // One extra bolt toward `point` (the slam's landing), whatever the range; false when the star is not running.
    public bool FireToward(Vector3 point)
    {
        if (!started || summon == null || !summon.IsActive || summon.IsRetiring) return false;
        var d = point - position; d.y = 0; if (d.sqrMagnitude < 1e-8f) return false;
        return Fire(d.normalized);
    }
    // The bolt is the star's registered skill; the runner admits it (authority only, the star's own control rights) and the registered Action creates the projectile.
    private bool Fire(Vector3 heading)
    {
        if (Context == null || !Context.IsCurrent || !Context.Owner.CanExecuteBehavior) return false;
        var admission = Context.TryCast(PNStarforgerCombatContent.StarBolt, heading, PNEnemyActionExecution.Instant, out _, null, null, position + Vector3.up * .2f);
        if (admission != PNEnemyCastAdmission.Started) return false;
        Shots++; return true;
    }
}

// The star's picture, owned by one PNStarforgerStarLook: a gold four-point star that bobs, with a soft glow, and a short flash when it shoots. Camera-facing, on the project's own star effect shader.
public sealed class PNStarforgerStarVisual
{
    private readonly GameObject root; private readonly PNStarforgerStarBody body; private float age,charge,shotAt=-10; private Vector3 position,shotDirection,birthOrigin; private bool disposed,running; private readonly PNStarreaperEnergyMesh sparks;
    public PNStarforgerStarVisual(Transform parent, int layer)
    {
        root = new GameObject("Starforger star visual"); root.layer = layer; root.transform.SetParent(parent, false);
        body=new PNStarforgerStarBody(root.transform,layer);
        sparks=new PNStarreaperEnergyMesh(root.transform,"Starforger star sparks");root.SetActive(false);
    }
    public void Begin(Vector3 at,Vector3? origin=null)
    {
        if(disposed)return;Stop();position=at;birthOrigin=origin??(at+Vector3.up*.2f);age=charge=0;shotAt=-10;shotDirection=Vector3.zero;running=true;root.SetActive(true);PNViewCamera.Updated+=OnView;OnView();
    }
    public void Flash(Vector3 direction,float seconds){shotAt=seconds;shotDirection=direction;}
    public void Advance(float seconds,float energy=0){if(disposed||!running)return;age=seconds;charge=Mathf.Clamp01(energy);OnView();}
    private void OnView(){Render(PNViewCamera.Current);}
    public void Render(Camera camera)
    {
        if(disposed||!running||camera==null)return;
        float shot=Mathf.Exp(-Mathf.Max(0,age-shotAt)*22),birth=1-Mathf.Exp(-age*16);
        float birthFlare=1-Mathf.SmoothStep(0,1,Mathf.Clamp01(age/.30f));
        float pop=birth*(1+.18f*Mathf.Sin(Mathf.Min(1,age/.32f)*Mathf.PI));
        float bob=Mathf.Sin(age*2.4f)*.018f*(1-Mathf.Max(charge,shot));
        float size=.2f*pop*(1+.12f*charge+.12f*shot),spin=Mathf.Sin(age*1.3f)*8;
        // Aligned with the existing physical muzzle at +0.2m; no projectile physics change.
        float arrival=Mathf.SmoothStep(0,1,Mathf.Clamp01(age/.28f));
        var at=Vector3.Lerp(birthOrigin,position+Vector3.up*(.2f+bob),arrival)+Vector3.up*(Mathf.Sin(arrival*Mathf.PI)*.08f)-shotDirection*(shot*.025f);
        body.Place(camera,at,size,spin,(.36f+.18f*birthFlare+.15f*charge+.12f*shot)*birth,.25f+.5f*birthFlare+.4f*charge+.35f*shot);
        var right=camera.transform.right;var up=camera.transform.up;var front=-camera.transform.forward*.004f;sparks.Begin(age);
        float appear=1-Mathf.Clamp01(age/.45f);
        sparks.Quad(true,at+front,right,up,.48f,.36f,new Color(3.0f,2.1f,.8f,Mathf.Exp(-Mathf.Max(0,age-.025f)*32)),2);
        if(age<.22f)sparks.Quad(true,at+front*2,right,up,.40f,.32f,new Color(1.15f,.35f,1.8f,appear*.8f),21,frame:Mathf.Clamp01(age/.22f)*3);
        for(int i=0;i<12;i++)
        {
            float a=i*2.39996f;var dir=right*Mathf.Cos(a)+up*Mathf.Sin(a);
            var point=at+dir*(.035f+(1-appear)*.22f)+Vector3.up*(-age*age*.25f);
            sparks.Quad(true,point+front,dir,Vector3.Cross(camera.transform.forward,dir),.065f*appear,.03f,new Color(2.0f,1.3f,.38f,appear),1);
            if(i%3==0)sparks.Quad(true,point+front,right,up,.04f*appear,.04f*appear,new Color(1.8f,1.2f,.45f,appear),3);
        }
        if(charge>0||shot>.005f)
        {
            float c=Mathf.Max(charge,shot);
            sparks.Quad(true,at+front*2,right,up,.20f,.20f,new Color(2.1f,1.6f,.6f,c*.7f),3);
            for(int i=0;i<5;i++)
            {
                float a=i*2.39996f-age*2;var dir=right*Mathf.Cos(a)+up*Mathf.Sin(a);var point=at+dir*(.14f*(1-charge));
                sparks.Quad(true,point+front,right,up,.018f,.018f,new Color(1.8f,.95f,.3f,c*.8f),3);
            }
        }
        sparks.End();
    }
    public void Stop(){if(!running)return;running=false;PNViewCamera.Updated-=OnView;sparks?.Clear();if(root!=null)root.SetActive(false);}
    public void Dispose()
    {
        if (disposed) return;Stop(); disposed = true;sparks?.Dispose();
        if (root != null) { if (Application.isPlaying) UnityEngine.Object.Destroy(root); else UnityEngine.Object.DestroyImmediate(root); }
        body?.Dispose();
    }
}
#endif
