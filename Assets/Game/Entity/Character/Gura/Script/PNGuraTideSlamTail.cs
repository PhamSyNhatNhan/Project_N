#if UNITY_5_3_OR_NEWER
using EveEngine;
using UnityEngine;

// EN: What is left of Gura's finisher when a Dash takes it back before the blow: the picture, frozen where it stood, breaks up over PNGuraTideSlam.BreakSeconds on the owner's own clock and
//     is then disposed. Picture only; the Action has already ended. Removed at once by a teardown.
// VI: Phan con lai cua don ket khi Dash huy truoc cu dap: hinh dung yen tai cho roi vo tan, xong thi tu huy.
internal sealed class PNGuraTideSlamTail : MonoBehaviour
{
    private PNGuraTideSlam slam;
    private EveTimeScale clock;
    private float since;

    internal bool Running => slam != null;

    internal static PNGuraTideSlamTail Begin(Transform owner, PNGuraTideSlam slam)
    {
        var tail = owner.gameObject.AddComponent<PNGuraTideSlamTail>();
        tail.slam = slam;
        tail.clock = owner.GetComponent<EveTimeScale>();
        tail.slam.Break(0f);
        return tail;
    }

    private void LateUpdate()
    {
        if (slam == null) return;
        since += clock != null && clock.isActiveAndEnabled ? clock.DeltaTime : Time.deltaTime;
        if (!slam.Break(since)) Remove();
    }

    internal void Remove()
    {
        slam?.Dispose();
        slam = null;
        if (this == null) return;
        if (Application.isPlaying) Destroy(this); else DestroyImmediate(this);
    }

    private void OnDestroy()
    {
        slam?.Dispose();
        slam = null;
    }
}
#endif
