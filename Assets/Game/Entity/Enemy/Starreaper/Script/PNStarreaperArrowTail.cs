#if UNITY_5_3_OR_NEWER
using System;
using EveEngine;
using UnityEngine;
using UnityEngine.SceneManagement;

// The tail of every straight arrow of the Starreaper and of its shadows (Docs/StarSidusSkillsPlan.md 4.5). The old one was a blurred cloud as big as a head, loose from the arrow, and was gone at once when the arrow ended; this one is
// strands of the same ink with the same violet rims as the sheath around the arrow, coming out of it (the user: the tail has to go with the violet veins of the arrow). Drawn into the arrow's own mesh, under the sheath.
public static class PNStarreaperArrowTail
{
    public const float Length = .98f;
    // Ink and the violet of its bow, linear: what the All In 1 drawer paints the reap with.
    public static readonly PNStarchanterTone.Palette Violet = new PNStarchanterTone.Palette { Body = new Color(.30f, .075f, .66f), Edge = new Color(.86f, .62f, 1.30f), Under = new Color(.018f, .005f, .045f), Holy = new Color(.52f, .16f, 1.05f), Grain = new Color(.80f, .48f, 1.35f) };
    // `centre`: of the arrow; `flown`: how far it has come, the tail is no longer than that; `whole` 1 while it flies, down to 0 as it goes out.
    public static void Draw(PNStarreaperEnergyMesh mesh, Vector3 centre, Vector3 x, Vector3 y, Vector3 front, float flown, float age, float scale, float whole, bool plain)
    {
        float length = Mathf.Min((plain ? .52f : 1f) * Length * scale, flown + .08f); mesh.Tail(centre, x, y, front, scale, length, age, whole, plain); if (plain) return;
        for (int i = 0; i < 9; i++)
        {
            float u = Mathf.Repeat(age * .9f + i * .618034f, 1f), size = (.006f + i % 3 * .003f) * scale; var at = centre - x * (.13f * scale + u * length) + y * (Mathf.Sin(i * 2.4f + age) * (.03f + .05f * u) * scale) + front * 3f;
            mesh.Quad(true, at, x, y, size, size, new Color(.85f, .5f, 1.5f, (1f - u) * .65f * whole), 3);
        }
    }
}

// What is left of the tail when its arrow has ended: it belongs to the world, stands where the arrow stopped and runs out.
public sealed class PNStarreaperArrowFade : MonoBehaviour
{
    public const float Duration = .30f;
    private PNStarreaperEnergyMesh mesh; private EveWorldContext world; private double started; private Vector3 at, way; private float flown, age, scale; private bool faint, disposed;
    public static PNStarreaperArrowFade Create(Scene scene, EveWorldContext world, Vector3 at, Vector3 way, float age, PNStarreaperArrowVisual arrow)
    {
        if (!scene.IsValid() || !scene.isLoaded && Application.isPlaying) return null;
        var go = new GameObject("Starreaper arrow tail fading"); go.layer = PNLayers.Projectile; SceneManager.MoveGameObjectToScene(go, scene); var v = go.AddComponent<PNStarreaperArrowFade>(); v.world = world; v.started = world?.GameplayTime ?? Time.timeAsDouble;
        v.at = at; v.way = way.normalized; v.age = age; v.scale = arrow.Scale * (arrow.Simplified ? 1f : 1.15f); v.faint = arrow.Simplified; v.flown = arrow.Flown;
        try { v.mesh = new PNStarreaperEnergyMesh(go.transform, "Starlight going out"); if (world != null) PNWorldPresentationRegistration.Register(world, go); PNViewCamera.Updated += v.OnView; v.OnView(); return v; } catch { v.Dispose(); throw; }
    }
    private float Elapsed => (float)((world != null ? world.GameplayTime : Time.timeAsDouble) - started);
    private void LateUpdate() { if (!disposed && (Elapsed >= Duration || world != null && (!world.Session.IsActive || world.State == EveWorldState.Unloading || world.State == EveWorldState.Disposed || world.State == EveWorldState.Failed))) Dispose(); }
    private void OnView() { if (this == null) { Release(); return; } Render(Elapsed, PNViewCamera.Current); }
    public void Render(float elapsed, Camera camera)
    {
        if (disposed || camera == null) return; var x = way; var y = Vector3.Cross(camera.transform.forward, x).normalized; if (y.sqrMagnitude < .01f) y = camera.transform.up; float whole = 1f - Mathf.Clamp01(elapsed / Duration);
        mesh.Begin(age + elapsed); if (whole > 0f) PNStarreaperArrowTail.Draw(mesh, at + way * Mathf.Min(.05f, elapsed * .3f), x, y, camera.transform.forward * -.004f, flown, age + elapsed, scale, whole, faint); mesh.End();
    }
    private void Release() { PNViewCamera.Updated -= OnView; mesh?.Dispose(); mesh = null; }
    public void Dispose() { if (disposed) return; disposed = true; Release(); if (this == null) return; if (Application.isPlaying) Destroy(gameObject); else DestroyImmediate(gameObject); }
    private void OnDestroy() { if (!disposed) { disposed = true; Release(); } }
}
#endif
