using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEngine;

// EN: Configures the reusable runtime with Project_N content modules.
// VI: Cáº¥u hÃ¬nh runtime dÃ¹ng láº¡i báº±ng cÃ¡c module ná»™i dung cá»§a Project_N.
public class EveGameRuntime : EveRuntime
{
    [SerializeField] private string baseContentFolder = "BaseContent";
    [SerializeField] private string modsFolder = "Mods";
    [SerializeField] private string enabledModsFile = "enabled.json";
    private IReadOnlyList<EveContentPack> packs;
    private string[] modTestPacks = System.Array.Empty<string>();
#if UNITY_5_3_OR_NEWER
    private PNLocalizationCatalog localizationCandidate;
    private PNWorldBundleService bundleService;
    private System.Guid bundleGeneration;
    public PNWorldBundleService WorldAssets
    {
        get
        {
            if(Content==null||!Content.IsReady)throw new System.InvalidOperationException("Ready content required for assets.");
            if(bundleService==null||bundleGeneration!=Content.GenerationId)
            {bundleService=new PNWorldBundleService((packs??System.Array.Empty<EveContentPack>()).Where(p=>p.Assets!=null).SelectMany(p=>p.Assets.Bundles));bundleGeneration=Content.GenerationId;Content.RegisterCleanup(bundleService.Dispose);}
            return bundleService;
        }
    }
#endif
    // EN: Bump when executable gameplay rules change, even if JSON stays the same.
    // VI: TÄƒng phiÃªn báº£n khi luáº­t gameplay trong code Ä‘á»•i dÃ¹ JSON váº«n giá»¯ nguyÃªn.
    public const string CurrentRulesVersion = "project_n:271";
    public override string RulesVersion => CurrentRulesVersion;
#if UNITY_5_3_OR_NEWER
    internal bool IsBootstrapOwner { get; set; }
    protected override void Awake()
    {
        if (!Application.isPlaying) return;
        if (IsBootstrapOwner) { EnsureContentLoaded(); return; }
        // A scene entry never owns content, even after the previous play has ended.
        try { PNGameBootstrap.SceneEntry(this); }
        finally { Destroy(this); }
    }
    protected override void BindSession(EveSessionContext session)
    {
        if (!Application.isPlaying) return;
        // Register before binding, so partial initialization also has a cleanup owner.
        session.RegisterCleanup(() => GetComponent<PNAreaManager>()?.Shutdown());
        session.RegisterCleanup(() => GetComponent<PNBlastManager>()?.Shutdown());
        session.RegisterCleanup(() => GetComponent<PNProjectileManager>()?.Shutdown());
        session.RegisterCleanup(() => GetComponent<PNUiRuntime>()?.Unbind());
        PNAreaManager.Attach(this);
        PNBlastManager.Attach(this);
        PNProjectileManager.Attach(this, PNGameBootstrap.Config.Projectiles);
        PNUiRuntime.Attach(this);
        PNGameSession.Attach(this, session);
        // Buff end effects that outlive their presenter (the Sidus crown shattering): capped, short, real clock; disposed with the session. No drawing without a GPU.
        PNBuffDetachedEffects.Configure(session, 64, 2, () => Time.realtimeSinceStartupAsDouble, SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null);
    }
#endif
    protected virtual bool ModsAllowed
    {
        get
        {
#if UNITY_5_3_OR_NEWER
            return Application.platform != RuntimePlatform.Android && Application.platform != RuntimePlatform.IPhonePlayer;
#else
            return true;
#endif
        }
    }
    protected override IEnumerable<EveOverrideSelection> ReadOverrideSelections()
        => ModsAllowed ? EveOverrideSelection.Read(Path.Combine(ModsDirectory, "overrides.json"))
            : System.Array.Empty<EveOverrideSelection>();
    protected virtual string ModsDirectory => Path.Combine(Application.persistentDataPath, modsFolder);

    protected override IEnumerable<EveContentDocument> ReadContentDocuments()
    {
        string modsDirectory = ModsDirectory;
        var selection = ModsAllowed ? EveDirectoryContentSource.ReadSelection(Path.Combine(modsDirectory, enabledModsFile)) : (System.Array.Empty<string>(), System.Array.Empty<string>());
        modTestPacks = selection.Item2;
        var source = new PNGameContentSource(
            Path.Combine(Application.streamingAssetsPath, baseContentFolder),
            modsDirectory, selection.Item1);
        packs = source.ReadPacks();
#if UNITY_5_3_OR_NEWER
        localizationCandidate=PNLocalization.PreparePacks(packs);
#endif
        return source.ReadDocuments(packs);
    }

    protected override void OnContentPublished(EveContentContext content)
    {
#if UNITY_5_3_OR_NEWER
        content.Registry.ListTestContent = ListsTestContent;
        // Existing memory-document runtimes override ReadContentDocuments without pack I/O.
        PNMobileStyleCatalog.Publish(content);
        PNVisualPacks.Publish(packs);   // where the PNG of every Visual part is read from
        // They retain base presentation; the normal pack path always supplies its staged catalogue.
        if(localizationCandidate==null){PNLocalization.EnsureBase();return;}
        PNLocalization.PublishContent(localizationCandidate,content);localizationCandidate=null;
#endif
    }

