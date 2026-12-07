using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using Newtonsoft.Json.Linq;

// EN: Live containers and the one gate that changes them (Docs/ItemFoundationPlan.md IT2, sections 3.4-3.5).
//     A container is read by anyone and changed ONLY by PNContainerStore.Apply: a transaction of operations that applies whole or not at all, on the machine that decides about the
//     containers it touches. A client never changes a container: it sends the transaction (with the versions it saw) and receives the result through the container channel.
//     Items moving between two deciding machines (a profile storage and a host's run bag) go through the two-step handoff below, never through one transaction.
// VI: Nơi chứa đang sống và cổng duy nhất thay đổi nó. Giao dịch áp dụng trọn hoặc không gì, ở máy có quyền. Chuyển giữa hai máy có quyền đi bằng bàn giao hai bước.
public sealed class PNContainer
{
    private PNItemStack[] slots;
    private ulong[] slotVersions;
    public PNContainerKey Key { get; }
    public PNContainerTypeDefinition Type { get; }
    // Rises by one with every change that reached it. 0 = never changed (a replica that has not received its first image).
    public ulong Version { get; private set; }
    public int Count => slots.Length;
    public PNItemStack this[int slot] => slots[slot];
    // The container version at which this slot last changed (the channel sends slots changed after what a peer has).
    public ulong SlotVersion(int slot) => slotVersions[slot];
    public IEnumerable<KeyValuePair<int, PNItemStack>> Filled() { for (int i = 0; i < slots.Length; i++) if (slots[i] != null) yield return new KeyValuePair<int, PNItemStack>(i, slots[i]); }
    public bool IsEmpty => slots.All(x => x == null);

    internal PNContainer(PNContainerKey key, PNContainerTypeDefinition type, int count)
    {
        if (type == null || type.Id != key.Type) throw new ArgumentException("A container is made from the type its key names.");
        if (count < 1 || count > type.MaxSlots) throw new ArgumentException("Container " + key + " has 1 to " + type.MaxSlots + " slots.");
        Key = key; Type = type; slots = new PNItemStack[count]; slotVersions = new ulong[count];
    }
    internal PNItemStack[] CopySlots() => (PNItemStack[])slots.Clone();
    internal void Commit(PNItemStack[] next, IEnumerable<int> changed, bool resized)
    {
        Version++;
        if (resized)
        {
            var versions = new ulong[next.Length];
            Array.Copy(slotVersions, versions, Math.Min(versions.Length, slotVersions.Length));
            for (int i = slotVersions.Length; i < versions.Length; i++) versions[i] = Version;
            slotVersions = versions;
        }
        slots = next;
        foreach (var i in changed) if (i < slots.Length) slotVersions[i] = Version;
    }
    // A replica (client) or a restored container takes what it is told as is.
    internal void Load(PNItemStack[] next, ulong version)
    {
        slots = next; Version = version;
        slotVersions = Enumerable.Repeat(version, next.Length).ToArray();
    }
}

// ---- operations ----
public abstract class PNItemOp { internal PNItemOp() { } }

