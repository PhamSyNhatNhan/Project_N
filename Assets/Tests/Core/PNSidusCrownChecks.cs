#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

// Native checks of the Sidus crown presenter on a real Starchanter prefab in a preview scene: it reserves room over the head, draws at the head after
// a camera tick, its objects live in the entity's scene, its ending draws and cleans up, and disposing the presenter's scope returns the room, the
// shared Herald materials and every object. No network, no rendered frame judged (the look is judged from PNHeraldFxPreview images).
public static class PNSidusCrownChecks
{
    private static int checks;
    private static void Check(bool ok, string what) { if (!ok) throw new Exception("PNSidusCrownChecks: " + what); checks++; }
    private static int Strays() => Resources.FindObjectsOfTypeAll<GameObject>().Count(x => x.name.StartsWith("Sidus crown"));
    public static string Run()
    {
        if (Application.isPlaying) throw new InvalidOperationException("Edit Mode only.");
        checks = 0; Scene scene = EditorSceneManager.NewPreviewScene(); GameObject cameraNode = null; var scope = new PNBuffResourceScope();
        int leases = PNHeraldArt.LeaseCount, strays = Strays();
        try
        {
            string root = Path.Combine(Application.streamingAssetsPath, "BaseContent"); PNVisualPacks.Set("project_n", root);
            var docs = new PNGameContentSource(root, ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray();
            var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, docs);
            var sidus = hub.Buffs().Get(EveId.Parse("project_n:sidus_star"));
            Check(sidus.PresenterId == PNSidusCrownContent.Id && sidus.Countdown != null, "sidus_star names the crown in its JSON and keeps its countdown");

            var node = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Game/Entity/Enemy/Starchanter/Prefab/Starchanter.prefab")); node.SetActive(false);
            SceneManager.MoveGameObjectToScene(node, scene); foreach (var b in node.GetComponents<MonoBehaviour>()) b.enabled = false; node.transform.position = new Vector3(1, 0, 2); node.SetActive(true);
            var body = node.GetComponent<PNVisualBody>(); body.Begin(hub.Characters.Get(EveId.Parse("project_n:starchanter")), hub); body.Actor.Tick(0);
            cameraNode = new GameObject("crown check camera"); SceneManager.MoveGameObjectToScene(cameraNode, scene); var camera = cameraNode.AddComponent<Camera>(); camera.enabled = false; camera.scene = scene;
            cameraNode.transform.position = new Vector3(1, 2, -1); cameraNode.transform.LookAt(new Vector3(1, .6f, 2)); PNHeraldArt.PreviewCamera = camera;

            var stat = node.GetComponent<PNStat>();
            var presenter = new PNSidusCrownPresenter(new PNBuffPresenterContext(stat, sidus, scope));
            Check(Math.Abs(PNOverheadSpace.HeightOf(node) - PNSidusCrownTimeline.Reserve) < 1e-6f, "the crown reserves its room over the head");
            Check(PNHeraldArt.LeaseCount == leases + 1, "the crown takes one lease of the shared Herald materials");
            presenter.View.Align(); Check(!presenter.View.TryFreeze(out _), "nothing is drawn before the first Buff state");
            presenter.Update(new[] { new PNBuffWireState(7, 1, sidus.Id, sidus.Id, default, null, false, default, PNBuffClock.Game, 2, 10, 1, 15) }, 10.5);
            presenter.Advance(10.5); presenter.View.Align();
            Check(presenter.View.TryFreeze(out var pose), "the crown draws once it has a state and a camera");
            body.Actor.TryGetSocketWorld("head_top", out var head);
            Check(Vector3.Distance(pose.Center, head + Vector3.up * PNSidusCrownTimeline.Height(pose.Time)) < 1e-3f && Math.Abs(pose.Time - 2.5f) < 1e-4f, "it sits over head_top at the Buff's visual time (" + pose.Time + ")");
            Check(pose.Scene == scene && Resources.FindObjectsOfTypeAll<GameObject>().Where(x => x.name.StartsWith("Sidus crown")).All(x => x.scene == scene), "its objects live in the entity's scene");

            var ending = new PNSidusCrownEnding(pose, PNSidusCrownEnd.Shatter, 0, () => .2f);
            Check(ending.Align() && PNHeraldArt.LeaseCount == leases + 2, "the shatter draws on its own lease");
            ending.Dispose(); ending.Dispose(); Check(PNHeraldArt.LeaseCount == leases + 1, "the ending returns its lease once");

            scope.Dispose(); presenter.Dispose();
            Check(PNOverheadSpace.HeightOf(node) == 0, "disposing the presenter's scope returns the room");
            Check(PNHeraldArt.LeaseCount == leases && Strays() == strays, "and the materials and every crown object");
            LineEnds(scene);
            return "PNSidusCrownChecks: PASS (" + checks + " checks)";
        }
        finally
        {
            scope.Dispose(); PNHeraldArt.PreviewCamera = null;
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    // Every line of the crown starts and ends on a star on screen, at the arena camera (pitch 38, FOV 38) for several places and spins.
    // A camera-plane line of the in-plane length missed the stars by up to ~7 px there (user 2026-12-06).
    private static void LineEnds(Scene scene)
    {
        var node = new GameObject("crown line check camera"); SceneManager.MoveGameObjectToScene(node, scene);
        var cam = node.AddComponent<Camera>(); cam.enabled = false; cam.fieldOfView = 38; cam.aspect = 1920f / 888f;
        node.transform.SetPositionAndRotation(new Vector3(12.25f, 4.14f, 7.13f), Quaternion.Euler(38, 0, 0));
        var lease = PNHeraldArt.Acquire();
        var above = new PNHeraldQuads("Sidus crown line check", lease.Get(PNHeraldArt.Layer.Above), 0, scene);
        var floor = new PNHeraldQuads("Sidus crown line check floor", lease.Get(PNHeraldArt.Layer.Floor), 0, scene);
        try
        {
            Vector2 P(Vector3 w) { var v = cam.WorldToScreenPoint(w); return new Vector2(v.x * 1920f / cam.pixelWidth, v.y * 888f / cam.pixelHeight); }
            bool In(Rect r, Vector2 uv) => r.Contains(uv + new Vector2(1e-4f, 1e-4f));
            var lineCell = PNHeraldArt.Cell(PNHeraldArt.Line); var starCell = PNHeraldArt.Cell(PNHeraldArt.Star); float worst = 0; int lines = 0;
            foreach (var center in new[] { new Vector3(15.75f, .64f, 13.5f), new Vector3(14.25f, .6f, 12.5f), new Vector3(9f, .6f, 15f), new Vector3(12.25f, .6f, 9.5f) })
                foreach (float spin in new[] { 0f, 30f, 77f })
                {
                    above.Begin(); floor.Begin();
                    PNSidusCrownView.Draw(above, floor, cam, center, center - Vector3.up * .6f, 5f, new float[] { 1, 1, 1, 1, 1 }, 1f, 1f, spin, 1f);
                    above.End(); floor.End();
                    var mesh = above.Node.GetComponent<MeshFilter>().sharedMesh; var v = mesh.vertices; var uv = mesh.uv;
                    var stars = Enumerable.Range(0, v.Length / 4).Select(k => k * 4).Where(k => In(starCell, uv[k])).Select(k => P((v[k] + v[k + 2]) * .5f)).ToList();
                    for (int k = 0; k < v.Length; k += 4)
                    {
                        if (!In(lineCell, uv[k])) continue; lines++;
                        foreach (var end in new[] { P((v[k] + v[k + 3]) * .5f), P((v[k + 1] + v[k + 2]) * .5f) }) worst = Mathf.Max(worst, stars.Min(s => Vector2.Distance(s, end)));
                    }
                }
            Check(lines == 60, "all five lines are drawn (" + lines + " in 12 frames)");
            Check(worst < .05f, "each line ends on a star centre on screen (worst " + worst.ToString("0.000") + " px)");
        }
        finally { above.Dispose(); floor.Dispose(); lease.Dispose(); }
    }
}
#endif
