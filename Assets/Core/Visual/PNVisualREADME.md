## Current: Lorica deadline and mirror snapshots (2026-11-01)

`PNVisualBody` now reads fractional Buff timing each Feed. Strings lower during the final .8 Buff-clock seconds, attach when the Buff actually ends and recover immediately; no extra .8s after break. Short breaks shorten lowering; reapply can retract it, early removal attaches immediately, time stop holds progress. `PNVisualStringState.SyncLowering(progress)` / Set.SyncLowering use external absolute [0,1] progress, refuse invalid values and avoid automatic double Advance. Cut/entrance/ordinary Lower remain automatic. Hurt does not override an ongoing break stun; body hold timers follow actor clock. Facing uses only the Buff permissions, with no actor/recover lock per user decision.

`PNVisualReflectionCapture.Capture(actor,camera)` draws the current pose mesh/material/property block into an owned transparent GPU RT through the capture-only `LoricaSnapshot` pass (same baked/raw ink/shadow fragment). It computes body art bounds from current visible vertices, not culling bounds with StringReach. Strings, ground shadow, weapons outside the rig and VFX are absent. The snapshot is frozen and owns its RT; borrowed actor mesh/material/page are not destroyed. The two normal renderer passes are unchanged. Shared `PNLoricaPresentation` triggers Mirror VFX on real positive-to-zero Lorica transitions independently of HUD visibility; initial zero baseline does not replay a historical break.

Native checks: `PNLoricaRigPresentationChecks.Run(output)`, `RunIntegration(output)`; report/evidence: Docs/LoricaRigImplementationReport.md. Native Editor evidence does not establish Player/AI/LAN/mobile or performance.

# Visual (rig puppet), RulesVersion 110

EN: Players and humanoid enemies are drawn as a **rig puppet**: a skeleton of parts (head, chest, hips, thighs, shins, face) driven by data. Everything is JSON + PNG interpreted by code at run time: no Animator, no AnimationClip, no bone GameObjects, no atlas baked in the Editor, so a mod ships only JSON and PNG. Design record and decisions: `Docs/VisualPlan.md`. Authoring tools: `ArtSource/VisualDemo` (the humanoid demo and the PNG/SVG pipeline) and `ArtSource/RigTool` (general editor, exports the JSON below).

VI: Người chơi và quái hình người được vẽ như **con rối rig**: bộ xương các part do dữ liệu điều khiển. Toàn bộ là JSON + PNG do code xử lý lúc chạy (không Animator, không clip, không GameObject xương, không atlas bake), mod chỉ cần JSON và PNG.

## Rig runtime features: free skeletons, springs, IK, lattice, skin, curve handles (2026-11-01, RulesVersion 109-110)

Plan: `Docs/VisualRigRuntimeImplementationPlan.md` (+ Guide). All fields are optional; old content is unchanged. Nothing goes on the wire (the pose is derived locally). Unknown fields are refused, limits are refused not clamped (`PNVisualLimits`).

- **Drawing box** (`drawBounds` on the rig: `width, height, bottom`): the mesh/culling box of a puppet that is not humanoid-shaped; `PNVisualActor.FitBounds`. Absent = the humanoid default.
- **Spring chains** (`dynamics` on the rig: `bone, channel rot|bend, tip[x,y], stiffness, damping, gravity, inertia, limit`; at most one per bone, `MaxDynamics`): Verlet at a fixed 1/120 s step (<= 8 steps, a gap over .25 s or a 3 m teleport resets), result = a signed angle added to the bone (`rot`) or to its bend (`bend`, adds 2 theta). The actor feeds the body's own movement (`FeedBodyMotion`, only when dt > 0, so `Tick(0)` stays idempotent). A motion may scale it with `dynamics` 0..1 (default 1). Bone chain is solved in the order: tracks -> IK -> springs per bone as the chain is built.
- **IK** (`ik` on the rig: `id, bones[1..2], tip, target, bend positive|negative, mix`; `MaxIk`): one bone turns to a goal, two bones use the law of cosines; the target bone may not be in or below the chain; out of reach = stretched straight (no NaN). A motion fades it with `ik:{id:{keys}}` (mix 0..1).
- **Lattice** (part `grid{cols,rows}` <= 16 cells / 289 vertices, `lattice{cols,rows}` 2..6 points; motion `deform:{slot:{"<col>_<row>":{x,y}}}` curves): bilinear control grid over a gridded part. A grid part is drawn with 4 corner vertices first (BL, BR, TR, TL, so shadow code that reads the first vertices keeps working), segments stay 1, a grid part cannot be a free part.
- **Skin** (part `skin{bones[<=8], weights auto|explicit, falloff}`): vertices (row-major from top-left) follow several bones; `auto` = weight by distance to the bone segment with falloff, `explicit` = up to 4 influences per vertex. Bound at Bind from the rest pose, so at rest a skinned part equals its grid. Limit `MaxSkinVerticesPerActor` 4096.
- **Bezier handles on curves** (2026-11-01, RulesVersion 110; `Docs/VisualCurveHandlesPlan.md`): a key may carry a third element, `[time, value, [cx1, dy1, cx2, dy2]]`, the handles of the segment that starts at that key. `cx` is a fraction (0..1) of the segment's length in time; `dy1` / `dy2` are value offsets of the two control points from the segment's first / last key (so a flat segment can bump and moving a key keeps the shape). A segment without handles uses the curve's `ease` exactly as before (old content is unchanged, `PNVisualCurve.Handles` is null); a segment with handles ignores `ease`. Refused: a handle on the last key, not four numbers, `cx` outside 0..1, `dy` beyond the coordinate limit. `[1/3, 0, 2/3, 0]` is the smooth ease; `[1/3, d/3, 2/3, -d/3]` (d = value change) is the straight line. Sampling (`PNVisualAnimator.Bezier`): Newton on x(u) from u = k, six steps at most, bisection inside a bracket when a step leaves it; the algorithm is part of the content contract, so changing it counts as a format change. Applies to every curve (bone tracks, `deform`, `ik` mix, slot-track alpha / sy). Measured: largest difference from a bisection reference 0.0067 of 40 (1.7e-4), 0 bytes per frame, +0.006 ms/frame pose-only for 128 actors with a handle on every key of the humanoid content (Editor Mono). The test creature's `bounce` state uses them.
- **Test creature** (forbidden, `project_n:visual_creature_test`, rig `project_n:creature_test`, art made by `ArtSource/VisualDemo/make_creature_test.py`): body, tail (spring), orbiting stars, flag (lattice), ribbon (skin + springs), two-bone feeler (IK).
- Checks: smoke `PNVisualDynamicsTests`, `PNVisualIkTests`, `PNVisualGridTests`; native `PNVisualEditorChecks.RunCreature()` and `RunFeatures()` (frames in `G:/ProjectN_Camera/RigRuntime`); Player probe `-pn-menu-play-creature` (`PNCreaturePlayReview`). The part shadow (`PNVisualActor.Casts()`) is a separate system and was not touched.

