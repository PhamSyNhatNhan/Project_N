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

Base items: `StreamingAssets/BaseContent/items/`, **one file per item**, named after its id (SandboxControlsPlan SC2a; user decision: JSON is split one way only). Files that hold something shared keep a name
of their own: `crafting.json`, `forge.json`, `carry.json`, `loot.json`, `tools_test.json`, `hand_buttons.json`.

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
`send`; test content: in the Editor, or in a Development build started with `--pn-content-test`, never in a release build).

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
(`loot` field, which also takes `"self"` or `{"item", "count"}` instead of a table, see the grid world README; sample `project_n:placeable_loot_crate`, registered when the module finalizes and only if `project_n:loot.crate` exists).

Tools (Docs/ToolWorkPlan.md TW1): the part `project_n:tool` (`PNToolItemPart`) `{types: [{id, power}], amount, interval 0.1..5 s, reach (4 m), damage (0, percent of attack)}`; the item also needs
`project_n:held`. It is the one source of a tool's numbers. The held part names the shared profile
`project_n:binding_tool` (behavior `project_n:held_tool`, Action `project_n:tool_swing_action`): a new tool is JSON only. Its payload (`PNHeldItemContent`) holds what all tools share (hit moment, sweep).
Attack speed changes a swing (`affectedByAttackSpeed` of the tool skill). A mouse press while the bag is open or over a button swings nothing (`PNPlayerSkill.PointerTaken`), for every held item.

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

Parts (`Assets/Game/Item/PNItemParts.cs`): `project_n:usable` `{time, cooldown, ability, consume, operations}` (`cooldown` and `ability` come together), `project_n:place_object` `{placeable, time, cooldown, reach}`, `project_n:place_ground`
`{ground, time, cooldown, reach}`, `project_n:equip` `{modifiers}`. A world with `project_n:item_use` gives each player a bag (40 slots, the first 10 are the quick bar) and an equipment
container (`project_n:equipment`, plan 0.21: slot 0 head, 1 body, 2 legs by the tags `project_n:armor_head/body/legs`, slots 3-8 accessories; no weapon slot); `project_n:item_building` also allows placing. What is in the
hand is used with the hand buttons (next section). From the bag screen, whatever is held, the sync command `project_n:item_use_slot` `{slot}` (Session target) drinks or puts on what lies in that slot; it runs as
the shared built-in skill `project_n:player_use_item` on the host, and a cut use costs nothing. Worn modifiers are a stat source
applied by `PNItemUseService`. A placeable interactable `project_n:open_chest` opens that placement's chest for the one who asked; a broken chest spills its contents.

## The bag screen and the quick bar (IT5)

