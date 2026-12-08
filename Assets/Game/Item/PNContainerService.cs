#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;

// EN: The containers of one play (Docs/ItemFoundationPlan.md IT2b). Three stores, chosen by the scope's authority:
//     - Profile: this person's own containers (the storage), decided on this machine, kept in `containers.json` beside the profile. It never goes through the world host.
//     - World (host and offline only): the containers of worlds and players (a player's sandbox bag, a chest), kept with the grid world that holds them (save section `project_n:containers`).
//     - Replica (client only): read-only copies the host sends through the container channel (Assets/Coop). A client changes nothing itself: it sends `project_n:container_move` with the
//       versions it saw, and the host checks the sender may see each container (owner, or opened by them) before applying it through the gate.
//     Items going from a host container to a person's storage on another machine travel by the two-step handoff: the host's outbox keeps them (saved with the world of the source) until the
//     person's machine has written them to its file and answered; a refusal or a lost answer returns them. The link to the other machine is set by the room (IPNContainerLink).
//     Test commands (`project_n:container_test`: give, chest, close, send) run only in the Editor, a Development build, or with --pn-item-test, until the bag screen exists (IT5).
// VI: Nơi chứa của một phiên: kho cá nhân (máy mình quyết, tệp cạnh hồ sơ), kho của máy chủ (túi, rương; lưu cùng world lưới), bản sao ở máy khách (chỉ đọc). Máy khách gửi lệnh chuyển kèm phiên bản;
//     máy chủ kiểm quyền rồi áp qua cổng. Đồ sang kho của máy khác đi bằng bàn giao hai bước.
public sealed class PNContainerService : IDisposable, IPNGridSaveSection, IPNContainerEndpoint
{
    public static readonly EveId MoveCommand = EveId.Parse("project_n:container_move");
    public static readonly EveId TestCommand = EveId.Parse("project_n:container_test");
    public static readonly EveId SandboxBag = EveId.Parse("project_n:sandbox_bag");
    public static readonly EveId Storage = EveId.Parse("project_n:storage");
    public static readonly EveId Chest = EveId.Parse("project_n:chest");
    public const string Section = "project_n:containers";
    public const string TestFlag = "--pn-item-test";
    public const int TestCommandBytes = 256;
    private const string StoragePrefix = "storage:";

    private static readonly Dictionary<EveSessionContext, PNContainerService> services = new Dictionary<EveSessionContext, PNContainerService>();
    public static PNContainerService Of(EveSessionContext session) => session != null && services.TryGetValue(session, out var s) ? s : null;
    public static bool TestEnabled => Application.isEditor || Debug.isDebugBuild || Environment.GetCommandLineArgs().Contains(TestFlag);

    public EveSessionContext Session { get; }
    public PNContainerStore Profile { get; }
    public PNContainerKey StorageKey { get; }
    public PNContainerFileStatus ProfileStatus { get; }
    public PNContainerStore World { get; }
    public PNContainerReplica Replica { get; }
    public IPNContainerLink Link { get; set; }
    PNContainerStore IPNContainerEndpoint.HostStore => World;
    // Rises with every change of the host's containers or of who may see them (the channel watches it).
    public long Revision { get; private set; }
    public int ProfileSaves { get; private set; }
    public string LastProblem { get; private set; }

    private readonly PNContainerFile file;
    private bool profileDirty;
    private float sinceProfileChange;
    // Which world keeps each host container in its save ("type|owner" -> world instance); and what each world brought back that is dormant.
    private readonly Dictionary<string, Guid> homes = new Dictionary<string, Guid>(StringComparer.Ordinal);
    private readonly HashSet<(long Owner, PNContainerKey Key)> opened = new HashSet<(long, PNContainerKey)>();
    // IT7: chests a player stands near lend their items to crafting, so that person's machine is sent them (seen, not changed: a move needs the chest open).
    private readonly Dictionary<long, HashSet<PNContainerKey>> near = new Dictionary<long, HashSet<PNContainerKey>>();
    // Client: the containers the host says this person has open (PNCraftService reads the session block); a near chest is sent too, but is not open.
    public HashSet<PNContainerKey> ClientOpened { get; } = new HashSet<PNContainerKey>();
    private readonly HashSet<string> inFlight = new HashSet<string>(StringComparer.Ordinal);
    private readonly Dictionary<Guid, long> worldSignatures = new Dictionary<Guid, long>();
    private float sinceSweep;

