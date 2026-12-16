#if UNITY_5_3_OR_NEWER
using System;
using System.Diagnostics;
using EveEngine;
using UnityEngine;

// EN: The applying side of the chunk channel (Docs/SandboxPlan.md, step G8), on the root of a CLIENT's grid world. The network layer puts the chunks the host sent into the world's inbox; every frame this
//     decodes a few of them into the world's cells, within a time budget, and the chunk host rebuilds the meshes and colliders of the chunks that changed (it already does that for any version change).
//     A chunk that cannot be decoded (a damaged blob) fails the world: the client leaves it instead of playing on a hole.
// VI: Phía áp của kênh mảnh (G8), trên root world lưới của CLIENT. Tầng mạng bỏ mảnh host gửi vào hộp thư của world; mỗi frame lớp này giải mã một ít vào ô của world trong ngân sách thời gian, host mảnh tự dựng lại mesh.
public sealed class PNGridChunkReceiver : MonoBehaviour
{
    public const int ChunksPerFrame = 8;
    public const double BudgetMilliseconds = 2;
    private EveWorldContext world;
    private PNGridWorldData data;
    private PNGridChunkInbox inbox;
    // Bodies this machine owns are freed from solid cells here, when chunks have been applied and every so often after (a held body, which the host does not let move, is tried again later).
    public const float RecheckSeconds = .25f;
    private float nextRecheck;
    private readonly System.Collections.Generic.List<PNMove> owned = new System.Collections.Generic.List<PNMove>();
    public int PushedOut { get; private set; }

    public PNGridChunkInbox Inbox => inbox;
    public int Applied { get; private set; }

    public static PNGridChunkReceiver Create(GameObject root, EveWorldContext world, PNGridWorldData data, PNGridChunkInbox inbox)
    {
        var receiver = root.AddComponent<PNGridChunkReceiver>();
        receiver.world = world ?? throw new ArgumentNullException(nameof(world)); receiver.data = data ?? throw new ArgumentNullException(nameof(data)); receiver.inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
        return receiver;
    }

    // One frame's worth; public so the provider can drive it while the world is still loading (the component is not updated before the root is active).
    public int Pump()
    {
        if (inbox == null || data == null) return 0;
        long deadline = Stopwatch.GetTimestamp() + (long)(BudgetMilliseconds * Stopwatch.Frequency / 1000.0);
        int done;
        try { done = inbox.Apply(data, ChunksPerFrame, deadline, ResolveShape); }
        catch (FormatException error) { if (world.State != EveWorldState.Disposed) world.Fail(error); return 0; }
        Applied += done;
        if (done > 0) { PushOwnedOut(); nextRecheck = Time.unscaledTime + RecheckSeconds; }
        ApplyPlacements();
        return done;
    }

    // GS2: a shape the host's palette has and this world's does not yet is the registered shape of that id.
    private PNGroundShape ResolveShape(string id) => PNGroundValidation.Shape(world.Session.Registry, id);

    // The placed things the host told this client about (G9c part 2): a few per frame into the world's list, which makes the markers and the world objects of interactable things. Nothing here edits cells.
    public const int PlacementsPerFrame = 64;
    public int PlacementsApplied { get; private set; }
    private int ApplyPlacements()
    {
        var queue = inbox.Placements;
        if (queue.Count == 0) return 0;
        var controller = PNGridWorldController.Find(world);
        if (controller == null) return 0;
        var known = world.Session.Registry.Instances(); int count = 0;
        try
        {
            while (count < PlacementsPerFrame && queue.TryTake(out var item))
            {
                count++;
                switch (item.Kind)
                {
                    case PNGridPlacementKind.Add:
                        var definition = EveId.TryParse(item.Definition, out var id) ? known.GetEffectiveKind<PNPlaceableDefinition>(id) : null;
                        if (definition == null) throw new FormatException("The host placed " + item.Definition + ", which this game does not register.");
                        controller.Placements.ReplicaAdd(definition, item.Id, item.X, item.Z, item.Direction, item.Health, item.Key, item.Small ? (item.Px, item.Pz) : ((int, int)?)null, item.Style);
                        controller.Placements.ReplicaWork(item.Id, item.Share, item.Hits, fresh: true); break;
                    case PNGridPlacementKind.Remove: controller.Placements.ReplicaRemove(item.Id); break;
                    case PNGridPlacementKind.Health: controller.Placements.ReplicaHealth(item.Id, item.Health); break;
                    case PNGridPlacementKind.GroundWork: controller.Ground?.Tell(item.Id - 1, item.Share, item.Hits != 0); break;
                    case PNGridPlacementKind.Work: controller.Placements.ReplicaWork(item.Id, item.Share, item.Hits); break;
                }
            }
        }
        catch (Exception error) { if (world.State != EveWorldState.Disposed) world.Fail(error); return count; }
        PlacementsApplied += count; return count;
    }

    // A body owned by this machine whose footprint is inside solid cells of this copy of the world is moved to the nearest free spot (PNMove.RelocateToPoint; its owner report carries the new place to the host).
    public int PushOwnedOut()
    {
        if (world == null || world.State == EveWorldState.Disposed || !world.Session.LocalOwnerId.HasValue) return 0;
        long local = world.Session.LocalOwnerId.Value; int moved = 0;
        owned.Clear();
        foreach (var entity in world.Session.Entities.Snapshot(world))
        {
            if (entity == null || !entity.IsReady) continue;
            var identity = entity.GetComponent<EveEntityIdentity>(); var move = entity.GetComponent<PNMove>();
            if (identity != null && move != null && identity.OwnerId == local) owned.Add(move);
        }
        foreach (var move in owned)
        {
            var at = move.transform.position;
            if (PNGridBodies.FootprintFree(data, at.x, at.z)) continue;
            if (!PNGridBodies.FindFreeSpot(data, at.x, at.z, out float x, out float z)) continue;
            try { move.RelocateToPoint(new Vector2(x, z)); moved++; }
            catch (Exception error) { UnityEngine.Debug.LogWarning("Could not move " + move.name + " out of a wall: " + error.Message, move); }
        }
        PushedOut += moved; return moved;
    }

    private void Update()
    {
        if (world == null || !world.CanExecute) return;
        Pump();
        if (Time.unscaledTime >= nextRecheck) { nextRecheck = Time.unscaledTime + RecheckSeconds; PushOwnedOut(); }
    }
}
#endif
