# Items / Vật phẩm

EN: The item foundation (`Docs/ItemFoundationPlan.md`, stage IT1). Definitions, parts, per-item state, stacks and content loading. Unity-free.
**Not here yet:** containers and the transaction gate (IT2), drops (IT3), any concrete part (IT4), UI (IT5), recipes (IT7).

VI: Nền vật phẩm, giai đoạn IT1: định nghĩa, bộ phận, trạng thái từng món, chồng và đọc nội dung. Chưa có nơi chứa, đồ rơi, bộ phận cụ thể, giao diện, công thức.

## Registries

| Registry | Type | Added by |
|---|---|---|
| `items` | `PNItemDefinition` | JSON or code |
| `itemTags` | `PNItemTagDefinition` | JSON or code (`PNItemTagIds` are built in) |
| `itemPartFactories` | `PNItemPartFactoryDefinition` | code only |
| `itemStates` | `PNItemStateDefinition` | JSON or code |
| `itemAttachments` | `PNItemAttachmentDefinition` | JSON or code |

All five are part of the compatibility hash. Items are **not** a kind of `instances`: an item answers "what can be kept in a container"; a part points at what the item creates.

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
- Inner container ids are not checked against container types yet (there are none before IT2).

## Checks

`Tests/EveEngine/PNItemTests.cs` (smoke suite).
