#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

// EN: Edit Mode look at the Ultimate inside Burst (PNGuraUltimateFx): a throw-away preview scene (floor, a stand-in for her and two enemies, the game camera's framing and the view's framings,
//     without shake or her own body), a scripted volley, one PNG per 1/fps s into `folder`. The shots themselves are projectiles and are not drawn here. Not a substitute for a look in the game.
// VI: Xem ulti trong Burst o Edit Mode: preview scene dung tam, chup tung khung theo tuoi.
public static class PNGuraUltimatePreview
{
    public const float Gather = 2.9f, Settle = .6f, Pause = 1.6f, Flight = 1.2f, Recovery = 1.8f;
    private const float Home = .6f, Radius = 4.5f;

    // `from`/`until`: the ages to draw; `aimYaw` 90 = to the right of the screen, 0 = up it.
    public static string Render(string folder, float aimYaw = 90f, int fps = 20, float from = 0f, float until = Gather + Settle + Pause + Flight + Recovery, int fangs = 8)
    {
        const int Width = 960, Height = 540;
        Directory.CreateDirectory(folder);
        foreach (var old in Directory.GetFiles(folder, "*.png")) File.Delete(old);
        Scene scene = EditorSceneManager.NewPreviewScene();
        var materials = new List<Material>();
        RenderTexture target = null;
        Texture2D picture = null;
        PNGuraUltimateFx fx = null;
        PNGuraAttackWeapon weapon = null;
        try
        {
            Vector3 aim = Quaternion.Euler(0f, aimYaw, 0f) * Vector3.forward;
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
            Make(PrimitiveType.Plane, "floor", aim * 4f, new Vector3(4f, 1f, 4f), new Color(.37f, .32f, .46f));
            var owner = new GameObject("preview owner");
            SceneManager.MoveGameObjectToScene(owner, scene);
            var her = Make(PrimitiveType.Capsule, "her stand-in", Vector3.zero, new Vector3(.45f, .45f, .45f), new Color(.85f, .93f, 1f));
            Vector3 side = Vector3.Cross(Vector3.up, aim).normalized;
            Vector3 enemy = aim * 5f + side * .8f;
            Make(PrimitiveType.Capsule, "near enemy", enemy + Vector3.up * .45f, new Vector3(.6f, .45f, .6f), new Color(.45f, .12f, .1f));
            Make(PrimitiveType.Capsule, "far enemy", aim * 6.5f - side * 1.4f + Vector3.up * .45f, new Vector3(.6f, .45f, .6f), new Color(.45f, .12f, .1f));

            var cameraNode = new GameObject("preview camera");
            SceneManager.MoveGameObjectToScene(cameraNode, scene);
            var camera = cameraNode.AddComponent<Camera>();
            camera.enabled = false;
            camera.scene = scene;
            camera.fieldOfView = 38f;
            camera.nearClipPlane = .1f;
            camera.farClipPlane = 200f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(.02f, .02f, .03f);
            cameraNode.AddComponent<UniversalAdditionalCameraData>().SetRenderer(1);
            // As the game camera stands to her.
            Quaternion look = Quaternion.Euler(38f, 0f, 0f);
            Vector3 offset = new(0f, 4f, -5.12f);

            Vector3 hover = Vector3.up * 2f - aim * 3.4f;
            var setup = new PNGuraUltimateFx.Setup
            {
                Feet = Vector3.zero, Hover = hover, Aim = aim, Scale = 1f, Radius = Radius, RingRadius = 1.05f, RingRaise = .45f,
                Jump = .6f, Settle = Settle, Pause = Pause, Flight = Flight, Recovery = Recovery, Home = Home, Look = look,
            };
            fx = new PNGuraUltimateFx(owner.transform);
            fx.Place(setup);
            weapon = new PNGuraAttackWeapon(owner.transform, "preview trident");

            target = new RenderTexture(Width, Height, 24);
            picture = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            camera.targetTexture = target;
            var shots = new List<PNGuraUltimateFx.Shot>();
            var spent = new bool[PNGuraFangAction.MaxFangs];
            float thrownAt = Gather + Settle + Pause, biteAt = thrownAt + Flight;
            var points = new List<Vector3>();
            Vector3 Frame() => PNGuraUltimateView.Framing(points, look, camera.fieldOfView, Width / (float)Height, offset.magnitude);
            Quaternion low = Quaternion.Euler(PNGuraUltimateView.OpeningPitch, 0f, 0f);
            PNGuraUltimateView.Opening(1.3f, out float closeIn, out float closeFor, out float backFor);
            fx.ClosePoints(points); Vector3 close = PNGuraUltimateView.Framing(points, low, camera.fieldOfView, Width / (float)Height, offset.magnitude * .35f);
            fx.VolleyPoints(points); Vector3 volley = Frame();
            fx.FormPoints(points); Vector3 form = Frame();
            fx.FlightPoints(points, enemy); Vector3 whole = Frame();
            int first = Mathf.RoundToInt(from * fps), last = Mathf.RoundToInt(until * fps);
            for (int i = first; i <= last; i++)
            {
                float t = i / (float)fps;
                // The shots of the script, 0.2 s apart from 1.3 s.
                shots.Clear();
                for (int k = 0; k < fangs; k++) spent[k] = false;
                for (int k = 0; k < fangs; k++)
                {
                    float at = 1.3f + k * .2f;
                    if (t < at) continue;
                    spent[k] = true;
                    if (t - at < PNGuraUltimateFx.ShotSeconds) shots.Add(new PNGuraUltimateFx.Shot { At = PNGuraFangAction.RingCentre(Vector3.zero, hover, .45f) + PNGuraFangAction.RingOffset(k, fangs, 1.05f), Time = at });
                }
                float thrown = t - thrownAt, since = t - biteAt;
                float turning = t >= Gather ? t - Gather : -1f;
                Vector3 lift = PNGuraUltimateFx.Leap(hover, .6f, t) - Vector3.up * PNGuraUltimateFx.Sink(turning, Settle);
                if (since >= Home) lift = Vector3.zero;
                her.transform.position = lift + Vector3.up * .4f;
                her.SetActive(since < .2f || since >= Home);
                Vector3 hand = PNGuraFangAction.Hand(Vector3.zero, lift, aim);
                float raise = PNGuraUltimateFx.Raise(turning, Settle);
                Vector3 axis = (PNGuraFangAction.Pointing(Vector3.zero, aim) - PNGuraFangAction.Hand(Vector3.zero, hover, aim)).normalized;
                axis = Vector3.Slerp(axis, (Vector3.up + aim * .2f).normalized, raise);
                if (thrown >= 0f) axis = Vector3.Slerp(axis, (aim + Vector3.down * .1f).normalized, thrown / .14f);
                if (since < .2f) weapon.Draw(new PNGuraAttackWeapon.Pose(hand, axis, Vector3.Cross(Vector3.up, axis).sqrMagnitude < 1e-6f ? Vector3.right : Vector3.Cross(Vector3.up, axis).normalized, PNGuraFangAction.TridentLength, .26f, 0f), 1f);
                else weapon.Hide();

                // The framings, blended as the view asks for them.
                float opening = Mathf.SmoothStep(0f, 1f, t / closeIn), back = Mathf.SmoothStep(0f, 1f, (t - closeFor) / backFor);
                Vector3 position = Vector3.Lerp(Vector3.Lerp(offset, close, opening), volley, back);
                Quaternion turned = Quaternion.Slerp(Quaternion.Slerp(look, low, opening), look, back);
                if (t >= Gather) position = Vector3.Lerp(volley, form, Mathf.SmoothStep(0f, 1f, (t - Gather) / (Settle + Pause * .3f)));
                if (thrown >= 0f) position = Vector3.Lerp(form, whole, Mathf.SmoothStep(0f, 1f, thrown / .35f));
                if (since >= Home) position = offset;
                camera.transform.SetPositionAndRotation(position, turned);

                fx.Draw(new PNGuraUltimateFx.Moment
                {
                    Time = t, Ring = t - .3f, Fangs = fangs, Spent = spent, Turning = turning, Gather = turning >= Settle ? turning - Settle : -1f, Point = hand + axis * PNGuraFangAction.TridentLength,
                    Grip = hand, Held = since < .2f ? Mathf.Clamp01((t - .1f) / .2f) * (1f - Mathf.Clamp01(since / .19f)) : 0f,
                    Thrown = thrown >= 0f ? thrown : -1f, Bite = since >= 0f ? since : thrown >= 0f ? Mathf.Min(-1e-4f, since) : -1000f,
                    Eye = position, Target = enemy, Lift = lift, Shots = shots,
                });
                camera.Render();
                var active = RenderTexture.active;
                RenderTexture.active = target;
                picture.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                picture.Apply();
                RenderTexture.active = active;
                File.WriteAllBytes(Path.Combine(folder, (i - first).ToString("D4") + ".png"), picture.EncodeToPNG());
            }
            camera.targetTexture = null;
            return (last - first + 1) + " frames in " + folder;
        }
        finally
        {
            fx?.Dispose();
            weapon?.Dispose();
            if (target != null) { target.Release(); Object.DestroyImmediate(target); }
            if (picture != null) Object.DestroyImmediate(picture);
            EditorSceneManager.ClosePreviewScene(scene);
            foreach (var material in materials) Object.DestroyImmediate(material);
        }
    }
}
#endif