// Moves `Count` items from one slot to another (same or another container). Onto an empty slot or the same item: as many as fit, the rest stays. Onto a different item with the
// whole stack: the two swap.
public sealed class PNItemMove : PNItemOp
{
    public PNContainerKey From { get; } public int FromSlot { get; } public PNContainerKey To { get; } public int ToSlot { get; } public int Count { get; }
    public PNItemMove(PNContainerKey from, int fromSlot, PNContainerKey to, int toSlot, int count) { From = from; FromSlot = fromSlot; To = to; ToSlot = toSlot; Count = count; }
}
// Moves a whole stack into another container wherever it fits (stacks first, then empty slots). What does not fit stays.
public sealed class PNItemQuickMove : PNItemOp
{
    public PNContainerKey From { get; } public int FromSlot { get; } public PNContainerKey To { get; }
    public PNItemQuickMove(PNContainerKey from, int fromSlot, PNContainerKey to) { From = from; FromSlot = fromSlot; To = to; }
}
// Puts a new stack into a container: into `Slot`, or wherever it fits when Slot is -1. With Partial, what does not fit is returned as a leftover; without, it must all fit.
public sealed class PNItemAdd : PNItemOp
{
    public PNContainerKey To { get; } public PNItemStack Stack { get; } public int Slot { get; } public bool Partial { get; }
    public PNItemAdd(PNContainerKey to, PNItemStack stack, int slot = -1, bool partial = false) { To = to; Stack = stack ?? throw new ArgumentNullException(nameof(stack)); Slot = slot; Partial = partial; }
}
// Takes `Count` items out of a slot (used up, dropped, sent away). With Item set, the slot must hold that item.
public sealed class PNItemRemove : PNItemOp
{
    public PNContainerKey From { get; } public int Slot { get; } public int Count { get; } public EveId? Item { get; }
    public PNItemRemove(PNContainerKey from, int slot, int count, EveId? item = null) { From = from; Slot = slot; Count = count; Item = item; }
}
// Puts a changed stack in place of the one in a slot (a mechanism changed its state or what it holds). The slot must hold `Expected` exactly.
public sealed class PNItemReplace : PNItemOp
{
    public PNContainerKey At { get; } public int Slot { get; } public PNItemStack Expected { get; } public PNItemStack Stack { get; }
    public PNItemReplace(PNContainerKey at, int slot, PNItemStack expected, PNItemStack stack) { At = at; Slot = slot; Expected = expected ?? throw new ArgumentNullException(nameof(expected)); Stack = stack ?? throw new ArgumentNullException(nameof(stack)); }
}
// Changes how many slots a container has (a storage that expands). Slots taken away must be empty.
public sealed class PNItemResize : PNItemOp
{
    public PNContainerKey At { get; } public int Slots { get; }
    public PNItemResize(PNContainerKey at, int slots) { At = at; Slots = slots; }
}

public sealed class PNItemTransaction
{
    public IReadOnlyList<PNItemOp> Ops { get; }
    // The versions the sender saw; a container that has changed since refuses the whole transaction. Optional per container.
    public IReadOnlyDictionary<PNContainerKey, ulong> Expect { get; }
    public const int MaxOps = 64;
    public PNItemTransaction(IEnumerable<PNItemOp> ops, IReadOnlyDictionary<PNContainerKey, ulong> expect = null)
    {
        var list = (ops ?? throw new ArgumentNullException(nameof(ops))).ToList();
        if (list.Count < 1 || list.Count > MaxOps || list.Any(x => x == null)) throw new ArgumentException("A transaction has 1 to " + MaxOps + " operations.");
        Ops = list.AsReadOnly(); Expect = expect ?? new Dictionary<PNContainerKey, ulong>();
    }
    public PNItemTransaction(params PNItemOp[] ops) : this((IEnumerable<PNItemOp>)ops) { }
}

public sealed class PNItemResult
{
    public bool Ok => Refusal == null;
    public string Refusal { get; internal set; }
    // What Remove took out, and what an Add with Partial could not place.
    public List<PNItemStack> Removed { get; } = new List<PNItemStack>();
    public List<PNItemStack> Leftovers { get; } = new List<PNItemStack>();
    public IReadOnlyList<PNContainerKey> Changed { get; internal set; } = Array.Empty<PNContainerKey>();
    // A handoff id that was already received: nothing was added again (the sender may confirm).
    public bool Duplicate { get; internal set; }
    public static PNItemResult Refuse(string why) => new PNItemResult { Refusal = why ?? "refused" };
}

