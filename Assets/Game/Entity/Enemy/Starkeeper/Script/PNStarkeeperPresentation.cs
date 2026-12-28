#if UNITY_5_3_OR_NEWER
using UnityEngine;

// The Starkeeper's golden spear. Presentation only: it hovers beside the puppet on the actor's own clock (a pause or time stop freezes it), and while a cast runs the cast
// Action drives it (BeginSweep / BeginPoint, SetAim, SetAge, EndPose) so the spear draws the same arcs and thrust the hitboxes use. It never decides gameplay.
[DefaultExecutionOrder(200)]
public sealed class PNStarkeeperPresentation : MonoBehaviour
{
    [SerializeField] private Transform weapon;
    [SerializeField, Min(0f)] private float hoverHeight = .02f, hoverWidth = .01f;
    [SerializeField, Min(.1f)] private float hoverPeriod = 2.6f;
    [SerializeField, Min(0f)] private float rockDegrees = 6f;
    private enum Pose { None, Sweep, Point }
    private PNVisualBody body;
    private PNVisualActor owner;
    private float phase, age, windup, second, release;
    private Pose pose;
    private Vector3 aim, thrustAim, lastOffset, heldOffset;
    private float thrustStart = -1f, thrustHit, lastAngle, heldAngle; private bool carried;
    public bool HasWeapon => weapon != null;
    private PNStarWeaponLight light; private MeshRenderer drawn; private float shine, clock; private readonly float[] blows = new float[3];
    // The light of the spear at this moment of the cast; the lunge's own visual lights the thrown spear with it while the held one is hidden.
    public float Shine => shine;
    private void Shining(float dt)
    {
        clock += dt; int n = 0;
        if (pose == Pose.Sweep) { blows[n++] = windup; blows[n++] = windup + second; if (thrustStart >= 0f) blows[n++] = thrustHit; }
        else if (pose == Pose.Point) blows[n++] = windup;
        float want = n > 0 ? PNStarWeaponLight.Rhythm(age, blows, n) : 0f; if (pose == Pose.Point && age >= windup) want = 1f;      // it shines as long as the lunge flies
        shine = n > 0 ? want : Mathf.Max(0f, shine - dt / PNStarWeaponLight.Out);
        if (light == null) { if (shine <= 0f) return; var mesh = weapon.GetComponent<MeshFilter>()?.sharedMesh; if (mesh == null) return; drawn = weapon.GetComponent<MeshRenderer>(); light = new PNStarWeaponLight(weapon, mesh, weapon.gameObject.layer, .05f, PNStarWeaponLight.Violet); }
        light.Set(drawn == null || drawn.enabled ? shine : 0f, clock, PNViewCamera.Current);
    }
    private void OnDestroy() { light?.Dispose(); light = null; }
    // The spear's blade tip in world space (local +Y of the mesh, 0.5 m long, origin at the middle diamond).
    public Vector3 TipPosition => weapon != null ? weapon.TransformPoint(new Vector3(0, .28f, 0)) : transform.position + Vector3.up * .3f;

    public void BeginSweep(float windupSeconds, float gapSeconds, Vector3 direction) { pose = Pose.Sweep; age = 0; windup = windupSeconds; second = gapSeconds; aim = direction; carried = false; thrustStart = -1f; if (isActiveAndEnabled) TickWeapon(0); }
    // `again` starts a second lunge from the pose the first one ended in, instead of from the rest place.
    public void BeginPoint(float windupSeconds, float lungeSeconds, Vector3 direction, bool again = false) { carried = again && pose == Pose.Point; heldAngle = lastAngle; heldOffset = lastOffset; pose = Pose.Point; age = 0; windup = windupSeconds; second = lungeSeconds; aim = direction; if (isActiveAndEnabled) TickWeapon(0); }
    public void SetAim(Vector3 direction) { if (pose != Pose.None) aim = direction; }
    // The thrust that ends the Sidus sweep: once the second arc is over the spear is drawn back along `direction` and shot forward at `hitAge` (ages of the sweep's run). Call again to turn it.
    public void SetThrust(float startAge, float hitAge, Vector3 direction) { if (pose == Pose.Sweep) { thrustStart = startAge; thrustHit = hitAge; thrustAim = direction; } }
    public void SetAge(float seconds) { if (pose != Pose.None) age = seconds; }
    public void EndPose() { if (pose != Pose.None) release = 1f; pose = Pose.None; if (isActiveAndEnabled) TickWeapon(0); }

    private void Awake() { body = GetComponent<PNVisualBody>(); }
    private void LateUpdate()
    {
        if (body == null) body = GetComponent<PNVisualBody>();
        if (body != null && body.Actor != null) TickWeapon(body.Actor.ClockDelta());
    }
    private void OnDisable() { owner = null; phase = 0f; pose = Pose.None; release = 0f; shine = 0f; light?.Set(0f, 0f, null); }

