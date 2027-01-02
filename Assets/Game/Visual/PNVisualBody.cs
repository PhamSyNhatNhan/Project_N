#if UNITY_5_3_OR_NEWER
using System;
using EveEngine;
using UnityEngine;

// EN: Puts a rig puppet on an entity whose character declares `body.visual` (Docs/VisualPlan.md P4): the prefab's own sprite stays authored but is switched off, a PNVisualActor
//     child draws the body instead, the capsule takes the build's size (feet stay where they were), and the movement/hurt/death of the
//     entity drive the puppet's states (position and replicated health, so a replica needs nothing extra on the wire). A character without `body.visual` is untouched. The factory calls Begin after configuring an entity and Clear when it returns to the pool.
// VI: Gắn con rối rig lên entity có `body.visual`: tắt sprite cũ, vẽ bằng PNVisualActor, capsule theo build, bóng theo build, chuyển động/bị đánh/chết của entity điều khiển trạng thái.
[DisallowMultipleComponent]
public sealed class PNVisualBody : MonoBehaviour, IPNGlowSurface, IPNInkSurface
{
    // Temporary inks asked for by looks and Buff presenters (PNVisualInkSwap.cs). Kept here, not on the puppet, so they carry over to a puppet made later; a body without one shows nothing.
    private readonly PNInkSwapStack inks = new PNInkSwapStack();
    public int AddInk(PNVisualInkSwapDefinition swap) { int handle = inks.Add(swap); WearInk(); return handle; }
    public void RemoveInk(int handle) { if (inks.Remove(handle)) WearInk(); }
    private void WearInk() { if (Active) picture.SetInk(inks.Worn?.Ink ?? default); }

    // Glows asked for by looks (PNGlowLook): the puppet draws and animates them.
    public bool GlowReady => Active;
    public int AddGlow(PNVisualGlowDefinition glow, Func<double?> remaining)
    {
        if (!Active || glow == null) return 0;
        Color Shade(PNVisualColor c) => new Color(c.R, c.G, c.B, c.A);
        return picture.AddGlow(new PNVisualGlow
        {
            Parts = glow.Parts, Key = glow.Key.HasValue ? Shade(glow.Key.Value) : (Color?)null, Tolerance = glow.Tolerance,
            Color = Shade(glow.Color), Core = Shade(glow.Core), Amount = glow.Amount, Spill = glow.Spill, Spread = glow.Spread, Priority = glow.Priority,
            Rise = glow.Rise, Release = glow.Release, PulseDepth = glow.PulseDepth, PulseRate = glow.PulseRate, Remaining = remaining, Warning = glow.WarningSeconds,
        });
    }
    public void RemoveGlow(int handle, bool now) { if (Active) picture.RemoveGlow(handle, now); }

    [SerializeField] private Transform visual;          // the authored sprite object, switched off while a puppet is drawn
    [SerializeField] private CapsuleCollider capsule;
    [SerializeField, Min(0f)] private float walkSpeed = .08f, runSpeed = 1.1f;   // m/s of the entity; below walkSpeed it stands
    // A position that does not change for a frame is not a stop: physics steps and replicated positions arrive less often than frames are drawn.
    public const float StillSeconds = .1f;
    private float stillTimer, moveSpeed; private PNPhysicsPose pose;

