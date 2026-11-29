#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

// EN: The water of Gura's tide: a flat disc (shader `Project_N/VFX/GuraTidePool`) and the list of rings on it. Rings come from (a) whoever wades through it - a step every so far, a deeper
//     furrow when rushing, a slow stir when standing; (b) heavy hits that views report with `Splash`; (c) what the tide itself asks each frame (its drops and shrimps, placed from the area's
//     age). Display only: every machine reads the positions it already shows; a late one simply starts without the old rings.
// VI: Mat nuoc cua thuy trieu: dia phang va danh sach gon song tu buoc chan, don manh, giot roi va tom. Chi la hinh, moi may tu tinh.
internal sealed class PNGuraTidePool : IDisposable
{
    private const int Max = 40;
    private const float Height = .02f;
    private static readonly int Ages = Shader.PropertyToID("_Age"), RadiusId = Shader.PropertyToID("_Radius"), FadeId = Shader.PropertyToID("_Fade"),
        RipplesId = Shader.PropertyToID("_Ripples"), CountId = Shader.PropertyToID("_RippleCount"),
        LinesId = Shader.PropertyToID("_WakeLines"), StatesId = Shader.PropertyToID("_WakeStates"), WakesId = Shader.PropertyToID("_WakeCount");
    private static readonly List<PNGuraTidePool> live = new();

    private struct Ring { internal Vector2 At; internal float Born, Strength; }
    // At: where its last ring began; Last: where it was a frame ago.
    private struct Wader { internal Vector3 At, Last; internal float Stirred, SeenAt; internal int Wake; }
    private struct Furrow { internal int Id; internal Vector2 From, To; internal float Pushed, Strength; }

    private readonly Transform host;
    private readonly GameObject node;
    private readonly Mesh mesh;
    private readonly MeshRenderer renderer;
    private readonly MaterialPropertyBlock block = new();
    // Rings that came from events (steps, hits): they live on by themselves.
    private readonly List<Ring> kept = new(Max);
    // Rings the tide places this frame from its own age.
    private readonly List<Vector4> now = new(Max);
    private readonly Vector4[] upload = new Vector4[Max];
    private const int Around = 64, MaxWakes = 6;
    private const float WakeSeconds = 1.1f;
    private readonly List<Furrow> furrows = new(MaxWakes);
    private readonly Vector4[] lines = new Vector4[MaxWakes], states = new Vector4[MaxWakes];
    private int lastWake;
    // Faster than this (m/s) is a rush, not a walk.
    private const float RushSpeed = 9f;
    private readonly Vector3[] points = new Vector3[Around + 1];
    private readonly Vector2[] uv = new Vector2[Around + 1];
    private readonly int[] triangles = new int[Around * 3];
    private readonly Dictionary<long, Wader> waders = new();
    private readonly List<long> gone = new();
    private Vector3 centre;
    private float age, radius;
    private bool shown;

    internal PNGuraTidePool(Transform host)
    {
        this.host = host;
        node = new GameObject("Gura tide pool") { layer = host.gameObject.layer };
        node.transform.SetParent(host, false);
        mesh = new Mesh { name = node.name, hideFlags = HideFlags.HideAndDontSave };
        mesh.MarkDynamic();
        node.AddComponent<MeshFilter>().sharedMesh = mesh;
        renderer = node.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = Resources.Load<Material>("PNVfx/GuraTidePool");
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        node.SetActive(false);
        for (int i = 0; i < Around; i++)
        {
            triangles[i * 3] = Around;
            triangles[i * 3 + 1] = (i + 1) % Around;
            triangles[i * 3 + 2] = i;
        }
        live.Add(this);
    }

    // A heavy blow at `position`: every tide whose water it lands in answers with a big ring and a second one behind it. For views only.
    internal static void Splash(Vector3 position, float strength)
    {
        for (int i = 0; i < live.Count; i++)
        {
            var pool = live[i];
            if (!pool.shown || !pool.Holds(position)) continue;
            pool.Keep(position, strength, 0f);
            pool.Keep(position, strength * .6f, .16f);
        }
    }

    private bool Holds(Vector3 position)
    {
        Vector3 d = position - centre;
        return d.x * d.x + d.z * d.z < radius * radius && Mathf.Abs(d.y) < 2.5f;
    }

    // `delay`: it begins that many seconds from now.
    private void Keep(Vector3 position, float strength, float delay)
    {
        if (kept.Count >= Max - 12) kept.RemoveAt(0);
        kept.Add(new Ring { At = new Vector2(position.x - centre.x, position.z - centre.z), Born = age + delay, Strength = strength });
    }

    internal void Begin(Vector3 centre, float radius, float age)
    {
        this.centre = centre;
        this.radius = radius;
        this.age = age;
        now.Clear();
    }

