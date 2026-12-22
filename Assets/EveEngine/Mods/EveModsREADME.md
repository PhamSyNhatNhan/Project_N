
## Current: Buff reliability and presentation coop (RulesVersion66 / Mod API5)

Buff registration requires explicit ImplementationId; Derive preserves it. Buff and
Area reference schemas use validateReferences/PNContentReferenceContext, including
dependency/alias/staged batch checks; property-name inference was removed. Nested
Action/Operation schemas may delegate their registered reference callbacks.
Stat resource max callbacks run only when max actually changes. Buff stat-source
keys use checked instance+sequence, retained through behavior changes/resume.
Automatic Buff manager clock/runtime failures retire only its collection and cleanup;
caller argument errors and per-behavior callback errors retain separate handling.

Buff gameplay is authoritative. Host/solo and client UI/VFX use a common replica
presentation source; UI Numbers and VFX clock data are separate. Elemental VFX is
presenter-owned/grouped, not acquired by gameplay behavior. No production transport,
Move/Skill/HP/Area replication is implied. See Assets/Core/Entity/Shared/Buff/PNBuffCoopREADME.md for epochs/sequences,
resync/cues/presenter scope and trust limits. Earlier no-replication statements refer
to the former local contract; the new transport-independent proxy is implemented.

# DLL mods / Mod DLL

VI: Bộ nạp hiện hỗ trợ Windows Editor/Standalone với Mono. Không hỗ trợ IL2CPP,
mobile, Linux hoặc macOS. CoreCLR sẽ dùng adapter `EveIModAssemblyLoader` khi
nâng Unity; chưa triển khai hoặc xác nhận CoreCLR trên Unity 6.7.

EN: The current backend supports Windows Editor/Standalone Mono. CoreCLR is a
future adapter behind `EveIModAssemblyLoader`; Unity 6.7 support is unverified.

## Camera and transition screens (additive; Mod API stays 6)

Registered content (no wire change, already part of the content compatibility hash):
`PNTransitionScreenDefinition` (id, kind `UiToolkit` | `Prefab` | `None`, payload, factory) through
`context.Register(...)`. The payload is parsed strictly (`PNTransitionPayload.Parse`): colour, text, fadeIn/Out,
min/max seconds (hard cap 60), coverage, optional prefab path; unknown fields are rejected. Selection chain,
first that exists and creates successfully: transfer request id (`PNWorldTransferRequest.TransitionScreen`,
host-local) > world policy (`new PNWorldPolicy(empty, participants, actorState, worldState, transitionScreen)`) >
mode (`IPNSessionPolicy.TransitionScreen`, a default interface member so existing policies keep working) >
`project_n:default_transition`. `base:none` shows nothing. A failing screen falls back to the default; screens only
draw (no input), use real time and are closed by the controller. Clients know a transfer only from the hold notice,
so they choose by mode/default (the destination world is not on the wire).
A prefab screen may not contain a Camera or AudioListener, its Canvas sorts above the HUD, takes no input and is
marked `PNRoomResource`. Use `new PNPrefabTransitionScreen(payload, () => prefab)` or `PNPrefabTransitionScreen.FromResources(path)`.
Gameplay code reaches the camera through `PNCameraServices.Resolve(session)` (`IPNCameraService`): handles
(`IPNCameraHandle`: `Ended` with a `PNCameraHandleEnd` reason, refusal codes in `PNCameraRefusal`), `RequestShake/Zoom/LockOn/Cinematic/CinematicSequence/Bounds/FollowTuning/Orbit`,
`SetProfileLayer`, `State`. Per-request `PNCameraEase` and `PNCameraClock`; details in `.agents/skills/project-n-camera/references/api.md`.
Example: `Examples/Mods/WorldSandboxMod` (orange UI Toolkit screen, code-built prefab screen, a failing screen).
Verified with the real DLL compiled from a freshly exported SDK; an older Mod API 6 DLL still loads and runs.

## Pack and entry point / Pack và điểm vào

Đặt pack dưới `Application.persistentDataPath/Mods/<namespace>/`. Cơ chế chọn
pack và dependency JSON hiện có vẫn áp dụng. Manifest ví dụ:

```json
{
  "schemaVersion": 1,
  "namespace": "example_combat",
  "version": "1.0.0",
  "dependencies": { "project_n": "1.0.0" },
  "code": {
    "apiVersion": "13",
    "assembly": "bin/ExampleCombatMod.dll",
    "entryPoint": "ExampleCombatMod.CombatMod",
    "libraries": []
  }
}
```

