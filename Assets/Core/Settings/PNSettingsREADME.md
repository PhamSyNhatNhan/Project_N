# Machine settings

`PNUserSettings` / `PNSettingsStore` own schema 10 for the local machine. The game
owner is `Assets/Game/Runtime/PNSettingsService.cs`; UI and Localization do not
write their own files. Storage is JSON, with no authored ScriptableObject asset.

Runtime path: `<Application.persistentDataPath>/Settings/settings.json`.

```json
{ "schemaVersion": 10, "locale": "vi", "targetFrameRate": 60,
  "mobileIconSet": "project_n:mobile_icons_shapes", "mobilePalette": "project_n:mobile_palette_u",
  "autoTargetMode": "nearest", "showPcControls": false, "showPcBindingLabels": true, "paperShadow": "actors", "inkMode": "baked",
  "groundDetail": "device", "pictureMemory": "device", "renderScale": "device", "windowMode": "default", "resolution": "default", "touchScene": true }
```

Locale is a validated code, allowed to be temporarily absent from the loaded
catalog. The default resolves from the base language manifest before saving.
Frame rate accepts30/60/90/120/144/0;0 means uncapped on PC. It is a requested
limit, not an FPS measurement or a guarantee that the hardware reaches it.

Schema1 is read with the built-in Shapes/U defaults and schema2 with its styles;
both read `autoTargetMode` as `nearest`, and the next explicit save writes schema5
(no write on load). `autoTargetMode` (schema3, 2026-10-25) is the player's auto
target rule: `nearest` | `lowest_health` | `lowest_health_percent`
(`PNTargetRule.ModeId`); `PNSettingsService.SetAutoTargetMode` saves it, the
Settings view shows it as the always-visible "Auto target" row (keys
`project_n:settings.auto_target[.<mode>]`, vi + en), and `PNTargetRules` gives it
to the local player's characters (see "Choosing a target" in PNCombatREADME). It
is machine-local and not part of coop parity; an `autoTargetMode` field inside a
schema2 file counts as unknown and protects the file. Legacy localization migration retains both old files. Locale/FPS/style
setters preserve all other fields. Unknown but valid style IDs are kept on disk;
the HUD resolves missing content to built-ins without rewriting the preference.

The bounded16KiB strict UTF-8 parser rejects duplicate keys, trailing documents,
wrong types and invalid values. Newer schemas and unknown fields protect
the file from writes. Load tries main then backup; a newer unsupported candidate
is not replaced by defaults. Missing both files permits one-way migration from
`localization.json` (then its backup). Legacy files remain; active code stops
writing them. Existing corrupt new settings do not reactivate stale legacy data.

Save validates, flushes a temp file and atomically replaces the main file. Before
replacing corrupt data it preserves a uniquely named `.corrupt-*` copy. A corrupt
main never overwrites a good backup. Reparse paths and newer files appearing
after load are rejected. Load itself never deletes or renames files. Save errors
are returned by the app service; the applied runtime choice remains in memory.

The app service loads before scene boot, survives EndPlay, and applies preferences
immediately. PC frame limits disable VSync; JSON0 maps to Unity targetFrameRate-1.
This favors explicit caps over VSync pacing. No ProjectSettings asset is edited.
On Editor Play exit or app shutdown it restores the FPS/VSync values it captured.
On mobile 0 maps to `PNSettingsService.DisplayRate`, the highest rate the display can
show, not the one it has at that moment (a phone slows its display down while nothing
moves). Mobile unlimited semantics need a platform
policy and corresponding label before release.

`showPcControls` (schema5) is a strict Boolean, default false for schemas1–3.
Loading an older schema does not write it; the next explicit save migrates to5.
A `showPcControls` field in schemas1–3 is unknown and protects the file. Every
immutable With* method preserves the other preferences. `SetShowPcControls` in
the app service is the sole writer for the desktop action HUD choice; it uses the
same machine-local file, backup and protected-save behavior. It is not coop parity.
Desktop Settings exposes this choice and the existing shared icon/palette rows;
mobile does not expose the PC toggle. Requested style IDs are shared across both views.