// An item on its way to another deciding machine: out of its container, not yet confirmed by the receiver. Kept and saved with the source until confirmed or returned.
public sealed class PNItemHandoff
{
    public string Id { get; }
    public PNContainerKey From { get; }
    public int FromSlot { get; }
    // Where it is going, as the game describes it (a profile storage of a player, a run bag).
    public string Target { get; }
    public PNItemStack Stack { get; internal set; }
    // Returning found no room: it waits here until there is (never lost).
    public bool Stuck { get; internal set; }
    public PNItemHandoff(string id, PNContainerKey from, int fromSlot, string target, PNItemStack stack)
    {
        if (!ValidId(id)) throw new ArgumentException("A handoff id is 1 to " + PNContainerLimits.MaxHandoffIdChars + " characters of a-z, 0-9, _ and -.");
        if (target == null || target.Length > PNContainerLimits.MaxOwnerChars) throw new ArgumentException("A handoff target is at most " + PNContainerLimits.MaxOwnerChars + " characters.");
        Id = id; From = from; FromSlot = fromSlot; Target = target; Stack = stack ?? throw new ArgumentNullException(nameof(stack));
    }
    public static bool ValidId(string id) => !string.IsNullOrEmpty(id) && id.Length <= PNContainerLimits.MaxHandoffIdChars && id.All(c => c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_' || c == '-');
}

// The containers one deciding machine keeps (a host's world containers, a person's profile storage), with the gate, the handoffs and what is kept for a removed mod.
public sealed class PNContainerStore
{
    private readonly EveRegistryHub hub;
    private readonly PNItemCatalog catalog;
    private readonly Dictionary<PNContainerKey, PNContainer> containers = new Dictionary<PNContainerKey, PNContainer>();
    private readonly List<PNItemHandoff> outbox = new List<PNItemHandoff>();
    private readonly LinkedList<string> received = new LinkedList<string>();
    private readonly HashSet<string> receivedSet = new HashSet<string>(StringComparer.Ordinal);
    // Saved containers of a type this game no longer has: kept as read and written back, so removing a mod loses nothing.
    private readonly Dictionary<string, JObject> dormant = new Dictionary<string, JObject>(StringComparer.Ordinal);

    public event Action<PNContainer> Changed;
    public event Action<PNContainerKey> Removed;
    public PNContainerStore(EveRegistryHub hub) { this.hub = hub ?? throw new ArgumentNullException(nameof(hub)); catalog = PNItemCatalog.Of(hub); }
    public EveRegistryHub Registry => hub;
    public IEnumerable<PNContainer> All => containers.Values;
    public IReadOnlyList<PNItemHandoff> Outbox => outbox;
    public IEnumerable<string> ReceivedIds => received;
    public IReadOnlyDictionary<string, JObject> Dormant => dormant;
    public bool TryGet(PNContainerKey key, out PNContainer container) => containers.TryGetValue(key, out container);
    public PNContainer Get(PNContainerKey key) => containers.TryGetValue(key, out var c) ? c : throw new KeyNotFoundException("No container " + key + ".");

    // A new empty container (or the one already there).
    public PNContainer Open(PNContainerKey key)
    {
        if (containers.TryGetValue(key, out var existing)) return existing;
        var type = hub.ContainerTypes().Get(key.Type);
        var container = new PNContainer(key, type, type.Slots);
        containers.Add(key, container);
        return container;
    }
    // Forgets a container. The caller has already emptied it or decided what happens to what it held (Expire).
    public bool Close(PNContainerKey key)
    {
        if (!containers.Remove(key)) return false;
        Removed?.Invoke(key);
        return true;
    }
    internal void Restore(PNContainerKey key, PNItemStack[] slots, ulong version)
    {
        var type = hub.ContainerTypes().Get(key.Type);
        if (slots.Length < 1 || slots.Length > type.MaxSlots) throw new FormatException("Container " + key + " has 1 to " + type.MaxSlots + " slots.");
        var container = new PNContainer(key, type, slots.Length);
        container.Load(slots, version);
        containers[key] = container;
    }
    internal void KeepDormant(string key, JObject raw) => dormant[key] = (JObject)raw.DeepClone();
    // Forgets what a world kept (its containers, live or dormant, by "type|owner") once the world is gone and saved; the handoffs stay until confirmed.
    public void Forget(IEnumerable<string> keys)
    {
        foreach (var key in keys.ToList())
        {
            dormant.Remove(key);
            var live = containers.Keys.FirstOrDefault(x => x.ToString() == key);
            if (live.IsValid) Close(live);
        }
    }
    internal void MergeHandoffs(IEnumerable<PNItemHandoff> handoffs, IEnumerable<string> ids)
    {
        foreach (var h in handoffs) if (outbox.All(x => x.Id != h.Id)) outbox.Add(h);
        foreach (var id in ids) Remember(id);
    }
    internal void RestoreHandoffs(IEnumerable<PNItemHandoff> handoffs, IEnumerable<string> ids)
    {
        outbox.Clear(); outbox.AddRange(handoffs);
        received.Clear(); receivedSet.Clear();
        foreach (var id in ids) Remember(id);
    }

