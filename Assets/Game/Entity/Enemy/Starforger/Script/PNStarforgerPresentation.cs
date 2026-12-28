#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// The Starforger's golden hammer. Presentation only: it hovers beside the puppet on the actor's own clock (a pause or time stop freezes it); while a cast runs the Action drives it
// (BeginSlam / BeginStar, SetAge, Slam, EndPose) so the hammer cocks back through the crouch, rises over the head while the body is airborne and swings down at the landing, then rests.
// A rigid chamfered gold hammer uses the project's normal-lit weapon shader; this component never decides gameplay.
[DefaultExecutionOrder(200)]
public sealed class PNStarforgerPresentation : MonoBehaviour
{
    private enum Pose { None, Slam, Star, Strike }
    [SerializeField, Min(.1f)] private float hoverPeriod = 3f;
    private PNVisualBody body; private PNVisualActor owner;
    private PNStarforgerFlightVisual flight;private PNStarforgerForgeVisual forge;
    private Transform hammer; private Mesh mesh; private Material material;
    private readonly List<UnityEngine.Object> owned = new List<UnityEngine.Object>();
    private Pose pose; private float phase, age, crouch, air, recovery, swing, release, pulse,landPoseAt;
    // Sidus: the hammers after the landing (seconds after it), and the struck stars (where each one is hit and which way it goes; zero until the view knows).
    private float[] beats = Array.Empty<float>(); private float stepSeconds, forging, every; private Vector3[] strikeAt = Array.Empty<Vector3>(), strikeWay = Array.Empty<Vector3>(); private float[] aimedAt = Array.Empty<float>();
    private PNStarforgerSwingFx swingFx; private readonly Vector3[] swingHeads = new Vector3[10], wheelHeads = new Vector3[14]; private Color hot = Color.white; private float heat;
    // The hammer head's centre in world space (the slam's impact point on the hammer).
    private static Vector3 ForgeLocal(float side)=>new Vector3(side*.36f,.11f,-.05f);
    public bool IsForging => pose == Pose.Star;
    public Vector3 ForgePosition => body!=null&&body.Actor!=null?body.Actor.transform.TransformPoint(ForgeLocal(body.Actor.FacingLeft?-1:1)):HeadPosition;
    public Vector3 ForgeStrikePoint => hammer!=null?hammer.TransformPoint(new Vector3((body!=null&&body.Actor!=null&&body.Actor.FacingLeft?-1:1)*PNStarforgerHammerGeometry.StrikeFaceX,PNStarforgerHammerGeometry.HeadY,0)):ForgePosition;
    public Vector3 HeadPosition => hammer != null ? hammer.TransformPoint(new Vector3(0, PNStarforgerHammerGeometry.HeadY, 0)) : transform.position + Vector3.up * .3f;

    public void BeginSlam(float crouchSeconds, float airSeconds, float recoverySeconds, float[] hammers = null, float lastStep = 0f) { beats = hammers ?? Array.Empty<float>(); stepSeconds = lastStep; forge?.Clear();flight?.Clear(); pose = Pose.Slam; age = 0; swing = 0; crouch = crouchSeconds; air = airSeconds; recovery = recoverySeconds; if (isActiveAndEnabled) Tick(0); }
    public void BeginStar(float castSeconds,float recoverySeconds) { flight?.Clear();forge?.Clear();pose = Pose.Star; age = 0; crouch = castSeconds; recovery=recoverySeconds; pulse = 0; if (isActiveAndEnabled) Tick(0); }
    public void BeginStrike(float forgeSeconds, int stars, float interval, float recoverySeconds)
    { flight?.Clear();forge?.Clear();pose = Pose.Strike; age = 0; forging = forgeSeconds; every = interval; recovery = recoverySeconds; strikeAt = new Vector3[stars]; strikeWay = new Vector3[stars]; aimedAt = new float[stars]; if (isActiveAndEnabled) Tick(0); }
    public void SetStrike(int star, Vector3 point, Vector3 way) { if (pose == Pose.Strike && star >= 0 && star < strikeAt.Length) { if (strikeWay[star] == Vector3.zero) aimedAt[star] = age; strikeAt[star] = point; strikeWay[star] = way; } }
    public void SetAge(float seconds) { if (pose != Pose.None) age = seconds; }
    public void Slam() { if (pose == Pose.Slam) {swing = .0001f;landPoseAt=age;} }
    public void EndPose() { forge?.Clear();flight?.Clear();swingFx?.Clear(); if (pose != Pose.None) release = 1f; pose = Pose.None; swing = 0; if (isActiveAndEnabled) Tick(0); }

