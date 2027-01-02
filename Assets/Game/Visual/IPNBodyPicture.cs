#if UNITY_5_3_OR_NEWER
using System.Collections.Generic;
using EveEngine;
using UnityEngine;

// EN: What draws the body of an entity (Docs/Entity3DPlan.md 5.1): the 2D rig puppet (PNVisualActor) or the 3D body (PNModelActor). PNVisualBody derives what the entity does and tells its picture; whatever belongs to every body (size, overhead
//     bar, crown, shadow, armour break, glows, inks) asks this and never which of the two it is. What only a puppet has (strings, slots, pages) is asked of PNVisualBody.Actor. The object's origin is the feet, its up axis the drawn body's.
//     A reference kept over frames is tested with PNBodyPictures.Alive: `!= null` on an interface does not see a destroyed object.
// VI: Thứ vẽ thân của entity: con rối 2D hoặc thân 3D. Mọi phần dùng chung hỏi giao diện này, không hỏi là loại nào. Giữ tham chiếu lâu thì kiểm bằng PNBodyPictures.Alive.
public interface IPNBodyPicture
{
    GameObject gameObject { get; } Transform transform { get; } bool isActiveAndEnabled { get; }
    float CapsuleHeight { get; } float CapsuleRadius { get; } float BodyTopLocal { get; } int SortingLayer { get; } int SortingOrder { get; }
    bool Play(string state, bool restart = false); void DriveAction(double age, double duration); void ReleaseAction(); bool IsDriven { get; }
    // The way the body really moved this frame, and the way an action is aimed as a camera with that right axis sees it.
    void FaceMove(Vector3 step); void FaceAim(Vector3 direction, Vector3 cameraRight);
    void PlaceFoot(Vector3 local);
    void SetFlash(float value); void SetFade(float value); void SetGrey(float value); void SetDissolve(float value); void SetInk(EveId ink);
    int AddGlow(in PNVisualGlow glow); void RemoveGlow(int handle, bool now = false);
    bool TryGetSocketWorld(string id, out Vector3 position); bool TryGetWorldBounds(out Bounds bounds);
    void Tick(float dt, bool writeMesh = true); float ClockDelta();
    // The slanted shadow: whether it can be drawn, and its drawing for this frame (`on` false: none). `camera` null: every camera.
    bool CanCast { get; } void Cast(bool on, Vector3 ground, float strength, Camera camera);
    // The body alone as `camera` sees it, for the mirror shards of an armour break; null when there is nothing to draw.
    PNVisualReflectionCapture Reflect(Camera camera);
}

public static class PNBodyPictures { public static bool Alive(IPNBodyPicture picture) => picture is Object o && o != null; }

// A glow on a body while it lasts (see PNVisualGlow): how strong it is now. Shared by both pictures; which parts it covers is theirs.
internal sealed class PNBodyGlow
{
    private static int ids;         // unique for the process: a handle of a destroyed body never touches another
    public int Id { get; } = ++ids; public PNVisualGlow Glow; public bool[] Bones, Slots;
    public float Age, Released = -1f, Blink, Strength;
    public Vector4 Settings, Key, Colour, Core;
    public PNBodyGlow(in PNVisualGlow value)
    {
        Glow = value; Key = Paint(value.Key ?? Color.white); Key.w = value.Spread > 0f ? value.Spread : 1f; Colour = Paint(value.Color); Core = Paint(value.Core);
    }
    public static Vector4 Paint(Color c) => QualitySettings.activeColorSpace == ColorSpace.Linear ? c.linear : c;     // authored as sRGB, like part colours
    public void Settle(float dt)
    {
        var glow = Glow;
        Age += dt;
        if (Released >= 0f) Released += dt;
        float strength = Mathf.Clamp01(glow.Amount);
        if (glow.Rise > 0f) strength *= Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(Age / glow.Rise));
        if (Released >= 0f) strength *= 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(Released / Mathf.Max(.001f, glow.Release)));
        if (glow.PulseDepth > 0f) strength *= 1f - glow.PulseDepth * (.5f - .5f * Mathf.Sin(Age * glow.PulseRate * 2f * Mathf.PI));
        double? left = Released < 0f && glow.Remaining != null ? glow.Remaining() : null;
        if (left.HasValue && left.Value > 0d && left.Value < glow.Warning)
        {
            Blink += dt * Mathf.Lerp(30f, 14f, (float)left.Value / glow.Warning);
            strength *= Mathf.Lerp(.15f, 1f, .5f + .5f * Mathf.Cos(Blink));
        }
        else Blink = 0f;
        Strength = strength;
        Settings = new Vector4(strength, Mathf.Clamp01(glow.Spill), glow.Tolerance > 0f ? glow.Tolerance : .5f, glow.Key.HasValue ? 1f : 0f);
    }
    public static bool Advance(List<PNBodyGlow> glows, float dt)
    {
        if (glows.Count == 0 || dt <= 0f) return false;
        for (int i = glows.Count - 1; i >= 0; i--) { glows[i].Settle(dt); if (glows[i].Released >= 0f && glows[i].Released >= glows[i].Glow.Release) glows.RemoveAt(i); }
        return true;
    }
    // Lets a glow go: it fades over its `Release` seconds, or vanishes at once with `now`.
    public static bool Remove(List<PNBodyGlow> glows, int handle, bool now)
    {
        for (int i = 0; i < glows.Count; i++)
        {
            if (glows[i].Id != handle) continue;
            if (now || glows[i].Glow.Release <= 0f) glows.RemoveAt(i); else if (glows[i].Released < 0f) glows[i].Released = 0f;
            return true;
        }
        return false;
    }
}
#endif
