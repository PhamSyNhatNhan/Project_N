using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;

// EN: A shared keyword of skill descriptions (Docs/CharacterScreenPlan.md C2): an ID, a localized name and a localized explanation shown when the
//     player taps the word. A keyword with `KindTag` is a skill kind: the character screen lists it on a block whose damage values carry that tag.
//     Character-only keywords live in the character's `data.skillPage.keywords`; these are the ones every character shares. Presentation only.
// VI: Từ khóa chung của mô tả skill: ID, tên và câu giải thích (khóa ngôn ngữ). Có `KindTag` thì là loại skill, tự hiện trên khối có đòn mang nhãn đó.
public sealed class PNKeywordDefinition : EveIIdentified, EveIRegistrationReferences
{
    public EveId Id { get; }
    public string NameKey { get; }
    public string TextKey { get; }
    // Default when the keyword is not a skill kind.
    public EveId KindTag { get; }

    public PNKeywordDefinition(EveId id, string nameKey, string textKey, EveId kindTag = default)
    {
        if (!id.IsValid) throw new ArgumentException("Keyword ID is required.", nameof(id));
        Key(nameKey, nameof(nameKey)); Key(textKey, nameof(textKey));
        Id = id; NameKey = nameKey; TextKey = textKey; KindTag = kindTag;
    }

    public bool IsKind => KindTag.IsValid;

    // A localization key is an `namespace:path` ID (the same rule as every other display key).
    public static string Key(string key, string name)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Localization key is required.", name);
        try { EveId.Parse(key); } catch (Exception e) { throw new ArgumentException("Invalid localization key: " + key, name, e); }
        return key;
    }

    public void ValidateRegistrationReferences(string owner, IReadOnlyCollection<string> dependencies)
    {
        foreach (var key in new[] { NameKey, TextKey })
        {
            string ns = EveId.Parse(key).Namespace;
            if (ns != owner && ns != "base" && !dependencies.Contains(ns)) throw new InvalidOperationException("Keyword text requires a declared dependency: " + ns);
        }
    }
}

namespace EveEngine
{
    public static class PNKeywordRegistry
    {
        public static EveRegistry<PNKeywordDefinition> Keywords(this EveRegistryHub hub) => hub.Get<PNKeywordDefinition>();
    }
}