`entryPoint` phải là class public, cụ thể, có constructor public không tham số,
triển khai `EveICodeMod` hoặc kế thừa `EveCodeMod`. Constructor không giữ tài nguyên.
Đường dẫn DLL phải nằm trong pack, không có junction/symlink hoặc `..`.
Mỗi DLL phụ phải khai báo trong `libraries`; dependency sang pack khác phải khai
báo trong manifest. Version dependency hiện so khớp chính xác.

## Content stage / Nội dung thử

Every content JSON of a pack states `"stage": "release"` or `"stage": "test"` beside
`schemaVersion`; a missing one is an error naming the file. One entry may say
`"stage": "test"` in a release file, never the reverse. In code, `Register` holds what
players get and `RegisterTest` the samples; `EveCodeMod` asks for both, empty is fine.
Test content of a pack is not registered unless that pack's test content is on, so
released content cannot name it: a release entry (or another pack) that names a test id in
its JSON is refused at load, with the file, the entry and the id, even when test content is on.

To try your own test content, in any PC build including the released game, name the mod in `Mods/enabled.json`:

```json
{ "schemaVersion": 1, "enabledMods": ["example_combat"], "testPacks": ["example_combat"] }
```

`testPacks` holds namespaces of enabled mods. Their test entries are loaded and offered in the game's lists.
Naming the game itself, a mod that is not enabled, or a misspelled field is a load error. Everyone in a room needs the
same `testPacks`. Example: `ExampleCombatMod` (`TestFighter.json` and `RegisterTest`).

`show` on an entry (or `context.Register(definition, show)`) names the lists that offer
it: absent = every list, `"none"` = no list but still usable, or an array of list ids.
The lists are the `lists` registry (`project_n:list.characters`, ...); an unknown list or a wrong kind is an error. Plan: `Docs/ContentStagePlan.md`.

Mỗi tệp JSON của gói phải khai `stage`; thiếu thì báo lỗi kèm tên tệp. Đồ thử của gói
không được đăng ký nếu gói đó chưa bật nội dung thử. Bật bằng `testPacks` trong `Mods/enabled.json` (mẫu ở trên), dùng được
cả trên bản phát hành; đồ thử khi đó có mặt trong các danh sách của game. Mọi người trong phòng phải khai giống nhau. Mục phát hành nhắc tới id đồ thử thì bị
từ chối lúc nạp, kể cả khi đang bật. `show` nêu danh sách lạ hoặc sai loại là lỗi khi nạp.

## SDK and example / SDK và ví dụ

Chạy từ gốc dự án với PowerShell và .NET SDK, sau khi Unity biên dịch thành công:

```powershell
./Tools/Mods/ExportModSdk.ps1
./Tools/Mods/BuildExampleMod.ps1
```

SDK tham chiếu xuất vào `.utmp/ModSdk`, pack mẫu vào `.utmp/ExampleCombatMod`.
Source mẫu: `Examples/Mods/ExampleCombatMod/CombatMod.cs`. Copy pack mẫu vào Mods
và chọn bằng cơ chế enabled.json hiện có. Không copy DLL từ SDK vào pack.

Assembly API: `EveEngine`, `ProjectN.Core`, `ProjectN.Game`, `ProjectN.Input`.
Core dùng `hub.Actions()`, `hub.Operations()`, `hub.Calculations()` và các extension
tương tự. `PNContentIds` nằm trong Core; các module triển khai nằm trong Game.
`EveModApi.Version` là hằng trong `EveModApi.cs` (hiện `13`); loader chỉ nhận đúng phiên bản đó, nên mỗi lần nâng phiên bản mọi DLL và manifest phải biên dịch lại với SDK mới (manifest khác phiên bản bị từ chối trước load). Lịch sử: API2 đổi stat/modifier/damage/calculation sang `double`; API11 gộp `PNGroundInkDefinition` và `PNPlaceableInkDefinition` thành `PNInkDefinition` (sổ `inks`, ghi đè được qua `base:ink.*`); API12 cho Ability tự khai `applyCooldownReduction`, `countdown`, `amountSlot`, và bỏ hàm `PNSkill.ApplyCooldownReduction` cùng công tắc giảm hồi chiêu của Dash; API13 cho Ability loại `Cooldown` khai `scope: Source` (mỗi món đồ một giờ hồi), `PNSkillOverrideRequest` nhận `source`, và khai lệch cùng một mã Ability ở hai hồ sơ là lỗi lúc nạp.
Khi thay đổi hợp đồng API phải tăng version và
xây lại SDK; API version không thay thế kiểm tra dependency/assembly identity.

```csharp
public sealed class CombatMod : EveCodeMod
{
    public override void RegisterTest(EveModRegistrationContext context) { }
    public override void Register(EveModRegistrationContext context)
    {
        var id = new EveId(context.Namespace, "scale");
        context.Register(new PNStatCalculationDefinition(id, typeof(CombatScale)));
        context.Override<PNStatCalculationDefinition>(EveId.Parse("base:scale"), id);
    }
}
```