    // ---- the gate ----
    public PNItemResult Apply(PNItemTransaction transaction)
    {
        if (transaction == null) throw new ArgumentNullException(nameof(transaction));
        var work = new Work(this);
        foreach (var expect in transaction.Expect)
        {
            if (!containers.TryGetValue(expect.Key, out var c)) return PNItemResult.Refuse("unknown container " + expect.Key);
            if (c.Version != expect.Value) return PNItemResult.Refuse("stale: " + expect.Key + " is at version " + c.Version + ", not " + expect.Value);
        }
        var result = new PNItemResult();
        foreach (var op in transaction.Ops)
        {
            string refusal;
            try { refusal = work.Run(op, result); }
            catch (ArgumentException error) { refusal = error.Message; }
            if (refusal != null) return PNItemResult.Refuse(refusal);
        }
        result.Changed = work.Commit();
        foreach (var key in result.Changed) Changed?.Invoke(containers[key]);
        return result;
    }

    // Everything the transaction has touched, on copies until it commits.
    private sealed class Work
    {
        private readonly PNContainerStore store;
        private readonly Dictionary<PNContainerKey, PNItemStack[]> slots = new Dictionary<PNContainerKey, PNItemStack[]>();
        private readonly Dictionary<PNContainerKey, HashSet<int>> changed = new Dictionary<PNContainerKey, HashSet<int>>();
        private readonly HashSet<PNContainerKey> resized = new HashSet<PNContainerKey>();
        public Work(PNContainerStore store) { this.store = store; }

        private PNItemStack[] Slots(PNContainerKey key)
        {
            if (slots.TryGetValue(key, out var s)) return s;
            if (!store.containers.TryGetValue(key, out var c)) throw new ArgumentException("unknown container " + key);
            slots.Add(key, s = c.CopySlots()); changed.Add(key, new HashSet<int>());
            return s;
        }
        private PNContainerTypeDefinition Type(PNContainerKey key) => store.containers[key].Type;
        private void Set(PNContainerKey key, int slot, PNItemStack stack) { slots[key][slot] = stack; changed[key].Add(slot); }
        private static void Range(PNItemStack[] s, int slot, PNContainerKey key) { if (slot < 0 || slot >= s.Length) throw new ArgumentException("slot " + slot + " is outside " + key + " (" + s.Length + " slots)"); }
        private PNItemEntry Known(PNItemStack stack)
        {
            var status = PNItems.Check(store.hub, stack);
            if (status != PNItemStatus.Ok) throw new ArgumentException(stack.Item + " cannot be placed (" + status + ")");
            return store.catalog.Get(stack.Item);
        }
        private int Limit(PNContainerKey key, int slot, PNItemEntry entry, PNItemStack stack)
            => stack.Contents.Count > 0 ? 1 : Type(key).StackLimit(slot, entry);