    private IPNBodyPicture picture; private PNVisualActor actor; private PNStat stat; private Vector3 lastPosition; private bool hasLast, dead, savedCapsule, hasHealth; private double lastHealth;
    private float baseHeight, baseRadius; private Vector3 baseCenter; private string locomotion = "";
    // Strings and the Lorica break (all derived from replicated data: the buff presentation snapshot and the health, so a replica needs nothing on the wire).
    private PNBuffManager buffs; private bool broken, pullPending;
    private PNPlayerMove skillFacing;
    public const float StringLowerSeconds = .8f, EntranceLowerSeconds = .9f, BreakPollSeconds = .1f;
    // Checks only: when set, it replaces the buff presentation as the source of "the Lorica is broken".
    public Func<bool> BreakSource;
    public Func<PNBuffTimingView> BreakTimingSource;
    private float lowerSpan=StringLowerSeconds;private bool reconnecting;
    public bool LoricaBroken => broken;
    // An action (a cast) or the recovery plays its motion and holds the locomotion states for `seconds`; EndAction (or a Lorica break, or death) releases it.
    private float holdTimer;
    public const float RecoverSeconds = .9f;
    public bool Holding => holdTimer > 0f;
    public bool PlayAction(string state, float seconds)
    {
        if (!Active || dead || broken || !picture.Play(state, true)) return false;
        holdTimer = Mathf.Max(.05f, seconds); locomotion = ""; return true;
    }
    public void EndAction() { holdTimer = 0f; locomotion = ""; drivenState = ""; if (Active) picture.ReleaseAction(); }
    // PV3: the motion of an Action run, placed by the run's AGE (the same on the machine that runs the Action and on one that only watches): `age` and `duration` are the run's own seconds
    // (its clock, attack speed and slow areas already inside), so the puppet neither double counts its own clock nor drifts from the host. `seeking` restarts the state and places it.
    // A Time clock motion takes age x speed scale (looping ones wrap), a Phase clock motion takes age / duration. Returns false when this body cannot show it (no puppet, dead, broken).
    private string drivenState = "";
    public bool PlayActionAt(string state, double age, double duration, bool seeking)
    {
        if (!Active || dead || broken) return false;
        if (seeking || drivenState != state || !picture.IsDriven)
        {
            if (!picture.Play(state, true)) return false;
            drivenState = state;
        }
        picture.DriveAction(age, duration);
        holdTimer = Mathf.Max(holdTimer, .1f); locomotion = ""; return true;
    }
    // Turns the puppet toward the way an action is aimed, as the camera sees it. While the action holds the pose, movement does not turn it back (Feed). An aim straight toward or away
    // from the camera leaves the puppet as it faces.
    public void FaceAction(Vector3 direction)
    {
        if (!Active || dead || broken) return;
        var camera = PNViewCamera.Current;
        picture.FaceAim(direction, camera != null ? camera.transform.right : Vector3.right);
    }
    public bool PullingUp => pullPending;
    private bool Hung => actor != null && actor.HasStrings;

    // ---- presence (Docs/EnemyEntranceExitPlan.md 3.7): the entrance and the exit as the puppet shows them ----
    // How grey a puppet whose strings a Lorica break cut becomes, and how fast the colour drains and comes back.
    public const float LoricaGrey = .65f, GreySpeed = 1f / .4f;
    private PNEntityPresence presence; private bool presenceLooked, presenceHidden; private int shownPhase = -1;
    private string stringEntrance = PNVisualStringStyleDefinition.EntranceNone;
    private float presenceGrey, loricaGrey, ownGrey;
    // The star becoming a body at the start of Dormant: put together from the feet up, white cooling to grey, dropped the last few centimetres.
    public const float AppearSeconds = .22f, CoolSeconds = .3f, LandSeconds = .16f, LandHeight = .12f, ReboundSeconds = .12f, ReboundHeight = .018f;
    private float ownFlash, ownDissolve; private Vector3 presenceLift;
    private PNGroundShadow groundShadow;

    // The 2D puppet of this body, null when it is drawn in 3D or has no picture: for what only a puppet has (strings, slots). Everything a body of either kind can do is asked of Picture.
    public PNVisualActor Actor => actor;
    public IPNBodyPicture Picture => picture;
    // Draws the puppet away from its body (a hover, a leap that is only a picture), in the body's local space. Zero puts it back; the gameplay position never moves.
    private Vector3 lift, placed;
    private Action<Vector3> footPlace;
    public void SetLift(Vector3 offset)
    {
        if (!Active || offset == lift) return;
        lift = offset; footPlace?.Invoke(placed);
    }
    public bool Active => PNBodyPictures.Alive(picture);

