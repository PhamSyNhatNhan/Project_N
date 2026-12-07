# Items / Vật phẩm

EN: The item foundation (`Docs/ItemFoundationPlan.md`, stages IT1, IT2a and IT3 core). Definitions, parts, per-item state, stacks, content loading, containers with their gate, handoff, saved form and channel data, loot tables and the drop list. Unity-free; the game wiring of containers (IT2b) and drops (IT3) is described below.
**Not here yet:** any concrete part (IT4), UI (IT5), recipes (IT7).

VI: Nền vật phẩm, giai đoạn IT1, IT2a và lõi IT3: định nghĩa, bộ phận, trạng thái từng món, chồng, đọc nội dung; nơi chứa, cổng giao dịch, bàn giao hai bước, dạng lưu, dữ liệu kênh; bảng rơi và danh sách đồ rơi. Phần nối vào trò chơi (IT2b, IT3) ghi bên dưới. Chưa có bộ phận cụ thể, giao diện, công thức.

## Registries

| Registry | Type | Added by |
|---|---|---|
| `items` | `PNItemDefinition` | JSON or code |
| `itemTags` | `PNItemTagDefinition` | JSON or code (`PNItemTagIds` are built in) |
| `itemPartFactories` | `PNItemPartFactoryDefinition` | code only |
| `itemStates` | `PNItemStateDefinition` | JSON or code |
| `itemAttachments` | `PNItemAttachmentDefinition` | JSON or code |

| `containerScopes` | `PNContainerScopeDefinition` | code only (8 base scopes in `PNContainerScopeIds`) |
| `containerTypes` | `PNContainerTypeDefinition` | JSON or code |
| `lootTables` | `PNLootTableDefinition` | JSON or code |

All eight are part of the compatibility hash. Items are **not** a kind of `instances`: an item answers "what can be kept in a container"; a part points at what the item creates.

## An item

A thin definition: id, `maxStack` (1 to 9999, default 1), classification tags, `icon` (a path inside the pack; may be empty for now) and parts. Name and description are
localization keys `<namespace>:item.<path>.name` / `.text`. There are no item subclasses. A tag classifies (filter, sort, recipe input) and never decides behaviour.

```json
"extensions": { "project_n": {
  "itemTags":   [ { "id": "pack:gem", "description": "A gem." } ],
  "itemStates": [ { "id": "pack:upgrade", "fields": [ { "name": "level", "kind": "integer", "min": 0, "max": 10 } ] } ],
  "items":      [ { "id": "pack:tonic", "maxStack": 5, "tags": ["project_n:consumable"], "parts": [ { "part": "pack:heal", "data": { } } ] } ],
  "itemAttachments": [ { "id": "pack:weapon_sockets", "tags": ["project_n:weapon"], "part": "pack:socket", "data": { "count": 2 } } ]
} }
```

Base items: `StreamingAssets/BaseContent/items/items.json` (wood, health_potion, stone_block, torch, wooden_crate, practice_blade). They have no parts yet.

## Parts

A part type is code: `PNItemPartFactoryDefinition(id, implementation, create, claims, repeatable, validate, validateReferences)`. `create` parses the data into an immutable
`IPNItemPart` and refuses unknown fields; it is shared by every stack and holds no state. `validateReferences` is the same contract as operations (pack dependencies).