        // Puts as much of `stack` as fits into `key` (merging first, then empty slots, in slot order). Returns what is left, or null.
        private PNItemStack Fill(PNContainerKey key, PNItemStack stack)
        {
            var s = Slots(key); var entry = Known(stack); var type = Type(key);
            var left = stack;
            for (int i = 0; i < s.Length && left != null; i++)
            {
                if (s[i] == null || !s[i].CanStackWith(left) || !type.Accepts(i, entry)) continue;
                int room = Limit(key, i, entry, left) - s[i].Count;
                if (room <= 0) continue;
                int moved = Math.Min(room, left.Count);
                Set(key, i, s[i].WithCount(s[i].Count + moved));
                left = moved == left.Count ? null : left.WithCount(left.Count - moved);
            }
            for (int i = 0; i < s.Length && left != null; i++)
            {
                if (s[i] != null || !type.Accepts(i, entry)) continue;
                int moved = Math.Min(Limit(key, i, entry, left), left.Count);
                Set(key, i, left.WithCount(moved));
                left = moved == left.Count ? null : left.WithCount(left.Count - moved);
            }
            return left;
        }

        public string Run(PNItemOp op, PNItemResult result)
        {
            switch (op)
            {
                case PNItemMove move: return Move(move);
                case PNItemQuickMove quick:
                {
                    var from = Slots(quick.From); Range(from, quick.FromSlot, quick.From);
                    var stack = from[quick.FromSlot];
                    if (stack == null) return "slot " + quick.FromSlot + " of " + quick.From + " is empty";
                    if (quick.From == quick.To) return "a quick move goes to another container";
                    var left = Fill(quick.To, stack);
                    if (left != null && left.Count == stack.Count) return "nothing of " + stack.Item + " fits in " + quick.To;
                    Set(quick.From, quick.FromSlot, left);
                    return null;
                }
                case PNItemAdd add:
                {
                    var s = Slots(add.To);
                    if (add.Slot >= 0)
                    {
                        Range(s, add.Slot, add.To);
                        var entry = Known(add.Stack);
                        if (!Type(add.To).Accepts(add.Slot, entry)) return add.Stack.Item + " does not go in slot " + add.Slot + " of " + add.To;
                        var there = s[add.Slot];
                        int limit = Limit(add.To, add.Slot, entry, add.Stack);
                        if (there == null) { if (add.Stack.Count > limit) return "slot " + add.Slot + " of " + add.To + " holds at most " + limit; Set(add.To, add.Slot, add.Stack); return null; }
                        if (!there.CanStackWith(add.Stack) || there.Count + add.Stack.Count > limit) return "slot " + add.Slot + " of " + add.To + " has no room for " + add.Stack.Item;
                        Set(add.To, add.Slot, there.WithCount(there.Count + add.Stack.Count));
                        return null;
                    }
                    var left = Fill(add.To, add.Stack);
                    if (left != null && !add.Partial) return "no room in " + add.To + " for " + add.Stack.Count + " " + add.Stack.Item;
                    if (left != null) result.Leftovers.Add(left);
                    return null;
                }
                case PNItemRemove remove:
                {
                    var s = Slots(remove.From); Range(s, remove.Slot, remove.From);
                    var stack = s[remove.Slot];
                    if (stack == null) return "slot " + remove.Slot + " of " + remove.From + " is empty";
                    if (remove.Item.HasValue && stack.Item != remove.Item.Value) return "slot " + remove.Slot + " of " + remove.From + " holds " + stack.Item + ", not " + remove.Item;
                    if (remove.Count < 1 || remove.Count > stack.Count) return "cannot take " + remove.Count + " of " + stack.Count;
                    PNItems.Split(stack, remove.Count, out var taken, out var rest);
                    Set(remove.From, remove.Slot, rest); result.Removed.Add(taken);
                    return null;
                }
                case PNItemReplace replace:
                {
                    var s = Slots(replace.At); Range(s, replace.Slot, replace.At);
                    if (s[replace.Slot] == null || !s[replace.Slot].Equals(replace.Expected)) return "slot " + replace.Slot + " of " + replace.At + " no longer holds the expected stack";
                    var entry = Known(replace.Stack);
                    if (!Type(replace.At).Accepts(replace.Slot, entry) || replace.Stack.Count > Limit(replace.At, replace.Slot, entry, replace.Stack)) return replace.Stack.Item + " does not go in slot " + replace.Slot + " of " + replace.At;
                    Set(replace.At, replace.Slot, replace.Stack);
                    return null;
                }
                case PNItemResize resize:
                {
                    var s = Slots(resize.At); var type = Type(resize.At);
                    if (resize.Slots < 1 || resize.Slots > type.MaxSlots) return resize.At + " has 1 to " + type.MaxSlots + " slots";
                    for (int i = resize.Slots; i < s.Length; i++) if (s[i] != null) return "slot " + i + " of " + resize.At + " is not empty";
                    var next = new PNItemStack[resize.Slots]; Array.Copy(s, next, Math.Min(s.Length, next.Length));
                    slots[resize.At] = next; resized.Add(resize.At);
                    changed[resize.At].RemoveWhere(x => x >= next.Length);
                    return null;
                }
                default: return "unknown operation " + op.GetType().Name;
            }
        }

