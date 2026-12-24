# World navigation

Since 2026-12-25 (Docs/WorldNavigationPlan.md, step WN1) the path search is the game's own. The bought A* package 5.3.3 is still installed and
still works behind `PNWorldNavigation.UsePackage` (read when a world loads, off), only so `PNPathComparePlayReview` can compare the two; step WN3
removes it. Do not write new code against the package.

`PNWorldNavigation` owns the navigation of one authoritative play: one private lease per world, one worker for all searches, and the shared budget of
four path starts a frame (movement and probes take turns). Callers get copied positions, never cells or nodes.

| File | What it is |
|---|---|
| `PNGridPathTables` | One byte per cell (solid, no room for the body, terrain tag) in 32 x 32 tables, made on the main thread when a search needs them. **A table that was handed out is never changed:** changed cells make a new one (`Forget`), so the worker needs no lock. Even chunks share one table |
| `PNGridWay` | The straight way of a body with a width over cells: the search pulls routes straight with it, and `PNEnemyMove` asks it (`lease.Turns`) whether a body near a corner may already turn. In a narrow gap it goes up to the corner first. |
| `PNGridPathSearch` | One question: A-star over the eight neighbours, no diagonal past a blocked corner; then the chain of cells is pulled straight wherever the whole body fits, and the corners are moved off the walls. Pure C#, no Unity, so `Tests/EveEngine/PNGridPathSearchTests.cs` runs it |
| `PNGridPathPlan` | The window: a world with sides up to 160 cells (80 m) is searched whole; a bigger one 80 m around the body and its goal, then once 160 m. A goal beyond that is walked in stages |
| `PNGridPathWorker` | One search at a time on the thread pool, in order; no thread is left when there is nothing to do |
| `PNNavigationPump` | Hands the answers over once per frame |

Rules that hold for both searches:

- `TryProject` and `StartProbe` tell the truth: a place beside the goal is not an answer. With the own search a goal beyond the widest window
  (about 150 m) counts as out of reach for a probe.
- Cells that change while a search runs: an answer they concern is searched again (at most three times), the others stand.
- Closing a world, replacing a request or ending the play answers or drops every waiting question at once; a late result is ignored.
- No relocation, rotation, heights, off-mesh links or crowd avoidance. Physics and sight use the actor world's PhysicsScene.

`PNEnemyMove` validates the capsule against the profile radius and height on request. The small profile is not suitable for a larger boss (body
sizes are step WN2). Defaults in `PNNavigationSettings` are starting values, not measured tuning.

[Agent toolkit](../AI/PNAgentToolkitREADME.md) probes are independent full-path questions, one per actor load at a time, on the same budget; they do
not replace the request of the follower, and there is no fallback to walking straight.

## Grid navigation (2026-11-12, Docs/SandboxPlan.md G2; RulesVersion 139)

A world built from cell data (`Core/GridWorld/PNGridWorldREADME.md`) declares its navigation in the build context (`PNWorldBuildContext.SetNavigation(IPNNavigationSource)`) (a world without a declaration has no navigation). `PNWorldNavigation.Prepare` then calls `LoadGrid`, which keeps the source and reads its cells into tables when they are needed (never a physics scan), and the lease keeps its API (`TryProject`, `Start`, `StartProbe`, `ProfileId`, `Radius`, `Height`) so enemies, toolkit and `PNRoomDirector` run unchanged. Every inner stretch of a route is at least a body radius from blocked cells, and the corners radius + the enemy's `CornerTolerance` + 0.02 where there is room (`PNGridPathRefiner` holds the geometry; its `Refine` only serves the package). Limits: flat floor (`LoadGrid` refuses heights), one profile per world.

## Locomotion (G12b)
Cells carry a terrain tag (`PNTerrainLayers.Tags`: land 0, others in barrier-layer order); a node is walkable when `Passable` (in bounds, not solid, clearance). Each request carries the tag mask of the body's effective locomotion (`PNWorldNavigationLease.MaskOf(body)`), and the search tests the tags of the tables against it. `PNEnemyMove` re-paths when `IPNLocomotionSource.LocomotionRevision` changes and its obstacle cast ignores `Body.excludeLayers`. `solid` blocks every locomotion. The spawner service still prepares with the ground mask.
