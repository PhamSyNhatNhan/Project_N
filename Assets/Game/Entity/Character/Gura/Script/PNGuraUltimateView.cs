#if UNITY_5_3_OR_NEWER
using System.Collections.Generic;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: The picture of Gura's Ultimate inside Burst (`gura_fang_action`), her body, trident and camera; what is drawn around them is PNGuraUltimateFx (Docs/GuraCharacter.md 4.4):
//     1. she leaps back against the aim, off a burst of water, and hangs there (a picture only: her body stays on the floor), her Fangs stand in a crown of water crescents behind her, every shot takes one
//        (the trident stays still);
//     2. a short turn (`settle`: she sinks a little, what is left of the volley runs back to the trident as it comes up); she raises the trident and water winds into it, gathers over it as a shark curled in a C and the shark dissolves into being;
//     3. it snaps out of the C and dives on the target, its body following the way its head went;
//     4. she comes apart into water where she hung and rises out of a pool at her place.
//     Camera (her own player only: the camera decides that): close and low on her as the leap makes the crown, back to the volley framing before the first shot, a slow push to the forming shark,
//     then, as it lunges, a move to one still view of the whole flight and the bite, then a cut home. Drawn from the Action's age; the number of Fangs, the end of the volley and where the shark goes arrive as facts; a shot is seen as its projectile
//     appearing on this machine (`PNGuraFangProjectile.Launched`), so everyone who watches sees which Fang leaves.
// VI: Hinh ulti trong Burst: than, dinh ba va camera; phan ve xung quanh nam o PNGuraUltimateFx.
internal sealed class PNGuraUltimateView : IPNActionView
{
    // The longest the volley framing is asked for; the gathering replaces it.
    private const float VolleyCameraSeconds = 120f;
    // How much of the screen the framed points may fill.
    private const float Filled = .88f;
    // After the bite: she has come apart at Gone, the view is home at Home, she is up at Risen.
    private const float Gone = .32f, Home = .6f, Risen = 1.2f;
    // The opening looks from lower than the game camera.
    internal const float OpeningPitch = 24f;
    // The opening before the first shot: how long to come close, how long the close shot lasts (that included), how long the way back takes.
    internal static void Opening(float firstShot, out float closeIn, out float closeFor, out float backFor)
    {
        closeFor = Mathf.Max(.15f, firstShot * .65f);
        // About as long as the leap, so she stays in the picture while it comes close.
        closeIn = Mathf.Min(.55f, closeFor * .7f);
        backFor = Mathf.Max(.1f, firstShot - closeFor - .05f);
    }

    // Where a camera turned `look` has to stand to hold all of `points`, no nearer to them than the game camera stands to her (`least`).
    internal static Vector3 Framing(List<Vector3> points, Quaternion look, float fieldOfView, float aspect, float least)
    {
        float tall = Mathf.Tan(fieldOfView * .5f * Mathf.Deg2Rad) * Filled, wide = tall * Mathf.Max(.4f, aspect);
        Quaternion into = Quaternion.Inverse(look);
        float lowX = float.NegativeInfinity, highX = float.PositiveInfinity, lowY = float.NegativeInfinity, highY = float.PositiveInfinity;
        float nearest = float.PositiveInfinity, depth = 0f;
        foreach (var point in points)
        {
            Vector3 at = into * point;
            lowX = Mathf.Max(lowX, at.x - at.z * wide); highX = Mathf.Min(highX, at.x + at.z * wide);
            lowY = Mathf.Max(lowY, at.y - at.z * tall); highY = Mathf.Min(highY, at.y + at.z * tall);
            nearest = Mathf.Min(nearest, at.z);
            depth += at.z / points.Count;
        }
        // Far enough that both the widest and the tallest pair fit, then centred between them.
        float z = Mathf.Min((highX - lowX) / (2f * wide), (highY - lowY) / (2f * tall));
        z = Mathf.Min(z, Mathf.Min(depth - least, nearest - 1f));
        return look * new Vector3((lowX + highX) * .5f, (lowY + highY) * .5f, z);
    }

    private readonly Transform owner;
    private readonly PNVisualBody body;
    private readonly Vector3 direction, hover;
    private readonly float jump, settle, pause, flight, recovery, radius, scale, firstShot, ringRadius, ringRaise;
    private readonly EveEntityId owned;
    private readonly PNGuraUltimateFx fx;
    private readonly PNGuraAttackWeapon weapon;
    private readonly List<Vector3> launched = new();
    private readonly List<PNGuraUltimateFx.Shot> shots = new();
    private readonly bool[] spent = new bool[PNGuraFangAction.MaxFangs];
    private int fangs;
    private float ringAt = -1f, thrownAt = -1f, gatherAt = -1f, previousSince = float.NegativeInfinity;
    private Vector3 sharkPoint;
    private bool placed, askedVolley, askedRumble, askedForm, askedFlight, home, posed, ended;
    private IPNCameraHandle volleyCamera, formCamera, flightCamera, rumble, shake;
    private Vector3 cameraEuler;
    private float cameraAway;
    private readonly List<Vector3> framed = new(48);
    private Quaternion look = Quaternion.Euler(45f, 0f, 0f);
    public bool HasTail => false;
    public bool Lead { private get; set; } = true;

