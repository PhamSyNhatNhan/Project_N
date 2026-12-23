using System;
using System.Collections.Generic;
using EveEngine;

// EN: What the player has set for the next use of the thing in the hand, beside where it points (Docs/SandboxControlsPlan.md 6): which way and with which picture a thing is placed, and the shape ring of the
//     hammer. The buttons' behaviors write it, wherever they run; what counts is the owner's machine, where a behavior reads it inside a decision and the screen draws the preview from it. On the host the copy
//     of another player's body holds nothing anybody asks for: the choice arrives with the cast. Never sent by itself.
// VI: Điều người chơi đã chọn cho lần dùng kế tiếp của món trên tay: hướng, kiểu hình và vòng chọn hình của búa. Behavior của nút ghi, hình xem trước đọc; chỉ máy của chủ thân là có nghĩa, lựa chọn đi kèm chiêu.
public sealed class PNHandChoice
{
    // The direction 0..3 and the picture style of what is placed next.
    public int Turn { get; set; }
    public int Style { get; set; }
    // The screen says it every frame (Shift): a small thing does not snap, a ground is not rounded, the hammer goes one shape back.
    public bool Free { get; set; }
    // The item the choices were made for: another one starts again.
    public EveId Item { get; private set; }

    // The shapes offered while the ring is open, else null; which of them the ground has now, and the one the pointer is on (written by the screen, -1 none).
    public IReadOnlyList<(string Shape, int Variant)> Ring { get; private set; }
    public int RingCurrent { get; private set; } = -1;
    public int Picked { get; set; } = -1;

    // A press that could do nothing: the screen answers it (a blink, and the words of the code when there is one).
    public int Refusals { get; private set; }
    public string Refused { get; private set; }
    public void Refuse(string code = null) { Refusals++; Refused = code; }

    // True when this is another item than before: the caller chooses its first picture.
    public bool Begin(EveId item)
    {
        if (item == Item) return false;
        Item = item; Turn = 0; Style = 0; CloseRing(); return true;
    }
    public void OpenRing(IReadOnlyList<(string Shape, int Variant)> choices, int current)
    { Ring = choices ?? throw new ArgumentNullException(nameof(choices)); RingCurrent = current; Picked = -1; }
    public void CloseRing() { Ring = null; RingCurrent = Picked = -1; }
    public void Clear() { Item = default; Turn = Style = 0; Free = false; Refused = null; CloseRing(); }
}