## Parts of the code

| Type | Where | Role |
|---|---|---|
| `PNVisualRigDefinition`, `PNVisualPartDefinition`, `PNVisualBuildDefinition`, `PNVisualMotionDefinition`, `PNVisualMotionSetDefinition`, `PNVisualExpressionDefinition`, `PNVisualAppearanceDefinition` | Core (`Assets/Core/Visual/PNVisualDefinitions.cs`) | The data. Hard limits are refused, never clamped (`PNVisualLimits`). |
| `PNBuffContentBatch` partial (`PNVisualContentJson.cs`) | Core | JSON of the seven registries inside `extensions.project_n`: `visualRigs, visualParts, visualBuilds, visualMotions, visualMotionSets, visualExpressions, visualAppearances`. Unknown fields refused, references checked (pending batch + registries + pack dependencies). Registry names `visual_*` are in `PNContentModule.Register`. |
| `PNVisualAnimator`, `PNVisualBend` | Core, pure C# | One puppet's pose (and the strip geometry of a bent part): `Play(state)` (base motion, blended from the pose being shown over `blendIn`; an overlay adds on its bone mask), `SetPhase`, `SetExpression`, `Advance(dt)` in entity-clock seconds, `Evaluate()` fills bone/slot affines (metres, y up, mirrored when `FacingLeft`) and socket positions. No allocation per frame. |
| `PNBodySettings.Visual / Build` | Core | `data.body.visual` = appearance id, `data.body.build` = `short|normal|tall` (`project_n:build_<name>`). Absent = the prefab's own sprite, unchanged. |
| `PNVisualPacks`, `PNVisualPage`, `PNVisualRuntime`, `PNVisualActor`, `PNVisualSystem` | Game (`Assets/Game/Visual/`) | PNG source per pack folder (`EveGameRuntime.OnContentPublished` publishes the packs), one GPU page per (appearance, ink, flavour) with its own materials, one mesh per actor (a quad per part, or `segments` strips for a bendable part; vertex order = draw order), one loop for every actor. |
| `PNVisualBody` | Game | On the entity prefab: `Begin` (factory, after configuring) switches the authored sprite off, creates the actor, applies the build's capsule (feet stay put) and shadow; movement and replicated health drive idle / walk / run / hurt / dead; `Clear` restores everything (pool-safe). |
| Shader `PN/VisualActor` | `Assets/Game/Visual/Resources` | Unlit, pass `Universal2D` (the project's default renderer is the URP 2D Renderer; a pass tagged only `UniversalForward` is not drawn). Part colour and alpha in the vertex colour (sRGB, converted), whole-actor flash and fade in UV1. |
| `PNCameraFacing`, `PNCameraFacingSystem`, `PNCameraFacingTarget` | Core / Game | Turning to the camera is a separate system (Eve's billboard, the Visual actors, props). The actor's object carries a `PNCameraFacingTarget` with its feet as the anchor. |

## Data in short (units: art pixels, y down; `pixelsPerMeter` of the rig converts once)

- **rig**: `id, pixelsPerMeter, facing:"right", capsule{height,radius}, extends?, bones[{id,parent,at,scale,scaleGroup}], slots[{id,bone,layer,face,blink,at}], sockets[{id,bone,at}]`. Exactly one root. A child's offset uses its parent's draw scale (rest scale x build group x track scale), never an accumulated one.
- **part**: `id, image (relative .png, no ".."), pivot, tint (none|skin|eye|hair|dye1|dye2), variants{name: png}, segments (1..16, default 1), axis (y|x, default y)`. **Bendable part**: with `segments` > 1 the image is cut into strips along `axis` and the bone's `bend` / `sway` tracks curve it from the pivot outwards (a fox tail, a cloak, a tentacle): the tangent turns by `bend * s/length + sway * sin(2 pi s/length)` degrees, so `bend` is the total turn of the far end (C shape) and `sway` an S shape; a pivot in the middle bends both halves; the part keeps its length. A `wave` on `bend` and `sway` with different `phase` gives a travelling wag. Children attached to a bent bone do not follow the curve (a tuft at the tip needs its own bone and track). Plain parts are unchanged.
- **build**: `scaleGroups{group:[x,y]}, capsule{height,radius}` (multipliers). (The build `shadow` factor was removed 2026-11-13; the soft ground shadow is `body.shadow` + `PNGroundShadow`, not the build.) Short 0.85/0.9, normal 1/1, tall 1.15/1.25.
- **Slanted drawn shadow** (2026-12-11, Docs/PlaceablePlan.md 10.13): besides its soft ellipse, `PNGroundShadow` draws the body's `PNVisualActor` mesh once more through a matrix that lays it on the found ground from the feet (object x along the ground, object y leaned by `PNDrawnShadows.Direction`; the mesh origin is the feet), shader `Hidden/PN/VisualShade` (atlas alpha clamped to the part rect x vertex alpha x the fade `effect.y`; dissolve is ignored), stencil bit 128 shared with the placed things' shadows. While it draws, the soft ellipse is hidden (two shadows looked odd, plan 10.14; `Slanted` true); a body without an actor or with `PNDrawnShadows.Puppets` off keeps the ellipse. Off with `PNDrawnShadows.Puppets`/`Enabled`, `body.shadow` false or `Suppressed`; `body.shadow.opacity` scales it. A check that renders a camera by hand calls `PNGroundShadow.DrawSlantedAll(camera)` first. A body must be in its world's scene (the ground ray uses the body's physics scene) or it has neither.
- **motion**: `kind pose|flipbook, clock time|phase, duration, loop, blendIn, blendOut, channel base|overlay, mask, noModifiers, speedScale, tracks{bone:{rot,x,y,sx,sy,bend,sway: {keys,ease} or {wave}}}, slotTracks, events, frames, fps`. `bend` and `sway` are degrees within +-360 (additive in an overlay; `sx`/`sy` multiply). `"current"` as the first key starts from the pose being shown (skill strikes; use with `clock:"phase"`). Overlay values are added on the mask.
- **motion set**: `states{name: motion id}`, `modifiers{breathe, blink}`. **expression**: per face slot `variant, sx, sy, ox, oy, rot`. **appearance**: rig, motion set, build, expression, colours (`#RRGGBB[AA]`), slots -> parts, free parts, hide, `blushAlpha`, socket overrides.
- Base content: `StreamingAssets/BaseContent/visual/humanoid.json` + `humanoid/*.png`, written by `ArtSource/VisualDemo/export_content.py`. The test character `project_n:visual_hero` (forbidden, movement only) uses prefab `project_n:visual_test`.

## Add a motion / a part

- Motion: edit it in `ArtSource/RigTool` (or `ArtSource/VisualDemo` for humanoid poses), export the JSON, put it in a content document (or `humanoid.json`), add the state to the motion set. Gameplay calls `actor.Play(state)` and, for skill motions, `actor.SetPhase(0..1)` from the skill's own timeline.
- Part (equipment, hair): add the PNG beside the JSON, a `visualParts` entry, and fill a rig slot or a free part (`bone, at, layer`) in the appearance. A mod does the same inside its own pack folder (the part's id namespace is the pack).

## Ink-on-paper look (2026-10-30)

The art style is a drawing in ink on paper (a reference: Don't Starve), not a cut-card object. It is NOT computed per frame: when a page is built, every image on it (parts and
their variants; a mod's PNG too) goes through `PNInkBake` (`Hidden/PN/VisualInkBake`) on the GPU. The marks that are fixed to the image
(grain, colour wash, dry ink, sparse hatching, a faint second contour, a broken offset contour, cut-edge ink) are baked into it with the "Strong Ink" values, expressed at a
reference scale of 6.17 art pixels per screen pixel (1630 px/m art, about 264 px/m on a 1080p screen). Each image gets a 16-art-pixel border so the marks can leave the
silhouette (the same 16 px that `PNVisualActor` adds around every quad); `PNVisualPage.TryGet` still returns the ORIGINAL image rect and size. `PNInkBake.BakeInto` (GPU to GPU) is the one
way to bake; grounds and placed things use it too. Edge widths are therefore fixed in art pixels: a close-up shows heavier contours, as intended.

`PN/VisualActor` has a `PN_BAKED` variant (`multi_compile_local_fragment`) that only does part tint, the overlap shadow, flash and fade; without it (`PNVisualPaperSettings.BakeInk = false`)
the shader computes the same marks itself (the shared `PNInkCore.hlsl`, anchored to the picture, so the hatching sits where a baked page has it; widths stay in screen pixels), at about 4 times the GPU cost for a crowd (7.7 vs 2.0 ms for 112 overlapping puppets at 1080p on a GTX 1650 Ti, Editor batch). UV0 is the atlas
coordinate, UV1 is flash/fade, UV2 the tile bounds (the border-inclusive rect when baked), UV3 the part's layer (x) and a flag that the vertex samples the pre-baked shade texture (y).

Overlap shadow between the parts of a puppet (a higher part darkens the lower part where they overlap; never the background) is a player setting: the saved `paperShadow` preference (`settings.json`, schema 6; the "Part shadow" row of the Settings view, which offers all but `All`) that `PNSettingsService` writes into `PNVisualPaperSettings.Mode`
(`PNPaperShadowMode`, in `Assets/Core/Settings`): `Off`; `KeyActors` (the player and bosses, `PNVisualActor.KeyActor`); `Actors` (every actor in view, the default); `All`; `Baked`. The dynamic modes pass up to
128 caster triangles per actor in a MaterialPropertyBlock (over the cap: bent parts cast with coarser strips, then the smallest parts stop casting, one warning per appearance); an
actor without the dynamic shadow uses a twin material with no block, so it can batch. `Baked` computes the shadow once at the rest pose on the GPU into copies of the receiving parts
(`PNVisualShade`, `Hidden/PN/VisualShadeBake`, cached per appearance + build) and costs about the same as no shadow; it does not follow a bent cloak or a mirrored actor and part
variants are not shaded. Which parts cast is still the Starweaver slot names (`PNVisualActor.Casts`), to become a data flag.

Only what is in view is worked on: `PNVisualSystem.Tick` tests every actor's bounds against the view plus a margin (12 percent, 5 percent hysteresis); outside it the animator only
advances, the pose is evaluated on demand (`Animator`, `TryGetSocketLocal`) or on re-entry, and no mesh or caster data is written (0.004-0.012 ms a frame for 96 puppets).

Loading: the page build is stepped under the loading cover (`PNShaderWarmup.Begin` queues `PNVisualRuntime.BeginPreload`, `Pump` does 6 ms of it a frame, `IsDone` and `Fraction` include
it); in the `Baked` mode it also computes the shade of the (appearance, build) pairs the content's characters spawn. An actor that binds earlier finishes its OWN page at once; the rest goes on. The shaders
(`PN/VisualActor` with and without `PN_BAKED`, both bake shaders) are registered in `PNShaderWarmupContent`.

Checks (main Editor, Edit Mode, preview scenes; set `PN_BAKE_SKIP_GPU=1` to skip the timing tables): `PNVisualBakeCheck.Run()` 5, `PNVisualShadeCheck.Run()` 15,
`PNVisualCullShadowCheck.Run()` 26, `PNVisualPreloadCheck.Run()` 16 (it runs `PNShaderWarmupEditorChecks` too), `PNVisualShadePreloadCheck.Run()` 10. A Windows Mono Player of the
Hall was run once from a clone: the Starweaver draws with the ink look and the loading cover hides the page build. Not measured: mobile/Android/IL2CPP, coop, characters other
than the Starweaver, a mobile Player for the Settings row (a Windows Player opened the view and changed the setting).

## Ink and shadow settings: the pages, the epoch, re-attaching actors (2026-10-31)

The ink look is a player setting next to the shadow (`inkMode` in `settings.json`, schema 7; `PNInkMode` in `Assets/Core/Settings`: `Baked` (default, also the mobile default), `LiveKeyActors`, `LiveActors`,
`LiveAll`). Shadow and ink are INDEPENDENT: every shadow choice works with every ink choice. Both change only in the Title and the Hall (`PNSettingsService.VisualLookChangeAllowed`); the Settings view locks the
two rows with a reason in a run and in a lobby.

**Inks** (RulesVersion project_n:271, Mod API 11, Docs/InkPlan.md IK1). One registry `inks` (`PNInkDefinition`, JSON field `inks`) for puppets, grounds and placed things: `id`, `description`, `color` and 14
numbers (`pressure`, 0 to 1: how unevenly the hand presses along the contour; 0 = an even line, except on 3D models, whose contour is uneven unless another number is given); a field left out takes the number of the puppets' ink. Base inks: `BaseContent/world/inks.json` (`project_n:ink.puppet`, `ink.placeable`, `ink.ground_light / _medium / _strong`). Any of them may be named by
any ground or placed thing. A puppet names its own in `visualAppearances[].ink`: no field = `ink.puppet`, `null` = no ink (`PNInks.None`); read it with `PNInks.Of(hub, appearance)`. A pack replaces a base ink through `base:ink.*` (JSON `overrides` with registry `inks`, or
`context.Override<PNInkDefinition>`), so readers ask `PNInks.TryFind` / `PNInks.Puppet`, never `hub.Inks().TryGet`. The `base:` names are published in code before the JSON is read (`RegisterBase(..., fromContent: true)`):
content without the file just has no such name, and puppets then take the default numbers. A new base ink goes into both the JSON and `PNInkIds.Base`. The picture is compared with `Tests/Core/PNInkBaseline.cs`.

**Ink patterns** (RulesVersion project_n:272, Docs/InkPlan.md IK3b). Registry `inkPatterns` (`PNInkPatternDefinition`, `PNInkPattern.cs`): the shape of the hatching marks; an ink names one in `pattern` (no field =
`project_n:pattern.hatch`, the ordinary strokes, replaceable as `base:pattern.hatch`). Kind `lines`: `spacing, angle, width, waver, light`; kind `image`: `image` (a square PNG of 16 to 512 that repeats, black = ink, `"ns:path"` names
another pack), `lightImage`, `size` (metres on a puppet), `angle`; both: `wear`, `color`. Kind `lines` may have `cross: { angle, below }` (InkPlan IK3c): a second layer, `angle` degrees from the first, on paint darker than `below`; the base hatching has one (70, 0.12). No base part uses `inkAngle` and no base ink `pressure`. `visualParts[].inkAngle` turns the marks of one part (degrees, counterclockwise); a picture on two parts at two angles is on the page twice. Where the marks are strong stays with the ink's `hatch` and `hatchCoverage`; a ground ink has `hatch` 0 and a placed thing needs `look.hatch`,
so a pattern there shows nothing until that is set. On grounds and placed things marks grow with the strokes of the ink. At most 32 pictures; they share one texture array per content session (`PNInkPatternImages`). A picture
that cannot be used is said once and drawn as ordinary hatching. Read with `PNInkPatterns.Of(hub, ink)`; `PNInkBake.PresetOf(hub, ink)` carries it to all ink shaders (`PNInkMarks` in `PNInkCore.hlsl`).

**Ink editor** (`Tools/Project N/Ink Editor`, Edit Mode, Docs/InkPlan.md IK3a): the pattern of an ink, the numbers of the pack's own patterns, import of a pattern picture; the numbers and colour of the inks of a pack, with a row of what wears the chosen one, saved against edited, drawn by the game's own
code and camera. Save rewrites only the changed values in the ink's own file (`PNInkFile`); for the base pack raise RulesVersion by hand. Check: `PNInkEditorCheck.Run(dir)` (Tests/Core/Editor), with the window closed.

A `PNVisualPage` (InkPlan IK2a, 2026-12-17) holds the pictures of ONE appearance in ONE ink on one GPU-only `RenderTexture`, baked (shader `PN_BAKED`) or live (the plain pictures), with its materials and shade tiles.
**Size (IK2b, 2026-12-17):** the marks are drawn at the full size of the pictures, then halved on the card (colour weighted by alpha) into a page of 1/2 (PC) or 1/4 (phones) with its own mips, trilinear, `MipBiasOf` a little
crisper than the card's choice. `page.ArtPerTexel` (2 or 4; shader `_ArtPerTexel`) = art pixels under one texel. **Whoever counts in texels of a page (a glow width, an outline cap, a lookup step) must count in art pixels: texel size /
`_ArtPerTexel`**, and an effect that borrows the texture sets `_ArtPerTexel` with it (`GuraEcho`, `GuraGlow`). `TryGet` still gives the size in art pixels. Tiles sit on a 16 art px grid, so no mip of a tile reaches its neighbour's drawing.
`PNVisualPage.SizeOverride` / `MipBiasOverride` are for checks and previews (release the pages after a change); `PNInkBaseline.Motion(pixelsPerMetre, live, names)` measures flicker (contrast over 1) against softness (under 1).
Both flavours share one layout: each picture with a 16 px transparent border, packed from the PNG headers on the smallest page up to 4096 texels. A page that cannot be made (too large, a missing PNG) breaks only
that appearance and the error names it. A picture that another page of the session already has in the same ink is copied on the card, not read again. `PNVisualRuntime.PageFor(hub, appearance, live)` makes a page on demand;
`BeginPreload` queues the flavours the current mode needs (baked -> baked; live key actors -> both; live actors/all -> live). The live material gets the ink's numbers through `PNInkBake.ApplyLive`.
**Leases:** the session, every actor and every effect that keeps the picture after its puppet (a frozen pose) `Hold()` the page and dispose the lease; the last one destroys the page with its materials. An effect that reads
`actor.Renderer.sharedMaterial` every frame needs no lease. Never destroy a page texture or cache it without one. **A lost picture** (a phone app put aside): `PNVisualSystem.Tick` -> `PNVisualPage.RestoreLost` draws it again in place.
An actor picks its flavour from `PNVisualPaperSettings.UsesRaw(KeyActor)`; `KeyActor` flipping under "live: player and bosses" re-attaches it at once (`Rebind`).

Saving a changed look in the Hall: `PNSettingsService.VisualLookChanged` -> `PNVisualLookApply.Request` starts a Custom transition cycle on the same world (the loading cover) and `PNVisualRuntime.BeginRebuild`.
`PNShaderWarmup.Pump` drives `RebuildStep` (6 ms a frame; `IsDone` and `Fraction` include it): only the pages the new settings lack are built (often none: both flavours may be there), while the old ones still draw, then
the missing shade tiles (Baked shadow only), and in ONE frame `Epoch++` and `PNVisualSystem.RebindAll()` re-attach every actor (`PNVisualActor.Rebind`: uv rects, material, shade; animator, pose, flash, fade, facing, strings
stay) and the session lets go of the flavour nobody needs. In the Title nothing runs; the next load builds the right pages. Shade tiles are copies of the page the actor uses and belong to it (one set per build),
and the live ink path samples the shade texture when a vertex is flagged shaded (`gShaded` in the shader), so the pre-baked shadow works with live ink.

Checks: `PNVisualPageCheck.Run()` (a tile from a PNG, from another page and without the card's copy are the same; leases; two contents; a lost picture; nothing left).
Checks: `PNVisualRebindCheck.Run()` (epoch, key-actor flip, poses kept, frames, shadow on both flavours, pooled reuse, old textures destroyed, 0 bytes).

## Puppet strings (2026-10-31, RulesVersion 105)

The stars hang puppets by strings. Data (`extensions.project_n`): `visualStringShapes` (how the line runs: `leave`, `leaveDistance`, `curve`, `slack`, `sway [amp,freq]`, `width [root,top]`, `length "toTop"|metres`,
`segments`), `visualStringColors` (`core`, `halo`, `knot`, `alpha`, `fadeTop`), `visualStringStyles` (a named bundle: `shape`, `color`, `lean`, `entrance` none|slumped|lowered, `extends` up to 4 deep) and the
`strings` list of an appearance (`{style | shape+color, socket, offset, lean}`, at most 4). `PNVisualStringResolver.Resolve` is the one place of precedence (style chain, base first, then the entry);
the run-time API calls it too. Limits are refused, never clamped (segments 4..48, width 0.002..0.08 m, sway amplitude <= 0.05 m and frequency <= 5, slack <= 0.2, length <= 20 m, 64 entries a registry).
Launch set: shapes `straight`, `drape`, `slack`; colours `star_white`, `silver`, `dark_cord`; styles `puppet_main`, `puppet_drape` (`BaseContent/visual/strings.json`). The Starweaver has a head string and a
tassel string (socket `tail_tip` on the `hatStar` bone). Names: the socket is a place on the rig, the shape is how the line runs, the colour is a palette, the style is a role; none names a body part.

Core (pure, smoke-tested): `PNVisualStringParams` (a spec as numbers, blendable), `PNVisualStringPath.Sample` (the line in the camera plane, mirrored with the facing), `PNVisualStringState`
(Hidden / Lowering / Attached / Cut with a blend towards a new target). Game: `PNVisualStringSet` (what one actor owns; `AddString`, `RemoveString`, `SetString`, `SetStringColor`, `SetStringShape`,
`SetStringsColor`, `CutStrings`, `LowerStrings`, `ShowStrings`, `HideStrings` on `PNVisualActor`; a fifth string and an invalid handle warn once) and `PNVisualStringSystem`, which draws every string of every
actor in view as ONE mesh with ONE material (`PN/VisualStrings`, passes `Universal2D` + `UniversalForward`, registered in the warm-up): a camera-facing ribbon per string up to the top of the view, preallocated
arrays, 0 bytes a frame (2026-10-30 recheck: 0.338 ms for 32 strings, 2.539 ms for 224 in the Editor; idle crowd, not a Player/mobile budget). An actor with strings keeps updating while its strings are on screen. Strings are presentation only: no collision, nothing replicated.

Gameplay link (`PNVisualBody`, from replicated data only): a Lorica break (`project_n:lorica_break` in the buff presentation snapshot, polled at 10 Hz) cuts the strings and plays `stun`; when it ends the strings
are lowered again (0.8 s) and then the puppet is pulled up to idle; death cuts the strings and revival shows them; a new puppet with `entrance: slumped` starts in the `stun` pose, the strings come down (0.9 s)
and pull it up (no entrance while the local loading cover is up). The pull-up plays the `recover` motion (from the slump, rising past the hover and settling, 0.9 s; a rig without it goes straight to idle). The Starweaver's cast motions `cast_weave` (0.95 s) and `cast_constellation` (2.4 s) are played by `PNStarweaverCastAction` through `PNVisualBody.PlayAction` (the body holds the locomotion states until `EndAction`, a Lorica break or death); they and `recover` are authored keyframes in `ArtSource/VisualDemo/starweaver_actions.py` (patches `starweaver.json`; `export_starweaver.py` imports it, so a re-export keeps them and the `tail_tip` socket and strings). Checks: `PNVisualStringTests` (smoke, 74),
`PNVisualStringsCheck.Run()` (frames, one draw, allocation), `PNVisualEditorChecks.RunStringsGameplay()`.

### String batch lifetime in the Editor

`PNVisualStringSystem.Release` disables drawing immediately before deferred destruction; subsystem reset releases previous resources before clearing references. `PNVisualSystem.Prune` releases the batch when no actors remain. Editor-only `PNVisualStringEditorLifetime` releases before assembly reload, quitting and Play/Edit transitions, and sweeps orphaned batches after reload. Recovery matches exact transient host/mesh/material names, HideAndDontSave and PN/VisualStrings, excludes persistent assets and the current live renderer. This repairs old hidden meshes whose static references were already lost; it does not remove active puppet strings or authored objects. `PNVisualStringLifetimeChecks.Run` verifies orphan host/mesh/material retirement, preserving the live pair, batch recreation and zero renderers after the last actor. A native actual assembly-reload check also seeded one orphan and observed zero afterwards (2026-10-30).

### String presentation effects (2026-10-30, RulesVersion 106)

Main implementation, preserving the registered shape/color/style API. Base shapes taper linearly to one third of the root width at the top (root widths unchanged). `PNVisualStringEffects` is internal Game presentation state: a damped bend against world X/Z velocity, a short hit ripple moving upward, sparse falling dust, and a faint single afterimage under motion. No ruler ticks or travelling star beads. Actor Tick feeds actual world position, so replicas and custom actors use the same path; `PNVisualBody` pulses only on a living entity's replicated health decrease. It adds no network messages, gameplay effects, content schema fields or public mod API.

Sway, spring, ripple, trails and particles advance on the actor clock, including pause. Each string has six preallocated dust slots; idle emits none, movement emits sparsely, hit/cut/lowering completion can emit a bounded burst. Hide/remove/reuse clear effects, a >3 m position jump resets them, and a >0.25 s catch-up settles them instead of simulating an unstable spring. Root history is observed when drawn. All ribbons, dust quads and afterimages share the existing mesh/material, with one extra vertex UV channel. Optional effects reserve remaining primary ribbons first and are skipped at the 65,000-vertex cap. This preserves 128 puppets x 4 primary strings x 48 segments; optional effects can disappear in a full batch. Existing view culling applies; mobile/Player/coop appearance and GPU cost of these new effects have not been measured.

Fresh checks: `PNVisualStringTests.PresentationEffects` (idle, motion, bounds, pause, settle, catch-up, reuse); `PNVisualStringEffectsCheck.Run/RunCapacity` (120 captured native frames, 300 active tick/draw frames at 0 B, hide cleanup, both renderer paths, 512 maximal primary ribbons retained); existing `PNVisualStringsCheck.Run` 22 and `PNVisualEditorChecks.RunStringsGameplay` 17. The latter checks Lorica/entrance/reuse; the new render fixture invokes the hit presentation directly, not a network session. Artifacts: `.utmp/StringEffects20261030/Frames`, `strings-main.gif`, `native-final.txt`.

## Glows: light on a puppet's own paint (2026-11-29, RulesVersion 203)

Nothing is redrawn: `PN/VisualActor` lights the paint that matches, in place, so it follows bends and is still covered by the parts in front.

Content, `extensions.project_n.visualGlows`:

```json
{ "id": "project_n:gura_burst_hair", "parts": ["hair_front", "hair_loop_near"], "key": "#50a8e8",
  "color": "#00b3ff", "core": "#bdfaff", "tolerance": 0.5, "amount": 1, "spill": 1, "spread": 1, "priority": 0,
  "rise": 0.35, "release": 0.5, "pulse": { "depth": 0.2, "rate": 0.83 } }
```

- Only `id` and `color` are required. `parts` = bone ids (free parts) and slot ids; absent = the whole puppet. `key` = the paint that lights (by hue); absent = all paint but the black ink. `spill` = bleed onto the paint around, `spread` = how wide (0.25..3). Limits are refused, never clamped.
- Every glow is also a **look** of the same ID (path: lowercase, digits, underscores, at most 24). Name it in `stateEffects[].look` (one ID or a list of up to 4), `perform.look` or `skill.SetLook`. No code, no network data: the look rides the entity's picture. A picture that reaches a machine before the body there has loaded (someone who comes later) is kept and drawn when the body is ready.
- Several glows at once: on different parts they all show; on one part the higher `priority` wins, then the newer (no blending).
- Code (view only): `PNVisualActor.AddGlow(PNVisualGlow)` returns a handle; `SetGlowAmount`, `RemoveGlow(handle, now)`, `ClearGlows`. The actor animates rise, pulse, blink and fade on its own clock. A new `Bind` drops all glows.
- Optional `"warning": { "state": "<Ability state>", "seconds": 2 }` blinks in the last seconds of that state (Gura does not use it). It blinks only where the Ability is known (the host and the owner); others see a steady glow.
- A puppet that never glowed keeps its vertex layout (uv4..uv7 are made on the first glow).
- A body without a puppet draws nothing.

## Worn solids

`extensions.project_n.visualWorn`: a 3D thing made of flat rings, bars and darts that hangs at a socket of the puppet, behind it (a clock, a halo). An appearance names up to 4 in `worn`. All fields with their meaning: the head of `PNVisualWorn.cs`; example: Kronii's clock in `BaseContent/visual/kronii.json`.

## Bodies in 3D (2027-01-02, RulesVersion 290-292, Mod API 17)

`extensions.project_n.visualModels[]`: `id`, `description`, `model` (a `.glb` of the pack with bones, weights and clips; `PNGltf.ReadBody`), `height` (metres), `capsule`, `ink` (a registered puppet ink; a large body wants a larger one), `anchor` and `sockets` (bones), `lean` (how far it leans to the camera), `states` (`clip`, `loop`, `speed`, `stride`, `blend`). Limits: `PNBodyLimits` (12,000 vertices, 64 bones, 32 clips). `body.visual` of a character names an appearance or one of these ids; `body.build` is refused with a 3D body.
`IPNBodyPicture` is what draws a body: `PNVisualActor` (puppet) or `PNModelActor` (3D). `PNVisualBody.Picture` is either; `PNVisualBody.Actor` is the puppet or null. State names are the puppets' (`idle`, `walk`, `hurt`, `stun`, `die` ...); a missing one falls back. Paper and contour come from the shared ink (`PNSolidInk.hlsl`), worked out on the body itself; its picture is sorted by one depth, that of its feet. A model that cannot be read is drawn as a plain block. Example: `visual/orlo.json`, model made by `ArtSource/Body3D/build_orlo.py`.

## Ink swaps: another ink for a while (2026-12-17, RulesVersion 274, InkPlan IK4)

Content, `extensions.project_n.visualInkSwaps`: `{ "id": "my_pack:charmed_ink", "ink": "my_pack:ink.charmed", "priority": 10 }` (`priority` -100..100, default 0; at most 256 swaps).

- Every swap is also a **look** and a **Buff presenter** of the same ID. Name it in a Buff's `"presenter"`, in `stateEffects[].look`, `perform.look` or `skill.SetLook`. No code, no network data.
- Several at once: the higher `priority` wins, then the newer; when it goes, the next one shows, then the puppet's own ink. The stack is on `PNVisualBody` (`IPNInkSurface`), so a remade puppet keeps it.
- The new page is baked one picture a frame while the old one stays, and shown in one frame (`PNVisualInkPages.cs`). 4 such pages are kept on PC, 1 on a phone; a page that is worn or leased (frozen silhouette) is never dropped. A page that fails is logged once and the puppet keeps its ink.
- A look asked for by the owner's own skill shows on the owner's machine from its own `SetLook`, not from the replicated picture.
- A body without a puppet changes nothing. Checks: `PNVisualInkSwapCheck` (Editor), `PNInkSwapCoopChecks` (Player, `.utmp/Items/RunInkSwapCoop.ps1`).

## Not done

The rig tools (`ArtSource/VisualDemo`, `ArtSource/RigTool`) do not show or author `segments`/`bend`/`sway` yet (write them in the JSON); a bent part's children do not follow the curve; Eve and Eve 2 still use their prefab sprite; first enemy art; equipment art and loadout; corpse behaviour; aim UI; authored interior sketch strokes; a boss flag for `KeyActors`, baking world sprites, the puppet strings; flipbook art; Android and mobile timing; a Player run of the Visual test character through the real factory in a coop session.

2026-11-03 string fade experiment (user asked to preserve current result and test stronger fade uniformly): shipped palettes star_white/silver/dark_cord now all fadeTop0.85 (baseline0.45/0.45/0.35). Existing shader unchanged: fade starts at along0.15 instead of0.55 for the common white palette. Root alpha,colour,width,taper,sway,dust and both styles untouched. No actor/role/distance/state hierarchy. Baseline strings.json,shader and string-system source saved with SHA256 manifest in .utmp/VisualStrings/FadeExperiment;not a commit. RulesVersion126 for content. Native A/B16 mixed actors/32 strings,both renderers,constant camera/pose/time,in Crowd subdirectory. Runtime retarget used only for before preview;current content remains0.85. No Player/build/full smoke/performance check.

2026-11-03 smoke-glass string experiment (user approved trial after uniform fade): all three shipped palettes now share core#b6a5ce/halo#8479b0/knot#efe7dc/alpha0.58/fadeTop0.85. Existing PN/VisualStrings ribbon frag uses translucent violet body,weak rim and narrow off-centre ivory reflection with soft static along-line patches;derivative-aware highlight coverage for thin cords. No scene-colour/refraction sampling,new pass/material/clock or actor importance rule. Existing top fade/taper/path/state remain;tie opacity softened0.9->0.65. Shader dust branch is unchanged. Strong-fade baseline preserved with hashes in .utmp/VisualStrings/GlassExperiment (earlier original still in FadeExperiment). RulesVersion127 for palette content. Native GlassExperiment/Crowd:16 actors/32 strings and1 actor/2-string detail,both URP paths;shader errorsFalse. Crowd/detail2D inspected. No Player/build/full smoke/performance check;experimental visual result awaiting user selection.

Uniform cord trial (2026-11-03, Rules128): matte grey ivory core#dedbd2/edge#b5b3ac replaces violet glass; no rim/reflection. All authored widths x0.8; alpha0.58/fadeTop0.85 retained. Previous glass baseline and fresh dual-renderer crowd/detail captures: `.utmp/VisualStrings/IvoryExperiment/`. No API/schema change.