    public static IPNActionView Create(PNActionViewBuild build) => new PNGuraUltimateView(build);

    private PNGuraUltimateView(PNActionViewBuild build)
    {
        owner = build.Skill.transform;
        body = build.Skill.GetComponent<PNVisualBody>();
        direction = new Vector3(build.Direction.x, 0f, build.Direction.z).normalized;
        if (direction.sqrMagnitude < .5f) direction = Vector3.right;
        var p = (JObject)build.Data.Action.Perform;
        float Read(string key) => p[key].Value<float>();
        jump = Mathf.Max(.05f, Read("jump")); firstShot = Read("firstShot");
        // The same places the Action fires from.
        hover = PNGuraFangAction.Hover(owner, direction, Read("hoverUp"), Read("hoverBack"));
        ringRadius = Read("ringRadius"); ringRaise = Read("ringRaise");
        var stat = build.Skill.GetComponent<PNStat>();
        owned = stat != null ? stat.EntityId : default;
        settle = Read("settle"); pause = Mathf.Max(.05f, Read("pause")); flight = Mathf.Max(.05f, Read("flight")); recovery = Read("recovery");
        scale = (float)build.Scale;
        radius = PNHitCapture.ScaleLength(p["blast"]["input"]["radius"].Value<float>(), build.Scale);
        sharkPoint = owner.position + direction * 4f;
        weapon = new PNGuraAttackWeapon(owner, "Gura ultimate trident");
        fx = new PNGuraUltimateFx(owner);
        PNGuraFangProjectile.Launched += Launched;
    }

    private void Launched(EveEntityId source, Vector3 at)
    {
        if (!ended && owner != null && source.Equals(owned)) launched.Add(at);
    }