    // Returns false (and changes nothing) when the character has no body.visual.
    public bool Begin(EveCharacterDefinition character, EveRegistryHub hub)
    {
        if (character == null) throw new ArgumentNullException(nameof(character)); if (hub == null) throw new ArgumentNullException(nameof(hub));
        if (Active) ReleaseBody();
        var body = PNBodySettings.Parse(character.Data);
        if (!body.Visual.HasValue) return false;
        var solid = hub.Snapshot().ContainsKey(typeof(PNVisualModelDefinition)) && hub.Get<PNVisualModelDefinition>().TryGet(body.Visual.Value, out var inThree) ? inThree : null;     // `body.visual` names a puppet's look or a 3D body
        var appearance = solid == null ? hub.Get<PNVisualAppearanceDefinition>().Get(body.Visual.Value) : null;
        if (capsule == null) capsule = GetComponent<CapsuleCollider>();
        if (visual == null) { var found = transform.Find("Visual"); if (found != null) visual = found; }
        // feet in this object's space: the bottom of the authored capsule (the body keeps standing on the same ground)
        var feet = capsule != null ? capsule.center + Vector3.down * (capsule.height * .5f) : Vector3.zero;
        var child = new GameObject("PN Visual Actor"); child.transform.SetParent(transform, false);
        try
        {
            if (solid != null) { var model = child.AddComponent<PNModelActor>(); model.Bind(solid, hub); model.PlaceFoot(feet); picture = model; }
            else { var created = child.AddComponent<PNVisualActor>(); created.Bind(appearance, hub, feet, body.BuildOverride); picture = actor = created; }
        }
        catch { picture = actor = null; DestroyObject(child); throw; }
        if (actor != null) { actor.KeyActor = GetComponent<PNPlayerStat>() != null; actor.RefreshShadowMode(); }   // the KeyActors shadow setting: the player now, bosses when they get a visual
        if (visual != null) visual.gameObject.SetActive(false);
        if (!TryGetComponent(out pose)) pose = gameObject.AddComponent<PNPhysicsPose>();
        // `lift` is a picture's own offset (SetLift): the puppet is drawn away from its body, which stays where it is.
        placed = Vector3.zero; lift = Vector3.zero;
        footPlace = offset => { if (Active) picture.PlaceFoot(feet + offset + lift + presenceLift); };
        pose.Bind(offset => { placed = offset; footPlace(offset); });
        stillTimer = moveSpeed = 0f;
        if (capsule != null)
        {
            baseHeight = capsule.height; baseRadius = capsule.radius; baseCenter = capsule.center; savedCapsule = true;
            capsule.height = Mathf.Max(picture.CapsuleHeight, picture.CapsuleRadius * 2f); capsule.radius = picture.CapsuleRadius;
            capsule.center = new Vector3(baseCenter.x, feet.y + capsule.height * .5f, baseCenter.z);
        }
        stat = GetComponent<PNStat>();
        dead = false; hasLast = false; hasHealth = false; locomotion = "";
        picture.Play("idle");
        picture.Tick(0f); // Publish the selected idle pose before a newly bound puppet can be rendered.
        buffs = GetComponent<PNBuffManager>(); broken = false; pullPending = false;
        skillFacing = GetComponent<PNPlayerMove>(); if (skillFacing != null) skillFacing.SkillFaced += OnSkillFaced;     // a skill that turns the body turns the puppet
        if(stat is PNEnemyStat)PNLoricaPresentation.Ensure(gameObject);
        // The string style's entrance says how the puppet waits for its strings (slumped, or standing while only the strings come down); the entity's presence says when (it no longer starts by itself).
        stringEntrance = actor != null && actor.HasStrings ? actor.Strings.Entrance(hub, appearance) : PNVisualStringStyleDefinition.EntranceNone;
        presence = null; presenceLooked = false; presenceHidden = false; shownPhase = -1; presenceGrey = loricaGrey = ownGrey = 0f; ownFlash = ownDissolve = 0f; presenceLift = Vector3.zero; groundShadow = null;
        WearInk();
        return true;
    }

