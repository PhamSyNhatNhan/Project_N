# Roguelite frame / Khung roguelite

EN: The data and the pure logic of the run (steps F0 and F1 of `Docs/RogueliteFramePlan.md`). Nothing here plays a room yet: the run director, the room director, enemy spawning, the
change of room and the end screen are steps F3-F6.

VI: Dữ liệu và logic thuần của run. Chưa có bộ điều khiển run/phòng, sinh quái, chuyển phòng, màn kết thúc (F3-F6).

Roguelite Buff (constellations, Sparks, Lodestars; the run `rogue` block, `reward.rogue`, the shop) is documented in `Rogue/PNRogueREADME.md`; it uses `PNRunState.Loadout` and the `Reward` stream.

## JSON (`extensions.project_n`, parsed in `PNBuffContentBatch.ParseRoguelite`)

| Key | Definition | Notes |
|---|---|---|
| `rogueliteRuns` | `PNRunDefinition` | `floors` (1-16 unique), `startShards`, `reviveHealth` in (0,1], `victory` = `last_room_cleared`, `name` (localization key, required unless `show` is `"none"`), optional `description` (localization key), `art` (Resources path), `show: "none"` (not offered on the map screen), optional `stella` {`perFloor` int 0-10000, `perShard` number 0-100, `randomPerFloor` int 0-10000} = what a finished run pays in stella (Docs/StellaPlan.md; no block = pays nothing). |
| `rogueliteFloors` | `PNFloorDefinition` | ONE stage of a run: `choices` 1-3 and `rooms` [{room, weight}] (1-16, distinct, `choices` <= rooms); optional `enemyBuffs` (<= 8 Buff ids). A run lists 1-64 floors, an id may repeat; going through a gate is going to the next floor (Docs/FloorRestructurePlan.md). |
| `rogueliteRooms` | `PNRoomDefinition` | `kind` combat/boss/rest/shop/event, `world` (a registered world = the map), `start` {mode interact/auto/none; for interact `piece` (default `project_n:start.switch`), `at` (default `start`), `params`; `countdown` 0-10 default 3, `delay` for auto 0-60}, `waves` (<= 16: `delay` 0-30, `spawns` [{character, entity default project_n:enemy, count 1-16, group}], <= 32 enemies), `clear` all_waves/none, `reward` {shards}, optional `gate` {`piece` default `project_n:gate.simple`, `at` default `gates`, `params`}, optional `things` [{placeable, at}] (<= 16, placed on entering). |

Combat and boss rooms start by interact or auto, have at least one wave and clear by `all_waves`; the other kinds start at once (`none`), have no waves and `clear: none`. `at` is a named point
of the room's grid map (a map group). Ids belong to the pack's namespace. A spawn must resolve to a prefab (the role's or the character's `body.prefab`). Whether a room's world is registered is checked by
`PNGameplayContentModule.ValidateContent`; so are its points and spawn groups in that world's grid map, and its things. Sample: `StreamingAssets/BaseContent/roguelite/standard_run.json`.

## Logic (no Unity)

`PNRunRandom` (SplitMix64, streams Layout/Spawn/Reward) · `PNRunState` (floor/room, options, team wallet, players with health ratio and dead flag, stats, result) · `PNRunPlanner`
(first room, `PrepareExits` draws the gates by weight without repeats, `Choose` moves in) · `PNRoomFlow` (Entering - Waiting - Countdown - Combat - Cleared - Leaving, commands for the director).
**Saved run (2026-11-04, `Docs/RunSavePlan.md`):** `PNRunSave` (capture / JSON / parse / rebuild; `seed` and the three stream positions are decimal strings; a seat is a person, `PNPlayerId`, not a session owner) · `PNRunSaveStore` (one file `run.json`, temp file then replace, `.bak`, `.corrupt`, newer schema left untouched; `Delete` removes the backup too) · `PNRunRandom(seed, streams)` / `Streams()` · `PNRunState.Restore`. Result `Retired` = summed up from a save. Checks: `Tests/EveEngine/PNRunSaveTests.cs`. `PNSyncWorldChecks.Run()` loads the real content, `RunMap()` checks the sample map.

## Room pieces (`PNRoomPieces.cs`, registry `roomPieces`, Docs/FirstMapRoomPlan.md 3.2)

What starts a room (role `Start`) and what leads out of it (role `Gate`). Neither exists in the map: the piece begins when its condition is met, places its things, and everything it placed goes when it ends, whatever ended it.
A kind is a class of `PNRoomPiece` (`Begin`, `Used(thing, owner)`, `Tick(seconds)`, `Ended`) registered as a `PNRoomPieceDefinition` (role, factory, check of the room's `params`). Through `Room` it may
`Place` a thing round its point (metres; the nearest free spot within 2 m), `Remove` it, `SetOpen` it with a label, ask `PlayersNear(metres)`, draw `Random()` (its own numbers), and end with `Done()` (start) or `Take(choice)` (gate; `Choices` are the ways out).
It runs on the authority only, one instance per room; the others see placed things. A placed thing whose interactable uses `PNRoomPieceHandler` (`project_n:room_start`, `project_n:room_exit`, or one derived from them) reports its use to the piece. What a kind throws ends the run as Failed (the save stays).
Base kinds: `start.switch` (one thing, one use; `params.placeable`), `gate.simple` (a gate per way out in a row; `params.placeable`, `params.spacing` 1.5-8 m, default 2, `params.along` `x` (default) or `z`: a row beside a wall on the right). A mod registers its own in `Register` and names it in a room.

VI: Thứ mở trận và cổng là "loại" đăng ký trong `roomPieces`, chưa tồn tại cho tới khi đủ điều kiện và tự gỡ khi xong. Loại chỉ viết luật; đặt vật, gỡ vật, quyền, mạng do khung lo.

## Map

`PNRoomSpawnGroup` (Game) names a place enemies may appear (points or a disc, picked from the Spawn stream). The rooms are two generated grid maps (`PNRoundRoomMaps`, Game, FirstMapRoomPlan RM3, RulesVersion project_n:286): `project_n:round_room_map` (world `project_n:map_round_room`, a bare round floor 16 m across, every fight, rest and boss room) and `project_n:round_shop_map` (world `project_n:map_round_shop`, 10 m, the shop). The registered step `project_n:round_floor` (`floor`, `outside`, `shape`) lays four quarter-disc ground shapes (`project_n:shape.disc16_*`, `disc10_*`) round the middle of the map, which must lie on a multiple of 16 m for the floor picture to be centred; the sky outside and in the rifts is the map's `backdrop`. Both are 64 x 64 cells with the middle at (16, 16) m. Spawn places `north`, `west`, `east`, `center` and points `start`, `gates`, `fountain`, `shop_rogue`, `shop_heal` are map groups (named point + Radius, read by `PNRoomDirector` from `PNGridWorldController.Meta.Groups`); a map places nothing itself. A scene map cannot be a room any more: things can only be placed in a grid world. (The worlds have the empty policy Continue: a new room world is empty until the team is transferred in, so a Discard policy would remove it before they arrive). A map scene carries no camera, runtime, light, event system or authored entity; its floor is on layer 13, its walls on layer 9.
A scene provider loads with `LoadSceneAsync`, so a map loads as a world only in Play Mode or a Player.