    private PNStarWeaponLight light; private float shine, clock; private readonly float[] blows = new float[8];
    // The hammer shines through the whole skill; the heat of its head (Heat) comes on top at the blows of the Sidus skills.
    private void Shining(float dt)
    {
        clock += dt; int n = 0;
        if (pose == Pose.Slam) { float land = swing > 0f ? landPoseAt : crouch + air; blows[n++] = land; for (int i = 0; i < beats.Length && n < blows.Length; i++) blows[n++] = land + beats[i]; }
        else if (pose == Pose.Star) blows[n++] = crouch;
        else if (pose == Pose.Strike) for (int i = 0; i < strikeAt.Length && n < blows.Length; i++) blows[n++] = forging + every * (i + 1);
        shine = n > 0 ? PNStarWeaponLight.Rhythm(age, blows, n) : Mathf.Max(0f, shine - dt / PNStarWeaponLight.Out);
        if (light == null) { if (shine <= 0f) return; light = new PNStarWeaponLight(hammer, mesh, gameObject.layer, .07f, PNStarWeaponLight.Gold); }
        light.Set(shine * (1f - .55f * heat), clock, PNViewCamera.Current);
    }
    private void Awake() { body = GetComponent<PNVisualBody>(); }
    private void LateUpdate()
    {
        if (body == null) body = GetComponent<PNVisualBody>();
        if (body != null && body.Actor != null) Tick(body.Actor.ClockDelta());
    }
    private void OnDisable() { forge?.Clear();flight?.Clear();swingFx?.Clear(); owner = null; phase = 0f; pose = Pose.None; release = 0f; swing = 0f; shine = 0f; light?.Set(0f, 0f, null); if (hammer != null) hammer.gameObject.SetActive(false); }
    private void OnDestroy() { light?.Dispose(); light = null; DisposeOwned(); }

    private void Ensure()
    {
        if (hammer != null) { if (!hammer.gameObject.activeSelf) hammer.gameObject.SetActive(true); return; }
        var shader = Resources.Load<Shader>("PNStarreaperWeapon"); if (shader == null) throw new InvalidOperationException("Missing PNStarreaperWeapon shader.");
        material = new Material(shader) { name = "Starforger golden hammer", hideFlags = HideFlags.HideAndDontSave }; owned.Add(material);
        material.SetColor("_Tint",Color.white);material.SetFloat("_Specular",.12f);
        mesh=PNStarforgerHammerGeometry.Build();owned.Add(mesh);
        var go = new GameObject("Starforger golden hammer"); go.layer = gameObject.layer; go.transform.SetParent(transform, false); hammer = go.transform;
        go.AddComponent<MeshFilter>().sharedMesh = mesh; var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = material; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
    }