    // The entrance a string style asks for, played over `seconds` of lowering: a puppet that comes into the world hangs slumped and the strings are lowered onto it ("slumped"),
    // or only the strings are lowered ("lowered"). The presence calls it at the start of Dormant; checks may call it directly.
    public void StartEntrance(float seconds = EntranceLowerSeconds)
    {
        if (!Active) return;
        bool slump = stringEntrance == PNVisualStringStyleDefinition.EntranceSlumped || !Hung;
        if (slump) { picture.Play("stun", true); picture.Tick(6.5f); }   // the stun motion holds its last pose: start there
        if (!Hung) return;
        if (stringEntrance == PNVisualStringStyleDefinition.EntranceNone) { actor?.ShowStrings(); return; }
        actor?.HideStrings(); actor?.LowerStrings(Mathf.Max(.05f, seconds)); pullPending = true;
    }

    // Draws the phase of the entity's presence. True while the presence holds the puppet (arriving, lying, being pulled up): no locomotion then.
    private bool DrivePresence()
    {
        if (!presenceLooked) { presenceLooked = true; presence = GetComponent<PNEntityPresence>(); groundShadow = GetComponentInChildren<PNGroundShadow>(true); }
        if (presence == null || !presence.enabled) { presenceGrey = 0f; Appear(0f, 0f, 0f); return false; }
        var phase = presence.Phase; double t = presence.Elapsed;
        bool hidden = presence.AwaitingImage || phase == PNPresencePhase.Arriving;
        if (hidden != presenceHidden)
        {
            presenceHidden = hidden; picture.SetFade(hidden ? 0f : 1f);
            if (groundShadow != null) groundShadow.Suppressed = hidden;
            if (hidden) { actor?.HideStrings(); pullPending = false; }
        }
        var entrance = presence.Entrance;
        // The appearing look first: starting the entrance below writes the mesh at once, and must not show one whole frame of the body.
        if (phase == PNPresencePhase.Dormant && !hidden) DormantLook((float)t);
        if ((int)phase != shownPhase && !hidden)
        {
            int was = shownPhase; shownPhase = (int)phase;
            if (phase == PNPresencePhase.Dormant) StartEntrance((float)Math.Max(.05, (entrance?.Dormant ?? 0) - t));
            else if (phase == PNPresencePhase.Waking)
            {
                if (was != (int)PNPresencePhase.Dormant) StartEntrance(0f);   // a late look: no lying first
                actor?.ShowStrings(); pullPending = false; locomotion = "";
                Recover(); if (holdTimer > 0f) holdTimer = Mathf.Max(.05f, (float)((entrance?.Waking ?? RecoverSeconds) - t));
            }
            else if (phase == PNPresencePhase.Active && (was == (int)PNPresencePhase.Dormant)) { actor?.ShowStrings(); pullPending = false; locomotion = ""; }
        }
        switch (phase)
        {
            case PNPresencePhase.Arriving: presenceGrey = entrance != null ? (float)entrance.GreyLevel : 0f; return true;
            case PNPresencePhase.Dormant:
            {
                presenceGrey = entrance != null ? (float)entrance.GreyLevel : 0f;
                return true;
            }
            case PNPresencePhase.Waking:
            {
                Appear(0f, 0f, 0f);
                double length = entrance?.Waking ?? 0;
                presenceGrey = entrance == null ? 0f : (float)(entrance.GreyLevel * (length > 0 ? Math.Max(0d, 1d - t / length) : 0d));
                return true;
            }
            case PNPresencePhase.Departing:
            {
                var exit = presence.Exit;
                if (exit == null) { presenceGrey = 0f; return false; }
                // Grey over `grey` seconds, lie still for `hold`, then break into star dust over `vanish` (the motes are drawn by the exit's effect).
                presenceGrey = (float)(exit.GreyLevel * (exit.Grey > 0 ? Math.Min(1d, t / exit.Grey) : 1d));
                double fadeAt = exit.Grey + exit.Hold;
                float gone = exit.Vanish > 0 ? (float)Math.Min(1d, Math.Max(0d, t - fadeAt) / exit.Vanish) : (t >= fadeAt ? 1f : 0f);
                Appear(gone, 0f, 0f);
                if (groundShadow != null) groundShadow.Suppressed = gone >= .999f;
                return false;
            }
            default: presenceGrey = 0f; Appear(0f, 0f, 0f); return false;
        }
    }