        private string Move(PNItemMove move)
        {
            var from = Slots(move.From); Range(from, move.FromSlot, move.From);
            var to = Slots(move.To); Range(to, move.ToSlot, move.To);
            if (move.From == move.To && move.FromSlot == move.ToSlot) return "a move needs two different slots";
            var source = from[move.FromSlot];
            if (source == null) return "slot " + move.FromSlot + " of " + move.From + " is empty";
            if (move.Count < 1 || move.Count > source.Count) return "cannot move " + move.Count + " of " + source.Count;
            var entry = Known(source);
            var target = to[move.ToSlot];
            if (target == null || target.CanStackWith(source))
            {
                if (!Type(move.To).Accepts(move.ToSlot, entry)) return source.Item + " does not go in slot " + move.ToSlot + " of " + move.To;
                int room = Limit(move.To, move.ToSlot, entry, source) - (target?.Count ?? 0);
                int moved = Math.Min(room, move.Count);
                if (moved <= 0) return "slot " + move.ToSlot + " of " + move.To + " is full";
                Set(move.To, move.ToSlot, target == null ? source.WithCount(moved) : target.WithCount(target.Count + moved));
                Set(move.From, move.FromSlot, moved == source.Count ? null : source.WithCount(source.Count - moved));
                return null;
            }
            // Two different items: they swap, whole stacks only, each must be allowed where it lands.
            if (move.Count != source.Count) return "only a whole stack swaps with another item";
            var other = Known(target);
            if (!Type(move.To).Accepts(move.ToSlot, entry) || source.Count > Limit(move.To, move.ToSlot, entry, source)) return source.Item + " does not go in slot " + move.ToSlot + " of " + move.To;
            if (!Type(move.From).Accepts(move.FromSlot, other) || target.Count > Limit(move.From, move.FromSlot, other, target)) return target.Item + " does not go in slot " + move.FromSlot + " of " + move.From;
            Set(move.To, move.ToSlot, source); Set(move.From, move.FromSlot, target);
            return null;
        }

        public IReadOnlyList<PNContainerKey> Commit()
        {
            var touched = new List<PNContainerKey>();
            foreach (var pair in slots)
            {
                var container = store.containers[pair.Key];
                bool size = resized.Contains(pair.Key) && pair.Value.Length != container.Count;
                var really = changed[pair.Key].Where(i => i >= container.Count || !Equals(container[i], pair.Value[i])).ToList();
                if (!size && really.Count == 0) continue;
                container.Commit(pair.Value, really, size);
                touched.Add(pair.Key);
            }
            return touched;
        }
    }

