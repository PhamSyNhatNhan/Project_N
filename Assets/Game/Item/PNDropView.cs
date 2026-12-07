#if UNITY_5_3_OR_NEWER
using System.Collections.Generic;
using EveEngine;
using UnityEngine;

// EN: Draws the drops of one world (Docs/ItemFoundationPlan.md 3.7, IT3) on every machine: the host's list or the client's copy, the same way. A drop is a standing picture facing the camera
//     (a placeholder disc tinted per item until items have icons), bobbing a little; when a drop goes while a player stands near, it flies to that player first. Presentation only: nothing here
//     changes the list.
// VI: Vẽ đồ rơi của một world ở mọi máy: hình đứng quay về máy quay (tạm là đĩa màu theo vật phẩm), nhấp nhô, bay về người nhặt khi biến mất. Chỉ là hình.
public sealed class PNDropView : MonoBehaviour
{
    private sealed class Shown { public GameObject Go; public SpriteRenderer Sprite; public Vector3 At; public float Phase; public string Item; public int Count; }
    private sealed class Flying { public GameObject Go; public Vector3 From; public Transform To; public float Age; }
    private const float Lift = 0.35f, Bob = 0.08f, FlySeconds = 0.25f, FlyReach = 2.5f;
    private EveWorldContext world;
    private readonly Dictionary<int, Shown> shown = new Dictionary<int, Shown>();
    private readonly List<Flying> flying = new List<Flying>();
    private readonly HashSet<int> seen = new HashSet<int>();
    private readonly List<int> scratch = new List<int>();
    private static Sprite disc;
    public int ShownCount => shown.Count;

    public static PNDropView Attach(GameObject host, EveWorldContext world)
    {
        var view = host.GetComponent<PNDropView>() ?? host.AddComponent<PNDropView>();
        view.world = world;
        return view;
    }

    private void LateUpdate()
    {
        if (world == null || !EveRegistrySession.IsReady) return;
        var service = PNDropService.Of(world.Session);
        if (service == null) return;
        seen.Clear();
        var list = service.ListOf(world);
        if (list != null) foreach (var d in list.All) Show(d.Id, d.Stack, new Vector3(d.X, d.Y, d.Z));
        else
        {
            var copy = service.ReplicaIfAny(world.InstanceId);
            if (copy != null) foreach (var d in copy.All) Show(d.Id, d.Stack, new Vector3(d.X, d.Y, d.Z));
        }
        scratch.Clear();
        foreach (var id in shown.Keys) if (!seen.Contains(id)) scratch.Add(id);
        foreach (var id in scratch) { Leave(shown[id]); shown.Remove(id); }
        var camera = Camera.main; float t = Time.time;
        foreach (var s in shown.Values)
        {
            s.Go.transform.position = s.At + Vector3.up * (Lift + Mathf.Sin(t * 2.2f + s.Phase) * Bob);
            if (camera != null) s.Go.transform.rotation = camera.transform.rotation;
        }
        for (int i = flying.Count - 1; i >= 0; i--)
        {
            var f = flying[i]; f.Age += Time.deltaTime;
            float k = Mathf.Clamp01(f.Age / FlySeconds);
            if (f.Go == null || f.To == null || k >= 1f) { if (f.Go != null) Destroy(f.Go); flying.RemoveAt(i); continue; }
            f.Go.transform.position = Vector3.Lerp(f.From, f.To.position + Vector3.up * 0.8f, k * k);
            f.Go.transform.localScale = Vector3.one * Mathf.Lerp(0.45f, 0.15f, k);
            if (camera != null) f.Go.transform.rotation = camera.transform.rotation;
        }
    }

    private void Show(int id, PNItemStack stack, Vector3 at)
    {
        seen.Add(id);
        if (!shown.TryGetValue(id, out var s))
        {
            var go = new GameObject("Drop " + id);
            go.transform.SetParent(transform, false);
            var sprite = go.AddComponent<SpriteRenderer>(); sprite.sprite = Disc(); sprite.sortingOrder = 5;
            shown[id] = s = new Shown { Go = go, Sprite = sprite, Phase = id * 0.73f };
        }
        s.At = at;
        string item = stack.Item.ToString();
        if (s.Item != item || s.Count != stack.Count)
        {
            s.Item = item; s.Count = stack.Count;
            s.Sprite.color = Tint(item);
            // A bigger heap stands a little bigger.
            s.Go.transform.localScale = Vector3.one * (0.4f + Mathf.Min(0.2f, Mathf.Log10(stack.Count + 1) * 0.08f));
        }
    }

    // A drop that went: if a player is near, it flies to them (picked up); otherwise it just goes.
    private void Leave(Shown s)
    {
        Transform nearest = null; float best = FlyReach * FlyReach;
        foreach (var loader in world.Session.Entities.Snapshot(world))
        {
            if (loader == null || !loader.IsReady || !PNEntityRoles.IsPlayer(loader)) continue;
            float d = (loader.transform.position - s.At).sqrMagnitude;
            if (d < best) { best = d; nearest = loader.transform; }
        }
        if (nearest == null) { Destroy(s.Go); return; }
        flying.Add(new Flying { Go = s.Go, From = s.Go.transform.position, To = nearest });
    }

    private void OnDestroy()
    {
        foreach (var s in shown.Values) if (s.Go != null) Destroy(s.Go);
        foreach (var f in flying) if (f.Go != null) Destroy(f.Go);
        shown.Clear(); flying.Clear();
    }

    private static Color Tint(string item)
    {
        uint h = 2166136261; foreach (char c in item) h = (h ^ c) * 16777619;
        return Color.HSVToRGB((h % 360) / 360f, 0.55f, 0.95f);
    }
    // A soft white disc with a dark rim, made once.
    private static Sprite Disc()
    {
        if (disc != null) return disc;
        const int size = 64; var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = "PNDropDisc", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var pixels = new Color32[size * size]; float c = (size - 1) * .5f;
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
        {
            float r = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c)) / c;
            float alpha = Mathf.Clamp01((1f - r) * 12f);
            byte shade = (byte)(r > 0.78f ? 70 : 255);
            pixels[y * size + x] = new Color32(shade, shade, shade, (byte)(alpha * 255));
        }
        texture.SetPixels32(pixels); texture.Apply(false, true);
        disc = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(.5f, .5f), size);
        return disc;
    }
}
#endif