    public PNContainerService(EveSessionContext session, string profileFolder)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        Profile = new PNContainerStore(session.Registry);
        StorageKey = new PNContainerKey(Storage, PNPlayerProfileService.PlayerId);
        file = new PNContainerFile(profileFolder);
        ProfileStatus = file.Load(Profile);
        if (ProfileStatus == PNContainerFileStatus.Corrupt || ProfileStatus == PNContainerFileStatus.NewerVersion) Debug.LogWarning("Item storage: " + ProfileStatus + " (" + file.FilePath + ")");
        Profile.Open(StorageKey);
        Profile.Changed += _ => { profileDirty = true; sinceProfileChange = 0; };
        if (session.HasAuthority)
        {
            World = new PNContainerStore(session.Registry);
            World.Changed += c => { Revision++; Touch(c.Key.ToString()); };
            World.Removed += k => { Revision++; opened.RemoveWhere(x => x.Key == k); foreach (var set in near.Values) set.Remove(k); };
            PNGridSaveSections.Add(session, this);
        }
        else Replica = new PNContainerReplica(session.Registry);
        services[session] = this;
    }

    public void Dispose()
    {
        if (World != null) PNGridSaveSections.Remove(Session, this);
        if (services.TryGetValue(Session, out var s) && ReferenceEquals(s, this)) services.Remove(Session);
        SaveProfile();
        Link = null;
    }

    // ---- reading ----
    // The container as this machine knows it: the profile's own, the host's, or the copy a client was sent. Null when unknown here.
    public PNContainer Find(PNContainerKey key)
    {
        if (Profile.TryGet(key, out var own)) return own;
        if (World != null) return World.TryGet(key, out var host) ? host : null;
        return Replica.TryGet(key, out var copy) ? copy : null;
    }
    public static PNContainerKey BagOf(string playerId, EveWorldContext world) => new PNContainerKey(SandboxBag, playerId + "@" + world.DefinitionId);
    public static PNContainerKey ChestOf(string name, EveWorldContext world) => new PNContainerKey(Chest, name + "@" + world.DefinitionId);
    public static bool Owns(string playerId, PNContainerKey key) => !string.IsNullOrEmpty(playerId) && (key.Owner == playerId || key.Owner.StartsWith(playerId + "@", StringComparison.Ordinal));

    // Host: the containers the person behind `owner` may see now (their own, those they opened, those everyone sees). At most PNContainerChannelLimits.MaxWatched.
    public void VisibleTo(long owner, string playerId, List<PNContainerKey> into)
    {
        into.Clear(); if (World == null) return;
        foreach (var c in World.All.OrderBy(x => x.Key.ToString(), StringComparer.Ordinal))
        {
            if (into.Count >= PNContainerChannelLimits.MaxWatched) break;
            if (PNContainerAccess.MaySee(c.Type, Owns(playerId, c.Key), opened.Contains((owner, c.Key)) || IsNear(owner, c.Key))) into.Add(c.Key);
        }
    }
    public bool IsOpen(long owner, PNContainerKey key) => opened.Contains((owner, key));
    public bool IsNear(long owner, PNContainerKey key) => near.TryGetValue(owner, out var set) && set.Contains(key);
    // Every (owner, container) that is open now, for the session block of opened containers.
    public IEnumerable<(long Owner, PNContainerKey Key)> OpenPairs => opened;
    // Host: the chests near this person now (replaces what was near before).
    public void SetNear(long owner, ICollection<PNContainerKey> keys)
    {
        near.TryGetValue(owner, out var had);
        if (keys == null || keys.Count == 0) { if (had != null && near.Remove(owner) && had.Count > 0) Revision++; return; }
        if (had != null && had.SetEquals(keys)) return;
        near[owner] = new HashSet<PNContainerKey>(keys); Revision++;
    }
    // Host: forgets what was near the people who are no longer here.
    public void KeepNear(ICollection<long> owners)
    {
        foreach (var owner in near.Keys.Where(x => !owners.Contains(x)).ToList()) { near.Remove(owner); Revision++; }
    }

    // ---- the host's side of commands ----
    // A client's moves: every container named must be a host container the sender may see. Dropped without a word otherwise (the client keeps what it was sent).
    public PNItemResult ApplyMoves(long sender, JToken payload)
    {
        if (World == null) return PNItemResult.Refuse("not the host");
        var transaction = PNContainerCommand.Decode(payload, out var keys);
        string person = PNPlayerDirectories.Current.PlayerIdOf(sender);
        foreach (var key in keys)
        {
            if (!World.TryGet(key, out var c)) return PNItemResult.Refuse("unknown container " + key);
            if (!PNContainerAccess.MaySee(c.Type, Owns(person, key), opened.Contains((sender, key)))) return PNItemResult.Refuse("not allowed: " + key);
        }
        return World.Apply(transaction);
    }

    // The world the sender's living player is in, or null.
    public EveWorldContext WorldOf(long owner)
    {
        foreach (var loader in Session.Entities.Snapshot())
            if (loader != null && loader.IsReady && PNEntityRoles.IsPlayer(loader) && loader.LoadContext.Identity.OwnerId == owner && loader.LoadContext.Identity.World != null) return loader.LoadContext.Identity.World;
        return null;
    }

    // Opens (makes if needed) a host container that a world keeps; `home` = the world whose save holds it.
    public PNContainer OpenIn(PNContainerKey key, EveWorldContext home)
    {
        if (World == null) throw new InvalidOperationException("Only the host opens world containers.");
        var c = World.Open(key);
        if (home != null) homes[key.ToString()] = home.InstanceId;
        Revision++;
        return c;
    }
    public void SetOpen(long owner, PNContainerKey key, bool open) { if (open ? opened.Add((owner, key)) : opened.Remove((owner, key))) Revision++; }
    // The containers this machine's player has open (not their own bag and equipment): the host's list, or the copies a client was sent of containers only openers see.
    public IEnumerable<PNContainer> Opened(long owner)
    {
        if (World != null) return opened.Where(x => x.Owner == owner).Select(x => World.TryGet(x.Key, out var c) ? c : null).Where(x => x != null);
        return Replica.All.Where(x => x.Type.Visibility == PNContainerVisibility.Openers && ClientOpened.Contains(x.Key));
    }
    // Host: a container that is no more (a broken chest, after what it held went elsewhere).
    public void Discard(PNContainerKey key)
    {
        if (World == null) return;
        var text = key.ToString();
        Touch(text);
        opened.RemoveWhere(x => x.Key == key);
        foreach (var set in near.Values) set.Remove(key);
        World.Forget(new[] { text }); homes.Remove(text);
        Revision++;
    }
    // Host: sort for a sender who may see the container.
    public bool Sort(long sender, PNContainerKey key, int from)
    {
        if (World == null || !World.TryGet(key, out var c)) return false;
        if (!PNContainerAccess.MaySee(c.Type, Owns(PNPlayerDirectories.Current.PlayerIdOf(sender), key), opened.Contains((sender, key)))) return false;
        return PNItemSort.Apply(World, key, from);
    }

    // The test command (until the bag screen exists). Returns what happened, for a log.
    public string RunTest(long sender, JToken payload)
    {
        if (!TestEnabled) return "test commands are off";
        if (World == null || !(payload is JObject p) || p["op"]?.Type != JTokenType.String) return "malformed";
        var world = WorldOf(sender); string person = PNPlayerDirectories.Current.PlayerIdOf(sender);
        if (world == null || string.IsNullOrEmpty(person)) return "no living player";
        var bag = BagOf(person, world);
        switch ((string)p["op"])
        {
            case "give":
            {
                if (p["item"]?.Type != JTokenType.String || p["count"]?.Type != JTokenType.Integer || !EveId.TryParse((string)p["item"], out var item)) return "give needs item and count";
                if (!PNItemCatalog.Of(Session.Registry).TryGet(item, out var entry)) return "unknown item";
                long count = (long)p["count"]; if (count < 1 || count > 10000) return "count is 1 to 10000";
                OpenIn(bag, world);
                var ops = new List<PNItemOp>();
                for (long left = count; left > 0 && ops.Count < PNItemTransaction.MaxOps; left -= Math.Min(left, entry.MaxStack)) ops.Add(new PNItemAdd(bag, PNItems.Create(Session.Registry, entry.Identity, (int)Math.Min(left, entry.MaxStack)), -1, partial: true));
                var r = World.Apply(new PNItemTransaction(ops));
                return r.Ok ? "gave, " + r.Leftovers.Sum(x => x.Count) + " did not fit" : r.Refusal;
            }
            case "chest":
            {
                if (p["name"]?.Type != JTokenType.String || !PNContainerKey.ValidOwner((string)p["name"])) return "chest needs a name";
                var chest = ChestOf((string)p["name"], world);
                OpenIn(chest, world); SetOpen(sender, chest, true);
                return "opened " + chest;
            }
            case "close":
            {
                if (p["name"]?.Type != JTokenType.String || !PNContainerKey.ValidOwner((string)p["name"])) return "close needs a name";
                SetOpen(sender, ChestOf((string)p["name"], world), false);
                return "closed";
            }
            case "send":
            {
                if (p["slot"]?.Type != JTokenType.Integer || p["count"]?.Type != JTokenType.Integer) return "send needs slot and count";
                if (!World.TryGet(bag, out _)) return "no bag";
                var r = SendToStorage(person, bag, (int)(long)p["slot"], (int)(long)p["count"]);
                return r.Ok ? "sent" : r.Refusal;
            }
            case "loot":
            case "drop":
            {
                // IT3: roll a table, or put a stack on the ground, at the sender's player plus (dx, dz). "drop" may reserve it for the sender ("mine": seconds) or make it private ("private": true).
                var drops = PNDropService.Of(Session);
                var body = Session.Entities.Snapshot(world).FirstOrDefault(x => x != null && x.IsReady && PNEntityRoles.IsPlayer(x) && x.LoadContext.Identity.OwnerId == sender);
                if (drops == null || drops.ListOf(world) == null || body == null) return "this world keeps no drops";
                float dx = p["dx"] == null ? 0 : (float)(double)p["dx"], dz = p["dz"] == null ? 0 : (float)(double)p["dz"];
                if (Math.Abs(dx) > 50 || Math.Abs(dz) > 50) return "dx and dz are -50 to 50";
                var at = body.transform.position + new Vector3(dx, 0, dz);
                if ((string)p["op"] == "loot")
                {
                    if (p["table"]?.Type != JTokenType.String || !EveId.TryParse((string)p["table"], out var table)) return "loot needs a table";
                    return "rolled " + drops.Roll(world, table, at, person) + " stacks";
                }
                if (p["item"]?.Type != JTokenType.String || p["count"]?.Type != JTokenType.Integer || !EveId.TryParse((string)p["item"], out var dropItem) || !PNItemCatalog.Of(Session.Registry).TryGet(dropItem, out var dropEntry)) return "drop needs item and count";
                long dropCount = (long)p["count"]; if (dropCount < 1 || dropCount > dropEntry.MaxStack) return "count is 1 to the stack size";
                double mine = p["mine"]?.Type == JTokenType.Integer || p["mine"]?.Type == JTokenType.Float ? (double)p["mine"] : 0;
                bool hidden = p["private"]?.Type == JTokenType.Boolean && (bool)p["private"];
                var list = drops.ListOf(world);
                var made = list.Add(PNItems.Create(Session.Registry, dropEntry.Identity, (int)dropCount), at.x, at.y, at.z, drops.Now, mine > 0 || hidden ? person : null, Math.Min(mine, PNLootLimits.MaxOwnerSeconds), hidden);
                return "dropped " + made.Id;
            }
            default: return "unknown op";
        }
    }

    // ---- handoffs to a person's storage ----
    public PNItemResult SendToStorage(string playerId, PNContainerKey from, int slot, int count)
    {
        if (World == null) throw new InvalidOperationException("Only the host sends from its containers.");
        if (!PNPlayerId.IsValid(playerId)) return PNItemResult.Refuse("unknown person");
        var id = Guid.NewGuid().ToString("N");
        var result = World.BeginSend(id, from, slot, count, StoragePrefix + playerId);
        if (!result.Ok) return result;
        Revision++;
        Deliver(World.Outbox.First(x => x.Id == id));
        return result;
    }

    private void Deliver(PNItemHandoff handoff)
    {
        if (handoff.Stuck || inFlight.Contains(handoff.Id) || !handoff.Target.StartsWith(StoragePrefix, StringComparison.Ordinal)) return;
        string person = handoff.Target.Substring(StoragePrefix.Length);
        if (person == PNPlayerProfileService.PlayerId)
        {
            // The host's own storage: the same two steps, on this machine.
            var taken = Profile.Receive(handoff.Id, handoff.Stack, StorageKey);
            if (taken.Ok) SaveProfile();
            HandoffAnswered(handoff.Id, taken.Ok && !profileDirty, person);
            return;
        }
        if (Link != null && Link.Deliver(person, handoff)) inFlight.Add(handoff.Id);
    }

    // Host: the person's machine answered (or the delivery was given up). Accepted: gone for good; refused: back where it came from (or stuck in the outbox, never lost).
    public void HandoffAnswered(string id, bool accepted, string playerId)
    {
        if (World == null) return;
        var handoff = World.Outbox.FirstOrDefault(x => x.Id == id);
        if (handoff == null || handoff.Target != StoragePrefix + playerId) return;
        inFlight.Remove(id);
        var from = handoff.From.ToString();
        if (accepted) World.Confirm(id); else World.Return(id);
        Revision++;
        // The outbox is saved with the world of the source, so that world must be written again.
        Touch(from);
    }
    // Host: the connection to that person went away; what was on its way is tried again when they come back (a duplicate is answered as accepted).
    public void PersonLeft(string playerId)
    {
        if (World == null) return;
        foreach (var h in World.Outbox) if (h.Target == StoragePrefix + playerId) inFlight.Remove(h.Id);
    }

    // Client (or the host for itself): items for this person's storage. Written to the file BEFORE the answer, so an accepted handoff survives a crash.
    public bool ReceiveHandoff(string id, PNItemStack stack)
    {
        var result = Profile.Receive(id, stack, StorageKey);
        if (!result.Ok) return false;
        if (result.Duplicate) return true;
        return SaveProfile();
    }

    // ---- saving ----
    public bool SaveProfile()
    {
        if (!profileDirty) return true;
        try { file.Save(Profile); profileDirty = false; ProfileSaves++; return true; }
        catch (Exception error) when (error is System.IO.IOException || error is InvalidOperationException || error is UnauthorizedAccessException) { LastProblem = "storage not saved: " + error.Message; Debug.LogWarning("Item storage: " + LastProblem); return false; }
    }

    public void Tick(float delta)
    {
        if (profileDirty) { sinceProfileChange += delta; if (sinceProfileChange >= 1f) SaveProfile(); }
        if (World == null) return;
        sinceSweep += delta;
        if (sinceSweep < 1f) return;
        sinceSweep = 0;
        // Handoffs waiting for their person, and stuck ones that may fit now.
        foreach (var h in World.Outbox.ToList())
        {
            if (h.Stuck) { if (World.TryGet(h.From, out _)) { World.Return(h.Id); Revision++; } continue; }
            string person = h.Target.StartsWith(StoragePrefix, StringComparison.Ordinal) ? h.Target.Substring(StoragePrefix.Length) : null;
            if (person != null && (person == PNPlayerProfileService.PlayerId || PNPlayerDirectories.Current.OwnerOf(person) != null)) Deliver(h);
        }
        // Containers of a world that is gone (its save already took them) are forgotten.
        var live = new HashSet<Guid>(Session.Worlds.Snapshot().Select(x => x.InstanceId));
        var gone = homes.Where(x => !live.Contains(x.Value)).Select(x => x.Key).ToList();
        if (gone.Count > 0) { World.Forget(gone); foreach (var key in gone) { homes.Remove(key); } Revision++; }
    }

    // ---- the save section of a grid world ----
    string IPNGridSaveSection.Name => Section;
    private void Touch(string key) { if (key != null && homes.TryGetValue(key, out var world)) worldSignatures[world] = (worldSignatures.TryGetValue(world, out var v) ? v : 0) + 1; }
    private void TouchAll() { foreach (var w in homes.Values.Distinct().ToList()) worldSignatures[w] = (worldSignatures.TryGetValue(w, out var v) ? v : 0) + 1; }
    long IPNGridSaveSection.Signature(EveWorldContext world) => worldSignatures.TryGetValue(world.InstanceId, out var v) ? v * 31 + World.Outbox.Count : World.Outbox.Count;
    JObject IPNGridSaveSection.Write(EveWorldContext world)
    {
        bool Mine(string key) => homes.TryGetValue(key, out var w) && w == world.InstanceId;
        if (!homes.Values.Contains(world.InstanceId)) return null;
        return PNContainerSave.ToJson(World, Mine, h => Mine(h.From.ToString()), false);
    }
    void IPNGridSaveSection.Read(EveWorldContext world, JObject data)
    {
        var brought = PNContainerSave.Merge(World, data, out var dormant);
        foreach (var key in brought) homes[key] = world.InstanceId;
        if (dormant.Count > 0) Debug.LogWarning("Item containers kept unopened (their type is not in this game): " + string.Join(", ", dormant));
        Revision++;
    }
}

