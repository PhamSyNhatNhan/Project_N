using System;
using System.Collections.Generic;

namespace EveEngine
{
    // EN: Marks a content definition that can be stored under an EveId.
    // VI: Đánh dấu định nghĩa nội dung có thể lưu theo EveId.
    public interface EveIIdentified
    {
        EveId Id { get; }
    }

    // EN: Exposes the registration lifecycle shared by all typed registries.
    // VI: Cung cấp vòng đời đăng ký chung cho các registry theo loại.
    public interface EveIRegistry
    {
        bool IsSealed { get; }
        IEnumerable<EveIIdentified> Definitions { get; }
        // The entries whose stage or show is not the default (release, every list).
        IEnumerable<KeyValuePair<EveId, EveEntryMark>> Marks { get; }
        void Seal();
    }

    // EN: Lets a family registry accept a subclass definition whose static type was inferred as the subclass (mod registration).
    // VI: Cho registry họ nhận định nghĩa lớp con mà kiểu tĩnh bị suy ra là lớp con (đăng ký của mod).
    internal interface EveIUntypedRegistry { void RegisterUntyped(EveIIdentified definition, EveShow show); IEnumerable<(EveId PublicId, EveId Identity)> PublicIds(); }

    // EN: Stores one type of content definition and rejects duplicate IDs.
    // VI: Lưu một loại định nghĩa nội dung và từ chối ID trùng.
    public sealed partial class EveRegistry<T> : EveIRegistry, EveIUntypedRegistry where T : class, EveIIdentified
    {
        void EveIUntypedRegistry.RegisterUntyped(EveIIdentified definition, EveShow show)
            => Register(definition as T ?? throw new ArgumentException($"Definition {definition?.Id} is not a {typeof(T).Name}.", nameof(definition)), show);
        private readonly Dictionary<EveId, T> entries = new Dictionary<EveId, T>();
        private readonly Dictionary<EveId, EveEntryMark> marks = new Dictionary<EveId, EveEntryMark>();
        private readonly EveRegistryHub hub;
        public EveRegistry() { }
        internal EveRegistry(EveRegistryHub hub) { this.hub = hub; }
        public bool IsSealed { get; private set; }
        public int Count => entries.Count;
        public IEnumerable<EveIIdentified> Definitions => entries.Values;

        public IEnumerable<KeyValuePair<EveId, EveEntryMark>> Marks => marks;

        // EN: Stage and show of an entry. A public id answers for the original entry, never for the implementation that replaces it.
        // VI: Trạng thái và nơi hiện của một mục. Id công khai trả lời cho mục gốc, không phải cho bản thay thế.
        public EveEntryMark MarkOf(EveId id)
        {
            id = ResolveIdentity(id);
            if (!entries.ContainsKey(id)) throw new KeyNotFoundException(Missing(id));
            return marks.TryGetValue(id, out var mark) ? mark : EveEntryMark.Default;
        }

        private string Missing(EveId id) => hub != null && hub.IsHeldBack(this, id)
            ? $"{typeof(T).Name} {id} is test content and is not loaded in this game."
            : $"Unknown {typeof(T).Name} ID: {id}.";

        public void Register(T definition) => Register(definition, null);

        // EN: `show` null = offered in every list of its kind. The stage comes from the module method or the JSON entry being registered, never from here.
        // VI: `show` null = có ở mọi danh sách cùng loại. Trạng thái lấy từ hàm module hoặc mục JSON đang đăng ký, không đặt ở đây.
        public void Register(T definition, EveShow show)
        {
            if (IsSealed) throw new InvalidOperationException($"Registry<{typeof(T).Name}> is sealed.");
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            EveId id = definition.Id;
            if (!id.IsValid) throw new ArgumentException("Definition ID is required.", nameof(definition));
            if (id.Namespace == "base") throw new InvalidOperationException("base is reserved for public bindings, not definitions.");
            if (entries.ContainsKey(id)) throw new InvalidOperationException($"Duplicate {typeof(T).Name} ID: {id}.");
            entries.Add(id, definition);
            var mark = hub != null ? hub.TakeMark(this, id, show) : new EveEntryMark(EveContentStage.Release, show);
            if (!mark.IsDefault) marks.Add(id, mark);
        }

        public T Get(EveId id)
        {
            if (bindings.ContainsKey(id)) return GetBindingDefinition(id);
            if (!entries.TryGetValue(id, out T value))
                throw new KeyNotFoundException(Missing(id));
            return value;
        }

        public bool TryGet(EveId id, out T value)
        {
            if (bindings.ContainsKey(id))
            {
                value = GetBindingDefinition(id);
                return true;
            }
            return entries.TryGetValue(id, out value);
        }
        public IReadOnlyDictionary<EveId, T> Snapshot() => new Dictionary<EveId, T>(entries);
        public void Seal()
        {
            ValidateBindings();
            IsSealed = true;
        }
    }
}