    private static float Ease(float from, float to, float value) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(from, to, value));

    // The places and times of this cast; the picture stands where it was begun.
    private void Place()
    {
        if (placed) return;
        placed = true;
        var view = PNViewCamera.Current;
        if (view != null) { var euler = view.transform.eulerAngles; look = Quaternion.Euler(euler.x, 0f, 0f); }
        fx.Place(new PNGuraUltimateFx.Setup
        {
            Feet = owner.position, Hover = hover, Aim = direction, Scale = scale, Radius = radius, RingRadius = ringRadius, RingRaise = ringRaise,
            Jump = jump, Settle = settle, Pause = pause, Flight = flight, Recovery = recovery, Home = Home, Look = look,
        });
    }

    // A shot takes the crescent nearest to where it appeared. A second picture of the same shot (a guess taken over by the real one) finds its place already empty and takes nothing.
    private void Spend(Vector3 at)
    {
        Vector3 middle = PNGuraFangAction.RingCentre(owner.position, hover, ringRaise);
        int count = Mathf.Clamp(fangs, 0, spent.Length), nearest = -1, free = -1;
        float nearestAway = float.MaxValue, freeAway = float.MaxValue;
        for (int i = 0; i < count; i++)
        {
            float away = (middle + PNGuraFangAction.RingOffset(i, count, ringRadius) - at).sqrMagnitude;
            if (away < nearestAway) { nearestAway = away; nearest = i; }
            if (!spent[i] && away < freeAway) { freeAway = away; free = i; }
        }
        if (nearest < 0 || spent[nearest] && nearestAway < .09f) return;
        if (free >= 0) spent[free] = true;
    }

    public void Advance(double age, double rate, bool seeking)
    {
        if (ended || owner == null) return;
        float t = (float)age;
        // Seconds since the shark was let go and since the bite; far negative while the throw is not known.
        float thrown = thrownAt >= 0f ? t - thrownAt : -1000f;
        float since = thrownAt >= 0f ? thrown - flight : -1000f;
        if (!Lead)
        {
            weapon.Hide(); fx.Hide(); Land();
            return;
        }
        Place();
        Camera(t, since, seeking);

        foreach (var at in launched)
        {
            Spend(at);
            shots.Add(new PNGuraUltimateFx.Shot { At = at, Time = t });
        }
        launched.Clear();
        shots.RemoveAll(shot => t - shot.Time >= PNGuraUltimateFx.ShotSeconds || t < shot.Time - .01f);

        // Up and back, a hover that breathes (still while the power gathers); after the bite she comes apart, and rises at her place.
        float turning = gatherAt >= 0f ? Mathf.Max(0f, t - gatherAt) : -1f;
        float breathe = turning >= 0f ? 1f - Ease(0f, .3f, turning) : 1f;
        // As she turns from shooting to gathering she sinks a little and comes up with the trident.
        Vector3 lift = PNGuraUltimateFx.Leap(hover, jump, t) + Vector3.up * (.07f * Mathf.Sin(t * 3.2f) * Ease(0f, jump, t) * breathe - PNGuraUltimateFx.Sink(turning, settle));
        float fade = 1f - Ease(.02f, Gone, since);
        if (since >= Home)
        {
            float risen = Ease(Home, Risen, since);
            lift = Vector3.down * (1.2f * (1f - risen) * (1f - risen));
            fade = Ease(Home, Risen - .15f, since);
        }
        Vector3 toShark = sharkPoint - owner.position; toShark.y = 0f;
        Vector3 aim = thrownAt >= 0f && toShark.sqrMagnitude > .01f ? toShark.normalized : direction;
        if (body != null)
        {
            body.SetLift(body.transform.InverseTransformVector(lift));
            if (fade < .999f) PNGuraSubmerge.Hold(body, this, fade);
            else PNGuraSubmerge.Release(body, this);
            if (since < Gone)
            {
                // Attack 4 borrowed: wound back through the volley and the gathering, swung as the shark is let go.
                double pose = thrownAt < 0f ? .2 * Mathf.Clamp01(t / .3f) : .2 + .32 * Mathf.Clamp01(thrown / .18f);
                if (body.PlayActionAt("attack_4", System.Math.Min(.85, pose), .85, seeking)) { body.FaceAction(aim); posed = true; }
            }
            else if (posed) { posed = false; body.EndAction(); }
        }

        Vector3 hand = PNGuraFangAction.Hand(owner.position, lift, aim);
        float raise = PNGuraUltimateFx.Raise(turning, settle);
        Vector3 axis = (PNGuraFangAction.Pointing(owner.position, aim) - PNGuraFangAction.Hand(owner.position, hover, aim)).normalized;
        axis = Vector3.Slerp(axis, (Vector3.up + aim * .2f).normalized, raise);
        if (thrownAt >= 0f) axis = Vector3.Slerp(axis, (aim + Vector3.down * .1f).normalized, Ease(0f, .14f, thrown));
        float held = Ease(.1f, .3f, t) * (1f - Ease(0f, Gone * .6f, since));
        if (held > .01f && since < Gone) weapon.Draw(Trident(hand, axis, PNGuraFangAction.TridentLength), held);
        else weapon.Hide();

        fx.Draw(new PNGuraUltimateFx.Moment
        {
            Time = t,
            Ring = ringAt >= 0f ? t - ringAt : -1f,
            Fangs = fangs,
            Spent = spent,
            Turning = turning,
            Gather = turning >= settle ? turning - settle : -1f,
            Point = hand + axis * (PNGuraFangAction.TridentLength * Mathf.Max(.5f, scale)),
            Grip = hand,
            Held = since < Gone ? held : 0f,
            Thrown = thrownAt >= 0f ? Mathf.Max(0f, thrown) : -1f,
            Bite = since >= 0f ? since : thrownAt >= 0f ? Mathf.Min(-1e-4f, since) : -1000f,
            Eye = PNViewCamera.Current != null ? PNViewCamera.Current.transform.position : default,
            Target = sharkPoint,
            Lift = lift,
            Shots = shots,
        });

        if (!seeking && previousSince < 0f && since >= 0f && previousSince > -1000f && Application.isPlaying)
        {
            shake?.Dispose();
            shake = PNCameraServices.Current.RequestShake(owner.gameObject, "gura.shark_bite",
                new PNShakeSpec(.16f, 24f, .34f, .24f, 0f, PNShakeShape.Recoil, .65f, 1f, .12f, 7f, PNShakeFalloff.Quadratic));
        }
        previousSince = since;
    }

    public void Fact(string key, double[] values, double age)
    {
        if (key == PNGuraFangAction.RingFact && values.Length > 0) { fangs = (int)values[0]; ringAt = (float)age; }
        else if (key == PNGuraFangAction.GatherFact) gatherAt = (float)age;
        else if (key == PNGuraFangAction.SharkFact && values.Length == 3)
        {
            sharkPoint = new Vector3((float)values[0], (float)values[1], (float)values[2]);
            thrownAt = (float)age;
        }
    }

    public void Result(in PNActionViewResult result) { }

    private void Land()
    {
        if (body == null) return;
        body.SetLift(Vector3.zero);
        PNGuraSubmerge.Release(body, this);
    }

    private void DropCamera()
    {
        volleyCamera?.Dispose(); formCamera?.Dispose(); flightCamera?.Dispose(); rumble?.Dispose();
        volleyCamera = formCamera = flightCamera = rumble = null;
    }

    public void Hide()
    {
        DropCamera();
        weapon.Hide(); fx.Hide(); Land();
        if (body != null) body.EndAction();
    }

    public void End(PNActionViewEnd kind)
    {
        if (ended) return;
        ended = true;
        PNGuraFangProjectile.Launched -= Launched;
        DropCamera();
        shake = null;
        weapon.Dispose();
        fx.Dispose();
        Land();
        if (body != null) body.EndAction();
    }

    private PNGuraAttackWeapon.Pose Trident(Vector3 grip, Vector3 axis, float length)
    {
        Vector3 across = Vector3.Cross(Vector3.up, axis);
        if (across.sqrMagnitude < 1e-6f) across = Vector3.right;
        return new PNGuraAttackWeapon.Pose(grip, axis, across.normalized, length * Mathf.Max(.5f, scale), .26f, 0f);
    }

    // The follow shot from the place that holds what `framed` has now, seen with `euler`, no nearer to it than `away`.
    private PNCinematicShot Shot(Camera view, Vector3 euler, float away, float duration, float blendIn, float blendOut)
    {
        Vector3 offset = Framing(framed, Quaternion.Euler(euler), view.fieldOfView, view.aspect, away) - owner.position;
        return PNCinematicShot.Follow(owner, offset, euler, duration: duration, blendIn: blendIn, blendOut: blendOut);
    }

    private IPNCameraHandle Ask(string key, params PNCinematicShot[] list) => PNCameraServices.Current.RequestCinematicSequence(owner, key, new PNCinematicSequence(list));

    // Moves on from where the camera stands now. A request that replaces another one cuts, so the move is written as: hold this view for a moment, then blend.
    private IPNCameraHandle MoveOn(Camera view, string key, float duration, float blendIn, float blendOut)
    {
        var from = view.transform;
        var held = PNCinematicShot.Follow(owner, from.position - owner.position, new Vector3(from.eulerAngles.x, 0f, 0f), duration: .01f, blendIn: 0f, blendOut: 0f);
        return Ask(key, held, Shot(view, cameraEuler, cameraAway, duration, blendIn, blendOut));
    }

    private void Camera(float age, float since, bool seeking)
    {
        var view = PNViewCamera.Current;
        if (view == null || !Application.isPlaying) return;
        if (!askedVolley && age < .25f)
        {
            askedVolley = true;
            cameraAway = Vector3.Distance(view.transform.position, owner.position);
            cameraEuler = view.transform.eulerAngles; cameraEuler.y = 0f; cameraEuler.z = 0f;
            // Close and low on her as the crown comes out of the leap, then back to the volley framing (her behind, the field ahead) as the first shot may leave.
            Opening(firstShot, out float closeIn, out float closeFor, out float backFor);
            var low = new Vector3(Mathf.Min(OpeningPitch, cameraEuler.x), 0f, 0f);
            fx.ClosePoints(framed);
            var close = Shot(view, low, cameraAway * .35f, closeFor, closeIn, 0f);
            fx.VolleyPoints(framed);
            volleyCamera = Ask("gura.ult_volley", close, Shot(view, cameraEuler, cameraAway, VolleyCameraSeconds, backFor, .4f));
        }
        if (!askedVolley) return;
        if (!askedForm && gatherAt >= 0f && age < gatherAt + settle + .3f)
        {
            askedForm = true;
            // A slow move to her and what forms over her.
            fx.FormPoints(framed);
            formCamera = MoveOn(view, "gura.ult_form", settle + pause + 1f, settle + pause * .3f, .4f);
            volleyCamera?.Dispose(); volleyCamera = null;
        }
        if (askedForm && !askedRumble && thrownAt < 0f && age >= gatherAt + settle)
        {
            askedRumble = true;
            if (!seeking)
                rumble = PNCameraServices.Current.RequestShake(owner.gameObject, "gura.ult_gather",
                    new PNShakeSpec(.03f, 22f, pause, .1f, pause * .6f, PNShakeShape.Rumble));
        }
        if (!askedFlight && thrownAt >= 0f && age < thrownAt + .2f)
        {
            askedFlight = true;
            // One still view of the whole way and the place of the bite.
            fx.FlightPoints(framed, sharkPoint);
            flightCamera = MoveOn(view, "gura.ult_flight", flight + 2f, .35f, 0f);
            formCamera?.Dispose(); formCamera = null;
        }
        // Home in one cut.
        if (!home && since >= Home) { home = true; DropCamera(); }
    }
}
#endif
