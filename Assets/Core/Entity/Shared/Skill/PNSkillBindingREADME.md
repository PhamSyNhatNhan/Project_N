# Skill binding override — Rules75 / Mod API6

Slot giữ binding; Skill sở hữu input, targeting, phases, cost, category và speed policy.
Attack slot không thêm category Attack. Mirror owner state/input/prediction đã có;
T4 dùng skill_owner schema2 (NetworkVersion27 / Rules169 / Mod API8), theo
`Assets/Core/Entity/Shared/Ability/PNAbilityREADME.md` và báo cáo NetworkTimeT4.

## Content

Registries: skill_behaviors, skill_binding_profiles, skill_base_bindings.
PNSkillBehaviorDefinition chứa Id/ImplementationId/factory/validators. Factory trả behavior
mới, chỉ chuẩn bị, không chạy effect. Helper logic không bắt buộc đăng ký. Profile chứa
EntrySkillId metadata, BehaviorId, Data/Input immutable, ActionDataIds, Abilities,
DisplayAbilityIds và ResetAbilitiesOnDeath. Không đặt runtime state trong definition.

Các Ability passive của profile đang chọn được khai báo trong PNSkill.CommitEntity,
bên trong initialization/module scope của loader, trước publication. EntityPublished
giữ bước kiểm và selection effects. Không dựa vào CanMutate=false để coi authority
đang loading/held là replica và vượt quyền Define; nếu không pet/cooldown của binding
có thể thiếu ở world vừa được publish. Framework sở hữu việc khai báo này, author
không thêm nhánh mạng hoặc tự dời effect gameplay vào CommitEntity.

Behavior gọi context.TryBegin trước cost; CreateAction dùng registry; Commit/Complete dùng
invocation hiện có. Advance nhận entity-scaled delta; behavior chọn clock và áp speed theo
metadata khi drive Action. Ability manager tick passive state một lần. Snapshot/Live và
Parent/Independent auxiliary giữ hợp đồng hiện tại.

SelectionChanged và context.SelectionResources dành cho subscription/effect chỉ sống khi
được chọn; deselect trả scope này trong khi cast FinishCurrent vẫn giữ owner riêng. SlotId
được cung cấp trong context; Resources giữ tài nguyên thuộc toàn lifetime behavior.

Mod không cần EveCharacterSkill. PNRogueliteSkill có Dash fallback. Subclass chọn character
mapping bằng UsesCharacterBindings=true. Eve dùng adapter với moveset context chung.

Legacy shared-player Dash profile dành cho shared Dash implementation; Eve dùng profile
binding_eve_dash. Factory từ chối nhầm capability trước khi đổi binding. Template Buff
phải derive với profile phù hợp target, không mặc định mọi legacy profile dùng trên mọi actor.

DefaultDashBindingProfile là virtual fallback cho character chưa có base mapping. Eve
override để giữ Eve Dash cho lớp kế thừa; ô không được quản giữ legacy hooks/Repeat.

Eve (từ RulesVersion 163) không còn dùng hàm tên nút (`TapAttack`...): profile Attack/Skill/Ultimate/Burst của Eve dùng behavior `project_n:eve_slot_skill`
(Input -> `DispatchSlotInput`, Cancel -> interrupt `project_n:binding_changed`). `PNLegacySkillBehavior` chỉ còn cho shared Dash; hàm tên nút là legacy,
nhân vật mới viết `PNSkillBehavior` riêng.

JSON schemaVersion1, extensions.project_n.skillBindingProfiles là array các object:
id, entrySkillId, behaviorId, data, input, actionDataIds, abilities, displayAbilityIds,
resetAbilitiesOnDeath, borrowSlots. Input dùng tên CanTap/PressImmediately/HoldMode/TapDuration/
HoldDuration/SlowTapDuration/RepeatDelay/RepeatInterval. Unknown fields/types bị từ chối.
`PressImmediately: true` đi cùng `HoldMode` khác None cũng bị từ chối (xem PNPlayerSkillREADME).
skillBaseBindings là array {characterId,slots:{"project_n:slot_attack":"addon:profile"}}.
ID thuộc namespace pack, foreign reference cần dependency. JSON không chỉ CLR class;
factory được code đăng ký. Validation hoàn tất trước bootstrap publication; skill aliases
tạo ở FinalizeContent được kiểm lại với document dependencies trước publication.

## Lease, input và state

