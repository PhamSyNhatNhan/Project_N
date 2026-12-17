using System;
using System.Collections.Generic;
using System.Linq;

namespace EveEngine
{
    // EN: Whether an entry exists in a game people play (Docs/ContentStagePlan.md). Test content is not registered at all unless its pack's test content is on.
    // VI: Mục có tồn tại trong bản người chơi dùng hay không. Đồ thử không được đăng ký trừ khi bật nội dung thử của gói đó.
    public enum EveContentStage { Release, Test }

    // EN: The lists an entry is offered in: every list that takes its kind (Everywhere), no list (Nowhere, still usable and nameable), or the named ones.
    // VI: Những danh sách có mục này: mọi danh sách nhận loại của nó, không danh sách nào (vẫn dùng và gọi được), hoặc các danh sách nêu tên.
    public sealed class EveShow
    {
        public static readonly EveShow Everywhere = new EveShow(null), Nowhere = new EveShow(Array.Empty<EveId>());
        // Null = everywhere; empty = nowhere.
        public IReadOnlyList<EveId> Lists { get; }
        private EveShow(EveId[] lists) { Lists = lists == null ? null : Array.AsReadOnly(lists); }

        public static EveShow In(params EveId[] lists)
        {
            if (lists == null || lists.Length == 0) throw new ArgumentException("Name at least one list; use EveShow.Nowhere for an entry no list offers.");
            if (lists.Any(x => !x.IsValid) || lists.Distinct().Count() != lists.Length) throw new ArgumentException("Shown lists must be distinct valid ids.");
            return new EveShow(lists.OrderBy(x => x.ToString(), StringComparer.Ordinal).ToArray());
        }

        public bool Allows(EveId list) => Lists == null || Lists.Contains(list);
        public override string ToString() => Lists == null ? "all" : Lists.Count == 0 ? "none" : string.Join(",", Lists.Select(x => x.ToString()));
    }

    public sealed class EveEntryMark
    {
        public static readonly EveEntryMark Default = new EveEntryMark(EveContentStage.Release, EveShow.Everywhere);
        public EveContentStage Stage { get; }
        public EveShow Show { get; }
        public bool IsDefault => Stage == EveContentStage.Release && Show.Lists == null;
        public EveEntryMark(EveContentStage stage, EveShow show) { Stage = stage; Show = show ?? EveShow.Everywhere; }
        public override string ToString() => (Stage == EveContentStage.Test ? "test" : "release") + "|" + Show;
    }

    // EN: The packs whose test content is loaded in this content session. `Game` is the namespace of the game's own modules and of documents without a pack.
    // VI: Các gói đang bật nội dung thử trong phiên nội dung này. `Game` là namespace của module game và của tài liệu không thuộc gói nào.
    public sealed class EveTestPacks
    {
        public static readonly EveTestPacks None = new EveTestPacks("");
        private readonly HashSet<string> packs;
        private readonly HashSet<string> listed = new HashSet<string>(StringComparer.Ordinal);
        public string Game { get; }
        public EveTestPacks(string game, params string[] packs)
        {
            Game = game ?? throw new ArgumentNullException(nameof(game));
            if (packs == null || packs.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("Test packs are named by their namespace.");
            this.packs = new HashSet<string>(packs, StringComparer.Ordinal);
        }
        public bool Allows(string pack) => packs.Contains(pack ?? Game);
        // Whether lists offer this pack's test content without being asked to: a mod author who turned it on wants to pick it.
        public bool Lists(string pack) => listed.Contains(pack ?? Game);

        // EN: The game's own switch together with the mods a person named in `testPacks` of the mod selection file. The game cannot be named there (a release Player has no way to turn its test
        //     content on), and a name that is not an enabled mod is an error: it would silently do nothing.
        // VI: Công tắc của game cộng các mod được nêu ở `testPacks` trong tệp chọn mod. Không nêu được game ở đó; nêu một gói không bật là lỗi, vì nếu không sẽ im lặng không làm gì.
        public static EveTestPacks ForMods(string game, bool gameOn, IEnumerable<string> testPacks, IEnumerable<string> enabledPacks)
        {
            var asked = (testPacks ?? throw new ArgumentNullException(nameof(testPacks))).ToArray();
            var enabled = new HashSet<string>(enabledPacks ?? throw new ArgumentNullException(nameof(enabledPacks)), StringComparer.Ordinal);
            if (asked.Contains(game) || asked.Contains("base")) throw new FormatException("testPacks of the mod selection cannot name the game itself ('" + game + "'): only mods turn their test content on there.");
            foreach (string pack in asked)
                if (string.IsNullOrWhiteSpace(pack) || !enabled.Contains(pack)) throw new FormatException("testPacks of the mod selection names '" + pack + "', which is not the namespace of an enabled mod.");
            if (asked.Distinct(StringComparer.Ordinal).Count() != asked.Length) throw new FormatException("testPacks of the mod selection names a mod twice.");
            var result = new EveTestPacks(game, gameOn ? asked.Append(game).ToArray() : asked);
            result.listed.UnionWith(asked);
            return result;
        }
    }

