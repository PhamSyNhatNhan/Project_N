# World navigation

The path search is the game's own (Docs/WorldNavigationPlan.md); no bought package is in the project any more (step WN3, 2026-12-25), so the mod tools can be given away
with everything navigation needs.

`PNWorldNavigation` owns the navigation of one authoritative play: one private lease per world, one worker for all searches, and the shared budget of
four path starts a frame (movement and probes take turns). Callers get copied positions, never cells or nodes.

| File | What it is |
|---|---|
| `PNGridPathTables` | One byte per cell (blocked, terrain tag) in 32 x 32 tables, made on the main thread when a search needs them. **A table that was handed out is never changed:** changed cells make a new one (`Forget`), so the worker needs no lock. Even chunks share one table |
| `PNGridWay` | The straight way of a body with a width over cells (`Straight`), and whether only walls count between two places (`Open`): the search pulls routes straight with it, a question whose straight way is clear is answered by it without a search, and `PNEnemyMove` asks it (`lease.Turns`) whether a body near a corner may already turn. In a narrow gap it goes up to the corner first. |
| `PNGridPathSearch` | One question: A-star over the eight neighbours for a body of n x n cells, no diagonal past a blocked corner; an answer may be `Short` (the nearest place instead of the goal); then the chain of cells is pulled straight wherever the whole body fits, and the corners are moved off the walls. Pure C#, no Unity, so `Tests/EveEngine/PNGridPathSearchTests.cs` runs it |
| `PNGridGeometry` | How far a point or a straight stretch is from the nearest blocked cell |
| `PNGridPathPlan` | The window: a world with sides up to 160 cells (80 m) is searched whole; a bigger one 80 m around the body and its goal, then once 160 m. A goal beyond that is walked in stages |
| `PNGridPathWorker` | One search at a time on the thread pool, in order; no thread is left when there is nothing to do |
| `PNNavigationPump` | Hands the answers over once per frame |

Rules:

- `TryProject` and `StartProbe` tell the truth: a place beside the goal is not an answer. A goal beyond the widest window
  (about 150 m) counts as out of reach for a probe.
- Cells that change while a search runs: an answer they concern is searched again (at most three times), the others stand.
- Closing a world, replacing a request or ending the play answers or drops every waiting question at once; a late result is ignored.
- A clear straight way is taken without a search and without the four starts a frame (`lease.StraightRoutes`, `lease.SearchedRoutes` count both).
- **A goal nobody can stand on or reach** (WN2, RulesVersion 278): `PNEnemyMove.GoTo` leads the body to the nearest place it can reach (a metre nearer is
  worth a detour of ten: `PNGridPathPlan.DetourWorth`, so nobody walks round a lake to stand half a metre nearer) and then reports
  `Waiting`, which is **not** an end. It remembers that: the same goal costs no search until cells change (near: at once; elsewhere: at most
  one a second), the goal moves, or the body's locomotion or width changes; a goal that wanders within the same closed place costs at most one
  search a second. `new PNLocomotionOptions(stop, unreachable: PNUnreachableGoal.Fail)` keeps the old answer (`NoPath`) for a caller that has
  another place to try; movement tasks that choose their own points use it by themselves.
- No relocation, rotation, heights, off-mesh links or crowd avoidance. Physics and sight use the actor world's PhysicsScene.

The width of a body is its capsule's radius (or `PNEnemyMove`'s default of 0.2 m), up to 2 m of radius; a wider one is refused with an exception. A
body counts as a block of whole cells: it takes every door at least as wide as itself, measured in cells of the world. There is no profile any
more, and height is not looked at (the floor is flat, nothing hangs over it). Defaults in `PNNavigationSettings` are starting values, not measured tuning.

[Agent toolkit](../AI/PNAgentToolkitREADME.md) probes are independent full-path questions, one per actor load at a time, on the same budget; they do
not replace the request of the follower, and there is no fallback to walking straight.

## Grid navigation (2026-11-12, Docs/SandboxPlan.md G2; RulesVersion 139)

A world built from cell data (`Core/GridWorld/PNGridWorldREADME.md`) declares its navigation in the build context (`PNWorldBuildContext.SetNavigation(IPNNavigationSource)`) (a world without a declaration has no navigation). `PNWorldNavigation.Prepare` then calls `LoadGrid`, which keeps the source and reads its cells into tables when they are needed (never a physics scan), and the lease keeps its API (`TryProject`, `Start`, `StartProbe`; `radius` 0 = a body of one cell) so enemies, toolkit and `PNRoomDirector` run unchanged. Every stretch of a route is at least a body radius from blocked cells (a body or a goal that stands nearer is led off the wall first), and the corners radius + the enemy's `CornerTolerance` + 0.02 where there is room. Limits: flat floor (`LoadGrid` refuses heights).

## Locomotion (G12b)
Cells carry a terrain tag (`PNTerrainLayers.Tags`: land 0, others in barrier-layer order); a cell is walkable when it is in bounds and not solid. Each request carries the tag mask of the body's effective locomotion (`PNWorldNavigationLease.MaskOf(body)`), and the search tests the tags of the tables against it. `PNEnemyMove` re-paths when `IPNLocomotionSource.LocomotionRevision` changes and its obstacle cast ignores `Body.excludeLayers`. `solid` blocks every locomotion. The spawner service still prepares with the ground mask.

## Round bodies, and the end of a route (2027-01-02, Docs/Entity3DPlan.md E3)
A placed thing with a `round` body keeps its cells open, so path finding asks `PNGridNavigationSource.Closures` (`PNPathClosures`, counted per cell, kept by `PNGridWorldController`) as well: routes lead round it. Cells, collision and picture of the world do not change.
A route may end up to `EndpointTolerance` before a goal at the edge of a wall. The easing of `PNLocomotionOptions.SlowDistance` counts that gap; before, the body slowed to nothing short of the end and was reported stuck.
Friction: a body that walks below about 0.12 m/s is held by the default friction of the floor; `npc_walker` therefore has a material without any.

## Checks
`Tests/EveEngine/PNGridPathSearchTests.cs` (the search, routes walked in a small simulation), `Assets/Tests/Core/PNGridNavPlayReview.cs` (real enemies on the grid), `PNWalkRulesPlayReview.cs` (straight ways, goals out of reach, wide bodies; with `|arena` the monsters round an island) and `PNNavigationPlayReview.cs` (24 bodies after a walking goal and what that costs a frame; `|reviews` runs the existing reviews of cells and monsters in one Play Mode).
