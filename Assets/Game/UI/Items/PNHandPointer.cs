#if UNITY_5_3_OR_NEWER
using EveEngine;
using UnityEngine;

// EN: Where this machine's player points when there is no mouse (Docs/SandboxControlsPlan.md 7): a pull (the right stick of a pad; a pulled button of a phone later, SC3) becomes a point on the ground.
//     Two kinds, the `aim` of the hand button: `Direction` (a sword, a tool) points that way, as far as the pull says within the reach, and lets go with the stick; `Cell` (placing) moves a chosen spot over the
//     ground, slowly with a small pull and fast with a full one, and the spot stays where it is when the stick is let go. A chosen spot is given up when it is more than twice the reach away.
// VI: Điểm ngắm khi không có chuột: kéo cần phải thành một điểm trên đất. Direction: ngắm theo hướng kéo, thả là hết. Cell: dời chỗ đã chọn, thả thì chỗ đó đứng yên.
internal sealed class PNHandPointer
{
    public const float DeadZone = .25f, SlowSpeed = 2.5f, FastSpeed = 11f;
    // The chosen spot (Cell only), standing still in the world while the player walks.
    public Vector3? Chosen { get; private set; }
    public void Forget() => Chosen = null;

    public Vector3? Point(Vector3 body, Vector3 front, PNHandAim kind, Vector2 pull, float reach, float delta)
    {
        float amount = Mathf.InverseLerp(DeadZone, 1f, Mathf.Min(1f, pull.magnitude));
        var way = pull.sqrMagnitude < 1e-6f ? Vector3.zero : new Vector3(pull.x, 0f, pull.y).normalized;
        if (kind == PNHandAim.Direction) { Chosen = null; return amount <= 0f ? (Vector3?)null : body + way * Mathf.Lerp(Mathf.Min(1f, reach), reach, amount); }
        if (kind != PNHandAim.Cell) { Chosen = null; return null; }
        if (Chosen.HasValue) { var off = Chosen.Value - body; off.y = 0f; if (off.sqrMagnitude > 4f * reach * reach) Chosen = null; }
        if (amount <= 0f) return Chosen;
        var at = (Chosen ?? front) + way * (Mathf.Lerp(SlowSpeed, FastSpeed, amount * amount) * delta); at.y = body.y;
        return Chosen = at;
    }
}
#endif