    // Someone seen in or near the water this frame, `key` telling them apart.
    internal void Wade(long key, Vector3 position)
    {
        if (!Holds(position)) { waders.Remove(key); return; }
        if (!waders.TryGetValue(key, out var wader))
        {
            // Walking in (or the first sight of someone already there) makes one ring.
            Keep(position, .55f, 0f);
            waders[key] = new Wader { At = position, Last = position, Stirred = age, SeenAt = age };
            return;
        }
        float passed = age - wader.SeenAt, jump = Flat(position, wader.Last), moved = Flat(position, wader.At);
        bool rushing = passed > .0001f && jump / passed > RushSpeed;
        // A rush parts the water along its way. A leap or a teleport leaves no trail, only a splash where it came down; otherwise a step every half metre or so and a slow stir when standing.
        if (rushing && jump <= 3f)
        {
            wader.Wake = Push(wader.Wake, wader.Last, position);
            wader.At = position;
            wader.Stirred = age;
            wader.Last = position;
            wader.SeenAt = age;
            waders[key] = wader;
            return;
        }
        wader.Wake = 0;
        float strength = jump > 3f ? 1f : moved >= .5f ? .55f : age - wader.Stirred > 1.3f ? .3f : 0f;
        if (strength > 0f)
        {
            Keep(position, strength, 0f);
            wader.At = position;
            wader.Stirred = age;
        }
        wader.Last = position;
        wader.SeenAt = age;
        waders[key] = wader;
    }

    // Lengthens the rush `id` to `to`, or starts one; returns its id.
    private int Push(int id, Vector3 from, Vector3 to)
    {
        var end = new Vector2(to.x - centre.x, to.z - centre.z);
        for (int i = 0; i < furrows.Count; i++)
        {
            if (furrows[i].Id != id) continue;
            var furrow = furrows[i];
            furrow.To = end;
            furrow.Pushed = age;
            furrows[i] = furrow;
            return id;
        }
        if (furrows.Count >= MaxWakes) furrows.RemoveAt(0);
        furrows.Add(new Furrow { Id = ++lastWake, From = new Vector2(from.x - centre.x, from.z - centre.z), To = end, Pushed = age, Strength = 1f });
        return lastWake;
    }

    private static float Flat(Vector3 a, Vector3 b) => Mathf.Sqrt((a.x - b.x) * (a.x - b.x) + (a.z - b.z) * (a.z - b.z));

    // A ring of this frame only, `since` seconds old (the caller computes it from the area's age).
    internal void Drop(Vector3 position, float since, float strength)
    {
        if (since < 0f || since > Life(strength) || now.Count >= 12) return;
        now.Add(new Vector4(position.x - centre.x, position.z - centre.z, since, strength));
    }

    private static float Life(float strength) => .75f + .55f * strength;

    internal void Draw(float fade)
    {
        shown = fade > .001f && renderer.sharedMaterial != null;
        node.SetActive(shown);
        if (!shown) return;

        // The disc, a little wider than the radius for the lapping shore.
        float outer = (radius + .6f) / Mathf.Cos(Mathf.PI / Around);
        points[Around] = node.transform.InverseTransformPoint(centre + Vector3.up * Height);
        for (int i = 0; i < Around; i++)
        {
            float turn = i / (float)Around * Mathf.PI * 2f;
            var offset = new Vector2(Mathf.Cos(turn), Mathf.Sin(turn)) * outer;
            points[i] = node.transform.InverseTransformPoint(centre + new Vector3(offset.x, Height, offset.y));
            uv[i] = offset;
        }
        mesh.Clear();
        mesh.vertices = points;
        mesh.uv = uv;
        mesh.triangles = triangles;
        mesh.RecalculateBounds();

        int count = 0;
        for (int i = 0; i < now.Count && count < Max; i++) upload[count++] = now[i];
        for (int i = kept.Count - 1; i >= 0; i--)
        {
            var ring = kept[i];
            float since = age - ring.Born;
            if (since > Life(ring.Strength)) { kept.RemoveAt(i); continue; }
            if (since >= 0f && count < Max) upload[count++] = new Vector4(ring.At.x, ring.At.y, since, ring.Strength);
        }
        int wakes = 0;
        for (int i = furrows.Count - 1; i >= 0; i--)
        {
            var furrow = furrows[i];
            float since = age - furrow.Pushed;
            if (since > WakeSeconds) { furrows.RemoveAt(i); continue; }
            lines[wakes] = new Vector4(furrow.From.x, furrow.From.y, furrow.To.x, furrow.To.y);
            states[wakes++] = new Vector4(since, furrow.Strength, 0f, 0f);
        }
        gone.Clear();
        foreach (var pair in waders) if (age - pair.Value.SeenAt > 1f) gone.Add(pair.Key);
        foreach (var key in gone) waders.Remove(key);

        block.SetFloat(Ages, age);
        block.SetFloat(RadiusId, radius);
        block.SetFloat(FadeId, fade);
        block.SetVectorArray(RipplesId, upload);
        block.SetFloat(CountId, count);
        block.SetVectorArray(LinesId, lines);
        block.SetVectorArray(StatesId, states);
        block.SetFloat(WakesId, wakes);
        renderer.SetPropertyBlock(block);
    }

    internal void Hide()
    {
        shown = false;
        kept.Clear();
        furrows.Clear();
        now.Clear();
        waders.Clear();
        if (node != null) node.SetActive(false);
    }

    public void Dispose()
    {
        live.Remove(this);
        shown = false;
        Free(node);
        Free(mesh);
    }

    private static void Free(Object item)
    {
        if (item == null) return;
        if (Application.isPlaying) Object.Destroy(item);
        else Object.DestroyImmediate(item);
    }
}
#endif
