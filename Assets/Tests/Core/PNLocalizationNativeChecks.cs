#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using EveEngine;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Localization.Settings;
using UnityEngine.Localization.Tables;

public static class PNLocalizationNativeChecks
{
    private sealed class ZeroFirst : IKeyGenerator { private long next; public long GetNextKey()=>next++; }
    public static int Run(string projectRoot)
    {
        if(Application.isPlaying)throw new InvalidOperationException("Idle Edit required.");
        int checks=PNLocalizationChecks.Run(projectRoot);
        void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;}
        string root=Path.Combine(projectRoot,"Assets/StreamingAssets/BaseContent/Localization");
        string manifest=PNLocalizationCatalog.ReadFile(root,"languages.json",true);
        // Every file the base declares (several per language, Docs/SkillGlossaryPlan.md G0).
        var files=new Dictionary<string,string>();foreach(var declared in PNLocalizationCatalog.DeclaredFiles(manifest))files[declared]=PNLocalizationCatalog.ReadFile(root,declared,true);
        PNLocalizationCatalog Catalog()=>PNLocalizationCatalog.Build(new[]{new PNLocalizationPack("project_n",true,Array.Empty<string>(),manifest,f=>files.TryGetValue(f,out var v)?v:null)});
        // Script reloads leave hidden copies of an earlier generation in the Editor's memory: count from what is there, not from zero.
        int Settings()=>Resources.FindObjectsOfTypeAll<PNJsonLocalizationSettings>().Length;
        int Tables()=>System.Linq.Enumerable.Count(Resources.FindObjectsOfTypeAll<StringTable>(),t=>t.hideFlags==HideFlags.HideAndDontSave);
        PNLocalization.Shutdown();int settingsBefore=Settings(),tablesBefore=Tables();
        PNLocalization.EnsureBase();PNLocalization.Select("vi",false);
        try
        {
            // The ids of the keys are ours, 1 to n: the library's own can be 0 (seen on a phone 2026-12-23), and an entry with id 0 cannot be added.
            foreach(string code in new[]{"vi","en"})
            {
                PNLocalization.Select(code,false);var entries=LocalizationSettings.StringDatabase.GetTable(PNLocalization.CollectionName).SharedData.Entries;bool inOrder=entries.Count>400;
                for(int i=0;i<entries.Count;i++)inOrder&=entries[i].Id==i+1;
                Check(inOrder,"key ids are 1 to n: "+code);
            }
            PNLocalization.Select("vi",false);
            var zero=ScriptableObject.CreateInstance<SharedTableData>();var zeroTable=ScriptableObject.CreateInstance<StringTable>();
            try{zero.KeyGenerator=new ZeroFirst();zero.AddKey("a:one");zeroTable.SharedData=zero;Check(zeroTable.AddEntry("a:one","x")==null,"the library still refuses an entry with id 0, the reason for our own ids");}
            finally{UnityEngine.Object.DestroyImmediate(zeroTable);UnityEngine.Object.DestroyImmediate(zero);}
            Check(PNLocalization.Text("project_n:example.damage",new Dictionary<string,object>{{"damage",12},{"duration",3}})=="Gây 12 sát thương trong 3 giây.","native named args");
            PNLocalization.Select("en",false);Check(LocalizationSettings.StringDatabase.GetLocalizedString(PNLocalization.CollectionName,"project_n:ui.start")=="Start","native provider path");
            var pluralEn=JObject.Parse(files["en/ui.json"]);pluralEn["project_n:plural"]=new JObject{{"text","{count} {count:plural:item|items}"},{"smart",true}};files["en/ui.json"]=pluralEn.ToString();
            var withFrench=JObject.Parse(manifest);((JArray)withFrench["languages"]).Add(new JObject{{"code","fr"},{"nativeName","Français"}});manifest=withFrench.ToString();files["fr.json"]="{}";
            var pluralHub=new EveRegistryHub();pluralHub.Seal();var pluralContent=new EveContentContext(EveCodeModSession.Empty());pluralContent.Publish(pluralHub,EveContentCompatibility.Create(pluralHub,Array.Empty<EveContentDocument>(),"localization-check"));
            try { PNLocalization.PublishContent(Catalog(),pluralContent);
                Check(PNLocalization.Text("project_n:plural",new Dictionary<string,object>{{"count",1}})=="1 item","English singular");
                Check(PNLocalization.Text("project_n:plural",new Dictionary<string,object>{{"count",2}})=="2 items","English plural");
                PNLocalization.Select("vi",false);
                Check(PNLocalization.Text("project_n:plural",new Dictionary<string,object>{{"count",1}})=="1 item","English fallback retains English plural grammar");
                PNLocalization.Select("fr",false);
                Check(PNLocalization.Text("project_n:plural",new Dictionary<string,object>{{"count",0}})=="0 items","English fallback does not use French zero-as-singular rule");
            }finally{pluralContent.Dispose();}
            var before=PNLocalization.Text("project_n:ui.start");int revision=PNLocalization.Revision;
            var bad=JObject.Parse(files["vi/ui.json"]);bad["project_n:broken"]=new JObject{{"text","Unclosed {"},{"smart",true}};files["vi/ui.json"]=bad.ToString();
            var hub=new EveRegistryHub();hub.Seal();var content=new EveContentContext(EveCodeModSession.Empty());content.Publish(hub,EveContentCompatibility.Create(hub,Array.Empty<EveContentDocument>(),"localization-check"));
            bool failed=false;try{PNLocalization.PublishContent(Catalog(),content);}catch(Exception){failed=true;}
            Check(failed&&PNLocalization.Revision==revision&&PNLocalization.Text("project_n:ui.start")==before,"malformed smart candidate leaves current generation intact");content.Dispose();
            Check(Settings()==settingsBefore+1,"failed candidate settings cleaned");
        }
        finally { PNLocalization.Shutdown(); }
        Check(Settings()==settingsBefore,"settings cleanup");
        Check(Tables()==tablesBefore,"table cleanup");
        return checks;
    }
}
#endif
