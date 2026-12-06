using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

// Shared room above an entity's head (presentation only, never networked). A look that draws over the head (the Sidus
// crown, a target mark, an elite label) reserves a height in metres and keeps the returned handle; disposing it gives the
// room back. The overhead UI (health bar and Buff row) sits at body top + Height, so it moves up by itself.
// Reservations do not add up: Height is the largest one, so two looks over the same head share the room.
// Key: the entity's root object (the PNStat's GameObject). A presenter reserves through its resource scope
// (context.Resources.Own(...)), so the room returns when the Buff ends, the entity dies or the session unloads.
public static class PNOverheadSpace
{
    private sealed class Space { public readonly List<Handle> Entries = new List<Handle>(); }
    private sealed class Handle : IDisposable
    {
        private Space space; public readonly float Height;
        public Handle(Space space, float height) { this.space = space; Height = height; }
        public void Dispose() { var owner = space; space = null; owner?.Entries.Remove(this); }
    }
    private static readonly ConditionalWeakTable<object, Space> spaces = new ConditionalWeakTable<object, Space>();
    public const float MaximumHeight = 2f;

    public static IDisposable Reserve(object entity, float metres)
    {
        if (entity == null) throw new ArgumentNullException(nameof(entity));
        if (float.IsNaN(metres) || float.IsInfinity(metres) || metres < 0 || metres > MaximumHeight) throw new ArgumentOutOfRangeException(nameof(metres));
        var space = spaces.GetOrCreateValue(entity); var handle = new Handle(space, metres); space.Entries.Add(handle); return handle;
    }
    public static float HeightOf(object entity)
    {
        if (entity == null || !spaces.TryGetValue(entity, out var space)) return 0;
        float height = 0; foreach (var entry in space.Entries) if (entry.Height > height) height = entry.Height; return height;
    }
    // Moves a shown height toward the reserved one at a fixed speed, so a 0.3 m change takes about 0.2 s and the bar never jumps.
    public const float Speed = 1.5f;
    public static float Approach(float shown, float target, float deltaSeconds)
    {
        if (!(deltaSeconds > 0) || float.IsNaN(shown)) return target;
        float step = Speed * deltaSeconds; float delta = target - shown;
        return Math.Abs(delta) <= step ? target : shown + Math.Sign(delta) * step;
    }
}