Override vẫn chịu hợp đồng `base:` và lựa chọn provider; xem
`Assets/Core/Content/Registry/PNBaseRegistryREADME.md`.

## Registry families / Họ registry (Rules97, Mod API 8)

EN: Spawnable definitions (area, projectile, and kinds a mod adds) are subclasses of `PNInstanceDefinition` and live in one registry named `instances`.
`context.Register(definition)` sends a definition of a family to its family registry even when its static type is the subclass; any other type still gets
its own registry. A mod can make a family of its own with `context.Registry.GetOrCreateFamily<MyBase>()` during `Register`, and a later mod can register
`MyBase` subclasses into it. A family never nests inside another and a subclass has no registry of its own (`GetOrCreate`/`Get` of it throws).
`context.Override<T>` accepts a subclass type and routes to the family. JSON for spawnable definitions: `extensions.project_n.instances`
(the kind is the kind of `factoryId`). See `Assets/Core/Instance/PNInstanceREADME.md`.

VI: Định nghĩa sinh được (area, projectile và kind do mod thêm) là lớp con của `PNInstanceDefinition`, nằm trong một registry tên `instances`. `context.Register`
gửi định nghĩa của một họ vào registry họ dù kiểu tĩnh là lớp con; kiểu khác vẫn có registry riêng. Mod tự tạo họ bằng `GetOrCreateFamily<MyBase>()`
trong `Register`; họ không lồng nhau và lớp con không có registry riêng.

## Lifecycle and loading rules / Vòng đời và quy tắc nạp

- Register chạy một lần mỗi content generation, theo thứ tự dependency trong bootstrap, trước khi khóa registry.
- OnSessionStarted nhận context đã dựng và registry đã khóa, trước công bố Ready.
  Không dựa vào `EveRegistrySession.IsReady` trong hook này; dùng context nhận được.
- Dọn entity trước, rồi OnSessionEnded theo thứ tự dependency ngược. Một mod instance có thể nhận nhiều
  cặp OnSessionStarted/OnSessionEnded qua nhiều phiên chơi dùng cùng content; dọn state phiên trong end hook.
  Dispose chỉ chạy khi unload/reload content hoặc hủy owner, không chạy mỗi lần EndSession.
  Instance được giữ để factory/definition đã đăng ký không trỏ object bị dispose.
  Context ở OnSessionEnded không còn active. Đăng ký lỗi vẫn được Dispose;
  start lỗi chỉ gọi end cho module đã bắt đầu để hoàn tác tài nguyên đã tạo một phần.
- Lỗi register không công bố content; start lỗi không công bố phiên và giữ content nếu cleanup thành công.
  Cleanup lỗi giữ trạng thái Stopping và tài nguyên
  chờ RetryCleanup; hook đã thành công không chạy lại. Hook lỗi cần hỗ trợ retry.
- DLL host/API không được đóng gói lại. DLL cùng simple name khác nội dung hoặc
  assembly identity bị từ chối; bản sao byte giống nhau của thư viện mod được dùng chung.
- Hash SHA256 của main DLL và tất cả thư viện khai báo tham gia kiểm tra coop,
  cùng manifest và registry bindings. Tăng version pack khi thay đổi hành vi.
- DLL lưu trong process. Đổi nội dung/bộ DLL đang bật hoặc entry point/version
  của code pack yêu cầu khởi động lại game; không có hot reload/unload assembly.
  Sau khi bắt đầu nạp DLL, sửa một lần nạp lỗi cũng có thể cần restart.
- Đây là code tin cậy chạy toàn quyền trong process, không có sandbox. Loader
  kiểm tra cấu hình/identity, không chứng minh DLL an toàn. Native DLL/PInvoke
  không nằm trong cơ chế quản lý thư viện và compatibility này.

EN: Code mods are trusted in-process extensions. Lifecycle failure aborts the
session; failed cleanup is retained for retry. Shared host API copies and conflicting
private assembly identities are rejected. All declared managed DLL bytes enter coop
hashes. Changed DLL selections require a process restart; there is no hot reload.

## Verification / Kiểm chứng

`Tests/EveEngine/EveRunSmokeTests.ps1`: 671 gameplay/registry checks and 25 DLL
checks using separately compiled main/dependency assemblies. SDK export and sample
compilation passed. `BuildNativeModFixture.ps1` then `EveDllModEditorChecks.Run()`
verified real DLL loading, library execution, base override, fingerprints and
cleanup in Unity 6000.6.3f1 Windows Mono Editor. Windows player build and CoreCLR
remain unverified.