    public sealed partial class EveRegistryHub
    {
        public EveTestPacks TestPacks { get; internal set; } = EveTestPacks.None;
        private EveContentStage stage;
        private readonly Dictionary<(EveIRegistry, EveId), EveEntryMark> announced = new Dictionary<(EveIRegistry, EveId), EveEntryMark>();
        private readonly HashSet<(EveIRegistry, EveId)> heldBack = new HashSet<(EveIRegistry, EveId)>();

        // EN: True for the id of a JSON entry that is test content and was left out of this game. Code entries are not known here: their RegisterTest never ran.
        // VI: Đúng với id của mục JSON là đồ thử và đã bị giữ lại. Mục đăng ký bằng mã không có ở đây vì RegisterTest của nó chưa từng chạy.
        public bool IsHeldBack(EveId id) => heldBack.Any(x => x.Item2 == id);
        internal bool IsHeldBack(EveIRegistry registry, EveId id) => heldBack.Contains((registry, id));
        internal void HoldBack(EveIRegistry registry, EveId id) => heldBack.Add((registry, id));

        // Everything registered by `register` belongs to this stage.
        internal void RunStage(EveContentStage value, Action<EveRegistryHub> register)
        {
            var previous = stage; stage = value;
            try { register(this); } finally { stage = previous; }
        }

        // What an entry registers beside itself (a glow is also a look of the same id) belongs to the entry's stage. Call after the entry itself is registered.
        public void RegisterBeside<T>(EveRegistry<T> registry, EveId id, Action register) where T : class, EveIIdentified => RunStage(registry.MarkOf(id).Stage, _ => register());

        // The JSON loader says what it is about to commit; the registry takes the mark when the entry arrives.
        internal void Announce(EveIRegistry registry, EveId id, EveEntryMark mark) => announced.Add((registry, id), mark);
        internal void RequireAnnouncedEntries()
        {
            if (announced.Count == 0) return;
            var missing = announced.Keys.Select(x => x.Item2.ToString()).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            announced.Clear();
            throw new InvalidOperationException("Entries with stage or show were not registered under their section: " + string.Join(", ", missing) + ".");
        }

        internal EveEntryMark TakeMark(EveIRegistry registry, EveId id, EveShow show)
        {
            if (announced.TryGetValue((registry, id), out var mark)) { announced.Remove((registry, id)); return mark; }
            return stage == EveContentStage.Release && show == null ? EveEntryMark.Default : new EveEntryMark(stage, show);
        }

        // EN: The registry a JSON section fills: the named registry with the same name, ignoring case and underscores (`rogueliteRuns` is `roguelite_runs`).
        // VI: Sổ mà một mảng JSON đổ vào: sổ có cùng tên, bỏ qua hoa thường và dấu gạch dưới.
        internal EveIRegistry Section(string section)
        {
            string name = Plain(section);
            foreach (var pair in namedRegistries) if (Plain(pair.Key) == name) return (EveIRegistry)pair.Value;
            throw new FormatException("Entries of '" + section + "' cannot carry stage or show: no registry has that name.");
        }
        private static string Plain(string name) => name.Replace("_", "").ToLowerInvariant();
    }
}
