#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

// Pictures of the live body size (PNBodyScale, body_scale +20% of the Starherald's blessing) on the five Star monsters: rows, the arena camera, casts, the growth. Edit Mode, throw-away scene; .utmp/SidusSize.
public static class PNBodyScalePreview
{
    private sealed class One { public GameObject Node; public PNVisualActor Actor; public string Name; public float Size = 1f, Weapon = 1f; public Transform Held; public PNSidusCrownPresenter Crown; public PNBuffResourceScope Scope; public MonoBehaviour Fx; public int Id; }
    private static Scene scene; private static EveRegistryHub hub; private static PNBuffDefinition sidus; private static readonly List<One> all = new List<One>(); private static Camera cam; private static RenderTexture rt; private static int ids;
    private static readonly string[] Names = { "starkeeper", "starreaper", "starweaver", "starforger", "starchanter" };

    private static One Make(string name, Vector3 at, float size, bool crown, bool left = false)
    {
        string cap = char.ToUpperInvariant(name[0]) + name.Substring(1);
        var node = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/" + (name == "gura" ? "Character/" : "Enemy/") + cap + "/Prefab/" + cap + ".prefab"));
        node.SetActive(false); SceneManager.MoveGameObjectToScene(node, scene); foreach (var b in node.GetComponents<MonoBehaviour>()) b.enabled = false; var capsule = node.GetComponent<CapsuleCollider>(); if (capsule != null) at.y -= capsule.center.y - capsule.height * .5f; node.transform.position = at; node.SetActive(true);
        var body = node.GetComponent<PNVisualBody>(); body.Begin(hub.Characters.Get(EveId.Parse("project_n:" + name)), hub);
        var o = new One { Node = node, Actor = body.Actor, Name = name, Size = size, Id = 100 + ids++ }; all.Add(o);
        o.Actor.HideStrings(); o.Actor.SetFacingLeft(left); o.Actor.Play("idle", true); o.Actor.Tick(.5f);
        o.Fx = node.GetComponents<MonoBehaviour>().FirstOrDefault(x => x is PNStarkeeperPresentation || x is PNStarreaperPresentation || x is PNStarweaverPresentation || x is PNStarforgerPresentation || x is PNStarchanterPresentation);
        if (crown) Bless(o); return o;
    }
    private static void Bless(One o) { o.Scope = new PNBuffResourceScope(); o.Crown = new PNSidusCrownPresenter(new PNBuffPresenterContext(o.Node.GetComponent<PNStat>(), sidus, o.Scope)); }
    private static void Unbless(One o) { o.Crown?.Dispose(); o.Scope?.Dispose(); o.Crown = null; o.Scope = null; }

