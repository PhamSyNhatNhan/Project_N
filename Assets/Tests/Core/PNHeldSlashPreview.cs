#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

// EN: The slash of held weapons (PNHeldSlash, the game's own drawing and the exported materials) seen in Edit Mode: a throw-away preview scene holds the real Gura and Starchanter puppets on a ground of the game,
//     from the game camera's angle, and shows the practice sword's strike (radius 1.7 m, 120 degrees, hit at .12 s of .4 s) frame by frame.
//     `PNHeldSlashPreview.Render(folder, "grass", colour, scale, yaw)` from a RunCommand writes <folder>/NNN.png; without a colour it is the sandbox's own.
//     `Author()` writes the source materials and the export prefab again (Assets/VFX/AllIn1/.../HeldSlash) and exports them; it needs the local All In 1 pack.
// VI: Xem hình chém của vũ khí cầm tay trong Edit Mode bằng chính mã và vật liệu của game. `Author()` dựng lại vật liệu nguồn rồi xuất, cần bộ All In 1 trên máy này.
public static class PNHeldSlashPreview
{
    public const float Radius = 1.7f, Angle = 120f, HitAt = .12f, Duration = .4f;
    private const string Textures = "Assets/Pack/AllIn1VfxToolkit/Demo & Assets/Textures/", Authored = "Assets/VFX/AllIn1/Materials/HeldSlash", Prefab = "Assets/VFX/AllIn1/Prefabs/HeldSlash.prefab";