    // Put together from the feet up, white cooling, dropped the last centimetres and a small rebound.
    private void DormantLook(float at)
    {
        float drop = Mathf.Clamp01(at / LandSeconds), back = at - LandSeconds;
        float height = LandHeight * (1f - drop) * (1f - drop) + (back > 0f && back < ReboundSeconds ? ReboundHeight * Mathf.Sin(Mathf.PI * back / ReboundSeconds) : 0f);
        Appear(1f - Mathf.Clamp01(at / AppearSeconds), 1f - Mathf.Clamp01(at / CoolSeconds), height);
    }

    // The presence's own dissolve, flash and drop, written only when they change (a hit flash or a lift of something else is left alone).
    private void Appear(float dissolveValue, float flashValue, float height)
    {
        if (dissolveValue != ownDissolve) { ownDissolve = dissolveValue; picture.SetDissolve(dissolveValue); }
        if (flashValue != ownFlash) { ownFlash = flashValue; picture.SetFlash(flashValue); }
        var raised = Vector3.up * height;
        if (raised != presenceLift) { presenceLift = raised; footPlace?.Invoke(placed); }
    }

    // Up from the slump: the `recover` motion when the rig has one (it starts from the pose being shown), the idle otherwise.
    private void Recover()
    {
        if (picture.Play("recover", true)) holdTimer = RecoverSeconds; else {picture.Play("idle", true);}
    }

    private bool ReadBreak(out PNBuffTimingView timing)
    {
        timing=default;
        if(BreakTimingSource!=null){timing=BreakTimingSource();return true;}
        if(BreakSource!=null){timing=new PNBuffTimingView(BreakSource(),1,null,false,1,PNBuffClock.Entity);return true;}
        return buffs!=null && buffs.TryReadPresentationTiming(PNContentIds.LoricaBreak,out timing);
    }

    private void OnSkillFaced(Vector2 direction) => FaceAction(new Vector3(direction.x, 0f, direction.y));

    public void Clear() { inks.Clear(); ReleaseBody(); }
    private void ReleaseBody()
    {
        if (skillFacing != null) skillFacing.SkillFaced -= OnSkillFaced;
        skillFacing = null;
        reconnecting=false;lowerSpan=StringLowerSeconds;stat = null;
        if (groundShadow != null) groundShadow.Suppressed = false;
        presence = null; presenceLooked = presenceHidden = false; shownPhase = -1; presenceGrey = loricaGrey = ownGrey = 0f; ownFlash = ownDissolve = 0f; presenceLift = Vector3.zero; groundShadow = null; stringEntrance = PNVisualStringStyleDefinition.EntranceNone;
        if (pose != null) pose.Unbind();
        stillTimer = moveSpeed = 0f;
        if (Active) DestroyObject(picture.gameObject); picture = actor = null;
        if (visual != null) visual.gameObject.SetActive(true);
        if (savedCapsule && capsule != null) { capsule.height = baseHeight; capsule.radius = baseRadius; capsule.center = baseCenter; }
        savedCapsule = false; hasLast = false; hasHealth = false; dead = false; locomotion = ""; buffs = null; broken = pullPending = false; holdTimer = 0f;
    }

    private static void DestroyObject(GameObject go) { if (Application.isPlaying) Destroy(go); else DestroyImmediate(go); }