    // The ground looks (surface picture arrays, GS5) belong to the content that is unloaded; a later content loads its own.
    public override void UnloadContent()
    {
        base.UnloadContent();
#if UNITY_5_3_OR_NEWER
        if (Content == null) PNGroundLooks.Release();
#endif
    }

    // EN: Where the game's test content is loaded (Docs/ContentStagePlan.md 2.1): the Editor (menu "Tools/Project N/Test Content"), and a development Player started with --pn-content-test.
    //     A release Player has no way. A mod's test content is on where `testPacks` of Mods/enabled.json names the mod, in every build.
    // VI: Nơi nội dung thử của game được nạp: Editor (menu "Tools/Project N/Test Content"), và bản phát triển chạy với --pn-content-test. Bản phát hành không có cách bật.
    //     Nội dung thử của mod bật khi `testPacks` trong Mods/enabled.json nêu tên mod đó, ở mọi bản.
    public const string ContentNamespace = "project_n", TestContentFlag = "--pn-content-test", ListTestFlag = "--pn-list-test";
    public static readonly EveTestPacks TestContentOn = new EveTestPacks(ContentNamespace, ContentNamespace), TestContentOff = new EveTestPacks(ContentNamespace);
    protected override EveTestPacks ReadTestPacks()
        => EveTestPacks.ForMods(ContentNamespace, LoadsTestContent, modTestPacks, (packs ?? System.Array.Empty<EveContentPack>()).Where(x => x.Namespace != ContentNamespace).Select(x => x.Namespace));
#if UNITY_EDITOR
    // The two Editor switches, kept per project and person (UserSettings); they apply from the next content load (the next Play).
    private static bool EditorSwitch(string key, bool fallback) => bool.TryParse(UnityEditor.EditorUserSettings.GetConfigValue(key), out var value) ? value : fallback;
    public static bool EditorLoadsTestContent { get => EditorSwitch("PN.TestContent.Load", true); set => UnityEditor.EditorUserSettings.SetConfigValue("PN.TestContent.Load", value.ToString()); }
    public static bool EditorListsTestContent { get => EditorSwitch("PN.TestContent.List", false); set => UnityEditor.EditorUserSettings.SetConfigValue("PN.TestContent.List", value.ToString()); }
    private static bool LoadsTestContent => EditorLoadsTestContent;
    private static bool ListsTestContent => EditorListsTestContent || System.Environment.GetCommandLineArgs().Contains(ListTestFlag);
#elif UNITY_5_3_OR_NEWER
    private static bool LoadsTestContent => Debug.isDebugBuild && System.Environment.GetCommandLineArgs().Contains(TestContentFlag);
    // Whether this machine's screens also offer the test content that is loaded (plan 3.4): only when asked for, so the Editor looks like the released game.
    private static bool ListsTestContent => Debug.isDebugBuild && System.Environment.GetCommandLineArgs().Contains(ListTestFlag);
#else
    private static bool LoadsTestContent => false;
#endif

    protected override EveCodeModSession LoadCodeMods() => ModsAllowed ? new EveCodeModLoader("project_n").Load(packs) : EveCodeModSession.Empty();
#if UNITY_5_3_OR_NEWER
    protected override IReadOnlyDictionary<string, string> ReadGameplayAssetHashes(EveRegistryHub registry)
    {
        var hashes=new Dictionary<string,string>();
        // The gameplay structure of every referenced entity prefab. Mobile has no mods and no crossplay, so it skips the walk.
        if(!Application.isMobilePlatform)foreach(var pair in PNEntityPrefabReferences.Hashes(registry,PNEntityPrefabs.Source))hashes.Add(pair.Key,pair.Value);
        foreach(var pack in packs??System.Array.Empty<EveContentPack>())if(pack.Assets!=null)
        {
            if(!ModsAllowed)throw new System.NotSupportedException("Mobile does not load mod assets.");
            hashes.Add("assets:"+pack.Namespace,pack.Assets.Hash);
            foreach(var bundle in pack.Assets.Bundles)
            {if(bundle.Target!="StandaloneWindows64"||bundle.UnityVersion!=Application.unityVersion)throw new System.NotSupportedException("Mod bundle target/Unity version differs: "+bundle.Id);hashes.Add("bundle:"+bundle.Id,bundle.Hash);}
        }
        return hashes;
    }
#endif

    protected override IEnumerable<EveIContentModule> CreateContentModules() => GameModules();
    // The game's own modules, also for tools and checks that build the content without a runtime.
    public static IEnumerable<EveIContentModule> GameModules()
    {
        yield return new PNContentModule();
        yield return new PNGameplayContentModule();
        yield return new PNMobileUiContentModule();
    }
}