Localization keeps its requested/effective distinction. Catalog unload or fallback
never saves over a preference; a returning locale becomes effective again.
`PNLocalization.Select(code, false)` remains temporary and does not save. With
persist=true it routes through the shared service. Tests inject an isolated store;
Development Players can use `-pn-settings-fixture=<root>`, ignored by release builds.

See `Docs/SettingsImplementationReport.md` for actual evidence and limitations;
the plan/guide describe the implementation sequence, not historical PASS evidence.

`paperShadow` (schema6, 2026-10-30) is the overlap shadow between the parts of a puppet (Visual, `Assets/Core/Visual/PNVisualREADME.md`): the exact lowercase id `off` | `key_actors` | `actors` | `all` | `baked` (`PNPaperShadowModes`), default `actors` on schemas1–5. A missing, non-string or unknown value is invalid (the file is rejected, not repaired); the field in a schema1–5 file is unknown and protects the file. Reading an older file never writes; the next explicit save writes schema6. `PNSettingsService.SetPaperShadow` is the only writer and also sets `PNVisualPaperSettings.Mode` (applied at load and on every change; actors re-select their material on the next tick). The Settings view shows it as the "Part shadow" row in General with four options (off, player and bosses, all characters, pre-baked; `all` is the same as all characters for now and is not offered; keys `project_n:settings.paper_shadow[.<id>]`, vi + en). Machine-local, not coop parity, not content. Every With* method preserves it.

`showPcBindingLabels` (schema5) is a strict Boolean, default true on schemas1–4.
It independently hides the five PC keycaps; icons and press/hold feedback remain.
`SetShowPcBindingLabels` uses the same writer/store. Every With* method preserves it;
read of an older schema never writes, explicit save upgrades to5. Its appearance in
schemas1–4 is unknown and protects the file, as do newer schema versions.
Settings groups General, Graphics, Combat and Interface vertically, at most two columns
inside each section, labels left and dropdowns right. Headers have a soft underline;
section dividers have a centred star. No heading constellation or scrollbar bling.
Scroll thumbs appear at alpha.5 on scroll, fade150ms after600ms idle. All view content
and decoration share a760ms opening and700ms closing. The view keeps its own unscaled
clock and owned animation state; it schedules no delayed scroll effects.

## Ink look, one Save, locks (schema 7, 2026-10-31)

`inkMode` (`PNInkMode`: `baked` default | `live_key_actors` | `live_actors` | `live_all`) is the ink look of the puppets (see PNVisualREADME). Schemas 1-6 read as `baked`; a schema 6 read does not rewrite;
the next explicit save writes 7; an `inkMode` field in a file older than 7 protects it as unknown. A phone's first file gets `paperShadow` `baked` (`Application.isMobilePlatform`, missing/corrupt file only).

The Settings view edits a DRAFT (`PNUserSettings`); nothing changes until the one Save button at the END of the list (inside the scroll, greyed while the draft equals the saved settings, with a status
line). `PNSettingsService.Apply(draft)` validates, applies the locale, the frame policy and the visual policy, writes once and notifies once; when the ink or shadow choice changed it raises
`VisualLookChanged` (the Hall rebuilds under the loading cover). Back/Close with a differing draft asks "discard?" (keys `project_n:settings.unsaved*`, `.discard`, `.keep_editing`). The `Set*` methods stay
for code and checks. Language and FPS therefore lose their instant preview.

`PNSettingsService.VisualLookChangeAllowed` is true in the Title and the Hall only; the shadow and ink rows are disabled with a reason elsewhere (run, lobby) and `Apply` keeps the saved look when it is false.
The exit animation of the view: the corner buttons and the rows/headings leave in about 0.2-0.35 s, the star art and the backdrop keep the whole 0.7 s.

## Ground sharpness, window size and mode (schema 8, 2026-12-07)

Machine-local presentation: nothing is sent over the network, no content and no mod is involved. Schemas 1-7 read as `device` / `default` / `default`; the fields in an older file protect it as unknown.

