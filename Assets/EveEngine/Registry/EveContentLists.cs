using System;
using System.Collections.Generic;
using System.Linq;

namespace EveEngine
{
    // EN: A list content is offered in: something a person picks from, or something drawn at random (Docs/ContentStagePlan.md section 3). It names the kinds of definition it takes;
    //     entries say with `show` whether they are in it. Games and mods register lists like any other content.
    // VI: Một danh sách chào mời nội dung: cho người chọn, hoặc để bốc ngẫu nhiên. Nó nêu các loại định nghĩa nó nhận; mục dùng `show` để nói có nằm trong đó không.
    public sealed class EveListDefinition : EveIIdentified
    {
        private readonly Type[] types;
        public EveId Id { get; }
        // The full names of the kinds, in a fixed order (part of the content hash).
        public IReadOnlyList<string> Kinds { get; }
        public EveListDefinition(EveId id, params Type[] kinds)
        {
            if (!id.IsValid) throw new ArgumentException("A list needs a valid id.");
            if (kinds == null || kinds.Length == 0 || kinds.Any(x => x == null || !x.IsClass || !typeof(EveIIdentified).IsAssignableFrom(x)) || kinds.Distinct().Count() != kinds.Length)
                throw new ArgumentException("List " + id + " names at least one kind of definition, each once.");
            Id = id; types = kinds.OrderBy(x => x.FullName, StringComparer.Ordinal).ToArray();
            Kinds = Array.AsReadOnly(types.Select(x => x.FullName).ToArray());
        }
        public bool Takes(Type kind) => kind != null && types.Any(x => x.IsAssignableFrom(kind));
        internal IReadOnlyList<Type> Types => types;
    }

    // EN: One row of a list: the original entry's id, and the definition to use for it (its replacement when a mod overrides it).
    // VI: Một dòng của danh sách: id của mục gốc, và định nghĩa dùng cho nó (bản thay thế nếu có mod ghi đè).
    public sealed class EveListRow<T> where T : class, EveIIdentified
    {
        public EveId Id { get; }
        public T Definition { get; }
        public bool IsTest { get; }
        internal EveListRow(EveId id, T definition, bool test) { Id = id; Definition = definition; IsTest = test; }
    }

    // EN: What a list needs to know about the entries of one registry.
    // VI: Điều một danh sách cần biết về các mục của một sổ.
    internal interface EveIListedRegistry
    {
        IEnumerable<(EveId Id, EveIIdentified Definition, EveEntryMark Mark)> Rows(EveId list);
        EveIIdentified Entry(EveId id);
    }

    public sealed partial class EveRegistry<T> : EveIListedRegistry where T : class, EveIIdentified
    {
        // An entry that only replaces another is not a row of its own, unless its `show` names the list; the row of the original shows what is in effect.
        IEnumerable<(EveId Id, EveIIdentified Definition, EveEntryMark Mark)> EveIListedRegistry.Rows(EveId list)
        {
            var replacements = new HashSet<EveId>(bindings.Values.SelectMany(x => x.Candidates).Select(x => x.Target));
            foreach (EveId id in entries.Keys)
            {
                var mark = marks.TryGetValue(id, out var own) ? own : EveEntryMark.Default;
                if (!mark.Show.Allows(list) || replacements.Contains(id) && mark.Show.Lists == null) continue;
                yield return (id, GetEffective(id), mark);
            }
        }
        EveIIdentified EveIListedRegistry.Entry(EveId id) => entries[id];
    }

    public sealed partial class EveRegistryHub
    {
        public EveRegistry<EveListDefinition> Lists() => IsSealed ? Get<EveListDefinition>() : GetOrCreate<EveListDefinition>();

        // EN: Whether lists also offer test content on this machine. It changes what is shown, never what exists, so it is not compared between machines.
        // VI: Danh sách trên máy này có chào cả đồ thử không. Chỉ đổi thứ được hiện, không đổi thứ tồn tại, nên không so giữa các máy.
        public bool ListTestContent { get; set; }

        // EN: The one way to read what may be offered: the entries whose `show` allows this list, with overrides applied, ordered by id. Test content is left out unless it is listed on this machine,
        //     it belongs to a mod named in `testPacks`, or the caller asks for it (tools). Looking an entry up by id never depends on this.
        // VI: Cách duy nhất để đọc những gì được chào mời: các mục có `show` cho phép danh sách này, đã áp ghi đè, xếp theo id. Đồ thử bị bỏ ra trừ khi máy này bật liệt kê hoặc nơi gọi yêu cầu.
        public IReadOnlyList<EveListRow<T>> List<T>(EveId list, bool? includeTest = null) where T : class, EveIIdentified
        {
            if (!IsSealed) throw new InvalidOperationException("Lists are read from sealed content.");
            if (!Lists().TryGet(list, out var definition)) throw new KeyNotFoundException("Unknown list " + list + ".");
            if (!definition.Types.Any(x => typeof(T).IsAssignableFrom(x) || x.IsAssignableFrom(typeof(T))))
                throw new InvalidOperationException("List " + list + " does not hold " + typeof(T).Name + ".");
            var result = new List<EveListRow<T>>();
            foreach (var registry in definition.Types.Select(RegistryOf).Where(x => x != null).Distinct().ToArray())
                foreach (var row in ((EveIListedRegistry)registry).Rows(list))
                {
                    if (!definition.Takes(row.Definition.GetType()) || !(row.Definition is T value)) continue;
                    bool isTest = row.Mark.Stage == EveContentStage.Test;
                    if (!isTest || (includeTest ?? (ListTestContent || TestPacks.Lists(row.Id.Namespace)))) result.Add(new EveListRow<T>(row.Id, value, isTest));
                }
            return result.OrderBy(x => x.Id.ToString(), StringComparer.Ordinal).ToList().AsReadOnly();
        }

        private EveIRegistry RegistryOf(Type kind) => registries.TryGetValue(kind, out var own) ? own : FamilyOf(kind);

        // A `show` that names a list which does not exist, or which does not take this kind of entry, would silently hide the entry: it is an error instead.
        private void ValidateShownLists()
        {
            registries.TryGetValue(typeof(EveListDefinition), out var found); var lists = found as EveRegistry<EveListDefinition>;
            foreach (var registry in registries.Values)
                foreach (var pair in registry.Marks)
                    foreach (var list in pair.Value.Show.Lists ?? Array.Empty<EveId>())
                    {
                        if (lists == null || !lists.TryGet(list, out var definition)) throw new InvalidOperationException("Content " + pair.Key + ": show names unknown list " + list + ".");
                        var kind = ((EveIListedRegistry)registry).Entry(pair.Key).GetType();
                        if (!definition.Takes(kind)) throw new InvalidOperationException("Content " + pair.Key + ": show names list " + list + ", which does not take " + kind.Name + ".");
                    }
        }
    }
}