AcquireOverride(owner,new PNSkillOverrideRequest(slotProfilePairs,priority,apply,release))
trả receipt/Lease. Một request nhiều ô publish atomically. Own lease ngay; check Status/Error;
Pending thì theo Completed. Priority cao thắng, bằng thì grant sequence mới hơn. Dispose
idempotent, gỡ đúng nguồn. Không chain SkillId hoặc sửa registry đã seal.

Theo từng món (RulesVersion 276, `Docs/AbilitySourcePlan.md` 2.3): `PNSkillOverrideRequest(..., source: "mã món")` nói hồ sơ
đến từ món nào. Ability `scope: Source` của hồ sơ khi đó đếm theo món ấy; behavior không biết gì. `source` null: không nêu món,
ô giữ món của lease bên dưới (vd state đổi nút trong lúc cầm). Cùng hồ sơ nhưng khác món vẫn là một lần đổi:
`PNSkillBindingChange.ChangedSlots` nêu ô đó, còn `Previous`/`Current` giống nhau. Cast chạy tiếp sau khi đổi món
(FinishCurrent) giữ bản của món cũ tới khi xong. Chưa món đồ nào truyền `source` (SC2c của `Docs/SandboxControlsPlan.md`).

Queue256/drain64 chặn cycle; exhaustion fault resolver, retire leases, CancelCurrent,
complete pending receipts với lỗi, từ chối slot input đến reload. Observer lỗi không retry.
Behavior transient theo profile+slot; exact calls có context riêng. Ability cache theo entity,
chia sẻ khi cùng ID/schema/death policy (hai hồ sơ, hay hồ sơ và nhân vật, khai lệch nhau là lỗi lúc nạp, nêu cả hai nơi); hidden cooldown vẫn tick, re-equip không reset.
Selected Ability tạo trước input đầu; HUD chỉ đọc selected profiles và state entity-wide.

RequestSlot resolve Started và pin gesture; RequestExact gọi profile cụ thể. Bool trả về
là dispatch, không phải cam kết activation. Legacy public TryAttack/TrySkill/TryUltimate/
TryDash/TryBurst giữ Skill cụ thể. Input dùng slot; phases giữ cast, repeat mới kiểm binding.

Đổi binding canceled về owner cũ, không performed giả; neutral trước input mới, chỉ refresh
action ô đổi. FinishCurrent mặc định cho committed cast tự chạy; charge chưa commit hủy
theo cancellation. CancelCurrent là opt-in cho grant/release có origin slot liên quan.
Không hoàn tiền cost đã commit; một main execution theo actor. Dash giữ luật interruption.

Mượn ô (2026-11-30, `Docs/SkillSlotBorrowPlan.md`): profile có `borrowSlots` (tùy chọn; không Dash, không trùng).
Khi cast của profile đang chạy, lần bấm của ô được liệt kê đi vào Input của behavior đó trong cả cử chỉ (kể cả thả nút
sau khi cast xong); skill gốc của ô không thấy. `PNSkillInputEvent.Slot` / `Borrowed` cho behavior phân biệt;
`PNSkill.BorrowedInputSerial` đếm các lần được nhận (host dựa vào đó để không báo declined).
Từ SC2c `borrowSlots` nhận cả mã nút tay cầm (`handButtons`); nút được mượn phải tự có input lắng nghe, vì nút mang profile trống không gửi gì.

Ô theo trạng thái (2026-11-30): một mục `stateEffects` có thể mang
`binding: {slot, profileId, priority?, applyTransition?, releaseTransition?}`. Authority giữ lease đúng bằng thời gian
state đang bật; client của chủ nhân chép theo lựa chọn của authority (`PNSkillBindingState.MirrorReplica`, gồm cả
ghi đè do Buff). Skill không viết mã binding hay mã mạng. Ví dụ: ultimate trong Burst của Gura (`gura_burst_state`).

Eve empowerment chỉ Eve attack consume; replacement không tự hưởng/tiêu. Timer vẫn chạy;
restore còn hạn có thể dùng. Thay ô không unload moveset/reset Burst/gauge/passive khác.
Eve death reset đúng state Eve, profile mới theo policy riêng.

Template base:buff_skill_binding_template nhận duration, slot, profileId, priority,
applyTransition/releaseTransition (FinishCurrent/CancelCurrent). Derive qua registry.
Lease thuộc Buff resource scope: suspend trả, resume cấp lại không cast. Pending grant lỗi
kết thúc Buff RuntimeError. FinishCurrent giữ cast scope, không kéo dài toàn Buff scope.

Behavior/Action/Operation cleanup trên complete/cancel/disable/death/unload/failure.
Unload trả cache/gesture/locks/subscriptions; cleanup lỗi propagate tới entity lifecycle.
