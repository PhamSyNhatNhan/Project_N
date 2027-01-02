using System;
using System.Collections.Generic;

// EN: Plays the motions of one 3D body (Docs/Entity3DPlan.md 5.3), pure C#. It means by Play, Drive, Release and RateMultiplier what PNVisualAnimator means by them, so PNVisualBody can drive either: a state is blended from
//     the pose being shown; a driven state stands exactly where the age of an Action run puts it, on every machine and for a late joiner. A walking state may have a `stride`: it then advances by the ground covered
//     (GroundSpeed), so the feet do not slide.
// VI: Phát động tác của một thân 3D, cùng nghĩa với PNVisualAnimator. Có thể đặt đúng tại một tuổi cho trước; động tác đi có sải chân thì chạy theo quãng đường.
public sealed class PNBodyAnimator
{
    private readonly PNVisualModelDefinition definition; private readonly PNBodyModel model; private readonly float[] rest, from; private PNVisualModelState state; private PNBodyClip clip; private float blend, blendTime; private bool blending;
    public float[] Pose { get; }
    public string State { get; private set; } = "";
    public float Time { get; private set; }
    public bool Driven { get; private set; }
    public float RateMultiplier { get; set; } = 1;
    public float GroundSpeed { get; set; }      // metres a second of the body's feet
    public bool Finished => state != null && !state.Loop && Time >= clip.Duration;

    public PNBodyAnimator(PNVisualModelDefinition definition, PNBodyModel model)
    { this.definition = definition ?? throw new ArgumentNullException(nameof(definition)); this.model = model ?? throw new ArgumentNullException(nameof(model)); rest = model.RestPose(); from = (float[])rest.Clone(); Pose = (float[])rest.Clone(); }

    public bool HasState(string name) => definition.Find(name) != null;
    // False when the body has no such motion: it keeps the one it plays. `run` without a motion of its own is `walk`.
    public bool Play(string name, bool restart = false)
    {
        var next = definition.Find(name); if (next == null) return false; if (ReferenceEquals(next, state) && !restart) { State = name; return true; }
        if (state != null && next.Blend > 0) { Array.Copy(Pose, from, Pose.Length); blending = true; blendTime = 0; blend = next.Blend; } else blending = false;
        state = next; clip = model.Clip(next.Clip) ?? throw new InvalidOperationException(definition.Id + " has no motion " + next.Clip + "."); State = name; Time = 0; Driven = false; return true;
    }
    public void Drive(double age, double duration)
    {
        if (state == null) return; Driven = true;
        if (state.WholeRun) { Time = duration > 0 ? (float)(Math.Max(0, Math.Min(1, age / duration)) * clip.Duration) : 0; return; }
        Time = Placed(Math.Max(0, age) * state.Speed);
    }
    public void Release() { Driven = false; }
    public void Advance(float dt)
    {
        if (!(dt > 0) || float.IsInfinity(dt) || state == null) return; if (blending && (blendTime += dt) >= blend) blending = false; if (Driven) return;
        double rate = state.Stride > 0 ? GroundSpeed / state.Stride * clip.Duration : state.Speed * RateMultiplier; if (rate > 0) Time = Placed(Time + dt * rate);
    }
    private float Placed(double t) => clip.Duration <= 0 ? 0 : state.Loop ? (float)(t % clip.Duration) : (float)Math.Min(t, clip.Duration);
    public void Evaluate()
    {
        Array.Copy(rest, Pose, Pose.Length); if (state == null) return; foreach (var channel in clip.Channels) channel.Sample(Time, Pose);
        if (!blending) return; float k = Math.Min(1, blendTime / blend); PNBodyModel.Blend(from, Pose, k * k * (3 - 2 * k));
    }
}