- `groundDetail`: `device` (nothing chosen: PC high, a phone with 8 GB or more medium, one with less low) | `high` | `medium` | `low` = 64 / 32 / 16 px per metre of the baked ground (`PNGroundDetails`).
  Changes only where the look changes (Title, Hall); `Apply` raises `GroundDetailChanged` when the pixels per metre or the picture memory in force change, and `PNGroundDetailApply` makes the pictures of the
  loaded grid worlds again. `high` on a phone with little picture memory keeps fewer chunks beyond the view, and may exceed the memory with the chunks in view.
- `windowMode`: `default` | `fullscreen` | `windowed`; `resolution`: `default` or `WIDTHxHEIGHT` (640x360 .. 16384). `default` / `default` leaves the window as the system or the command line opened it; a stored choice
  is applied at load and overrides the command line. Desktop only (the rows are not shown on a phone, and a phone ignores the fields). Once chosen, the view offers no way back to `default`.
- A new window size or mode is TRIED, not stored: `Apply` saves everything else, changes the window and sets `DisplayPending`; `ConfirmDisplay` stores it, `RevertDisplay` goes back. The view asks, and reverts on
  the button, Escape, 15 s without an answer, or when the view goes away; quitting while asking keeps the stored window.

## Touching the scene (schema 9, 2026-12-23)

`touchScene` (bool, default true; schemas 1-8 read as true, the field in an older file protects it as unknown): on a phone, a finger on the scene uses the thing in the hand of a sandbox body
(`Docs/SandboxControlsPlan.md` 8.2). Off, such a finger only chooses the place and the move zone keeps its full half of the screen. The row "Chạm màn hình để dùng" (`pn-settings-touch-scene`, key
`project_n:settings.touch_scene`) stands under the auto target and only where the phone's rows stand. Machine-local: no network, no content, no mod access.

## Graphics level, picture memory, the scene's resolution (schema 10, 2026-12-24)

Machine-local presentation again: nothing is sent, no content and no mod is involved. Schemas 1-9 read as `device` / `device`; the fields in an older file protect it as unknown.

- `pictureMemory`: `device` | `low` | `medium` | `high` (`PNPictureMemory`), the memory the pictures of a grid world may take. What a level is on a machine, which one it takes by itself and the most it can
  bear are `PNPictureBudget`'s (`Own`, `Most`, `Of`): PC 170 / 340 / 680 MB, own by the card, one above it allowed; phone 85 / 170 / 340 MB, more than its own only from 12 GB (Android closes a game that takes
  too much). A stored level above the most counts as the most. The service sets `PNPictureBudget.Chosen`; ask `PNSettingsService.PictureBudget`. Changes only in the Title and the Hall.
- `renderScale`: `device` or a percentage `50` .. `100` as text (`PNRenderScales`; the view offers 100 / 85 / 70). Phones only: the scene is drawn in fewer pixels (`UniversalRenderPipeline.asset.renderScale`) and
  stretched, UI Toolkit draws over it at the full screen, `Screen.width` and touch positions stay as they are. World-space bars and damage numbers belong to the scene and soften with it. It applies anywhere, also in
  a run. Never write the pipeline asset off a phone: in the Editor that would change the project.
- The **graphics level** (`PNGraphicsLevels`: automatic, low, medium, high, custom) is NOT stored: it is what `groundDetail`, `pictureMemory` and, on a phone, `renderScale` amount to. `Apply` sets those rows,
  `Of` reads the level back; anything that is no preset is Custom. Shadow, ink and frame rate are taste and stay out of it. The table is `PNGraphicsLevels.Rows`: a new preset value goes there and nowhere else.
- The view has a Graphics section: the level, ground, memory (hidden where the machine bears one level only), the scene's resolution (phones), shadow, ink. "Automatic (…)" says what it comes to here.
- The work a frame spends on pictures (`PNPicturePace`) is not a setting: it follows the card by itself.
- Player review for a PC and a phone: `-pn-graphics-review=<out> -pn-settings-fixture=<root>` (`PNGraphicsLevelPlayReview`).