    // Everything of one monster for the frame at `now` seconds; the crown's Buff began at `since` and lasts `last` seconds.
    private static void Pose(One o, float dt, double now, double since = 0, double last = 15)
    {
        var size = PNBodyScale.Ensure(o.Node); size.enabled = false; size.Source = () => o.Size; size.Tick(dt); o.Actor.Tick(dt);
        var f = o.Actor.GetComponent<PNCameraFacingTarget>(); f.ViewCamera = cam; f.Align();
        switch (o.Fx)
        {
            case PNStarkeeperPresentation a: a.TickWeapon(dt); Hold(o); break;
            case PNStarweaverPresentation a: a.TickWeapon(dt); Hold(o); break;
            case PNStarforgerPresentation a: a.Tick(dt); Hold(o); break;
            case PNStarreaperPresentation a: a.Tick(dt); Hold(o); break;
            case PNStarchanterPresentation a: a.Preview(o.Actor, cam); a.Advance(dt); a.Align(); Hold(o); break;
        }
        if (o.Crown == null) return;
        o.Crown.Update(new[] { new PNBuffWireState(o.Id, 1, sidus.Id, sidus.Id, default, null, false, default, PNBuffClock.Game, 0, since, 1, last) }, now); o.Crown.Advance(now); o.Crown.View.Align();
    }
    private static void Hold(One o)
    {
        if (o.Held != null) return;
        string name = o.Fx is PNStarforgerPresentation ? "Starforger golden hammer" : o.Fx is PNStarreaperPresentation ? "Starreaper violet bow" : o.Fx is PNStarchanterPresentation ? "Open gold tuning fork" : null;
        o.Held = name == null ? new SerializedObject(o.Fx).FindProperty("weapon")?.objectReferenceValue as Transform : o.Node.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == name);
        if (o.Held == null) throw new Exception(o.Name + " has no weapon object");
    }
    private static void View(int w, int h, float fov, Vector3 look, float distance)
    {
        if (rt != null) { cam.targetTexture = null; rt.Release(); Object.DestroyImmediate(rt); }
        rt = new RenderTexture(w, h, 24); rt.Create(); cam.targetTexture = rt; cam.fieldOfView = fov;
        cam.transform.SetPositionAndRotation(look + Quaternion.Euler(38, 0, 0) * Vector3.back * distance, Quaternion.Euler(38, 0, 0));
    }
    private static void Shot(string path)
    {
        cam.Render(); RenderTexture.active = rt; var pic = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false); pic.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); pic.Apply(); RenderTexture.active = null;
        File.WriteAllBytes(path, pic.EncodeToPNG()); Object.DestroyImmediate(pic);
    }
    private static void Clear()
    {
        foreach (var o in all) { Unbless(o); (o.Fx as IDisposable)?.Dispose(); (o.Fx as PNStarforgerPresentation)?.Dispose(); o.Node.GetComponent<PNVisualBody>()?.Clear(); Object.DestroyImmediate(o.Node); } all.Clear();
    }
    private static void Cast(One o, int step)
    {
        var aim = new Vector3(1, 0, 0);
        switch (o.Fx)
        {
            case PNStarkeeperPresentation a: if (step == 0) { a.BeginSweep(.5f, .3f, aim); a.SetAge(.45f); } else if (step == 1) { a.BeginSweep(.5f, .3f, aim); a.SetAge(.6f); } else { a.BeginPoint(.6f, .2f, aim); a.SetAge(.75f); } break;
            case PNStarweaverPresentation a: a.SetCastVisual(step == 2, step == 0 ? .5f : 1f, 1f, aim); break;
            case PNStarforgerPresentation a: if (step == 0) { a.BeginStar(1f, .5f); a.SetAge(.55f); } else if (step == 1) { a.BeginStar(1f, .5f); a.SetAge(1f); } else { a.BeginSlam(.4f, .5f, .5f); a.SetAge(.6f); } break;
            case PNStarreaperPresentation a: a.BeginDraw(.8f, aim, step == 1, step == 2); a.SetAge(.75f); a.Tick(.05f); break;
        }
    }

    public static string Run(string mode)
    {
        if (Application.isPlaying) throw new InvalidOperationException("Edit Mode only.");
        string dir = Path.GetFullPath(".utmp/SidusSize"); Directory.CreateDirectory(dir); var log = new System.Text.StringBuilder(); int leases = PNHeraldArt.LeaseCount; ids = 0; Material floorMaterial = null;
        scene = EditorSceneManager.NewPreviewScene(); PNHeraldArt.PreviewScene = scene; var endings = new List<PNSidusCrownEnding>();
        try
        {
            string root = Path.Combine(Application.streamingAssetsPath, "BaseContent"); PNVisualPacks.Set("project_n", root);
            var docs = new PNGameContentSource(root, ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray();
            hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, docs); sidus = hub.Buffs().Get(EveId.Parse("project_n:sidus_star"));
            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane); SceneManager.MoveGameObjectToScene(floor, scene); Object.DestroyImmediate(floor.GetComponent<Collider>()); floor.transform.localScale = new Vector3(3, 1, 3);
            floorMaterial = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { hideFlags = HideFlags.HideAndDontSave }; var tone = new Color(.63f, .58f, .73f); floorMaterial.SetColor("_BaseColor", tone); floorMaterial.SetFloat("_ZWrite", 0); floorMaterial.renderQueue = 1000; floor.GetComponent<MeshRenderer>().sharedMaterial = floorMaterial;
            var node = new GameObject("size camera"); SceneManager.MoveGameObjectToScene(node, scene); cam = node.AddComponent<Camera>(); cam.enabled = false; cam.scene = scene; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = tone; node.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1); PNHeraldArt.PreviewCamera = cam;
            if (mode == "rows") foreach (var n in Names)
            {
                View(1800, 520, 20, new Vector3(0, .4f, 0), 3.3f); ids = 7; var sizes = new[] { 1f, 1f, 1.2f, 1.4f };
                for (int k = 0; k < 4; k++) Make(n, new Vector3((k - 1.5f) * .92f, 0, 0), sizes[k], k > 0); foreach (var o in all) o.Id = 107;
                foreach (var o in all) Pose(o, 0, 5); Shot(Path.Combine(dir, "row_" + n + ".png"));
                log.Append(n + " head " + string.Join("/", all.Select(o => { o.Actor.TryGetSocketWorld("head_top", out var h); return h.y.ToString("0.000"); })) + " weapon " + string.Join("/", all.Select(o => o.Held.lossyScale.y.ToString("0.00"))) + "\n"); Clear();
            }
            if (mode == "field") foreach (var s in new[] { 1f, 1.2f })
            {
                View(1920, 1080, 38, Vector3.zero, 6.73f);   // the arena camera: 4.14 m up, pitch 38, FOV 38
                Make("starherald", new Vector3(1.9f, 0, 1.5f), 1, false, true); Make("starforger", new Vector3(.9f, 0, .55f), s, true, true); Make("starreaper", new Vector3(-1.6f, 0, 1.2f), s, true);
                Make("starkeeper", new Vector3(-1f, 0, -.5f), 1, false); Make("starforger", new Vector3(1.75f, 0, -.35f), 1, false, true); Make("starreaper", new Vector3(-2.35f, 0, .35f), 1, false); Make("starweaver", new Vector3(.1f, 0, 1.75f), 1, false, true); Make("starchanter", new Vector3(-.75f, 0, 2f), 1, false);
                Make("gura", new Vector3(.05f, 0, -.25f), 1, false);
                foreach (var o in all) Pose(o, 0, 5); Shot(Path.Combine(dir, "field_" + (s * 100).ToString("0") + ".png")); Clear();
            }
            if (mode == "casts") foreach (var n in Names) for (int step = 0; step < 3; step++)
            {
                View(1500, 620, 20, new Vector3(.1f, .42f, 0), 4f);
                for (int k = 0; k < 2; k++) { var o = Make(n, new Vector3(k == 0 ? -.75f : .75f, 0, 0), k == 0 ? 1f : 1.2f, k > 0); Pose(o, 0, 5); Cast(o, step); Pose(o, 0, 5); PNStarforgerPresentation forge = o.Fx as PNStarforgerPresentation; forge?.RenderFlight(cam); }
                Shot(Path.Combine(dir, "cast_" + n + "_" + step + ".png")); Clear();
            }
            if (mode == "grow")
            {
                string frames = Path.Combine(dir, "grow"); if (Directory.Exists(frames)) Directory.Delete(frames, true); Directory.CreateDirectory(frames);
                View(1400, 520, 20, new Vector3(0, .3f, 0), 4.0f); const float On = .5f, Held = 1.9f; const int fps = 25; float previous = 0;
                var factors = new[] { 1.2f, 1.2f, 1.2f, 1.2f }; var kinds = new[] { "starreaper", "starforger", "starkeeper", "starchanter" }; for (int k = 0; k < 4; k++) Make(kinds[k], new Vector3((k - 1.5f) * .9f, 0, 0), 1, false);
                for (int frame = 0; frame < 80; frame++)
                {
                    float t = frame / (float)fps, dt = t - previous, off = t - On - Held; previous = t;
                    for (int k = 0; k < 4; k++)
                    {
                        var o = all[k]; o.Size = t < On || off >= 0 ? 1f : factors[k];
                        if (t >= On && off < 0 && o.Crown == null) Bless(o);
                        if (off >= 0 && o.Crown != null) { if (o.Crown.View.TryFreeze(out var pose)) endings.Add(new PNSidusCrownEnding(pose, PNSidusCrownEnd.Shatter, 0, () => previous)); Unbless(o); }
                        Pose(o, dt, t, On, 15);
                    }
                    foreach (var e in endings) e.Align(); Shot(Path.Combine(frames, frame.ToString("D3") + ".png"));
                }
            }
            return log + "done " + mode;
        }
        finally
        {
            foreach (var e in endings) e.Dispose(); Clear(); PNHeraldArt.PreviewCamera = null; PNHeraldArt.PreviewScene = default; if (cam != null) cam.targetTexture = null;
            if (rt != null) { rt.Release(); Object.DestroyImmediate(rt); rt = null; } EditorSceneManager.ClosePreviewScene(scene); if (floorMaterial != null) Object.DestroyImmediate(floorMaterial);
            if (PNHeraldArt.LeaseCount != leases) Debug.LogWarning("PNBodyScalePreview left " + (PNHeraldArt.LeaseCount - leases) + " leases");
        }
    }
}
#endif