public sealed class PNContainerMoveCommandHandler : IPNSyncCommandHandler
{
    public void Execute(PNSyncCommandContext context)
    {
        var service = PNContainerService.Of(context.Session);
        if (service == null) return;
        try { service.ApplyMoves(context.SenderOwnerId, context.Payload); }
        catch (FormatException) { }
    }
}

// {type, owner[, from]}: names one container.
internal static class PNContainerNames
{
    public static bool Read(JToken payload, out PNContainerKey key, out JObject body)
    {
        key = default; body = payload as JObject;
        if (body == null || body["type"]?.Type != JTokenType.String || body["owner"]?.Type != JTokenType.String) return false;
        if (!EveId.TryParse((string)body["type"], out var type) || !PNContainerKey.ValidOwner((string)body["owner"])) return false;
        key = new PNContainerKey(type, (string)body["owner"]); return true;
    }
}
public sealed class PNContainerSortCommandHandler : IPNSyncCommandHandler
{
    public void Execute(PNSyncCommandContext context)
    {
        var service = PNContainerService.Of(context.Session);
        if (service == null || !PNContainerNames.Read(context.Payload, out var key, out var body)) return;
        var from = body["from"];
        long start = from != null && from.Type == JTokenType.Integer ? (long)from : 0;
        if (start >= 0 && start < PNContainerLimits.MaxSlots) service.Sort(context.SenderOwnerId, key, (int)start);
    }
}
public sealed class PNContainerCloseCommandHandler : IPNSyncCommandHandler
{
    public void Execute(PNSyncCommandContext context)
    {
        var service = PNContainerService.Of(context.Session);
        if (service != null && PNContainerNames.Read(context.Payload, out var key, out _)) service.SetOpen(context.SenderOwnerId, key, false);
    }
}

public sealed class PNContainerTestCommandHandler : IPNSyncCommandHandler
{
    public void Execute(PNSyncCommandContext context)
    {
        var service = PNContainerService.Of(context.Session);
        if (service == null) return;
        var said = service.RunTest(context.SenderOwnerId, context.Payload);
        Debug.Log("Item test command from " + context.SenderOwnerId + ": " + said);
    }
}
#endif