- `claims` are the actions the part takes (`PNItemActions.Use / Place / Hold`, or a mechanism's own id). **One part per action per item**; a second one fails the load.
- The same part type twice on one item fails unless it is `repeatable`.
- An **attachment** is a mechanism's file adding a part to items by id or by tag. The item does not know; a mod can attach to base items.
- A part author writes no network code.

## State and stacks

`PNItemStack` = item id (always the original id, never `base:`), count, `PNItemState`, contents. Immutable.

- State is split into compartments named by a registered `itemStates` id, one per mechanism. The foundation stores, compares and bounds it and never interprets it.
- Canonical form: keys sorted, whole numbers written as integers. Remove a field that is back at its default (`With(compartment, field, null)`), so stacks merge again.
- Contents are the slots of containers owned by the item (sockets); they travel with it. An item holding something has count 1.
- Two stacks share a slot only with the same item, the same state and no contents (`CanStackWith`; `PNItems.TryMerge` applies the stack size).
- `PNItems.Create` is for new stacks (known item, count and state checked). `PNItemStack.Parse` is for saved or received ones and checks **shape and bounds only**:
  an item or compartment of a removed mod is kept exactly. `PNItems.Check` answers `Ok / UnknownItem / UnknownState / InvalidState / OverStack`; only `Ok` stacks may be used.

Limits (`PNItemLimits`): 4 compartments, 16 fields each, names `a-z0-9_` up to 32, texts up to 64 (no control characters), state 256 bytes; 4 inner containers of 16 slots, depth 2; a stack 4096 bytes.
A state definition is refused at load when its fields, all at their longest (`WorstBytes`: integers by their bounds, numbers 24, flags 5, texts 2 + 3 x length, ids 66), exceed 256 bytes:
one mechanism can always write its whole state. Several full compartments together can still exceed 256; the mechanism writing then gets a refusal.
A whole number larger than a long, in state, count or slot index, is bad data (`FormatException`), like every other malformed stack.

## Lookup

`PNItemCatalog.Of(hub)` (sealed content, one per hub): `Get(id)` gives the selected definition with its own and attached parts; `Claiming(action)`, `PartsOf<T>()`, `WithTag`.
Building it is the validation of all item content and runs from `PNContentModule.ValidateContent`.

## Mods and network

- Mods add tags, state compartments, items and attachments in JSON, and part types in code. Ids belong to the pack; naming another pack's ids needs a declared dependency.
- A code item may publish a `base:` id. **The JSON base items publish none yet** (like ground materials), so a mod cannot replace a base item definition; it can add parts to it.
- Nothing here runs on the network. Stacks are data with a fixed shape and hard bounds, ready for the IT2 container channel and saves.
- When reading saved JSON with a reader of your own, keep date parsing off (`DateParseHandling.None`) so a state text that looks like a date stays text (`JObject.Parse` already does).
- Inner container ids are not checked against container types yet (still open after IT2a).

## Containers (IT2a)

A container is a row of slots with a **type** (data: slots and the most it may grow to, quick slots = the first slots, view grid / grouped, lifetime forever / scope, onExpire
discard / move (+ `moveTo`) / drop, visibility owner / everyone / openers, filter and slot rules) and a **scope** (code: what owns it and which machine decides:
`Local` profile, `Host` world things, `Carried` character, `Inherit` inside an item). `PNContainerKey` = type + owner text (`a-z0-9_.:/@-`, up to 128; use the profile's
`PlayerId`, never the session owner number).

```json
"containerTypes": [ { "id": "pack:pouch", "scope": "project_n:scope_player", "slots": 4, "filter": { "tags": ["pack:gem"] },
                      "slotRules": [ { "from": 0, "to": 1, "filter": { "items": ["pack:ruby"] }, "maxStack": 5 } ] } ]
```

Base types (`BaseContent/items/containers.json`): `storage` (profile, 200 up to 1000, grouped), `sandbox_bag` (player, 40, 10 quick), `chest` (placed, 20, openers),
`run_bag` (run, 10, moves its leftovers to `storage` when the run ends).

- **The gate:** `PNContainerStore.Apply(PNItemTransaction)` is the only way to change a container. Operations: `Move` (onto empty / same item: what fits; onto another item with
  the whole stack: swap), `QuickMove`, `Add` (a slot, or anywhere; `partial` returns leftovers), `Remove`, `Replace` (needs the expected stack), `Resize` (shrinks only over
  empty slots). Whole or nothing; each container that really changed rises one version, and each changed slot remembers that version. `Expect` refuses a stale sender.
  An item of a removed mod stays where it is and cannot be moved or placed.
- **Two deciding machines** (profile storage <-> host run bag): `BeginSend` (out of the slot into the saved outbox) -> receiver `Receive(id, ...)` (taken once; a retry
  answers `Duplicate`) -> `Confirm`; on refusal or a lost connection `Return` (own slot, else anywhere, else it stays in the outbox, `Stuck`). Never lost, never doubled.
- **End of life:** `Expire` hands back the items and closes the container; `MoveInto` puts what fits elsewhere and returns the rest to be dropped.
- **Saved form** `PNContainerSave` `{ schema 1, containers, outbox, received }`; a removed type or a container larger than its type now allows is kept dormant and written back.
  `PNContainerFile` keeps the profile storage (`containers.json`, 1 MiB, `.bak`, `.corrupt`, a newer file untouched).
- **Channel data** `PNContainerSender` (host, per client: `Watch` / `Unwatch`, `Peek` / `Commit`) and `PNContainerReplica` (client, read-only copies): full image first, then
  changed slots; split at 8192 bytes / 64 slots, applied only at the part marked final; closing packets. Client commands: `PNContainerCommand` (moves only, the versions seen,
  512 bytes). Who may see: `PNContainerAccess.MaySee` over the type's visibility; the game says who owns and who has it open. A client never changes its copy itself.
- Measured (smoke): a full 1000-slot storage with long states = 19 packets, about 148 KB, largest 8038 bytes; a full 40-slot bag 1781 bytes; one move 146 bytes.
- An untouched container (version 0, empty: a chest just opened) is sent as an empty full image at version 0; any other packet must move the version forward.
- `PNItemCatalog.Check` also checks the containers inside an item: a registered type with scope `Inherit`, slots below its most, each stack accepted by the type and within its limit
  (`UnknownContainer`, `InvalidContents`).

## Containers in the game (IT2b)

`Assets/Game/Item/PNContainerService.cs`, one per play session (`PNGameSession.Containers`, `PNContainerService.Of(session)`). Three stores, chosen by the scope's authority:

- `Profile`: this person's storage (`project_n:storage`, owner = `PlayerId`), read from and written to `containers.json` beside the profile (debounced 1 s, and on dispose).
- `World` (host or offline): bags and chests. Owner text `<playerId>@<worldDefinitionId>` for a sandbox bag, `<name>@<worldDefinitionId>` for a chest (`BagOf`, `ChestOf`).
  Each container is tied to the world whose save keeps it; once that world is gone it is forgotten (its save already took it).
- `Replica` (client): read-only copies the host sends.

Sync commands (Session target, registered in `PNGameplayContentModule`): `project_n:container_move` (payload = `PNContainerCommand`; the host refuses any container the
sender may not see: own = owner equals its `PlayerId` or starts with `PlayerId@`, opened chests, everyone types) and `project_n:container_test` (`give`, `chest`, `close`,
`send`; only in the Editor, a Development build, or with `--pn-item-test`; replaced by the bag screen in IT5).

Grid save: a grid world save may hold named `data` sections (`<ns>:<name>` objects, at most 16; `PNGridSaveSections.Add`, `IPNGridSaveSection`). The containers are the section
`project_n:containers`: the world's containers and the outbox entries whose source is in it. A section nobody reads (a removed mod) is kept and written back. Format stays 2.

Network (`Assets/Coop/PNContainerTransport.cs`, NetworkVersion 52): Coop reaches the game through `IPNContainerEndpoint` / `IPNContainerLink` (Core), set by the composition.
The host keeps one `PNContainerSender` per client; what it watches is worked out again when `Revision` rises; packets obey the send budget. Handoffs to a person's storage:
`PNContainerHandoffMessage` -> the person's machine writes its file **before** answering `PNContainerHandoffReply` -> `Confirm` / `Return`. An absent person's handoffs wait in
the outbox and are tried each second once they are back; a repeated delivery is answered accepted without taking twice. The host's own storage goes through the same two steps locally.

Not yet: the run bag is not in the run save (decision 0.16, smoke only); no screen (IT5); a chest is opened only by the test command.

## Drops (IT3)

Loot tables (`PNLoot.cs`, JSON `lootTables`): `{id, rolls: n | [min,max] (0..16), entries: [{item | table, weight 1..1000, count: n | [min,max], chance (0,1]}] (1..32), share: shared | each,
ownerSeconds 0..60, description}`. Each roll picks one entry by weight, then its chance decides whether it gives anything. Tables nest at most 4 deep, without cycles; references are
checked when content loads. `PNLoot.Roll(hub, id, next)` takes the random stream (`next(n)` in [0,n)); the game rolls from the world's own stream. Base tables: `BaseContent/items/loot.json`.

Who names a table: an enemy body (`body.loot`, checked at load; the entity module `project_n:loot_enemy` adds `PNLootSource` in a world with `project_n:loot`), a placeable
(`loot` field; sample `project_n:placeable_loot_crate`, registered when the module finalizes and only if `project_n:loot.crate` exists).

The drop list (`PNDrops.cs`, `PNDropList`): per world on the host. Equal stacks within 1 m merge; at most 512 per world (the oldest goes); lifetime 300 s; pickup delay 0.6 s
(thrown: 1.5 s); an owner window (`OwnerUntil`) keeps a drop for one person for a while; a `Private` drop is seen and taken by its person only. `PickUp` goes through the container
gate: what does not fit stays on the ground. Saved form `{schema 1, drops: [...]}`; drops of unknown items are kept unseen and written back.

Game (`Assets/Game/Item/PNDropService.cs`, `PNGameSession.Drops`): a world keeps drops only if it declares `project_n:item_drops`; `project_n:item_drops_saved` also keeps them in the
grid save section `project_n:drops`; `project_n:item_drops_press` turns off automatic pickup (1.2 m into the player's sandbox bag). A roguelite room has `project_n:loot` but not
`project_n:item_drops`, so nothing drops there. Share `each` makes one private drop per person in the world; a kill gives the owner window to the player who dealt the last hit.
Sync commands (Session target): `project_n:drop_pickup` `{id}` (within 2.5 m) and `project_n:drop_throw` `{slot, count}` (from the sandbox bag, 1.5 m in front). Test ops in
`project_n:container_test`: `loot` `{table, dx, dz}` and `drop` `{item, count, dx, dz, mine, private}`. `PNDropView` draws either side the same way (placeholder disc tinted per item).

Network (`Assets/Coop/PNDropTransport.cs`, NetworkVersion 53): one `PNDropSender` per connection and world the client's player stands in; interest radius 32 m (leave 36 m);
differences only; the first packet of a world empties the client's copy (`PNDropReplica`). At most 32 entries and 8 KB per packet, 4 packets per frame, within the send budget.

Not yet: pickup mode per item; container expiry does not drop items; no icons; press-to-pick-up worlds have no entry in the interaction list yet (no shipped world declares it).

## Using, placing and wearing (IT4)

Parts (`Assets/Game/Item/PNItemParts.cs`): `project_n:usable` `{time, cooldown, consume, operations}`, `project_n:place_object` `{placeable, time, cooldown, reach}`, `project_n:place_ground`
`{ground, time, cooldown, reach}`, `project_n:equip` `{modifiers}`. A world with `project_n:item_use` gives each player a bag (40 slots, the first 10 are the quick bar) and an equipment
container (`project_n:equipment`: one weapon, two accessories); `project_n:item_building` also allows placing. The sync command `project_n:item_use_slot` `{slot[, x, z]}` (Session target) does
the one thing the item in that slot does; a use runs as the shared built-in skill `project_n:player_use_item` on the host, and a cut use costs nothing. Worn modifiers are a stat source
applied by `PNItemUseService`. A placeable interactable `project_n:open_chest` opens that placement's chest for the one who asked; a broken chest spills its contents.

## The bag screen and the quick bar (IT5)

`Assets/Game/UI/Items/`: `PNBagView` (screen and bar), `PNItemHand` (input, aim cell, outline, use command), `PNItemIcon` (an item's `icon` from Resources, else a temporary drawing).
It only sends commands: `project_n:container_move`, `project_n:container_sort` `{type, owner, from}`, `project_n:container_close` `{type, owner}`, `project_n:drop_throw`,
`project_n:item_use_slot`. A held stack exists only on the screen. Controls: `Docs/ItemFoundationPlan.md` 5.1.

## Checks

`Tests/EveEngine/PNItemTests.cs`, `Tests/EveEngine/PNContainerTests.cs`, `Tests/EveEngine/PNDropTests.cs` (smoke suite). Two Player processes: `Assets/Tests/Coop/PNContainerPlayChecks.cs`
(`--pn-item-coop=<folder> --pn-item-role=<host|c1> --pn-item-test`), runner `.utmp/Items/RunItemCoop.ps1`.
Drops: `Assets/Tests/Coop/PNDropPlayChecks.cs` (`--pn-drop-coop=<folder> --pn-drop-role=<host|c1>`), runner `.utmp/Items/RunDropCoop.ps1`.
Use, wear, place, chest: `Tests/EveEngine/PNItemUseTests.cs`; two processes `Assets/Tests/Coop/PNItemUsePlayChecks.cs` (`--pn-use-coop=<folder> --pn-use-role=<host|c1>`), runner
`.utmp/Items/RunUseCoop.ps1`. The screen in a windowed Player with queued keyboard and mouse input, with screenshots: `Assets/Tests/Core/PNBagPlayReview.cs` (`--pn-bag-review=<folder>`),
runner `.utmp/Items/RunBagReview.ps1`.
To try it by hand (the game has no way into a sandbox yet): `.utmp/Items/PlayBag.ps1` runs the same Player with `--pn-bag-play`.