    public void Tick(float dt)
    {
        if (body == null) body = GetComponent<PNVisualBody>();
        var actor = body != null ? body.Actor : null; if (actor == null) return;
        Ensure();
        if (owner != actor) { owner = actor; phase = 0f; }
        dt = Mathf.Max(0f, dt);
        phase = Mathf.Repeat(phase + dt * Mathf.PI * 2f / Mathf.Max(.1f, hoverPeriod), Mathf.PI * 2f);
        release = Mathf.Max(0f, release - dt * 4f); if (swing > 0f) swing += dt;
        float side = actor.FacingLeft ? -1 : 1, lift = Mathf.Sin(phase);
        var position = actor.transform.TransformPoint(new Vector3(side * .24f, .16f + .008f * lift, -.02f)); float angle = side * (-12f+1.2f*Mathf.Sin(phase*.73f));     // resting: hangs beside the body, head up
        if (pose == Pose.Slam)
        {
            float cock=Mathf.SmoothStep(0,1,Mathf.Clamp01(age/Mathf.Max(.01f,crouch)));
            float rise=Mathf.Clamp01((age-crouch)/Mathf.Max(.01f,air));
            float drop=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.72f,.99f,rise));
            if(swing>0)drop=1;
            float settle=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.20f,Mathf.Max(.21f,recovery),age-(swing>0?landPoseAt:crouch+air)));
            var rest=position;float restAngle=angle;
            angle=Mathf.Lerp(restAngle,side*70,cock);angle=Mathf.Lerp(angle,side*35,Mathf.SmoothStep(0,1,rise));angle=Mathf.Lerp(angle,side*-92,drop);
            var over=actor.transform.TransformPoint(new Vector3(side*.05f,.55f,-.045f));
            var down=actor.transform.TransformPoint(new Vector3(side*.10f,.15f,-.045f));
            position=Vector3.Lerp(position,over,Mathf.Max(cock*.55f,Mathf.SmoothStep(0,1,rise)));position=Vector3.Lerp(position,down,drop);
            position=Vector3.Lerp(position,rest,settle);angle=Mathf.Lerp(angle,restAngle,settle);

        }
        else if (pose == Pose.Star)
        {
            float q=Mathf.Clamp01(age/Mathf.Max(.01f,crouch));
            float raise=Mathf.SmoothStep(0,1,Mathf.InverseLerp(0,.58f,q));
            float strike=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.60f,1,q));
            // Swing around a stable grip and land the OUTER end cap on the
            // blank. The collar/handle under the head never pass through it.
            var rest=position;float restAngle=angle;
            var contactRotation=actor.transform.rotation*Quaternion.Euler(0,0,-side*90);
            var face=new Vector3(side*PNStarforgerHammerGeometry.StrikeFaceX,PNStarforgerHammerGeometry.HeadY,0);
            var grip=ForgePosition-contactRotation*(face*actor.transform.localScale.x);
            position=Vector3.Lerp(rest,grip,raise);angle=Mathf.Lerp(restAngle,side*32,raise);
            angle=Mathf.Lerp(angle,-side*90,strike);
            float hold=Mathf.Min(.05f,recovery*.25f);
            float settle=Mathf.SmoothStep(0,1,Mathf.InverseLerp(hold,Mathf.Max(hold+.001f,recovery),age-crouch));
            position=Vector3.Lerp(position,rest,settle);angle=Mathf.Lerp(angle,restAngle,settle);
            if(forge==null)forge=new PNStarforgerForgeVisual(transform);forge.Advance(actor,age,crouch,ForgeLocal(side));
        }
        else if (release > 0f) { /* drifting back to rest: the rest pose above is already the target, the blend is the position lerp below */ }
        // The wake of the jump, and of the step before the last hammer.
        float stepEnd=stepSeconds>0&&beats.Length>0?landPoseAt+beats[beats.Length-1]:0;bool steps=pose==Pose.Slam&&swing>0&&stepEnd>0&&age>=stepEnd-stepSeconds&&age<stepEnd+.20f;
        if(steps || pose==Pose.Slam && age>=crouch && (swing<=0 || age-landPoseAt<.20f))
        {
            if(flight==null)flight=new PNStarforgerFlightVisual(transform);
            flight.Advance(actor,age,steps?age>=stepEnd?stepEnd:-1:swing>0?landPoseAt:-1);
        }
        else flight?.Clear();
        var held = new HammerPose(position, actor.transform.rotation * Quaternion.Euler(0, 0, angle)); heat = 0f;
        if (pose == Pose.Strike || pose == Pose.Slam && swing > 0f && beats.Length > 0) SidusPose(actor, side, ref held);
        else swingFx?.Clear();
        material.SetColor("_HotGlow", hot * (heat * .30f));
        hammer.position = held.Grip; hammer.rotation = held.Turn; hammer.localScale = actor.transform.localScale;   // as big as the body (body_scale)
        Shining(dt);
    }

    // ---- The two Sidus skills. Each pose is a function of the age alone, so the streak behind a swing asks for the moments before. Directions are written for a body that faces right: 0 = forward, 90 = up. ----
    private readonly struct HammerPose
    {
        public readonly Vector3 Grip; public readonly Quaternion Turn;
        public HammerPose(Vector3 grip, Quaternion turn) { Grip = grip; Turn = turn; }
        public Vector3 Head(float size) => Grip + Turn * new Vector3(0, PNStarforgerHammerGeometry.HeadY * size, 0);
        public static HammerPose At(Vector3 head, Quaternion turn, float size) => new HammerPose(head - turn * new Vector3(0, PNStarforgerHammerGeometry.HeadY * size, 0), turn);
        public static HammerPose Lerp(HammerPose a, HammerPose b, float t, float size) => At(Vector3.Lerp(a.Head(size), b.Head(size), t), Quaternion.Slerp(a.Turn, b.Turn, t), size);
    }
    private static float Smooth(float from, float to, float at) => Mathf.SmoothStep(0, 1, Mathf.InverseLerp(from, to, at));
    private static Vector2 Curve(Vector2 a, Vector2 b, Vector2 c, float s) => (1 - s) * (1 - s) * a + 2 * s * (1 - s) * b + s * s * c;
    private static Quaternion Handle(PNVisualActor actor, float side, float degrees) => actor.transform.rotation * Quaternion.Euler(0, 0, side * (degrees - 90f));
    private static HammerPose Grip(PNVisualActor actor, float side, float x, float y, float degrees) => new HammerPose(actor.transform.TransformPoint(new Vector3(side * x, y, -.045f)), Handle(actor, side, degrees));

    private void SidusPose(PNVisualActor actor, float side, ref HammerPose held)
    {
        float lastBlow = beats.Length > 0 && stepSeconds > 0f ? beats[beats.Length - 1] : -1f; bool wheel = pose == Pose.Slam && lastBlow > 0f && age - landPoseAt >= lastBlow - stepSeconds - WheelEarly && age - landPoseAt < lastBlow + .25f;
        float Back = wheel ? .017f : .011f; var heads = wheel ? wheelHeads : swingHeads; var rest = held; float size = actor.transform.localScale.x, since = age - landPoseAt; bool strike = pose == Pose.Strike;
        HammerPose At(float back) => strike ? StrikePose(actor, side, rest, Mathf.Max(0f, age - back)) : BlowPose(actor, side, rest, Mathf.Max(0f, since - back));
        held = At(0f); for (int i = 0; i < heads.Length; i++) heads[i] = i == 0 ? held.Head(size) : At(i * Back).Head(size);
        if (strike) { ForgeTaps(actor, side); StrikeHeat(); } else BlowHeat(since);
        swingFx ??= new PNStarforgerSwingFx(transform); swingFx.Draw(PNViewCamera.Current, heads, size, age, hot, heat, wheel ? 1.45f : 1f);
    }
    // The colour of the head: `rising` toward the next blow, dying after the last one.
    private void Heat(Color before, float dying, Color next, float rising) { bool up = rising > dying; hot = up ? next : before; heat = Mathf.Clamp01(up ? rising : dying); }

    private const float WheelEarly = .05f;                                    // the wheel begins this long before the feet leave the floor
    // After the landing: each hammer is lifted over the shoulder and comes down on its beat; the last one turns a full circle overhead first and falls from higher. With a step before it the circle is made
    // during the jump up, and the blow falls with the body.
    private HammerPose BlowPose(PNVisualActor actor, float side, HammerPose rest, float since)
    {
        int next = 0; while (next < beats.Length && since >= beats[next]) next++;
        var down = Grip(actor, side, .10f, .15f, -2f); float size = actor.transform.localScale.x;
        if (next == beats.Length) return HammerPose.Lerp(down, rest, Smooth(.20f, Mathf.Max(.21f, recovery), since - beats[next - 1]), size);
        float from = next > 0 ? beats[next - 1] : 0f, wait = beats[next] - from, u = since - from, raise = Smooth(.07f, wait - .16f, u), fall = Mathf.InverseLerp(wait - .11f, wait - .004f, u); fall *= fall; bool last = next == beats.Length - 1;
        if (last && stepSeconds > 0f)
        {
            float begin = wait - stepSeconds - WheelEarly, lift = Smooth(.09f, begin - .02f, u); if (u < begin) return Grip(actor, side, Mathf.Lerp(.10f, -.07f, lift), Mathf.Lerp(.15f, .40f, lift), Mathf.Lerp(-2f, 140f, lift));
            float s = Mathf.InverseLerp(begin, wait - .004f, u), spin = Smooth(0f, .60f, s), over = Smooth(0f, .30f, s), high = Smooth(.40f, .66f, s), dive = Mathf.InverseLerp(.76f, 1f, s); dive *= dive;
            float turn = Mathf.Lerp(Mathf.Lerp(140f, -212f, spin) - 16f * Smooth(.60f, .78f, s) * (1f - dive), -362f, dive);
            // one full circle while the body rises (the hand goes round too, so the head draws a wide wheel beside the body), a moment high behind the shoulder at the top, then all of it comes down with the body
            var wheel = new Vector2(.05f, .40f) + .15f * new Vector2(Mathf.Cos(turn * Mathf.Deg2Rad), Mathf.Sin(turn * Mathf.Deg2Rad)); var grip = Vector2.Lerp(Vector2.Lerp(Vector2.Lerp(new Vector2(-.07f, .40f), wheel, over), new Vector2(-.02f, .56f), high), new Vector2(.10f, .15f), dive);
            return Grip(actor, side, grip.x, grip.y, turn);
        }
        float x = last ? .02f : -.05f, y = last ? .60f : .40f, degrees = Mathf.Lerp(-2f, last ? 488f : 132f, raise); if (fall > 0f) degrees = Mathf.Lerp(last ? 128f : 132f, -2f, fall);
        return Grip(actor, side, Mathf.Lerp(Mathf.Lerp(.10f, x, raise), .10f, fall), Mathf.Lerp(Mathf.Lerp(.15f, y, raise), .15f, fall), degrees);
    }
    private void BlowHeat(float since)
    {
        int next = 0; while (next < beats.Length && since >= beats[next]) next++; float from = next > 0 ? beats[next - 1] : 0f;
        Color Of(int i) => i < 0 ? PNStarforgerBlowFx.Violet : i == beats.Length - 1 ? PNStarforgerBlowFx.White : PNStarforgerBlowFx.Gold;
        Heat(Of(next - 1), Mathf.Exp(-(since - from) * 5f), next < beats.Length ? Of(next) : Color.white, next < beats.Length ? .9f * Smooth(from + .08f, beats[next] - .12f, since) : 0f);
    }

    // Struck stars: the anvil is tapped from one side, from the other, then after a turn overhead; the stars are hit by a flat swing around the body, a swing from below and one from above after a full wheel.
    private int SwingOf(int star) => star == strikeAt.Length - 1 && star > 0 ? 2 : star % 2;
    private void ForgeTaps(PNVisualActor actor, float side)
    {
        const float Flash = .14f; int stars = strikeAt.Length; float beat = forging / stars; forge ??= new PNStarforgerForgeVisual(transform);
        if (age >= forging) { if (age - forging < .2f) forge.Advance(actor, beat + age - forging, beat, ForgeLocal(side)); else forge.Clear(); return; }
        int tap = Mathf.Min(stars - 1, (int)(age / beat)); float local = age - tap * beat;
        // the burst of the tap before, then the next blank grows
        if (tap > 0 && local < Flash) forge.Advance(actor, beat + local, beat, ForgeLocal(side));
        else { float lost = tap > 0 ? Flash : 0f; forge.Advance(actor, (local - lost) * beat / (beat - lost), beat, ForgeLocal(side)); }
    }
    private void StrikeHeat()
    {
        int stars = strikeAt.Length; float beat = forging / stars;
        if (age < forging) { int tap = (int)(age / beat); Heat(PNStarforgerBlowFx.Gold, tap > 0 ? .5f * Mathf.Exp(-(age - tap * beat) * 9f) : 0f, PNStarforgerBlowFx.Gold, 0f); return; }
        int star = Mathf.Min(stars, (int)((age - forging) / every)); float u = age - forging - star * every; Color Of(int i) => i == stars - 1 ? PNStarforgerBlowFx.White : PNStarforgerBlowFx.Gold;
        Heat(Of(star - 1), (star > 0 ? 1f : .5f) * Mathf.Exp(-u * 6f), star < stars ? Of(star) : Color.white, star < stars ? .85f * Smooth(.12f, every - .12f, u) : 0f);
    }
    private HammerPose TapPose(PNVisualActor actor, float side, int tap, float lift, float degrees)
    {
        bool far = tap % 2 == 1; return Grip(actor, side, ForgeLocal(1).x + (far ? 1f : -1f) * PNStarforgerHammerGeometry.HeadY, ForgeLocal(1).y + PNStarforgerHammerGeometry.StrikeFaceX + lift, degrees);
    }
    private static float TapEnd(int tap) => tap % 2 == 1 ? 180f : 0f;
    private HammerPose StrikePose(PNVisualActor actor, float side, HammerPose rest, float at)
    {
        int stars = strikeAt.Length; float beat = forging / stars, size = actor.transform.localScale.x;
        if (at < forging)
        {
            int tap = Mathf.Min(stars - 1, (int)(at / beat)); float q = (at - tap * beat) / beat, raise = Smooth(tap > 0 ? .16f : 0f, .62f, q), blow = Mathf.InverseLerp(.68f, 1f, q); blow *= blow;
            bool turn = tap == stars - 1 && tap > 0; float top = tap % 2 == 1 ? 62f : 118f, lift = (turn ? .26f : .12f) * raise * (1f - blow), start = tap > 0 ? TapEnd(tap - 1) : 78f;
            var before = tap > 0 ? TapPose(actor, side, tap - 1, lift, 0f).Grip : rest.Grip; var over = TapPose(actor, side, tap, lift, 0f).Grip;
            return new HammerPose(Vector3.Lerp(before, over, raise), Handle(actor, side, blow > 0f ? Mathf.Lerp(top, TapEnd(tap), blow) : Mathf.Lerp(start, top + (turn ? 360f : 0f), raise)));
        }
        int star = Mathf.Min(stars, (int)((at - forging) / every)); float u = at - forging - star * every;
        var from = star > 0 ? Through(actor, side, star - 1, u, at) : TapPose(actor, side, stars - 1, 0f, TapEnd(stars - 1));
        if (star == stars) return HammerPose.Lerp(from, rest, Smooth(.17f, Mathf.Max(.18f, recovery * .9f), u), size);
        float hit = Mathf.InverseLerp(every - .13f, every, u); if (hit > 0f) return Swing(actor, side, star, Mathf.Pow(hit, 1.6f), at);
        float wind = Smooth(star > 0 ? .13f : .03f, every - .14f, u); if (wind <= 0f) return from;
        if (SwingOf(star) == 2 && SwingOf(star - 1) == 1)
        {
            // the wheel: from in front of the face down, under, behind and up again, the head outward all the way
            float a = Mathf.Lerp(36f, -202f, wind) * Mathf.Deg2Rad, r = Mathf.Lerp(.28f, .37f, wind);
            return Place(actor, side, star, new Vector2(-.10f + Mathf.Cos(a) * r, .15f + Mathf.Sin(a) * r * .85f), 0f, 0f, at, Mathf.Lerp(30f, -200f, wind));
        }
        var back = Swing(actor, side, star, 0f, at); var eased = HammerPose.Lerp(from, back, wind, size); return new HammerPose(eased.Grip + actor.transform.up * (Mathf.Sin(wind * Mathf.PI) * (star > 0 ? .20f : .10f) * size), eased.Turn);
    }
    // A swing at a star, `s` = how much of it is done (1 = the face is on the star, square to the way it will fly).
    private HammerPose Swing(PNVisualActor actor, float side, int star, float s, float at)
    {
        switch (SwingOf(star))
        {
            case 0: return Flat(actor, side, star, 150f * (1f - s), s, at);
            case 1: return Place(actor, side, star, Curve(new Vector2(-.42f, .12f), new Vector2(-.28f, -.22f), Vector2.zero, s), 0f, s, at, Mathf.Lerp(185f, 270f, s), true);
            default: return Place(actor, side, star, Curve(new Vector2(-.44f, .28f), new Vector2(-.24f, .24f), Vector2.zero, s), 0f, s, at, Mathf.Lerp(160f, 90f, s), true);
        }
    }
    // The hammer stops for a moment on the star, then goes on through.
    private HammerPose Through(PNVisualActor actor, float side, int star, float seconds, float at)
    {
        float q = 1f - Mathf.Exp(-Mathf.Max(0f, seconds - .05f) * 17f);
        switch (SwingOf(star))
        {
            case 0: return Flat(actor, side, star, -85f * q, 1f, at);
            case 1: return Place(actor, side, star, Curve(Vector2.zero, new Vector2(.12f, .06f), new Vector2(.12f, .30f), q), 0f, 1f - q, at, Mathf.Lerp(270f, 390f, q), true);
            default: return Place(actor, side, star, Curve(Vector2.zero, new Vector2(.14f, .02f), new Vector2(.16f, -.12f), q), 0f, 1f - q, at, Mathf.Lerp(90f, 2f, q), true);
        }
    }
    // Around the body at one height: behind it, past the back and across the front, the head leaning outward.
    private HammerPose Flat(PNVisualActor actor, float side, int star, float around, float s, float at)
    {
        float a = around * Mathf.Deg2Rad; var pose = Place(actor, side, star, new Vector2(-Mathf.Sin(a) * (around > 0f ? .46f : .26f), .05f * Mathf.Abs(Mathf.Sin(a))), .17f * (1f - Mathf.Cos(a)), s, at, 90f, true); float size = actor.transform.localScale.x;
        return HammerPose.At(pose.Head(size), pose.Turn * Quaternion.Euler(0, side * around, 0) * Quaternion.Euler(-40f, 0, 0), size);
    }
    // A place around the point where the face meets star `star`, in the frame of the blow: `offset` along its way and across it, `depth` away from the viewer. The frame turns to the star's own way as the blow arrives
    // (`s` = 1), so a wind-up looks the same whichever way the star will go. `degrees`: the handle; `follow`: counted from the way instead of from the body.
    private HammerPose Place(PNVisualActor actor, float side, int star, Vector2 offset, float depth, float s, float at, float degrees, bool follow = false)
    {
        float size = actor.transform.localScale.x, known = strikeWay[star] != Vector3.zero ? Mathf.Clamp01((at - aimedAt[star]) / .10f) : 0f, way = 0f; var turn = actor.transform.rotation; var target = actor.transform.TransformPoint(new Vector3(side * .33f, .21f, 0f));
        if (known > 0f) { var flat = Quaternion.Inverse(turn) * strikeWay[star]; way = Mathf.LerpAngle(0f, Mathf.Atan2(flat.y, flat.x * side) * Mathf.Rad2Deg, known); target = Vector3.Lerp(target, strikeAt[star], known); }
        float frame = way * Mathf.Lerp(.35f, 1f, Mathf.SmoothStep(0, 1, s)), c = Mathf.Cos(way * Mathf.Deg2Rad), n = Mathf.Sin(way * Mathf.Deg2Rad), fc = Mathf.Cos(frame * Mathf.Deg2Rad), fn = Mathf.Sin(frame * Mathf.Deg2Rad), gap = .10f + PNStarforgerHammerGeometry.StrikeFaceX;
        var local = new Vector3(side * (-c * gap + offset.x * fc - offset.y * fn), -n * gap + offset.x * fn + offset.y * fc, depth - .03f); var head = target + turn * local * size;
        var inBody = actor.transform.InverseTransformPoint(head); if (inBody.y < .10f) { inBody.y = .10f; head = actor.transform.TransformPoint(inBody); }        // never through the floor
        return HammerPose.At(head, Handle(actor, side, degrees + (follow ? frame : 0f)), size);
    }

    public void RenderFlight(Camera camera){flight?.Render(camera);forge?.Render(camera);}
    public void Dispose(){DisposeOwned();}
    private void DisposeOwned()
    {
        forge?.Dispose();forge=null;flight?.Dispose();flight=null;swingFx?.Dispose();swingFx=null;
        foreach (var o in owned) if (o != null) { if (Application.isPlaying) Destroy(o); else DestroyImmediate(o); }
        owned.Clear(); mesh = null; material = null;
        if (hammer != null) { if (Application.isPlaying) Destroy(hammer.gameObject); else DestroyImmediate(hammer.gameObject); }
        hammer = null;
    }
}