    // The look of each ribbon is its texture and where its alpha begins and is full.
    public static string Author()
    {
        Directory.CreateDirectory(Authored); AssetDatabase.Refresh(); var root = new GameObject("HeldSlash");
        try
        {
            var noise = AssetDatabase.LoadAssetAtPath<Texture2D>(Textures + "Noise/Noise16.png") ?? throw new FileNotFoundException("Noise16"); int order = 0;
            foreach (var (name, texture, from, full) in new[] { ("Under", "SlashCore5", .10f, 1f), ("Blade", "SlashCore5", .12f, .70f), ("Edge", "SlashCore4", .10f, .60f) })
            {
                string path = Authored + "/" + name + ".mat"; var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (material == null) { material = new Material(Shader.Find("AllIn1Vfx/AllIn1VfxURP")); AssetDatabase.CreateAsset(material, path); }
                material.SetTexture("_MainTex", AssetDatabase.LoadAssetAtPath<Texture2D>(Textures + "Trails/" + texture + ".png") ?? throw new FileNotFoundException(texture));
                material.SetTexture("_FadeTex", noise); material.SetTextureScale("_FadeTex", new Vector2(2.2f, .7f));
                foreach (var keyword in new[] { "SHAPE1SHAPECOLOR_ON", "ALPHASMOOTHSTEP_ON", "FADE_ON" }) material.EnableKeyword(keyword);
                material.SetFloat("_AlphaStepMin", from); material.SetFloat("_AlphaStepMax", full); material.SetFloat("_FadeTransition", .18f); material.SetFloat("_FadeAmount", -.1f);
                material.SetFloat("_SrcMode", 5f); material.SetFloat("_DstMode", 10f); material.SetFloat("_CullingOption", 0f); material.SetFloat("_ZWrite", 0f); material.renderQueue = 3000 + order++;
                EditorUtility.SetDirty(material); var child = new GameObject(name); child.transform.SetParent(root.transform, false); child.AddComponent<MeshRenderer>().sharedMaterial = material;
            }
            AssetDatabase.SaveAssets(); PrefabUtility.SaveAsPrefabAsset(root, Prefab);
        }
        finally { Object.DestroyImmediate(root); }
        // Through reflection: the exporter lives in the editor assembly of the game, which the checks do not reference.
        var exporter = AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetType("PNVfxExporter")).First(x => x != null);
        return (string)exporter.GetMethod("Export").Invoke(null, new object[] { Prefab, "HeldSlash" });
    }

    public static string Render(string folder, string ground = "grass", Color? colour = null, float scale = 1f, float yaw = 0f, int fps = 50, float until = .46f)
    {
        if (Application.isPlaying) throw new InvalidOperationException("Edit Mode only.");
        Directory.CreateDirectory(folder); foreach (var old in Directory.GetFiles(folder, "*.png")) File.Delete(old);
        PNHeldSlash slash = null; var made = new List<Object>(); var scene = EditorSceneManager.NewPreviewScene(); RenderTexture target = null; bool asyncShaders = ShaderUtil.allowAsyncCompilation;
        ShaderUtil.allowAsyncCompilation = false;
        try
        {
            string root = Path.Combine(Application.streamingAssetsPath, "BaseContent"); PNVisualPacks.Set("project_n", root);
            var docs = new PNGameContentSource(root, ".utmp/no-mods", Array.Empty<string>()).ReadDocuments().ToArray();
            var hub = new EveContentBootstrap().Build(new EveIContentModule[] { new PNContentModule(), new PNGameplayContentModule() }, docs);
            var picture = new Texture2D(2, 2, TextureFormat.RGBA32, true); made.Add(picture); picture.LoadImage(File.ReadAllBytes(Path.Combine(root, "world/ground/" + ground + ".png"))); picture.wrapMode = TextureWrapMode.Repeat;
            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane); SceneManager.MoveGameObjectToScene(floor, scene); Object.DestroyImmediate(floor.GetComponent<Collider>()); floor.transform.localScale = new Vector3(4f, 1f, 4f);
            var floorMaterial = new Material(Shader.Find("Universal Render Pipeline/Unlit")); made.Add(floorMaterial); floorMaterial.SetTexture("_BaseMap", picture); floorMaterial.SetTextureScale("_BaseMap", new Vector2(8f, 8f));
            floor.GetComponent<MeshRenderer>().sharedMaterial = floorMaterial;
            PNVisualActor Puppet(string prefab, string id, Vector3 position)
            {
                var node = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(prefab)); node.SetActive(false); SceneManager.MoveGameObjectToScene(node, scene);
                foreach (var b in node.GetComponents<MonoBehaviour>()) b.enabled = false;
                node.transform.position = position; node.SetActive(true);
                var body = node.GetComponent<PNVisualBody>(); body.Begin(hub.Characters.Get(EveId.Parse(id)), hub); body.Actor.HideStrings(); body.Actor.Play("idle", true); return body.Actor;
            }
            var forward = Quaternion.Euler(0f, 90f - yaw, 0f);   // yaw as the strike's own: 0 = +x, counterclockwise
            var actors = new[]
            {
                Puppet("Assets/Game/Entity/Character/Gura/Prefab/Gura.prefab", "project_n:gura", Vector3.zero),
                Puppet("Assets/Game/Entity/Enemy/Starchanter/Prefab/Starchanter.prefab", "project_n:starchanter", forward * new Vector3(.2f, 0f, 1.15f * scale)),
            };
            var node = new GameObject("camera"); SceneManager.MoveGameObjectToScene(node, scene); var camera = node.AddComponent<Camera>();
            camera.enabled = false; camera.scene = scene; camera.fieldOfView = 38f; camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = Color.gray;
            node.transform.rotation = Quaternion.Euler(38f, 0f, 0f); node.transform.position = new Vector3(0f, .3f, 0f) - node.transform.forward * 6.5f; node.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1);
            target = new RenderTexture(1920, 1080, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 2 }; camera.targetTexture = target;

            var holder = new GameObject("slash"); SceneManager.MoveGameObjectToScene(holder, scene); holder.transform.rotation = forward;
            slash = new PNHeldSlash(holder.transform, holder.transform.forward, Radius * scale, Angle, HitAt, Duration, colour ?? PNSandboxEffectColour.Of(null));
            var shot = new Texture2D(1280, 720, TextureFormat.RGB24, false); made.Add(shot); int frames = Mathf.CeilToInt(until * fps);
            for (int frame = 0; frame < frames; frame++)
            {
                float age = frame / (float)fps; foreach (var actor in actors) actor.Tick(1f / fps);
                slash.Sample(age);
                camera.Render(); var previous = RenderTexture.active; RenderTexture.active = target; shot.ReadPixels(new Rect(320, 180, 1280, 720), 0, 0); shot.Apply(); RenderTexture.active = previous;
                File.WriteAllBytes(Path.Combine(folder, frame.ToString("000") + ".png"), shot.EncodeToPNG());
            }
            return ground + " " + frames + " frames";
        }
        finally
        {
            ShaderUtil.allowAsyncCompilation = asyncShaders; slash?.Dispose(); EditorSceneManager.ClosePreviewScene(scene); foreach (var o in made) if (o != null) Object.DestroyImmediate(o);
            if (target != null) { target.Release(); Object.DestroyImmediate(target); }
        }
    }
}
#endif
