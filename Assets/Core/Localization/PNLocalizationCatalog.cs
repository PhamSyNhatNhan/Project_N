using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using EveEngine;

// Presentation data only: never registered in, or hashed as, gameplay definitions.
public sealed class PNLanguage
{
    public string Code { get; }
    public string NativeName { get; }
    // The first of Files (a language of one file keeps its old meaning).
    public string File { get; }
    // Every file of this language in the pack that first declared it, in declaration order (paths inside Localization/, '/' separated).
    public IReadOnlyList<string> Files { get; }
    public string FontProfile { get; }
    public string Fallback { get; }
    public PNLanguage(string code, string name, string file, string font, string fallback) : this(code, name, new[] { file }, font, fallback) { }
    public PNLanguage(string code, string name, IReadOnlyList<string> files, string font, string fallback)
    { Code=code; NativeName=name; Files=Array.AsReadOnly(files.ToArray()); File=Files[0]; FontProfile=font; Fallback=fallback; }
}
public sealed class PNTranslation
{
    public string Text { get; }
    public bool Smart { get; }
    public string Source { get; }
    public PNTranslation(string text, bool smart, string source) { Text=text; Smart=smart; Source=source; }
}
public sealed class PNLocalizationPack
{
    public string Namespace { get; }
    public bool IsBase { get; }
    public IReadOnlyList<string> Dependencies { get; }
    public string Manifest { get; }
    public Func<string,string> ReadOptional { get; }
    public PNLocalizationPack(string ns, bool isBase, IEnumerable<string> dependencies, string manifest, Func<string,string> readOptional)
    { Namespace=ns; IsBase=isBase; Dependencies=Array.AsReadOnly(dependencies.ToArray()); Manifest=manifest; ReadOptional=readOptional; }
}
public sealed class PNLocalizationCatalog
{
    public const int MaxFileBytes=4*1024*1024, MaxManifestBytes=256*1024, MaxEntryBytes=16*1024, MaxKeys=50000, MaxLocales=128;
    // A language may split its strings into several files (Docs/SkillGlossaryPlan.md G0): at most this many, and paths at most MaxFolders deep.
    public const int MaxFilesPerLanguage=64, MaxFolders=3, MaxPathChars=120;
    public string Default { get; private set; }
    public string Fallback { get; private set; }
    public IReadOnlyDictionary<string,PNLanguage> Languages { get; private set; }
    private readonly Dictionary<string,Dictionary<string,PNTranslation>> tables=new Dictionary<string,Dictionary<string,PNTranslation>>(StringComparer.Ordinal);
    public IEnumerable<string> Keys => tables.Values.SelectMany(t=>t.Keys).Distinct(StringComparer.Ordinal).OrderBy(k=>k,StringComparer.Ordinal);
    public IEnumerable<string> Namespaces => Keys.Select(k=>k.Split(':')[0]).Distinct(StringComparer.Ordinal);
    public static string Code(string input)
    {
        if(string.IsNullOrWhiteSpace(input)||input.Length>32)throw new FormatException("Invalid locale code.");
        try { var culture=CultureInfo.GetCultureInfo(input); if(culture.Equals(CultureInfo.InvariantCulture))throw new FormatException("Invariant locale is not a language.");return culture.Name; }
        catch(CultureNotFoundException e){throw new FormatException("Unsupported locale code: "+input,e);}
    }
    public static JObject Object(string json, int maxBytes, string source)
    {
        if(json==null||Encoding.UTF8.GetByteCount(json)>maxBytes)throw new FormatException(source+": missing or oversized JSON.");
        try { using(var sr=new StringReader(json))using(var reader=new JsonTextReader(sr){MaxDepth=32}) {
            var obj=JObject.Load(reader,new JsonLoadSettings{DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error});
            if(reader.Read())throw new FormatException(source+": trailing JSON."); return obj;
        }} catch(JsonException e){throw new FormatException(source+": "+e.Message,e);}
    }
    public static void Fields(JObject obj, params string[] allowed)
    { foreach(var p in obj.Properties())if(!allowed.Contains(p.Name,StringComparer.Ordinal))throw new FormatException("Unknown localization field: "+p.Name); }
    private static string Required(JObject obj,string name)
    { var t=obj[name];if(t?.Type!=JTokenType.String||string.IsNullOrWhiteSpace((string)t))throw new FormatException("Required string: "+name);return (string)t; }
    private static string Optional(JObject obj,string name,string fallback=null)
    { if(obj[name]==null)return fallback;return Required(obj,name); }
    // A JSON file inside Localization/, optionally in up to MaxFolders sub-folders ('/' only): folders are letters, digits, '-' and '_'; the file name
    // may also hold '.'; no empty part, no "..", no absolute path, no backslash.
    public static string RelativeFile(string value)
    {
        bool Bad()
        {
            if(string.IsNullOrWhiteSpace(value)||value.Length>MaxPathChars||!value.EndsWith(".json",StringComparison.Ordinal)||value.Contains("..")||value.StartsWith("/",StringComparison.Ordinal))return true;
            var parts=value.Split('/'); if(parts.Length>MaxFolders+1)return true;
            for(int i=0;i<parts.Length;i++)
            {
                string part=parts[i]; bool last=i==parts.Length-1;
                if(part.Length==0||part.Any(c=>!(char.IsLetterOrDigit(c)&&c<128||c=='-'||c=='_'||last&&c=='.')))return true;
            }
            return false;
        }
        if(Bad())throw new FormatException("Localization file must be a JSON file inside Localization/ (up to "+MaxFolders+" folders): "+value);
        return value;
    }
    // The files of one language entry of languages.json: "files" (a list) or "file" (one), never both; "<code>.json" when neither is given.
    public static IReadOnlyList<string> LanguageFiles(JObject language, string code)
    {
        if(language["file"]!=null&&language["files"]!=null)throw new FormatException("Use file or files, not both: "+code);
        if(language["files"]==null)return new[]{RelativeFile(Optional(language,"file",code+".json"))};
        if(!(language["files"] is JArray list)||list.Count==0||list.Count>MaxFilesPerLanguage)throw new FormatException("files must be a list of 1-"+MaxFilesPerLanguage+" paths: "+code);
        var result=new List<string>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var t in list){if(t.Type!=JTokenType.String)throw new FormatException("files must be strings: "+code);string f=RelativeFile((string)t);if(!seen.Add(f))throw new FormatException("Duplicate localization file: "+f);result.Add(f);}
        return result;
    }
    // Every file a languages.json declares (the packaged reader fetches them by name: a pack's folder cannot be listed on every platform).
    public static IReadOnlyList<string> DeclaredFiles(string manifest)
    {
        var root=Object(manifest,MaxManifestBytes,"languages.json");
        if(!(root["languages"] is JArray array))throw new FormatException("languages array required.");
        var result=new List<string>();
        foreach(var item in array){var l=item as JObject??throw new FormatException("Language must be object.");result.AddRange(LanguageFiles(l,Code(Required(l,"code"))));}
        return result;
    }
    public static string ReadFile(string root,string file,bool required=false,int maxBytes=MaxFileBytes)
    {
        RelativeFile(file); string path=Path.Combine(root,file.Replace('/',Path.DirectorySeparatorChar));
        if(!System.IO.File.Exists(path)){if(required)throw new FileNotFoundException("Missing localization file",path);return null;}
        // No link anywhere on the way: the root, every sub-folder and the file.
        string step=root;
        if((System.IO.File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)throw new FormatException("Linked localization paths are not allowed: "+root);
        foreach(var part in file.Split('/')){step=Path.Combine(step,part);if((System.IO.File.GetAttributes(step)&FileAttributes.ReparsePoint)!=0)throw new FormatException("Linked localization paths are not allowed: "+step);}
        if(new FileInfo(path).Length>maxBytes)throw new FormatException("Oversized localization file: "+path);
        return new UTF8Encoding(false,true).GetString(System.IO.File.ReadAllBytes(path));
    }
    public static PNLocalizationCatalog Build(IEnumerable<PNLocalizationPack> inputs)
    {
        var packs=inputs.ToArray(); if(packs.Count(p=>p.IsBase)!=1)throw new FormatException("One base localization pack required.");
        var result=new PNLocalizationCatalog();long totalBytes=0;var languages=new Dictionary<string,PNLanguage>(StringComparer.Ordinal);var manifests=new Dictionary<PNLocalizationPack,JObject>();
        var mappings=new Dictionary<PNLocalizationPack,Dictionary<string,IReadOnlyList<string>>>();var knownPacks=new HashSet<string>(StringComparer.Ordinal);
        foreach(var p in packs){if(!knownPacks.Add(p.Namespace))throw new FormatException("Duplicate localization pack: "+p.Namespace);}
        foreach(var p in packs.OrderByDescending(p=>p.IsBase))
        {
            var map=new Dictionary<string,IReadOnlyList<string>>(StringComparer.Ordinal); mappings.Add(p,map);
            if(p.Manifest==null){if(p.IsBase)throw new FormatException("Base languages.json required.");continue;}
            var root=Object(p.Manifest,MaxManifestBytes,p.Namespace+"/Localization/languages.json");Fields(root,"schemaVersion","default","fallback","languages","overrides");
            if(root["schemaVersion"]?.Type!=JTokenType.Integer||(int)root["schemaVersion"]!=1)throw new FormatException("Localization schemaVersion must be 1.");
            manifests.Add(p,root);
            if(p.IsBase){result.Default=Code(Required(root,"default"));result.Fallback=Code(Required(root,"fallback"));}
            else if(root["default"]!=null||root["fallback"]!=null)throw new FormatException("Only base may set default/fallback.");
            if(!(root["languages"] is JArray array))throw new FormatException("languages array required.");
            var files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var item in array){var l=item as JObject??throw new FormatException("Language must be object.");Fields(l,"code","nativeName","file","files","fontProfile","fallback");
                string code=Code(Required(l,"code"));var list=LanguageFiles(l,code);if(map.ContainsKey(code))throw new FormatException("Duplicate locale/file: "+code);
                foreach(var f in list)if(!files.Add(f))throw new FormatException("Duplicate locale/file: "+f);map.Add(code,list);
                var desc=new PNLanguage(code,Optional(l,"nativeName",languages.TryGetValue(code,out var prior)?prior.NativeName:null)??throw new FormatException("nativeName required: "+code),list,Optional(l,"fontProfile","default"),l["fallback"]==null?null:Code(Required(l,"fallback")));
                if(desc.NativeName.Length>100)throw new FormatException("Language name too long.");
                if(languages.TryGetValue(code,out var old)){if(old.NativeName!=desc.NativeName||old.FontProfile!=desc.FontProfile||old.Fallback!=desc.Fallback)throw new FormatException("Conflicting locale metadata: "+code);}
                else languages.Add(code,desc);
            }
        }
        if(languages.Count>MaxLocales||!languages.ContainsKey(result.Default)||!languages.ContainsKey(result.Fallback))throw new FormatException("Invalid default/fallback/locales count.");
        result.Languages=new ReadOnlyDictionary<string,PNLanguage>(languages);
        foreach(var code in languages.Keys)result.Chain(code).ToArray();
        var writers=new Dictionary<string,PNLocalizationPack>(StringComparer.Ordinal);
        foreach(var p in packs)
        {
            var permissions=new HashSet<string>(StringComparer.Ordinal);
            if(manifests.TryGetValue(p,out var manifest)&&manifest["overrides"]!=null){if(!(manifest["overrides"] is JArray overrides))throw new FormatException("overrides must be array.");foreach(var t in overrides){var o=t as JObject??throw new FormatException("override must be object.");Fields(o,"locale","keys");var code=Code(Required(o,"locale"));if(!languages.ContainsKey(code)||!(o["keys"] is JArray keys))throw new FormatException("Invalid override locale/keys.");foreach(var k in keys){if(k.Type!=JTokenType.String||!permissions.Add(code+"/"+(string)k))throw new FormatException("Duplicate/invalid override key.");}}}
            int keyCount=0;
            foreach(var language in languages.Values)
            {
                var explicitFiles=mappings[p].TryGetValue(language.Code,out var declared);var fileList=declared??new[]{language.Code+".json"};
                // Keys of this language in this pack, by the file that gave them: the same key in two files of one pack is an error.
                var origin=new Dictionary<string,string>(StringComparer.Ordinal);
                foreach(var file in fileList){
                string json=p.ReadOptional(file);if(json==null){if(explicitFiles||p.IsBase&&language.Code==result.Fallback)throw new FormatException("Missing declared localization file: "+p.Namespace+"/"+file);continue;}
                totalBytes+=Encoding.UTF8.GetByteCount(json);if(totalBytes>32*1024*1024)throw new FormatException("Localization catalogue exceeds 32MiB.");
                string source=p.Namespace+"/Localization/"+file;var root=Object(json,MaxFileBytes,source);
                if(!result.tables.TryGetValue(language.Code,out var table))result.tables.Add(language.Code,table=new Dictionary<string,PNTranslation>(StringComparer.Ordinal));
                foreach(var entry in root.Properties())
                {
                    if(origin.TryGetValue(entry.Name,out var first))throw new FormatException("Duplicate translation key "+entry.Name+" in "+first+" and "+source);
                    origin.Add(entry.Name,source);
                    if(++keyCount>MaxKeys)throw new FormatException("Too many localization entries: "+p.Namespace);
                    var split=entry.Name.Split(':');if(split.Length!=2||!EveId.TryParse(entry.Name,out _)||split[1].Any(c=>!(c>='a'&&c<='z'||c>='0'&&c<='9'||c=='_'||c=='-'||c=='.')))throw new FormatException("Invalid translation key: "+entry.Name);
                    string ns=split[0],writerKey=language.Code+"/"+entry.Name;
                    if(ns!=p.Namespace){if(!p.Dependencies.Contains(ns)||!permissions.Contains(writerKey)||!result.Keys.Contains(entry.Name))throw new FormatException("Foreign translation key requires dependency/override and existing owner key: "+entry.Name);}
                    if(writers.TryGetValue(writerKey,out var writer)&&writer!=p&&!p.Dependencies.Contains(writer.Namespace))throw new FormatException("Conflicting translation providers: "+entry.Name);
                    string text;bool smart=false;
                    if(entry.Value.Type==JTokenType.String)text=(string)entry.Value;
                    else {var v=entry.Value as JObject??throw new FormatException("Translation must be string/object: "+entry.Name);Fields(v,"text","smart");if(v["text"]?.Type!=JTokenType.String||v["smart"]?.Type!=JTokenType.Boolean)throw new FormatException("text/string and smart/bool required.");text=(string)v["text"];smart=(bool)v["smart"];}
                    if(Encoding.UTF8.GetByteCount(text)>MaxEntryBytes)throw new FormatException("Translation entry too long: "+entry.Name);
                    table[entry.Name]=new PNTranslation(text,smart,source);writers[writerKey]=p;
                }
                }
            }
            foreach(var permission in permissions)if(!writers.TryGetValue(permission,out var writer)||writer!=p)throw new FormatException("Unused localization override: "+permission);
        }
        return result;
    }
    public IEnumerable<string> Chain(string code)
    {
        var seen=new HashSet<string>(StringComparer.Ordinal);int depth=0;
        while(code!=null){if(!Languages.TryGetValue(code,out var l))throw new FormatException("Unknown fallback locale: "+code);if(!seen.Add(code)||++depth>16)throw new FormatException("Cyclic/deep locale fallback: "+code);yield return code;code=l.Fallback;}
        if(seen.Add(Fallback))yield return Fallback;
    }
    public bool TryGet(string code,string key,out PNTranslation entry)
        =>TryGet(code,key,out entry,out _);
    public bool TryGet(string code,string key,out PNTranslation entry,out string resolvedLocale)
    {
        foreach(string c in Chain(code))if(tables.TryGetValue(c,out var table)&&table.TryGetValue(key,out entry)){resolvedLocale=c;return true;}
        entry=null;resolvedLocale=null;return false;
    }
}