// One cast owns this warning/impact. All animation uses the Action's explicit age.
public sealed class PNStarforgerTelegraph : IDisposable
{
    private readonly GameObject root;private readonly PNStarreaperEnergyMesh fx;
    private readonly Vector3 centre;private readonly float radius,total;private readonly PNStarforgerBlow blow;
    private bool disposed,impacted;private float age,impactAt,kickAt=-1;private Vector3 kickFrom,kickWay;private IPNCameraHandle impactShake;
    public static readonly PNShakeSpec LandingShake=new PNShakeSpec(.065f,28,.18f,.15f,0,PNShakeShape.Recoil,.35f,1,0,6,PNShakeFalloff.Quadratic);
    // the last hammer of a Sidus slam
    public static readonly PNShakeSpec ShatterShake=new PNShakeSpec(.10f,26,.26f,.2f,0,PNShakeShape.Recoil,.35f,1,0,6,PNShakeFalloff.Quadratic);
    public static PNStarforgerTelegraph Create(UnityEngine.SceneManagement.Scene scene,Vector3 centre,float radius,float seconds,PNStarforgerBlow blow=PNStarforgerBlow.Landing)=>new PNStarforgerTelegraph(scene,centre,radius,seconds,blow);
    private PNStarforgerTelegraph(UnityEngine.SceneManagement.Scene scene,Vector3 at,float r,float seconds,PNStarforgerBlow kind)
    {
        blow=kind;centre=at;radius=r;total=Mathf.Max(.01f,seconds);root=new GameObject("Starforger slam warning");root.transform.position=at;UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root,scene);
        fx=new PNStarreaperEnergyMesh(root.transform,"Starforger slam");PNViewCamera.Updated+=OnView;SetTime(0);
    }
    private void OnView(){Render(PNViewCamera.Current);}
    public void SetTime(float seconds){if(disposed)return;age=seconds;OnView();}
    public float Age=>age;
    public float Radius=>radius;
    public bool Impacted=>impacted;
    public Vector3 Centre=>centre;
    public void SetVisible(bool visible){if(!disposed&&root!=null)root.SetActive(visible);}
    // The body pushes off from `from` at `at` seconds of this ring and comes here.
    public void Kick(Vector3 from,float at){kickFrom=from;kickWay=centre-from;kickWay.y=0;if(kickWay.sqrMagnitude<.0025f)return;kickWay.Normalize();kickAt=at;}
    public void Impact()
    {
        if(disposed||impacted)return;impacted=true;impactAt=age;
        if(Application.isPlaying)impactShake=PNCameraServices.Current.RequestShake(root,"starforger.slam",blow==PNStarforgerBlow.Shatter?ShatterShake:LandingShake);
        OnView();
    }
    public void Render(Camera camera)
    {
        if(disposed||camera==null)return;fx.Begin(age);
        var ground=centre+Vector3.up*.025f;var right=camera.transform.right;var up=camera.transform.up;var front=-camera.transform.forward*.004f;
        if(kickAt>=0)PNStarforgerBlowFx.Kick(fx,camera,kickFrom,kickWay,age-kickAt);
        if(!impacted)
        {
            float p=Mathf.Clamp01(age/total);
            fx.Quad(true,ground,Vector3.right,Vector3.forward,radius*2/.82f,radius*2/.82f,new Color(1.15f,.68f,.18f,.48f+p*.25f),16);
            fx.Quad(true,ground+Vector3.up*.003f,Vector3.right,Vector3.forward,radius*1.7f*p,radius*1.7f*p,new Color(.75f,.35f,.08f,.12f+p*.12f),17);
        }
        else if(blow!=PNStarforgerBlow.Landing)PNStarforgerBlowFx.Floor(fx,camera,centre,radius,Mathf.Max(0,age-impactAt),blow==PNStarforgerBlow.Shatter);
        else
        {
            float t=Mathf.Max(0,age-impactAt),q=t/.65f,fade=1-Mathf.SmoothStep(0,1,q);
            if(q<1)
            {
                float grow=1-Mathf.Exp(-t*24),blast=1-Mathf.SmoothStep(0,1,Mathf.Clamp01(t/.20f));
                fx.Quad(false,ground,Vector3.right,Vector3.forward,radius*2,radius*2,new Color(.022f,.006f,.04f,fade*.9f),17);
                // White-gold contact lasts only a few frames. The body then opens
                // horizontally into a torn violet shell, rather than rising flames.
                fx.Quad(true,centre+Vector3.up*.10f+front*3,right,up,1.35f,.78f,new Color(4.2f,3.5f,2.3f,Mathf.Exp(-Mathf.Max(0,t-.035f)*42)),2);
                fx.Quad(true,centre+Vector3.up*.10f+front*4,right,up,1.25f,.08f,new Color(3.1f,2.1f,.85f,Mathf.Exp(-t*30)),3);
                if(t<.25f)
                {
                    float a=Mathf.Clamp01(t/.25f),w=.25f+grow*1.35f,h=.18f+grow*.75f;
                    var at=centre+Vector3.up*(h*.35f);
                    fx.Quad(false,at,right,up,w,h,new Color(.028f,.005f,.055f,(1-a)*.9f),22,frame:a*3);
                    fx.Quad(true,at+front*2,right,up,w*1.06f,h*1.05f,new Color(1.6f,.34f,2.7f,(1-a)*1.3f),21,frame:a*3);
                    // Short radial eruption lobes break the shell's outline.
                    for(int i=0;i<6;i++)
                    {
                        float a0=(i+.35f)*Mathf.PI*2/6;var outwards=(right*Mathf.Cos(a0)+up*Mathf.Sin(a0)*.5f).normalized;
                        var side=Vector3.Cross(camera.transform.forward,outwards).normalized;
                        var lobe=centre+Vector3.up*.15f+outwards*(.12f+grow*.32f);
                        fx.Quad(true,lobe+front,outwards,side,.32f+grow*.32f,.38f,new Color(1.05f,.21f,1.95f,blast*.8f),20,frame:4+a*3);
                    }
                }
                // The low shock and dust travel outward first, then curl up.
                float shock=Mathf.Clamp01(t/.18f);
                fx.Quad(true,ground+Vector3.up*.008f,Vector3.right,Vector3.forward,radius*2*shock/.82f,radius*2*shock/.82f,new Color(1.5f,.55f,2.1f,(1-shock)*1.1f),16);
                for(int i=0;i<5;i++)
                {
                    float a=i*2.39996f;var radial=new Vector3(Mathf.Cos(a),0,Mathf.Sin(a));
                    var at=centre+radial*radius*(.08f+grow*(.38f+i%3*.18f))+Vector3.up*(.04f+Mathf.Max(0,t-.10f)*.45f);
                    float size=.45f+grow*(.25f+i%3*.08f);float theta=i*1.7f;var sx=right*Mathf.Cos(theta)+up*Mathf.Sin(theta);var sy=up*Mathf.Cos(theta)-right*Mathf.Sin(theta);
                    fx.Quad(false,at,sx,sy,size,size*.80f,new Color(.075f,.025f,.11f,fade*.82f),23,frame:Mathf.Min(11,q*10+i%3));
                    fx.Quad(true,at+front,sx,sy,size,size*.80f,new Color(.80f,.18f,1.25f,fade*.12f),24,frame:Mathf.Min(11,q*10+i%3));
                }
                for(int i=0;i<30;i++)
                {
                    float a=i*2.39996f;var radial=new Vector3(Mathf.Cos(a),0,Mathf.Sin(a));
                    float spread=radius*(.02f+(.70f+i%4*.13f)*(1-Mathf.Exp(-t*16)));
                    float h=Mathf.Max(0,(1.5f+i%4*.42f)*t-5.0f*t*t);
                    var at=centre+radial*spread+Vector3.up*(.04f+h);var along=(radial+Vector3.up*.35f).normalized;var across=Vector3.Cross(camera.transform.forward,along).normalized;
                    fx.Quad(true,at+front*2,along,across,(.13f+i%3*.05f)*fade,.04f,new Color(2.0f,1.25f,.40f,fade),1);
                    if(i%2==0)
                    {
                        float tilt=a+t*(i%3-1)*5,c=Mathf.Cos(tilt),sn=Mathf.Sin(tilt);var sx=right*c+up*sn;var sy=up*c-right*sn;
                        float size=(.07f+i%4*.022f)*fade;
                        fx.Quad(false,at+front*3,sx,sy,size,size,new Color(.16f,.06f,.02f,fade*.95f),14);
                        fx.Quad(true,at+front*4,sx,sy,size*1.15f,size*1.15f,new Color(2.2f,1.45f,.45f,fade),15);
                        fx.Quad(true,at+front*5,right,up,size*.9f,size*.9f,new Color(1.8f,1.15f,.4f,fade*.75f),3);
                    }
                }
            }
        }
        fx.End();
    }
    public void Dispose(){if(disposed)return;disposed=true;impactShake?.Dispose();impactShake=null;PNViewCamera.Updated-=OnView;fx.Dispose();if(root!=null){if(Application.isPlaying)UnityEngine.Object.Destroy(root);else UnityEngine.Object.DestroyImmediate(root);}}
}
#endif