    // ---- handoffs between two deciding machines ----
    // Step 1 on the source: the items leave their container and wait in the outbox under `id`. Send them to the receiver; then Confirm or Return.
    public PNItemResult BeginSend(string id, PNContainerKey from, int slot, int count, string target)
    {
        if (!PNItemHandoff.ValidId(id)) return PNItemResult.Refuse("invalid handoff id");
        if (outbox.Any(x => x.Id == id)) return PNItemResult.Refuse("handoff " + id + " is already on its way");
        if (outbox.Count >= PNContainerLimits.MaxOutbox) return PNItemResult.Refuse("too many items on their way");
        var result = Apply(new PNItemTransaction(new PNItemRemove(from, slot, count)));
        if (!result.Ok) return result;
        outbox.Add(new PNItemHandoff(id, from, slot, target, result.Removed[0]));
        return result;
    }
    // Step 2 on the source, once the receiver has taken it: it is gone for good.
    public bool Confirm(string id) => outbox.RemoveAll(x => x.Id == id) > 0;
    // Step 2 on the source when the receiver refused or the connection was lost: back to its slot, else anywhere in its container. What still does not fit stays in the outbox, stuck
    // (the result's Leftovers); call Return again when there is room.
    public PNItemResult Return(string id)
    {
        var handoff = outbox.FirstOrDefault(x => x.Id == id);
        if (handoff == null) return PNItemResult.Refuse("no handoff " + id);
        if (!containers.ContainsKey(handoff.From)) { handoff.Stuck = true; return PNItemResult.Refuse("container " + handoff.From + " is gone; the items wait in the outbox"); }
        var back = Apply(new PNItemTransaction(new PNItemAdd(handoff.From, handoff.Stack, handoff.FromSlot)));
        if (!back.Ok) back = Apply(new PNItemTransaction(new PNItemAdd(handoff.From, handoff.Stack, -1, partial: true)));
        if (!back.Ok) { handoff.Stuck = true; return back; }
        if (back.Leftovers.Count > 0) { handoff.Stack = back.Leftovers[0]; handoff.Stuck = true; }
        else outbox.Remove(handoff);
        return back;
    }
    // On the receiver: takes the items unless this id was already taken (then nothing changes and Duplicate is set, so the source may confirm again). All must fit.
    public PNItemResult Receive(string id, PNItemStack stack, PNContainerKey to, int slot = -1)
    {
        if (!PNItemHandoff.ValidId(id)) return PNItemResult.Refuse("invalid handoff id");
        if (receivedSet.Contains(id)) return new PNItemResult { Duplicate = true };
        var result = Apply(new PNItemTransaction(new PNItemAdd(to, stack, slot)));
        if (result.Ok) Remember(id);
        return result;
    }
    private void Remember(string id)
    {
        if (!receivedSet.Add(id)) return;
        received.AddLast(id);
        while (received.Count > PNContainerLimits.MaxReceivedIds) { receivedSet.Remove(received.First.Value); received.RemoveFirst(); }
    }

    // ---- end of a container's life ----
    // A container whose scope ended: its items, slot by slot, for the caller to discard, move (OnExpire Move: into the type's moveTo, here or by handoff) or drop. The container is closed.
    public List<PNItemStack> Expire(PNContainerKey key)
    {
        var container = Get(key);
        var items = container.Filled().Select(x => x.Value).ToList();
        Close(key);
        return items;
    }
    // Moves what fits into a container of this store; returns what did not fit (to drop on the ground, never lost).
    public List<PNItemStack> MoveInto(PNContainerKey to, IEnumerable<PNItemStack> stacks)
    {
        var left = new List<PNItemStack>();
        foreach (var stack in stacks)
        {
            if (PNItems.Check(hub, stack) != PNItemStatus.Ok) { left.Add(stack); continue; }
            var result = Apply(new PNItemTransaction(new PNItemAdd(to, stack, -1, partial: true)));
            if (!result.Ok) left.Add(stack); else left.AddRange(result.Leftovers);
        }
        return left;
    }
}