    // The movement feed: how fast and which way the entity really moved this frame (position based, so it also works for a replica that is not simulated here).
    private void LateUpdate() => Feed(Active?picture.ClockDelta():0);
    public void Feed(float dt)
    {
        if (!Active) return;
        bool held = DrivePresence();
        // A Lorica break drains the colour like a death (the strings are the soul); it comes back when they attach again.
        loricaGrey = Mathf.MoveTowards(loricaGrey, broken && !dead ? LoricaGrey : 0f, GreySpeed * Mathf.Max(0f, dt));
        float grey = Mathf.Max(presenceGrey, loricaGrey);
        if (grey != ownGrey) { ownGrey = grey; picture.SetGrey(grey); }   // written only when it changes: something else may grey the puppet too
        if (held && !(stat != null && stat.IsDead))
        {
            if (holdTimer > 0f) holdTimer -= dt;
            lastPosition = transform.position + (pose != null ? pose.Offset : Vector3.zero); hasLast = true; stillTimer = moveSpeed = 0f;
            return;
        }
        // Health is replicated, so the hurt and death of a replica (no damage events run there) are read from it, the same way on every machine.
        if (stat != null && stat.HasHealth)
        {
            double hp = stat.GetCurrent(PNContentIds.Health); bool nowDead = stat.IsDead;
            if (hasHealth && hp < lastHealth - 1e-6 && !nowDead && !broken) { actor?.PulseStringEffects();picture.Play("hurt", true); }
            lastHealth = hp; hasHealth = true;
            if (nowDead && !dead) { dead = true; broken = pullPending = false; holdTimer = 0f; actor?.CutStrings(); picture.Play("dead"); }          // death lets the stars let go
            else if (!nowDead && dead) { dead = false; locomotion = ""; actor?.ShowStrings(); picture.Play("idle"); }
        }
        if (dead) return;
        // Absolute Buff-clock timing, not integer UI seconds or an extra post-break delay.
        if(ReadBreak(out var timing))
        {
            if(timing.Present && !broken)
            {
                broken=true;pullPending=false;holdTimer=0;reconnecting=false;
                lowerSpan=(float)Math.Min(StringLowerSeconds,timing.Remaining.HasValue?Math.Max(.001,timing.Remaining.Value):StringLowerSeconds);
                actor?.CutStrings();picture.Play("stun",true);
            }
            if(timing.Present)
            {
                if(timing.Remaining.HasValue && timing.Remaining.Value<=lowerSpan)
                {actor?.Strings?.SyncLowering(Mathf.Clamp01(1-(float)timing.Remaining.Value/lowerSpan));reconnecting=true;}
                else if(reconnecting){actor?.HideStrings();reconnecting=false;}
            }
            else if(broken)
            {
                broken=false;reconnecting=false;pullPending=false;actor?.ShowStrings();locomotion="";Recover();
            }
        }
        if (pullPending && actor != null && actor.Strings != null && !actor.Strings.AnyLowering) { pullPending = false; locomotion = ""; Recover(); }       // the strings are on again: pull the puppet up
        if (holdTimer > 0f) { holdTimer -= dt; if (holdTimer <= 0f) locomotion = ""; }
        var position = transform.position + (pose != null ? pose.Offset : Vector3.zero);
        if (broken || pullPending || holdTimer > 0f) { lastPosition = position; hasLast = true; stillTimer = moveSpeed = 0f; return; }       // no walking animation while slumped or being pulled up
        if (hasLast && dt > 1e-5f)
        {
            var delta = position - lastPosition; delta.y = 0f; stillTimer += dt;
            // A step after a rest is timed by this frame alone, else by the time since the last step.
            if (delta.sqrMagnitude > 1e-10f) { moveSpeed = delta.magnitude / (moveSpeed > 0f ? stillTimer : dt); stillTimer = 0f; }
            else if (stillTimer >= StillSeconds) moveSpeed = 0f;
            picture.FaceMove(delta);
            string next = moveSpeed < walkSpeed ? "idle" : moveSpeed < runSpeed ? "walk" : "run";
            if (next != locomotion) { locomotion = next; picture.Play(next); }
        }
        lastPosition = position; hasLast = true;
    }

    private void OnDestroy() => Clear();
}
#endif
