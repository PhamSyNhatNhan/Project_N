#if UNITY_5_3_OR_NEWER
using System;
using EveEngine;
using UnityEngine;

// EN: What is left of a heavy strike's water when the next press cuts its recovery: it plays on to the end of the strike's own length on the owner's clock, at the pace the strike had,
//     then lets go. Picture only; the Action has already ended. Removed at once by a teardown.
// VI: Phan nuoc con lai cua don nang khi lan bam ke cat phan hoi: dien not toi het do dai cua don roi tu huy. Chi la hinh.
internal sealed class PNGuraStrikeTail : MonoBehaviour
{
    private Func<float, bool> draw;
    private Action release;
    private EveTimeScale clock;
    private float age, rate;

    internal bool Running => draw != null;

    // `draw(age)` draws the strike's picture at that age and answers false once nothing is left; `release` frees what it drew with.
    internal static PNGuraStrikeTail Begin(Transform owner, float age, float rate, Func<float, bool> draw, Action release)
    {
        var tail = owner.gameObject.AddComponent<PNGuraStrikeTail>();
        tail.clock = owner.GetComponent<EveTimeScale>();
        tail.age = age;
        tail.rate = Mathf.Clamp(rate, .25f, 4f);
        tail.draw = draw;
        tail.release = release;
        tail.Step(0f);
        return tail;
    }

    private void LateUpdate() => Step(clock != null && clock.isActiveAndEnabled ? clock.DeltaTime : Time.deltaTime);

    internal void Step(float delta)
    {
        if (draw == null) return;
        age += delta * rate;
        if (!draw(age)) Remove();
    }

    internal void Remove()
    {
        Release();
        if (this == null) return;
        if (Application.isPlaying) Destroy(this); else DestroyImmediate(this);
    }

    private void Release()
    {
        var free = release;
        draw = null;
        release = null;
        free?.Invoke();
    }

    private void OnDestroy() => Release();
}
#endif
