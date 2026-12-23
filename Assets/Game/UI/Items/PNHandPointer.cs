#if UNITY_5_3_OR_NEWER
using EveEngine;
using UnityEngine;

// EN: Where this machine's player points when there is no mouse (Docs/SandboxControlsPlan.md 7): a pull (the right stick of a pad, a pulled button of a phone) becomes a point on the ground, and a finger on the
//     scene chooses one. Two kinds of pull, the `aim` of the hand button: `Direction` (a sword, a tool) points that way, as far as the pull says within the reach, and lets go with the stick; `Cell` (placing)
//     moves a chosen spot over the ground, slowly with a small pull and fast with a full one, and the spot stays where it is when the stick is let go. A pull never carries it out of
//     reach (user decision 2026-12-23). A chosen spot is given up when it is more than twice the reach away. A thing that works on places (`works`: a tool) uses a spot a finger chose too, until it is pulled another way.
// VI: Điểm ngắm khi không có chuột: kéo (cần phải, nút điện thoại) hoặc ngón tay chọn trên cảnh thành một điểm trên đất. Direction: ngắm theo hướng kéo, thả là hết. Cell: dời chỗ đã chọn, thả thì chỗ đó
//     đứng yên. Công cụ cũng dùng được chỗ ngón tay đã chọn, tới khi kéo hướng khác.
internal sealed class PNHandPointer
{
    public const float DeadZone = .25f, SlowSpeed = 2.5f, FastSpeed = 11f;
    // The chosen spot, standing still in the world while the player walks, and how the finger's ray rose over it (PNPlayerSkill.AimRise; zero for a pulled one).
    public Vector3? Chosen { get; private set; }
    public Vector2 Rise { get; private set; }
    public void Forget() { Chosen = null; Rise = Vector2.zero; }
    public void Choose(Vector3 at, Vector2 rise) { Chosen = at; Rise = rise; }

    // `cells`: another button of the item places things, so aiming this one leaves the chosen spot alone.
    public Vector3? Point(Vector3 body, Vector3 front, PNHandAim kind, Vector2 pull, float reach, float delta, bool works = false, bool cells = false, float slow = SlowSpeed, float fast = FastSpeed)
    {
        float amount = Mathf.InverseLerp(DeadZone, 1f, Mathf.Min(1f, pull.magnitude));
        var way = pull.sqrMagnitude < 1e-6f ? Vector3.zero : new Vector3(pull.x, 0f, pull.y).normalized;
        if (Chosen.HasValue) { var off = Chosen.Value - body; off.y = 0f; if (off.sqrMagnitude > 4f * reach * reach) Forget(); }
        if (kind == PNHandAim.Direction)
        {
            if (amount <= 0f) return works ? Chosen : null;
            if (!cells) Forget();
            return body + way * Mathf.Lerp(Mathf.Min(1f, reach), reach, amount);
        }
        if (kind != PNHandAim.Cell) { Forget(); return null; }
        if (amount <= 0f) return Chosen;
        var at = (Chosen ?? front) + way * (Mathf.Lerp(slow, fast, amount * amount) * delta); at.y = body.y;
        at = body + Vector3.ClampMagnitude(at - body, reach);
        Choose(at, Vector2.zero); return at;
    }
}
#endif