`Assets/Game/UI/Items/`: `PNBagView` (screen and bar), `PNItemHand` (draws where the thing in the hand would go: outline, see-through picture, reason), `PNItemIcon` (an item's `icon` from Resources, else a temporary drawing).
It only sends commands: `project_n:container_move`, `project_n:container_sort` `{type, owner, from}`, `project_n:container_close` `{type, owner}`, `project_n:drop_throw`,
`project_n:item_use_slot`. A held stack exists only on the screen. Controls: `Docs/ItemFoundationPlan.md` 5.1.

## Carrying, installing and control layouts (IT6)

Control layouts (`Assets/Core/ControlLayout/`): registries `controlConditions` (code; shipped: `project_n:holding` `{container}`) and `controlLayouts`
(`extensions.project_n.controlLayouts`: `id`, `priority`, `when {condition, data}`, `keep` slot ids, `buttons [{slot, command, payload, key}]`, `items`, `description`; a mod adds layouts
by data). The layout in use is DERIVED from the player's state every frame, never switched: the highest priority that applies wins, none means the player's own controls. A slot neither kept nor a
button is closed (`PNPlayerSkillSlots`; `PNControlLayoutService`, host for everyone, a client for its own player). Closing a slot releases it and cuts what it was running; a key already down
does nothing until it is pressed again. A button sends its sync command and stands on its slot's bindings and fixed icon (`Assets/Game/UI/PNControlButtons.cs`); movement is never taken away.

The sample (`BaseContent/items/carry.json`, world feature `project_n:carrying`, `Assets/Game/Item/PNCarryService.cs`): a placed part is picked up into the one-slot "hands" container
(`project_n:carry`), which makes the carrying layout apply (put down on the attack slot, or `hand_1` of a sandbox body, and the left mouse button; move; no other slot, no dash, no bag or item use). A machine's slot (`project_n:machine_slot`) takes it or gives it back;
an installed `project_n:machine_part` works while it stays and falls out when the machine breaks. Sync command `project_n:carry_put_down`. A carrier who dies puts it down where they fell;
one who left the world or the game, where they last stood (after 1 s). A carried thing saved with a world nobody returned to stays in that person's hands.

## Holding and the sandbox controls (`Docs/SandboxControlsPlan.md` SC2a)

**The body.** A world with the feature `project_n:sandbox_controls` names a player role (`PNWorldFeatureDefinition.PlayerRole` = `project_n:sandbox_player`): the entity factory builds every player of that world
from the role's own prefab, whatever the character, with `PNSandboxSkill` (`Assets/Core/Entity/Player/Held/`) in place of the character's skill class. It has no Dash and loads none of the character's skills or
Abilities. Going back to a world without the feature gives the character's own body again.

**The buttons** are content: `extensions.project_n.handButtons` (`id`, `order`, `key`, `pad`, `touch {x, y, size}`, `icon`; at most 8 in a session). Four ship (`BaseContent/items/hand_buttons.json`): `hand_1` .. `hand_4` =
left mouse / RT, right mouse / LT, E / East, Q / North. They are **equal**: no code asks which one it is. A button with nothing to do holds the empty profile: hidden, not sent, not answered. Two buttons on one
key are a load error; a button on a key the screen uses is a warning.

**The moveset** says what the buttons do: `extensions.project_n.heldMovesets` (one file each in `BaseContent/movesets/`): `skill` (the same skill data a character has), `slots {button: {profile, aim, touch}}`,
`applyTransition`, `releaseTransition`, `implementation` (a registered `PNHeldMovesetTypeDefinition`; missing = the plain one). A weapon with work shared by several buttons registers a class deriving from
`PNHeldMoveset`: `Enter`, `Exit(PNHeldExit)`, `OnHitConfirmed`, `OnAbilityEnded`. `aim`: `cell` or `direction`; `touch`: `release`, `paint` or `hold`, for at most one button (what a finger on the scene does).

**The picture of a strike** is one line in the strike's data: `action.perform.look`. `project_n:held_slash` draws one slash per entry of `hits`, on that hit's own `radius`, `angle` and `yawDegrees`, at the holder's melee size
and at the pace of the strike, on every machine. No look = no picture. It has no colour of its own: every effect of the sandbox takes `PNSandboxEffectColour` (white), until a colour system decides.

**The item** names it: part `project_n:held` `{moveset[, modifiers]}` (`PNHeldItemPart`). Levels of one weapon share a moveset and differ in modifiers. An item that can be used in the hand but names no moveset loads
with a warning (`PNHeldItemContent.Warnings`) and does nothing.

**Holding is one state** (`PNSandboxSkill.Hold`). Each machine's bag screen sends `project_n:item_select` `{slot, n}` (Session target; `n` counts up) when the selection or the world changes; `PNHeldItemService` keeps it per
person and every frame asks the body to `Take` what lies there or to `LetGo`. The buttons (binding lease `project_n:held_item`) and the modifiers (stat source `project_n:held_item`) change in one step, so no strike
carries another item's numbers: with `releaseTransition` `FinishCurrent` the running strike ends first and the button held down is let go; `CancelCurrent`, death and leaving the world cut it. Reasons:
`Switched`, `Gone`, `Died`, `LeftWorld`. Carrying something, an upgrade of the item and a form that changes buttons are not a change of what is held. The owner's client does not wait for the answer: its hand changes as soon as its own last
strike is over (`PNSkillOwnerView.ExpectHold`), and the skill's owner image then says what is really held (`h`, and `l` = the last `n` it answers, so an older image does not turn the hand back). A press for the
new item that reaches the host while the old one's strike still runs there waits for the swap, at most 0.25 s (`PNSkillRemoteInput`). Other machines are not told. Before a body changes worlds the transfer puts the item away (`PNHeldItemService.PutAway`), because a body with a borrowed button cannot be captured.

**Attack speed** follows the skill's own `affectedByAttackSpeed`, for a sword and a pickaxe alike (`PNSkill.ExecutionSpeed`); the owner's client is told its body's speed (owner image `s`). Samples: `practice_blade` (`held_strike`: one decision `strike_yaw`, aimed at this
machine's mouse, else the nearest enemy, else the last move), the tools (`tool_moveset`), and `test_five_blade`, which uses a fifth button that only test content has.

Control layouts have the conditions `project_n:holding`, `project_n:world_feature` `{feature}` and `project_n:all` `{conditions}` (no nesting). `held_grants`, `keys` and the two sandbox layouts are gone: a sandbox
body has its own buttons. A layout's button stands on a slot the body has, so a layout for both kinds of body names both (`layout_carrying`: the attack slot and `hand_1`).

**Things put down, laid, shaped, drunk or put on** are skills like a sword's (SC2b): the behaviors `hand_place`, `hand_shape`, `hand_choice {change: turn | style}`, `hand_use` (`Assets/Game/Skill/PNHandItemBehaviors.cs`),
one Action `project_n:hand_item_action` without tags, and the movesets of `BaseContent/movesets/hand_items.json`: `place_moveset`, `place_turn_moveset`, `place_style_moveset`, `place_turn_style_moveset`,
`ground_moveset`, `hammer_moveset`, `use_moveset`. The item's own part still says what happens and how fast (`time`, `cooldown`); a held button repeats in that rhythm. The owner's machine chooses the place
(`PNHandPlacing.Aim`, from `PNPlayerSkill.AimPoint` and `PNPlayerSkill.Choice`: turn, picture, no snap) and sends it as the decision `hand_spot` (the hammer's shape: `hand_shape`); with nothing to choose no cast
begins on any machine (`PNSkillBeginChoice.TryBeginWith`). The host judges the place again when the use takes effect (`PNItemUseService.UseHeld`) and answers a refusal with its code. Turning and changing the
picture are no casts. A potion leaves a State Ability (`ability`, for `cooldown` seconds): while it is there nothing that names it can be drunk, from the hand or from the bag; potions that name the same one wait
for each other. The Ability is declared by a skill of a held moveset (`hand_drink`: `project_n:potion_wait`) and stands on every sandbox body, whatever it holds. `test_throw_torch` (stage `test`) is put down with one
button and thrown with another: a use with `PNHandUse.Spend` above 0 only takes that many from the stack, the rest is the skill's effects.

**What a moveset owns** (SC2c). The skill entry with the moveset's own id may declare `abilities` and `stateEffects` like a character's (`PNHeldOwnData`): they stand on the body while the thing is held. When it is
put away every State among them ends, with its look, Buffs and numbers (what should stay longer is a Buff granted in `Exit`); cooldowns go on. `StartStateBuff` works as on a character (`PNOwnedBuff`). A form is one
State that the behavior of each button asks when it is pressed. A profile's `borrowSlots` may name hand buttons; the borrowed button needs an input of its own that listens.

**One recovery for each copy.** A Cooldown Ability of a button profile with `scope: Source` counts for each item: the host writes a short random mark into the item's state the first time it is held
(`PNItemCopies`, state `project_n:copy`; a marked item is still a plain one for recipes, stations and hands). `PNHeldItemService.RecoversIn(stack)` says on every machine how long its own player's marked item still
recovers, also put away, on a dead body or in another world; the quick bar fades the icon and shows the seconds. It is a picture: when the host refuses a shot after the swap, the number is wrong until the
item is held again.

**The two test weapons** (`Assets/Game/Weapon/`, stage `test`) are the pattern for real ones: a folder each, one behavior per button, a class deriving from `PNHeldMoveset` when buttons share work.
`test_crow_staff` (calls crows, `limit` 3 in its moveset file; turns the player into a crow with four strikes: melee, projectile, area, blast) and `test_one_shot` (one shot, 30 s, per copy). Checks:
`PNHeldWeaponChecks` (Editor), `PNHeldWeaponCoopChecks` (Players, `.utmp/Items/RunWeaponCoop.ps1`).

**Between worlds** a body keeps the Abilities it was made with when the other body played by other skills (a character's own, or what the hand holds): `PNActorWorldStateProvider` carries Ability records only between
bodies of one kind.

A held item's attack is bound only once the body may execute (`PNWorldGameplay.CanExecute`): during a transfer or right after a world is built from a save it is retried the next frame.
Binding too early threw and put the profile on the failed list for the whole session (found by the save check, IT9).

## Crafting and stations (IT7, plan 0.22)

Registries `stations` and `recipes` (`Assets/Core/Item/PNRecipe.cs`, JSON in `extensions.project_n.stations` / `.recipes`, sample `BaseContent/items/crafting.json`).
A station is `{id, mode: instant|process, range (0.5–16 m, default 3), container, description}`: an `instant` station has no container; a `process` station names a container type of the placed
scope with at least 2 slots (slot 0 in, slot 1 out). A recipe is `{id, station?, inputs [{item | tag, count}], outputs [{item, count}], time?, description}` (at most 8 inputs, 4 outputs, counts ≤ 999);
a recipe of a process station has exactly one item input, one output and `time` > 0, any other recipe has no `time`. No station means by hand. A placeable names its station with `station`.

Crafting (`Assets/Game/Item/PNCraftService.cs`, host): sync command `project_n:craft` `{recipe, count 1–99}` (Session target). The player must be alive, in a world with item use, with free
hands, within the station's range (distance to the footprint edge). Ingredients come from the bag, then from chests within 3 m; only plain stacks (no state, no contents) count, named inputs
before tag inputs. All of it is one transaction (`PNCraft.Plan`, at most 64 operations, every source's version expected): the outputs go into the bag, a full bag refuses and nothing is lost.
Chests within 3 m are sent to a player for counting (`PNContainerService.SetNear`); the session block `project_n:opened_containers` tells each client which containers it really has open.

A process station (`project_n:furnace` sample, interaction `project_n:open_station` "Open furnace") works on slot 0 one item at a time while its world is Ready; the stack is the queue.
Its progress is the world block `project_n:station_work` (`{w:[[key, done, length, at]]}`, host clock), which a client runs on with the host's clock; late joiners get it. Progress is
saved with the grid world (section `project_n:stations`, `{works:{key:{recipe, done}}}`) and taken up when the same recipe starts there again. A broken station spills both slots.

The bag screen lists hand recipes and the recipes of instant stations nearby (dimmed when nothing can be made); one press crafts one, holding repeats at Terraria's rhythm
(`PNCraft.HoldWait`, batches when fast, `PNCraft.HoldBatch`). What was asked is held back from the counts until the bag answers (1.5 s at most). An open furnace shows its slots in the chest row and a bar.

A third station mode, `hold` (IT8), names a placed container (any slot count) but processes nothing and takes no recipe: it only keeps what lies in it, opened through its interaction,
saved with the world, spilled when broken. `PNCraft.Enough` / `PNCraft.Withdraw` are public so other mechanisms pay with the same sources and order as crafting.

## Upgrading and socketing (IT8, plan 0.23)

Core (`Assets/Core/Item/PNForge.cs`, ids in `PNForgeIds`): registry `upgrades` (JSON `extensions.project_n.upgrades`, sample `BaseContent/items/forge.json`):
`{id, items?, tags?, station, maxLevel 1–20, bonus 0–10 (per level, of the item's own stats), inputs [{item | tag, count}] (price per level), description}`. The station must be `instant`.
A rule naming the item wins over rules by tag; two rules of the same rank for one item are refused at validation. The level is the item state `project_n:upgrade {level 1–20}`
(level 0 = no field, so an upgraded item never stacks with a plain one). `PNUpgrades.Plan` builds one transaction: replace the stack (old one expected) + withdraw `inputs × next level`.
Refusals: empty slot, unknown item, no rule, more than one item in the stack, highest level, missing ingredients.

Sockets are a container inside the item (scope `item`): part `project_n:sockets {container, station}` (Game, `PNForgeParts.cs`), attached to weapons by tag
(`attach.weapon_sockets`); container type `gem_sockets` (2 slots, filter tag `project_n:gem`, one each). `PNSockets.Insert` / `Take` return the new stack; the item core checks the filter.
A gem is part `project_n:gem {modifiers}`. Extra stats of a stack: registry `itemStatSources` (Game); `PNItemStats.Of(hub, stack, own)` returns the item's own modifiers plus each
source in id order (`project_n:gems`, `project_n:upgrade` = own × bonus × level). The held and worn services both use it.
The sample gem also drops from the Starkeeper (`loot.gem`, about one kill in four); gem, table and its entry go together when the real socket system arrives.

Game (`Assets/Game/Item/PNForgeService.cs`, host, one per play session): sync commands `project_n:upgrade_item {slot}` (the rule's station within range; price from the bag, then chests
within 3 m) and `project_n:socket_gem {socket, gem?}` (the sender must have a hold station open whose slot holds an item with sockets for that station; with `gem` a bag slot's gem goes in,
without it the gem goes back to the bag; free; a full bag refuses). Socket station: interaction `project_n:open_socket_station`, container `socket_station_slot` (1 slot, only items with sockets).
Bag screen: "+N" after the name and in the slot's corner (`pn-slot-mark`), an upgrade button and price in the details near an anvil, sockets line in the details, socket slots
(`pn-slot-socket`) beside the open station's slot; Shift on a gem sockets it into the first empty socket, Shift on a socket takes it out.

## Checks

`Tests/EveEngine/PNItemTests.cs`, `Tests/EveEngine/PNContainerTests.cs`, `Tests/EveEngine/PNDropTests.cs` (smoke suite). Two Player processes: `Assets/Tests/Coop/PNContainerPlayChecks.cs`
(`--pn-item-coop=<folder> --pn-item-role=<host|c1> --pn-content-test`), runner `.utmp/Items/RunItemCoop.ps1`.
Drops: `Assets/Tests/Coop/PNDropPlayChecks.cs` (`--pn-drop-coop=<folder> --pn-drop-role=<host|c1>`), runner `.utmp/Items/RunDropCoop.ps1`.
Use, wear, place, chest: `Tests/EveEngine/PNItemUseTests.cs`; two processes `Assets/Tests/Coop/PNItemUsePlayChecks.cs` (`--pn-use-coop=<folder> --pn-use-role=<host|c1>`), runner
`.utmp/Items/RunUseCoop.ps1`. The screen in a windowed Player with queued keyboard and mouse input, with screenshots: `Assets/Tests/Core/PNBagPlayReview.cs` (`--pn-bag-review=<folder>`),
runner `.utmp/Items/RunBagReview.ps1`.
Carrying: `Tests/EveEngine/PNControlLayoutTests.cs`; two processes `Assets/Tests/Coop/PNCarryPlayChecks.cs` (`--pn-carry-coop=<folder> --pn-carry-role=<host|c1> --pn-auto-start=hall
[--pn-carry-character=<id>]`), runner `.utmp/Items/RunCarryCoop.ps1`; keys and touch buttons in a windowed Player with screenshots: `Assets/Tests/Core/PNCarryPlayReview.cs`
(`--pn-carry-review=<folder>`), runner `.utmp/Items/RunCarryReview.ps1`. A client's skill input needs `project_n:skill_sync`, which the sandbox test worlds do not declare.
Crafting: `Tests/EveEngine/PNCraftTests.cs`; two processes `Assets/Tests/Coop/PNCraftPlayChecks.cs` (`--pn-craft-coop=<folder> --pn-craft-role=<host|c1> --pn-auto-start=hall`),
runner `.utmp/Items/RunCraftCoop.ps1`.
Upgrading and socketing: `Tests/EveEngine/PNForgeTests.cs`; two processes `Assets/Tests/Coop/PNForgePlayChecks.cs` (`--pn-forge-coop=<folder> --pn-forge-role=<host|c1> --pn-auto-start=hall`),
runner `.utmp/Items/RunForgeCoop.ps1`. A "full bag" in such a check must also fill the stack the returning item would merge into.
A real save to a file and reload in a second process (containers, bag, drops, a working furnace, the socket station, the held attack): `Assets/Tests/Coop/PNItemSavePlayChecks.cs`
(`--pn-item-save=<folder> --pn-item-save-phase=<write|read> --pn-auto-start=hall`), runner `.utmp/Items/RunItemSave.ps1`. All runners take `-Player <build folder>`.
To try it by hand (the game has no way into a sandbox yet): `.utmp/Items/PlayBag.ps1` runs the same Player with `--pn-bag-play`.

## Refusals (Docs/PlaceablePlan.md 3.13, PL5)

A refused item use, craft, upgrade or socket answers with a public code `project_n:refusal.*` (`PNRefusalCodes`, `Assets/Core/Item/PNRefusals.cs`; placement reasons stay `PNPlacementReasons`); any other text from a lower layer becomes `project_n:refusal.refused`. The code is also the text key (vi/en in `Localization/*/items.json`; a code without words shows the general sentence). The host reports each refusal (`PNRefusals.Report`, `Assets/Game/Sync/PNRefusalView.cs`) into the owner-only entity state `project_n:refusals` (`PNRefusalLog`: sequence plus the last 4 entries of source, code and up to 2 short arguments; 1024 bytes) on the person's player body (entity module `project_n:refusals_player`); a person without a body is dropped. The person's screen shows the newest one for 2 s beside the pointer, no backdrop. `LastRefusal` on the services keeps the code for checks.