    // A fast swing from `from` to `to` degrees over `seconds` starting at `start`, eased out; before start it holds `from`, after the end `to`.
    private static float Swing(float t, float start, float seconds, float from, float to) => Mathf.Lerp(from, to, 1f - Mathf.Pow(1f - Mathf.Clamp01((t - start) / seconds), 3f));

    public void TickWeapon(float dt)
    {
        if (body == null) body = GetComponent<PNVisualBody>();
        var actor = body != null ? body.Actor : null;
        if (weapon == null || actor == null) return;
        if (owner != actor) { owner = actor; phase = 0f; }
        phase = Mathf.Repeat(phase + Mathf.Max(0f, dt) * Mathf.PI * 2f / Mathf.Max(.1f, hoverPeriod), Mathf.PI * 2f);
        float side = actor.FacingLeft ? -1 : 1, lift = Mathf.Sin(phase), drift = Mathf.Sin(phase * 2f);
        var position = actor.transform.TransformPoint(new Vector3(-side * (.22f + hoverWidth * drift), .2f + hoverHeight * lift, -.025f));
        float angle = side * (18f + rockDegrees * Mathf.Sin(phase + .45f));
        release = Mathf.Max(0f, release - Mathf.Max(0f, dt) * 5f);                 // after a cast the spear drifts back to its rest place instead of snapping
        float engage = pose != Pose.None ? (carried ? 1f : Mathf.Clamp01(age / .2f)) : release;
        if (engage > 0f) position = Vector3.Lerp(position, actor.transform.TransformPoint(new Vector3(side * .1f, .2f, -.03f)), Mathf.SmoothStep(0, 1, engage));   // a cast brings it in front of the body
        if (pose != Pose.None)
        {
            var local = actor.transform.InverseTransformDirection(aim);
            float toward = Mathf.Atan2(-local.x, local.y) * Mathf.Rad2Deg;           // the blade (+Y) turned toward the aim
            var forward = aim.sqrMagnitude > 1e-6f ? aim.normalized : Vector3.forward;
            if (pose == Pose.Sweep)
            {
                // cock behind the shoulder through the windup, then two fast arcs: forward through the aim at the first hit, back at the second
                float back = toward - side * 75f, front = toward + side * 75f, cock = Mathf.SmoothStep(0, 1, Mathf.Clamp01(age / Mathf.Max(.01f, windup)));
                float second1 = windup + second;
                if (age < windup) { angle = Mathf.LerpAngle(angle, back, cock); position -= forward * .05f * cock; }
                else if (age < second1) { angle = Swing(age, windup, .12f, back, front); position += forward * (.08f * Mathf.Exp(-(age - windup) * 6f) - .01f); }
                else { angle = Swing(age, second1, .12f, front, back); position += forward * (.08f * Mathf.Exp(-(age - second1) * 6f) - .01f); }
                if (thrustStart >= 0f && age >= thrustStart + .14f)
                {
                    var flat = actor.transform.InverseTransformDirection(thrustAim); float straight = Mathf.Atan2(-flat.x, flat.y) * Mathf.Rad2Deg;
                    var ahead = thrustAim.sqrMagnitude > 1e-6f ? thrustAim.normalized : forward;
                    float draw = Mathf.SmoothStep(0, 1, Mathf.Clamp01((age - thrustStart - .14f) / .14f)), push = age < thrustHit ? 0f : 1f - Mathf.Pow(1f - Mathf.Clamp01((age - thrustHit) / .06f), 3f);
                    float back2 = Mathf.SmoothStep(0, 1, Mathf.Clamp01((age - thrustHit - .22f) / .25f));     // held out for a beat, then drawn in again
                    angle = Mathf.LerpAngle(angle, straight, draw); position += ahead * (-.12f * draw + .42f * push * (1f - .75f * back2));
                }
            }
            else
            {
                // point: aim at the star, pull back and tremble through the windup, thrust in the lunge, hold the thrust, then let the cast end release it
                float progress = Mathf.Clamp01(age / Mathf.Max(.01f, windup)), pull = Mathf.SmoothStep(0, 1, progress);
                float tremble = age < windup ? Mathf.Sin(age * 60f) * .004f * Mathf.SmoothStep(0, 1, Mathf.Clamp01((progress - .75f) / .25f)) : 0f;
                if (carried) pull = Mathf.SmoothStep(0, 1, Mathf.Clamp01(age / Mathf.Max(.01f, windup * .4f)));
                angle = Mathf.LerpAngle(carried ? heldAngle : angle, toward, pull);
                var offset = (carried ? Vector3.Lerp(heldOffset, forward * -.07f, pull) : forward * (-.07f * pull)) + forward * tremble;
                if (age >= windup) offset += forward * (.16f * Mathf.Clamp01((age - windup) / Mathf.Max(.01f, second)) + .07f);
                position += offset; lastOffset = offset; lastAngle = angle;
            }
        }
        weapon.position = position;
        weapon.rotation = actor.transform.rotation * Quaternion.Euler(0, 0, angle);
        weapon.localScale = actor.transform.localScale;   // the weapon is as big as the body (body_scale)
        Shining(Mathf.Max(0f, dt));
    }
}
#endif
