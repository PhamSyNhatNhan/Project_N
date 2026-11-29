#if UNITY_EDITOR
using System.IO;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

// EN: Edit Mode look at the finisher: a throw-away preview scene (floor, a stand-in for her and two enemies, the game camera's framing and the finisher's own camera path, without shake), one PNG per
//     1/fps s of Action age into `folder`. Nothing of the open scene is touched. Not a substitute for one look at real speed in the game.
// VI: Xem don ket trong Edit Mode: preview scene dung tam, chup tung khung theo tuoi cua Action.
public static class PNGuraTideSlamPreview
{
    // `cancelAt` >= 0: a Dash takes it back at that age and the rest is its break-up.
    public static string Render(string folder, float yawDegrees = 90f, bool lightFloor = false, int fps = 30, float until = 2.7f, float cancelAt = -1f)
    {
        const int Width = 960, Height = 540;
        Directory.CreateDirectory(folder);
        foreach (var old in Directory.GetFiles(folder, "*.png")) File.Delete(old);
        Scene scene = EditorSceneManager.NewPreviewScene();
        var materials = new System.Collections.Generic.List<Material>();
        RenderTexture target = null;
        Texture2D picture = null;
        PNGuraTideSlam slam = null;
        try
        {
            Vector3 forward = Quaternion.Euler(0f, yawDegrees, 0f) * Vector3.forward;
            GameObject Make(PrimitiveType type, string name, Vector3 position, Vector3 size, Color color)
            {
                var node = GameObject.CreatePrimitive(type);
                node.name = name;
                SceneManager.MoveGameObjectToScene(node, scene);
                node.transform.position = position;
                node.transform.localScale = size;
                Object.DestroyImmediate(node.GetComponent<Collider>());
                var material = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { color = color, hideFlags = HideFlags.HideAndDontSave };
                material.SetColor("_BaseColor", color);
                materials.Add(material);
                node.GetComponent<MeshRenderer>().sharedMaterial = material;
                return node;
            }
            Make(PrimitiveType.Plane, "floor", forward * 4f, new Vector3(3f, 1f, 3f), lightFloor ? new Color(.82f, .85f, .8f) : new Color(.37f, .32f, .46f));
            var owner = new GameObject("preview owner");
            SceneManager.MoveGameObjectToScene(owner, scene);
            Make(PrimitiveType.Capsule, "her stand-in", new Vector3(0f, .35f, 0f), new Vector3(.35f, .35f, .35f), new Color(.85f, .93f, 1f));
            Vector3 side = Vector3.Cross(Vector3.up, forward).normalized;
            Make(PrimitiveType.Capsule, "near enemy", forward * 3f + side * .6f + Vector3.up * .45f, new Vector3(.6f, .45f, .6f), new Color(.45f, .12f, .1f));
            Make(PrimitiveType.Capsule, "far enemy", forward * 8f - side * .8f + Vector3.up * .45f, new Vector3(.6f, .45f, .6f), new Color(.45f, .12f, .1f));

            var cameraNode = new GameObject("preview camera");
            SceneManager.MoveGameObjectToScene(cameraNode, scene);
            var camera = cameraNode.AddComponent<Camera>();
            camera.enabled = false;
            camera.scene = scene;
            camera.fieldOfView = 34f;
            camera.nearClipPlane = .1f;
            camera.farClipPlane = 200f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = lightFloor ? new Color(.6f, .7f, .75f) : new Color(.02f, .02f, .03f);
            cameraNode.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1);
            Quaternion look = Quaternion.Euler(45f, 0f, 0f);
            Vector3 from = look * new Vector3(0f, 0f, -10f) + Vector3.up * .3f;

            slam = new PNGuraTideSlam(owner.transform, forward, 3f, 13f, 1.85f, 1.5f, 2.4f) { PreviewCamera = camera };
            target = new RenderTexture(Width, Height, 24);
            picture = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            camera.targetTexture = target;
            int frames = Mathf.RoundToInt(until * fps);
            bool cut = false;
            for (int i = 0; i <= frames; i++)
            {
                float age = i / (float)fps;
                camera.transform.SetPositionAndRotation(slam.Framing(age, from), look);
                if (cancelAt >= 0f && age >= cancelAt)
                {
                    if (!cut) { cut = true; if (!slam.Release()) slam.Hide(); }
                    slam.Break(age - cancelAt);
                }
                else if (age < 2.4f) slam.Draw(age, true, Vector3.zero);
                else slam.Hide();
                camera.Render();
                var active = RenderTexture.active;
                RenderTexture.active = target;
                picture.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                picture.Apply();
                RenderTexture.active = active;
                File.WriteAllBytes(Path.Combine(folder, i.ToString("D4") + ".png"), picture.EncodeToPNG());
            }
            camera.targetTexture = null;
            return (frames + 1) + " frames in " + folder;
        }
        finally
        {
            slam?.Dispose();
            if (target != null) { target.Release(); Object.DestroyImmediate(target); }
            if (picture != null) Object.DestroyImmediate(picture);
            EditorSceneManager.ClosePreviewScene(scene);
            foreach (var material in materials) Object.DestroyImmediate(material);
        }
    }
}
#endif
