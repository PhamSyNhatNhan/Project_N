# Unity verification / Kiểm thử Unity

Test content (2026-12-15, `Docs/ContentStagePlan.md` section 13): the Editor has it on; a Development Player needs `--pn-content-test` to load ErMode
(`test_arena`), `sandbox_test_*`, the test items or the `container_test` command; a release Player never loads it. A check that builds content by hand passes
`EveGameRuntime.TestContentOn` to `EveContentBootstrap.Build` when it uses test entries. With coop, every process needs the same flag.

VI: Các script kiểm thử/debug bên trong Assets được tập trung tại đây. Di chuyển giữ nguyên GUID để scene/prefab tiếp tục resolve script. Comment giải thích phải có đủ cặp EN/VI.

EN: Unity-side verification and debug scripts live here. Original script GUIDs are preserved. Explanatory code comments must include both English and Vietnamese.

| Folder | Purpose / Mục đích |
| --- | --- |
| Core | Opt-in native damage/action and migrated dummy preview-scene checks / Kiểm thử damage/action và dummy bản mới bằng preview scene |
| EveEngine/Editor | Opt-in native Unity pooling and slash Play Mode checks / Kiểm thử Unity thật chạy tường minh |
| EveEngine/EveEasyPoolingProbe.cs | Editor-only attachable pooling probe; stays outside Editor so Unity can clone its component / Probe chỉ biên dịch trong Editor, đặt ngoài folder Editor để Unity clone component được |
| Legacy | Existing manual event/input/controller debugging scripts / Script debug thủ công cũ |

EN: `Assets/Game/Entity/Character/Eve` contains the new game's Eve character. Standalone smoke harness and Unity stubs remain outside Assets at `Tests/EveEngine`; importing those stubs into Unity would conflict with real Unity types.

VI: `Assets/Game/Entity/Character/Eve` chứa nhân vật Eve của bản game mới. Bộ smoke chạy ngoài Unity và các stub tiếp tục nằm riêng ở `Tests/EveEngine` ngoài Assets; đưa stub vào Unity sẽ xung đột kiểu dữ liệu Unity thật.

Pooling checks: `EveEasyPoolingEditorChecks.Run()` outside Play Mode. Current Eve input checks: `EveSlashPlayModeChecks.Begin()` in running Play Mode in ErMode. Neither runs automatically or saves gameplay scenes.

Dummy migration check: `PNDummyEditorChecks.Run()` outside Play Mode with ErMode
open. Uses a temporary clone, real BaseContent JSON, and checks loading, damage,
death and reload without mutating or saving the original scene.

Pitch billboard check: `PNBillboardEditorChecks.Run()` outside Play Mode verifies
Eve/dummy Visual attachments, multiple camera pitches, fixed feet, unchanged root
physics and flipX. Uses a disposable preview scene and never saves gameplay scenes.

`RunSkillFacing()` checks the actual no-argument Eve skill-to-VFX pipeline using
last movement directions25/155/-72, idle retention and explicit unload cleanup.

Eve JSON/sweep revision: EveConfigurationEditorChecks.Run() checks content-driven
states/tuning; EveMovesetEditorChecks.Run() checks native gameplay; EveMovesetTraceChecks.Execute() compares the frame-by-frame golden trace of Eve against Tests/EveEngine/Baselines (Docs/EveMovesetRefactorPlan.md E0);
EveVfxEditorChecks.RenderPreview() checks moving ribbons/trails/particles and exports
.utmp/EveSweepSequence.png. EveSlashPlayModeChecks.Begin() delegates to the current
EveMovesetPlayModeChecks.Run() input test. No test runs automatically.

EN: EveSwordPlayReview.Run() is an opt-in real ErMode Play Mode review of dynamic Rigidbody Dash and Game View screenshots. Back up unsaved scene, run, read Status/.utmp/EveMeshBladeReview/Results.txt, then stop Play Mode to restore authored scene. It repositions live entities; do not save during review.

VI: EveSwordPlayReview.Run() chạy tường minh trong Play Mode của ErMode để đo Dash trên Rigidbody động và chụp Game View. Sao lưu scene chưa lưu, chạy, đọc Status/.utmp/EveMeshBladeReview/Results.txt rồi dừng Play Mode để khôi phục scene gốc. Nó đổi vị trí entity khi thử; không lưu scene trong lúc thử.

Camera checks (edit mode, Brain in `ManualUpdate`, `director.Advance` driven by hand; not rendered-frame acceptance):
`PNCameraDirectorChecks.Run()` (claim/release, channel isolation, ExternalCamera, fallback rig, teardown),
`PNCameraZoomChecks.Run()` (distance/lens/orthographic/no-camera worlds, profile layers),
`PNCameraCinematicChecks.Run()` (blend in/out, priority, yaw opt-in, Edit Mode billboard stays pitch-only).
Smoke (`Tests/EveEngine`): `PNTransitionTests`, `PNCameraStackTests`, `PNZoomTests`. Rendered/host/client/real-mod evidence
comes from disposable Player builds of a project clone (see `Docs/CameraImplementationPlan.md`). `PNBillboardEditorChecks`
needs the authored ErMode scene to contain the Eve and dummy characters; with the current scene it stops at its content
precondition before reaching any billboard code.

Hall / lobby / run flow Player fixtures (host + clients, LAN discovery, latency simulation) are kept outside the project in `Tests/Flow` (see its README); they run in a disposable clone, never by Play in the main Editor.
