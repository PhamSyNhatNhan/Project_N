#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using EveEngine;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;

// Combat presentation reads live entity values; the separate local menu owns pause/input gates.
public sealed class PNUiRuntime : MonoBehaviour
{
    [SerializeField] private long localOwnerId;
    [SerializeField] private Vector3 playerOffset = new Vector3(0, .85f, 0);
    [SerializeField] private Vector3 enemyOffset = new Vector3(0, .75f, 0);
    // Relative to HUD reference pixels; camera zoom must not explode the labels.
    [SerializeField] private float worldScale = 1f;
    [SerializeField, Range(1,8)] private int abilityColumns = 4;
    [SerializeField, Range(12,96)] private float abilitySize = 35;
    [SerializeField, Range(0,31)] private int worldLayer = 31;
    [SerializeField] private bool showMobileControls;
    // A preview switch for the Editor and the reviews: it stays false on a real phone. Ask OnPhone to know whether the screen is used by touch.
    public bool ShowMobileControls { get=>showMobileControls; set=>showMobileControls=value; }
    internal bool OnPhone => showMobileControls || PNMobilePlatform.IsMobile(PNMobilePlatform.UsesSimulatedScreen);
    // How much bigger everything along the top edge stands on a phone, held at arm's length: the character HUD, the corner buttons, the run's texts. 1 on a desktop.
    internal float TopScale => OnPhone ? PNTouchTuning.TopScale : 1f;
    // Grows an element of the top edge from the corner it hangs on.
    internal static void ScaleFrom(VisualElement element,float scale,float originPercent)
    { element.style.transformOrigin=new TransformOrigin(Length.Percent(originPercent),0);element.style.scale=new Scale(new Vector2(scale,scale)); }
    private PNMobileControls mobile;
    internal PNMobileControls Touch => mobile;
    private PNPcControls pcControls;
    // The control layout of the local player and the input of its command buttons (Docs/ItemFoundationPlan.md IT6).
    private PNControlButtons controlButtons;
    internal PNControlButtons Controls => controlButtons;
    // Whether a screen point lies on something of the interface that takes the pointer: a click there is the interface's, not the world's.
    internal bool OverUi(Vector2 screenPosition)
    {
        var panel=HudRoot?.panel;if(panel==null)return false;
        return panel.Pick(RuntimePanelUtils.ScreenToPanel(panel,new Vector2(screenPosition.x,Screen.height-screenPosition.y)))!=null;
    }
    private PNRunHudView runHud;
    private PNInteractionListView interactionList;
    private PNRunEndView runEnd;
    private PNBagView bagView;
    internal PNBagView Bag => bagView;
    internal float HudBuffsHeight => hudBuffs?.Height ?? 0;
    internal bool BagOpen => bagView != null && bagView.IsOpen;
    private PNRogueOfferView rogueOffer;
    private PNRogueShopView rogueShop;
    private PNRogueHudView rogueHud;
    private PNPauseMenu pause;
    private PNModeMenu modeMenu;
    private GameObject ownedEventSystem;
    private PNMenuFlow menuFlow;
    // Any local menu that owns the screen: the pause menu or the mode / setup / character flow (HUD, mobile controls and world UI hide for both).
    public bool MenuOpen => PauseOpen || FlowOpen;
    // The Roguelite pick screen or shop is up and the local player can act on it: a phone's virtual stick and buttons step aside (they sit over the left half and would take the finger).
    internal bool RogueModalOpen => (rogueOffer != null && rogueOffer.Interactive) || (rogueShop != null && rogueShop.Interactive);
    internal bool PauseOpen => pause!=null && pause.IsOpen;
    internal bool FlowOpen => menuFlow!=null && menuFlow.IsOpen;
    internal PNMenuFlow MenuFlow => menuFlow;
    internal PNPauseMenu Pause => pause;   // reviews open the pause menu through this
    public void OpenMenu()=>pause?.Open();
    public void CloseMenu()=>pause?.Close();
    internal void ResetMobileInput(){mobile?.Reset();pcControls?.Reset();}
    public long LocalOwnerId { get=>EveRegistrySession.IsReady && !EveRegistrySession.Context.HasAuthority
        ? EveRegistrySession.Context.LocalOwnerId.GetValueOrDefault(-1) : localOwnerId; set=>localOwnerId=value; }
    private bool IsLocalPlayer(PNStat stat)=>PNEntityRoles.IsPlayer(stat) && stat.GetComponent<EveEntityIdentity>().OwnerId==LocalOwnerId;
    public EveEntityId LocalPlayerId { get; set; }
    public Camera ViewCamera { get; set; }
    public int WorldLayer => worldLayer;
    public PNStat HudPlayer { get; private set; }
    public int WorldCount => worlds.Count;
    public VisualElement HudRoot => hud?.rootVisualElement;
    public bool TestExpanded { get; private set; }
    private UIDocument hud;
    private PanelSettings overlaySettings, worldSettings;
    private VisualTreeAsset worldTemplate;
    private StyleSheet styles;
    private readonly Dictionary<EveEntityId,WorldView> worlds=new Dictionary<EveEntityId,WorldView>();
    private readonly Dictionary<string,Sprite> images=new Dictionary<string,Sprite>();
    private readonly Dictionary<string,Texture2D> glows=new Dictionary<string,Texture2D>();
    private readonly Dictionary<Sprite,Sprite> portraits=new Dictionary<Sprite,Sprite>();
    private readonly List<PNStat> entities=new List<PNStat>();
    private readonly List<EveEntityId> selectionIds=new List<EveEntityId>();
    private Camera attachedCamera, uiCamera;
    private UniversalAdditionalCameraData cameraData;
    private bool originalUiBit;
    private Guid session;
    private EveSessionContext boundSession;
    private PNLocalWorldContext localView;
    private EveEntityId selected;
    private DropdownField entitySelect;
    private Label details;
    private Label statsDetails, abilityDetails;
    private ProgressBar playerHp;
    private PNBuffView hudBuffs;
    private VisualElement portrait;
    private VisualElement portraitImage;
    private PNHudGlow healthGlow;
    private PNSparkleArtwork sparkleArtwork;
    private PNHudSparkles avatarSparkles,healthSparkles;
    private PNStat sparklePlayer;
    private double previousHealth;
    private Button testButton;
    private string selectionKey="";

    public static void Attach(EveGameRuntime runtime)
    {
        if(runtime==null || !runtime.IsReady) throw new InvalidOperationException("Ready runtime required.");
        var ui=runtime.GetComponent<PNUiRuntime>() ?? runtime.gameObject.AddComponent<PNUiRuntime>();
        ui.Bind(EveRegistrySession.Context);
    }
    public void Bind(EveSessionContext context)
    {
        if(context==null || !context.IsActive) throw new InvalidOperationException("Active session required.");
        if(ReferenceEquals(boundSession,context) && hud!=null) return;
        Unbind(); boundSession=context; boundSession.Stopping+=Unbind;
        localView=PNLocalWorldContext.Current;if(ReferenceEquals(localView?.Session,context))localView.Changed+=ResetMobileInput;
        try { Build(); } catch { Unbind(); throw; }
    }
    // Copies the view camera onto the world-UI overlay camera. Called after Brain has written the view camera for the frame.
    private void SyncCamera()
    {
        var camera=attachedCamera;
        if(uiCamera==null || camera==null) return;
        uiCamera.transform.SetPositionAndRotation(camera.transform.position,camera.transform.rotation);
        uiCamera.orthographic=camera.orthographic; uiCamera.orthographicSize=camera.orthographicSize;
        uiCamera.fieldOfView=camera.fieldOfView; uiCamera.nearClipPlane=camera.nearClipPlane;
        uiCamera.farClipPlane=camera.farClipPlane; uiCamera.rect=camera.rect;
        uiCamera.projectionMatrix=camera.projectionMatrix;
        MatchRenderer();
        syncedFrame=Time.frameCount;
        foreach(var view in worlds.Values) view.Sync(camera);
    }
    // The last frame in which the views were placed after the camera moved (SyncCamera). While that goes on every frame, a view is placed only there.
    private int syncedFrame=-10;
    private readonly HashSet<EveEntityId> present=new HashSet<EveEntityId>(); private readonly List<EveEntityId> departed=new List<EveEntityId>();
    // The single rendering camera changes its renderer when a view preset is applied (G14 finding: Renderer2D vs UniversalRenderer, "Only cameras with compatible renderer types can be stacked ... Will skip rendering"
    // hid every overhead bar), so the overlay camera follows it each frame instead of copying the renderer once at connect time.
    private void MatchRenderer()
    {
        if(cameraData==null || uiCamera==null) return;
        var pipeline=UniversalRenderPipeline.asset; if(pipeline==null) return;
        var target=cameraData.scriptableRenderer; var data=uiCamera.GetUniversalAdditionalCameraData();
        if(ReferenceEquals(data.scriptableRenderer,target)) return;
        for(int index=0; index<pipeline.rendererDataList.Length; index++)
            if(pipeline.GetRenderer(index)==target) { data.SetRenderer(index); break; }
    }
    public void Unbind()
    {
        if(boundSession!=null) boundSession.Stopping-=Unbind;
        if(localView!=null)localView.Changed-=ResetMobileInput;localView=null;
        boundSession=null;
        DisposeUI(); LocalPlayerId=default; ViewCamera=null;
    }
    private void OnEnable()
    {
        if(boundSession==null) return;
        try { Build(); } catch { DisposeUI(); throw; }
    }
    private void Build()
    {
        if(hud!=null) return;
        PNViewCamera.Updated-=SyncCamera; PNViewCamera.Updated+=SyncCamera;
        var template=Resources.Load<VisualTreeAsset>("UI/Combat/CombatHud");
        worldTemplate=Resources.Load<VisualTreeAsset>("UI/Combat/CombatWorld");
        styles=Resources.Load<StyleSheet>("UI/Combat/CombatUI");
        var theme=Resources.Load<ThemeStyleSheet>("UI/Combat/RuntimeTheme");
        if(template==null || worldTemplate==null || styles==null || theme==null)
            throw new InvalidOperationException("Combat UI Resources are missing.");
        overlaySettings=ScriptableObject.CreateInstance<PanelSettings>(); overlaySettings.name="Combat overlay settings";
        overlaySettings.themeStyleSheet=theme; overlaySettings.scaleMode=PanelScaleMode.ScaleWithScreenSize;
        overlaySettings.referenceResolution=new Vector2Int(1280,720); overlaySettings.match=.5f;
        overlaySettings.sortingOrder=100;
        worldSettings=ScriptableObject.CreateInstance<PanelSettings>(); worldSettings.name="Combat world settings";
        worldSettings.themeStyleSheet=theme; worldSettings.renderMode=PanelRenderMode.WorldSpace;
        var obj=new GameObject("Combat HUD"); obj.transform.SetParent(transform,false);
        hud=obj.AddComponent<UIDocument>(); hud.panelSettings=overlaySettings; hud.visualTreeAsset=template;
        var root=hud.rootVisualElement; root.styleSheets.Add(styles); root.pickingMode=PickingMode.Ignore;
        root.Q("combat-hud").pickingMode=PickingMode.Ignore;
        IgnorePicking(root.Q("player-hud"));
        playerHp=root.Q<ProgressBar>("player-hp"); portrait=root.Q("portrait");
        hudBuffs=new PNBuffView(this,root.Q("player-buffs"),false);
        portraitImage=root.Q("portrait-image");
        root.Q("portrait-host").Insert(0,new PNHudGlow(true));
        healthGlow=new PNHudGlow(false); root.Q("hud-health").Insert(0,healthGlow);
        sparkleArtwork=new PNSparkleArtwork();
        avatarSparkles=new PNHudSparkles(root.Q("portrait-host"),"hud-avatar-sparkles",28);
        healthSparkles=new PNHudSparkles(root.Q("hud-health"),"hud-health-sparkles",40);
        testButton=root.Q<Button>("toggle-test"); testButton.clicked+=ToggleTest;
        entitySelect=root.Q<DropdownField>("test-entity"); entitySelect.RegisterValueChangedCallback(SelectEntity);
        details=root.Q<Label>("test-details");
        statsDetails=root.Q<Label>("test-stats"); abilityDetails=root.Q<Label>("test-abilities");
        SetTestExpanded(false);
        controlButtons=new PNControlButtons(this);
        mobile=new PNMobileControls(this,root);
        pcControls=new PNPcControls(this,root);
        runHud=new PNRunHudView(this,root);
        interactionList=new PNInteractionListView(this,root);
        runEnd=new PNRunEndView(this,root);
        rogueOffer=new PNRogueOfferView(this,root);
        rogueShop=new PNRogueShopView(this,root);
        rogueHud=new PNRogueHudView(this,root);
        bagView=new PNBagView(this,root);
        pause=new PNPauseMenu(this,root);
        modeMenu=new PNModeMenu(this,root,pause);
        menuFlow=new PNMenuFlow(this,root);
        EnsureEventSystem();
    }
    // World scenes carry no EventSystem (several worlds can coexist); the UI owns the single one, unless a scene already provides it.
    private void EnsureEventSystem()
    {
        if(ownedEventSystem!=null || FindAnyObjectByType<EventSystem>()!=null) return;
        ownedEventSystem=new GameObject("PN Event System"); ownedEventSystem.transform.SetParent(transform,false);
        ownedEventSystem.AddComponent<EventSystem>();
        ownedEventSystem.AddComponent<InputSystemUIInputModule>().AssignDefaultActions();
    }
    public void SetTestExpanded(bool value)
    {
        TestExpanded=value;
        if(hud==null) return;
        hud.rootVisualElement.Q("test-body").style.display=value?DisplayStyle.Flex:DisplayStyle.None;
        testButton.text=value?"Test panel ▾":"Test panel ▸";
    }
    private void ToggleTest()=>SetTestExpanded(!TestExpanded);
    private static void IgnorePicking(VisualElement element)
    {
        element.pickingMode=PickingMode.Ignore;
        foreach(var child in element.Children()) IgnorePicking(child);
    }
    private void SelectEntity(ChangeEvent<string> change)
    {
        int index=entitySelect.choices.IndexOf(change.newValue);
        if(index>=0 && index<selectionIds.Count) selected=selectionIds[index];
    }
    private void LateUpdate()=>RefreshUI();
    public void RefreshUI()
    {
        if(hud==null) return;
        pause?.Tick();
        menuFlow?.Tick();
        modeMenu?.Tick();
        // A menu action can end the session (and unbind this UI) from inside its Tick.
        if(hud==null) return;
        // The test panel is hidden for now (user, 2026-11-13); the element and its code stay. Show it again by restoring `MenuOpen?None:Flex`.
        hud.rootVisualElement.Q("test-panel").style.display=DisplayStyle.None;
        var camera=ViewCamera!=null?ViewCamera:PNViewCamera.Current;
        if(camera!=attachedCamera) ConnectCamera(camera);
        // With a camera director the sync runs after Brain (PNViewCamera.Updated); Brain's execution order is after this LateUpdate,
        // so syncing here would copy the previous frame's pose. Outside a director session keep the original per-frame sync.
        if(PNViewCamera.Service==null) SyncCamera();
        if(!EveRegistrySession.IsReady)
        {
            ClearWorlds(); entities.Clear(); HudPlayer=null; controlButtons?.Refresh(null); mobile?.Refresh(null); pcControls?.Refresh(null); runHud?.Refresh(null); interactionList?.Refresh(null); bagView?.Refresh(null); runEnd?.Refresh(); rogueOffer?.Refresh(); rogueShop?.Refresh(); rogueHud?.Refresh(null); UpdateHud(); UpdateSelection(); UpdateDetails(); return;
        }
        if(session!=EveRegistrySession.Context.SessionId)
        { ClearWorlds(); ClearPortraits(); selected=default; session=EveRegistrySession.Context.SessionId; images.Clear(); ClearGlows(); }
        entities.Clear();
        foreach(var loader in EveRegistrySession.Context.Entities.Snapshot())
        {
            var stat=loader.GetComponent<PNStat>();
            if(stat==null || !stat.IsReady || ReferenceEquals(PNLocalWorldContext.Current?.Session,EveRegistrySession.Context)&&!PNLocalWorldContext.Current.Accepts(loader)) continue;
            entities.Add(stat);
            // Players, enemies and any other entity that has Health (a plain PNStat: a summon, an NPC, a prop) get a world view; body.healthBar=hidden hides the bar itself.
            if(!PNEntityRoles.IsPlayer(stat) && !(stat is PNEnemyStat) && !stat.HasHealth) continue;
            if(!worlds.TryGetValue(stat.EntityId,out var view))
            { view=new WorldView(this,stat); worlds.Add(stat.EntityId,view); }
        }
        present.Clear(); foreach(var stat in entities) present.Add(stat.EntityId);
        foreach(var id in worlds.Keys) if(!present.Contains(id)) departed.Add(id);
        foreach(var id in departed) { worlds[id].Dispose(); worlds.Remove(id); }
        departed.Clear();
        HudPlayer=entities.FirstOrDefault(s=>PNEntityRoles.IsPlayer(s) && s.isActiveAndEnabled &&
            s.gameObject.activeInHierarchy && s.GetComponent<EveEntityIdentity>().OwnerId==LocalOwnerId &&
            (!LocalPlayerId.IsValid || s.EntityId==LocalPlayerId));
        foreach(var view in worlds.Values) view.Refresh(camera);
        controlButtons?.Refresh(HudPlayer);
        mobile?.Refresh(HudPlayer);
        pcControls?.Refresh(HudPlayer);
        runHud?.Refresh(HudPlayer);
        interactionList?.Refresh(HudPlayer);
        bagView?.Refresh(HudPlayer);
        runEnd?.Refresh();
        rogueOffer?.Refresh();
        rogueShop?.Refresh();
        rogueHud?.Refresh(HudPlayer);
        UpdateHud(); UpdateSelection(); UpdateDetails();
    }
    private void UpdateHud()
    {
        bool ready=PNVitals.TryRead(HudPlayer,PNContentIds.Health,out var currentHealth,out _,out _);
        hudBuffs.Bind(ready?HudPlayer.GetComponent<PNBuffManager>():null);hudBuffs.Animate();
        var playerHud=hud.rootVisualElement.Q("player-hud");playerHud.style.display=ready&&!MenuOpen?DisplayStyle.Flex:DisplayStyle.None;ScaleFrom(playerHud,TopScale,0);
        if(!ready){sparklePlayer=null;avatarSparkles.Clear();healthSparkles.Clear();return;}
        Health(playerHp,HudPlayer,false);
        healthGlow.Fill=playerHp.value/100;
        // currentHealth comes from the same authoritative presentation read as the bar.
        if(sparklePlayer!=HudPlayer){sparklePlayer=HudPlayer;previousHealth=currentHealth;avatarSparkles.Clear();healthSparkles.Clear();}
        if(MenuOpen){avatarSparkles.Clear();healthSparkles.Clear();}
        else if(currentHealth!=previousHealth)
        {
            // Latest demo replaces a prior HP burst so rapid loss/heal cannot mix colors.
            avatarSparkles.Clear();healthSparkles.Clear();
            float red=1-playerHp.value/100;
            float light=1-red*.42f,chroma=(1-Mathf.Abs(2*light-1))*red*.9f;
            var glow=currentHealth>previousHealth?new Color(.3525f,.9475f,.6004f):new Color(light+chroma*.5f,light-chroma*.5f,light-chroma*.5f);
            avatarSparkles.Ring(7,glow,Time.unscaledTime,false);healthSparkles.Health(glow,Time.unscaledTime);
        }
        previousHealth=currentHealth;avatarSparkles.Tick(Time.unscaledTime);healthSparkles.Tick(Time.unscaledTime);
        var definition=EveRegistrySession.Current.Characters.Get(HudPlayer.CharacterId);
        var sprite=Image(definition.PortraitPath);
        if(sprite!=null && !portraits.ContainsKey(sprite))portraits.Add(sprite,PNHudPortrait.TrimTransparentMargin(sprite));
        portraitImage.style.backgroundImage=sprite==null?StyleKeyword.None:new StyleBackground(portraits[sprite]);
        portrait.style.backgroundColor=PNAvatarArt.Background(definition);   // the accent disc behind a transparent portrait (PNAvatarArt)
        portrait.Q("portrait-placeholder").style.display=sprite==null?DisplayStyle.Flex:DisplayStyle.None;
    }
    private void UpdateSelection()
    {
        string key=string.Join("|",entities.Select(s=>s.EntityId.ToString()));
        if(key!=selectionKey)
        {
            selectionKey=key; selectionIds.Clear(); selectionIds.AddRange(entities.Select(s=>s.EntityId));
            entitySelect.choices=entities.Select(s=>Name(s)+" #"+s.EntityId).ToList();
        }
        if(!selectionIds.Contains(selected)) selected=HudPlayer!=null?HudPlayer.EntityId:selectionIds.FirstOrDefault();
        int index=selectionIds.IndexOf(selected);
        entitySelect.SetValueWithoutNotify(index>=0?entitySelect.choices[index]:"No entity");
    }
    private void UpdateDetails()
    {
        if(!TestExpanded) return;
        var stat=entities.FirstOrDefault(s=>s.EntityId==selected);
        if(stat==null) { details.text="Waiting for a Ready entity."; statsDetails.text="—"; abilityDetails.text="—"; return; }
        var text=new StringBuilder();
        text.AppendLine(PNVitals.TryRead(stat,PNContentIds.Health,out var hp,out var hpMax,out _) ? "HP  "+Number(hp)+" / "+Number(hpMax) : "HP  —");
        text.AppendLine("Iframe  "+stat.IFrameRemaining.ToString("F3",CultureInfo.InvariantCulture)+"s · Game");
        var time=stat.GetComponent<EveTimeScale>();
        text.AppendLine("Time  "+(time!=null?"scale "+Number(time.Scale)+" · raw "+Number(time.RawScale)+" · min "+Number(time.EffectiveMinScale):"1"));
        var eve=stat.GetComponent<EveCharacterSkill>();
        if(eve!=null) text.AppendLine("Cast  "+eve.CurrentCast+" / "+eve.CurrentPhase);
        details.text=text.ToString().TrimEnd(); text.Clear();
        foreach(var pair in stat.Set.BaseSnapshot().OrderBy(p=>p.Key))
            text.AppendLine(pair.Key.Path+"  "+Number(stat.Evaluate(pair.Key))+" / "+Number(pair.Value.Value));
        statsDetails.text=text.ToString().TrimEnd(); text.Clear();
        var manager=stat.GetComponent<PNAbilityManager>();
        if(manager!=null && manager.IsReady)
            foreach(var ability in manager.Abilities.Instances)
                text.AppendLine(ability.Id.Path+" #"+ability.Handle.Instance+"\n  "+ability.Definition.Kind+" · "+ability.Definition.Clock+
                    " · UI "+ability.Definition.ShowInUI+"\n  amount "+(ability.Amount?.ToString()??"—")+" / "+(ability.Maximum?.ToString()??"—")+
                    " · active "+ability.IsActive+"\n  cooldown "+Number(ability.CooldownRemaining)+"s · duration "+
                    (ability.DurationRemaining.HasValue?Number(ability.DurationRemaining.Value)+"s":"∞ / inactive"));
        else text.AppendLine("No skill Ability collection.");
        abilityDetails.text=text.ToString().TrimEnd();
    }
    private void ConnectCamera(Camera value)
    {
        DisconnectCamera(); attachedCamera=value;
        if(value==null) return;
        // Native world panels get their own URP overlay camera with cleared depth, so terrain cannot occlude them.
        cameraData=value.GetUniversalAdditionalCameraData();
        if(cameraData.renderType!=CameraRenderType.Base)
            throw new InvalidOperationException("Combat UI needs a URP Base camera.");
        originalUiBit=(value.cullingMask&(1<<worldLayer))!=0; value.cullingMask&=~(1<<worldLayer);
        var obj=new GameObject("Combat world camera"); obj.transform.SetParent(transform,false);
        uiCamera=obj.AddComponent<Camera>(); uiCamera.CopyFrom(value); uiCamera.cullingMask=1<<worldLayer;
        var data=uiCamera.GetUniversalAdditionalCameraData(); data.renderType=CameraRenderType.Overlay;
        var pipeline=UniversalRenderPipeline.asset;
        for(int index=0; index<pipeline.rendererDataList.Length; index++)
            if(pipeline.GetRenderer(index)==cameraData.scriptableRenderer) { data.SetRenderer(index); break; }
        data.renderPostProcessing=false;
        cameraData.cameraStack.Add(uiCamera);
    }
    private void DisconnectCamera()
    {
        if(cameraData!=null && uiCamera!=null) cameraData.cameraStack.Remove(uiCamera);
        if(attachedCamera!=null) attachedCamera.cullingMask=originalUiBit?attachedCamera.cullingMask|(1<<worldLayer):attachedCamera.cullingMask&~(1<<worldLayer);
        if(uiCamera!=null) Retire(uiCamera.gameObject);
        uiCamera=null; attachedCamera=null; cameraData=null;
    }
    internal Sprite Image(string path)
    {
        if(string.IsNullOrEmpty(path)) return null;
        if(images.TryGetValue(path,out var result)) return result;
        result=Resources.Load<Sprite>(path); images.Add(path,result);
        if(result==null) Debug.LogWarning("Combat UI Sprite missing from Resources: "+path,this);
        return result;
    }
    // The baked glow of a Buff icon, one texture per icon path (tinted per card); null when the icon is missing.
    internal Texture2D Glow(string path)
    {
        if(string.IsNullOrEmpty(path)) return null;
        if(glows.TryGetValue(path,out var result)) return result;
        result=PNBuffGlowArt.Build(Image(path)); glows.Add(path,result);
        return result;
    }
    private void ClearGlows()
    {
        foreach(var texture in glows.Values){ if(texture==null) continue; if(Application.isPlaying) Destroy(texture); else DestroyImmediate(texture); }
        glows.Clear();
    }
    private void ClearWorlds() { foreach(var view in worlds.Values) view.Dispose(); worlds.Clear(); }
    private void ClearPortraits()
    {
        foreach(var pair in portraits)if(pair.Value!=pair.Key)Retire(pair.Value);
        portraits.Clear();
    }
    private void OnDisable()=>Unbind();
    private void OnApplicationFocus(bool focus) { if(!focus)ResetMobileInput(); }
    private void OnApplicationPause(bool paused) { if(paused)ResetMobileInput(); }
    private void OnDestroy()=>Unbind();
    private void DisposeUI()
    {
        hudBuffs?.Dispose();hudBuffs=null;
        avatarSparkles?.Clear();healthSparkles?.Clear();avatarSparkles=null;healthSparkles=null;sparklePlayer=null;
        modeMenu?.Dispose(); modeMenu=null;
        menuFlow?.Dispose(); menuFlow=null;
        if(ownedEventSystem!=null){Retire(ownedEventSystem);ownedEventSystem=null;}
        pause?.Dispose(); pause=null;
        mobile?.Dispose(); mobile=null;
        pcControls?.Dispose(); pcControls=null;
        controlButtons?.Dispose(); controlButtons=null;
        runHud?.Dispose(); runHud=null;
        interactionList?.Dispose(); interactionList=null;
        runEnd?.Dispose(); runEnd=null;
        bagView?.Dispose(); bagView=null;
        rogueOffer?.Dispose(); rogueOffer=null; rogueShop?.Dispose(); rogueShop=null; rogueHud?.Dispose(); rogueHud=null;
        sparkleArtwork?.Dispose();sparkleArtwork=null;
        PNViewCamera.Updated-=SyncCamera;
        ClearWorlds(); ClearPortraits(); DisconnectCamera();
        if(testButton!=null) testButton.clicked-=ToggleTest;
        if(entitySelect!=null) entitySelect.UnregisterValueChangedCallback(SelectEntity);
        if(hud!=null) Retire(hud.gameObject); hud=null;
        if(overlaySettings!=null) Retire(overlaySettings); if(worldSettings!=null) Retire(worldSettings);
        overlaySettings=null; worldSettings=null; entities.Clear(); images.Clear(); ClearGlows(); selectionIds.Clear();
        selectionKey=""; session=Guid.Empty; HudPlayer=null;
    }
    internal static void Retire(UnityEngine.Object value)
    {
        if(value is GameObject root && root!=null) root.SetActive(false);
        if(Application.isPlaying) Destroy(value); else DestroyImmediate(value);
    }
    public static string Number(double value)=>value.ToString("0.##",CultureInfo.InvariantCulture);
    private static string Name(PNStat stat)=>stat.CharacterId.Path;
    private static void Health(ProgressBar bar, PNStat stat, bool showText)
    {
        if(!PNVitals.TryRead(stat,PNContentIds.Health,out var current,out var max,out _)){bar.value=0;bar.title="";return;}
        bar.value=max>0?(float)(100*current/max):0;
        bar.title=showText?Number(current)+" / "+Number(max):"";
    }
    private sealed class WorldView : IDisposable
    {
        private const float RingGlowMargin=6f;      // room for the enemy ring's halo; matches PNHudGlow's 6 px feather
        private readonly PNUiRuntime owner;
        private readonly PNStat stat;
        private readonly GameObject obj;
        private readonly UIDocument document;
        private readonly VisualElement root, grid, frame;
        private readonly ProgressBar health;
        private readonly bool player;   // the role is part of how the entity was built
        private BoxCollider collider; private PNBuffManager buffManager; private float buffHeight=float.NaN; private bool shown;
        private SpriteRenderer characterSprite; private IPNBodyPicture rigActor;
        private readonly PNBuffView buffs;
        // Enemies draw their Buff row in a second document above the health ring, so a Buff appearing or disappearing never changes the document that holds the bar.
        private readonly GameObject buffObj; private readonly UIDocument buffDocument; private readonly VisualElement buffRoot;
        private readonly PNLoricaOverlay lorica;
        private readonly Dictionary<EveId,AbilityCard> cards=new Dictionary<EveId,AbilityCard>();
        private bool initialSnapshot=true;
        private float overhead=float.NaN;   // shown share of PNOverheadSpace (metres), eased toward the reserved height once per frame in Refresh
        public WorldView(PNUiRuntime owner, PNStat stat)
        {
            this.owner=owner; this.stat=stat;
            obj=new GameObject("Combat UI "+stat.EntityId); obj.layer=owner.worldLayer; obj.transform.SetParent(owner.transform,false);
            document=obj.AddComponent<UIDocument>(); document.panelSettings=owner.worldSettings;
            document.worldSpaceSizeMode=WorldSpaceSizeMode.Fixed; document.worldSpaceSize=new Vector2(260,175);
            document.pivot=Pivot.BottomCenter; document.visualTreeAsset=owner.worldTemplate;
            root=document.rootVisualElement; root.styleSheets.Add(owner.styles); root.pickingMode=PickingMode.Ignore;
            IgnorePicking(root); frame=root.Q("world-root"); player=PNEntityRoles.IsPlayer(stat);
            // UIDocument creates an interaction collider; combat labels never participate in physics/input.
            collider=obj.GetComponent<BoxCollider>(); if(collider!=null) { collider.isTrigger=true; collider.enabled=false; }
            characterSprite=BodySprite(stat);
            if(stat is PNEnemyStat && stat.GetComponent<PNLoricaPresentation>()==null)PNLoricaPresentation.Ensure(stat.gameObject);
            if(PNEntityRoles.IsPlayer(stat))
            {
                root.Q("world-root").AddToClassList("player-world");
            }
            else
            {
                root.Q("world-root").AddToClassList("enemy-world");
                document.worldSpaceSize=new Vector2(96,48);
            }
            root.Q("enemy-vitals").style.display=!owner.IsLocalPlayer(stat)?DisplayStyle.Flex:DisplayStyle.None;
            grid=root.Q("ability-grid"); grid.style.display=owner.IsLocalPlayer(stat)?DisplayStyle.Flex:DisplayStyle.None;
            health=root.Q<ProgressBar>("enemy-hp");
            if(stat is PNEnemyStat)
            {
                buffObj=new GameObject("Combat UI buffs "+stat.EntityId); buffObj.layer=owner.worldLayer; buffObj.transform.SetParent(owner.transform,false);
                buffDocument=buffObj.AddComponent<UIDocument>(); buffDocument.panelSettings=owner.worldSettings;
                buffDocument.worldSpaceSizeMode=WorldSpaceSizeMode.Fixed; buffDocument.worldSpaceSize=new Vector2(PNBuffView.Width,18);
                buffDocument.pivot=Pivot.BottomCenter; buffDocument.visualTreeAsset=owner.worldTemplate;
                buffRoot=buffDocument.rootVisualElement; buffRoot.styleSheets.Add(owner.styles); buffRoot.pickingMode=PickingMode.Ignore; IgnorePicking(buffRoot);
                var buffCollider=buffObj.GetComponent<BoxCollider>(); if(buffCollider!=null){buffCollider.isTrigger=true;buffCollider.enabled=false;}
                buffRoot.Q("world-root").AddToClassList("enemy-world");
                buffRoot.Q("enemy-hp-ring").style.display=DisplayStyle.None; buffRoot.Q("ability-grid").style.display=DisplayStyle.None;
                root.Q("enemy-buffs").style.display=DisplayStyle.None;
                buffs=new PNBuffView(owner,buffRoot.Q("enemy-buffs"),true);
            }
            else if(PNEntityRoles.IsPlayer(stat) && !owner.IsLocalPlayer(stat))buffs=new PNBuffView(owner,root.Q("enemy-buffs"),true);
            // Both widths are constant; the heights follow the Buff row (Refresh). Ring document: constant size. Buff document: sits right above the ring (the row keeps its 4 px gap through the container margin).
            if(buffs!=null)
            {
                frame.style.width=PNBuffView.Width;
                if(buffDocument!=null){ document.worldSpaceSize=new Vector2(PNBuffView.Width,14+2*RingGlowMargin); buffRoot.Q("world-root").style.width=PNBuffView.Width; }
            }
            if(stat is PNEnemyStat)
            {
                lorica=new PNLoricaOverlay();health.hierarchy.Add(lorica);
                // Soft feathered halo around the ring like the player HUD's; the ring document has 6 px of room for it below (see Refresh).
                root.Q("world-root").style.paddingBottom=RingGlowMargin; root.Q("enemy-hp-ring").Insert(0,new PNHudGlow(false,new Color(1f,.84f,.84f)));
            }
        }
        // Lorica overlay only; the world effect is owned by PNLoricaPresentation, independent of HUD visibility.
        private void PresentLorica(PNEnemyStat enemy,Camera camera)
        {
            bool has=PNLoricaView.TryRead(enemy,out var ratio,out var recovery);
            lorica.Present(has,ratio,recovery,Time.unscaledTime);
        }
        // The sprite the bars sit above: the first one that is not a floor shadow (a body's "Ground Shadow" / the ErMode shadow is a SpriteRenderer at the feet; taking it put every bar at body height).
        // A body drawn by a rig puppet (the Star enemies: "PN Visual Actor") has no body sprite; the puppet gives its head on its own axis (BodyTopLocal).
        private static IPNBodyPicture RigActor(PNStat stat) { var body=stat.GetComponent<PNVisualBody>(); return body!=null?body.Picture:null; }   // the body's own picture (2D or 3D), not an echo or effect puppet under it
        private static SpriteRenderer BodySprite(PNStat stat)
        {
            foreach(var renderer in stat.GetComponentsInChildren<SpriteRenderer>(true))
                if(renderer.GetComponent<PNGroundShadow>()==null && renderer.GetComponent<IPNSceneEntityVisual>()==null) return renderer;
            return null;
        }
        // Where the view sits and how big it is, from the camera pose of THIS frame. Runs from Refresh (LateUpdate, before Brain) and again from PNUiRuntime.SyncCamera right after Brain wrote the pose: placing it only
        // before Brain used last frame's pose while the overlay camera is synced after Brain, so a bar drifted off its entity by the camera's one-frame motion/zoom. Returns whether the view is shown.
        public bool Place(Camera camera)
        {
            if(collider==null) collider=obj.GetComponent<BoxCollider>();
            if(collider!=null && collider.enabled) { collider.isTrigger=true; collider.enabled=false; }
            // Rebuilt Toolkit documents have no resolved layout until a panel update.
            // Hide for that frame rather than project a NaN anchor or invent a scale.
            float referenceHeight=owner.HudRoot.resolvedStyle.height;
            if(float.IsNaN(referenceHeight) || float.IsInfinity(referenceHeight) || referenceHeight<=0)
            { root.style.display=DisplayStyle.None; if(buffRoot!=null)buffRoot.style.display=DisplayStyle.None; return shown=false; }
            bool visible=!owner.MenuOpen && camera!=null && stat.IsReady && !stat.Absent && stat.isActiveAndEnabled && stat.gameObject.activeInHierarchy && stat.HealthBar!=PNHealthBarMode.Hidden && PNVitals.TryRead(stat,PNContentIds.Health,out _,out _,out var dead) && !dead;
            // The root only moves on physics steps while the camera and the puppet are drawn between them (PNPhysicsPose), so the bars anchor to the drawn place too. Zero for a body without it.
            var smoothing=PNPhysicsPose.OffsetOf(stat.transform);
            var drawn=stat.transform.position+smoothing;
            float lift=float.IsNaN(overhead)?0:overhead;
            var position=drawn+(player?owner.playerOffset:owner.enemyOffset)+Vector3.up*lift;
            if(camera!=null && characterSprite!=null && characterSprite.enabled && characterSprite.sprite!=null)
            {
                var anchor=camera.WorldToScreenPoint(drawn);
                var bounds=characterSprite.sprite.bounds;
                float top=anchor.y;
                float left=float.PositiveInfinity, right=float.NegativeInfinity;
                for(int corner=0;corner<4;corner++)
                {
                    var point=bounds.center+Vector3.Scale(bounds.extents,new Vector3((corner&1)==0?-1:1,(corner&2)==0?-1:1,0));
                    if(characterSprite.flipX)point.x=-point.x;
                    if(characterSprite.flipY)point.y=-point.y;
                    var projected=camera.WorldToScreenPoint(characterSprite.transform.TransformPoint(point)+smoothing);
                    top=Mathf.Max(top,projected.y);
                    left=Mathf.Min(left,projected.x); right=Mathf.Max(right,projected.x);
                }
                float gap=14*camera.pixelHeight/referenceHeight;
                if(lift>0) top+=camera.WorldToScreenPoint(drawn+stat.transform.up*lift).y-anchor.y;   // room reserved over the head (PNOverheadSpace)
                anchor.x=(left+right)*.5f; anchor.y=top+gap; position=camera.ScreenToWorldPoint(anchor);
            }
            else if(camera!=null && PNBodyPictures.Alive(rigActor) && rigActor.isActiveAndEnabled)
            {
                // The head on the puppet's own axis, in its local space (feet = origin), carried by its transform: it tilts with the camera facing like the drawn body, so the bar sits over the head at any
                // view angle and does not jump when the puppet turns. (The renderer's bounds are a padded culling box, and a world-vertical point above the feet drifts with perspective.)
                var anchor=camera.WorldToScreenPoint(drawn);
                var head=camera.WorldToScreenPoint(rigActor.transform.TransformPoint(new Vector3(0f,rigActor.BodyTopLocal+lift,0f)));   // the puppet is already placed at the drawn point
                float gap=14*camera.pixelHeight/referenceHeight;
                anchor.x=head.x; anchor.y=Mathf.Max(anchor.y,head.y)+gap; position=camera.ScreenToWorldPoint(anchor);
            }
            if(visible)
            {
                var screen=camera.WorldToViewportPoint(position);
                visible=screen.z>0 && screen.x>=0 && screen.x<=1 && screen.y>=0 && screen.y<=1;
            }
            root.style.display=visible?DisplayStyle.Flex:DisplayStyle.None; if(buffRoot!=null)buffRoot.style.display=visible?DisplayStyle.Flex:DisplayStyle.None;
            shown=visible; if(!visible) return false;
            obj.transform.SetPositionAndRotation(position,camera.transform.rotation);
            float depth=camera.WorldToViewportPoint(position).z;
            float visibleHeight=camera.orthographic?2*camera.orthographicSize:2*depth*Mathf.Tan(camera.fieldOfView*Mathf.Deg2Rad*.5f);
            // Native world mesh uses centimeters. Match the overlay's logical pixel scale.
            float pixelsToWorld=visibleHeight/Math.Max(1,referenceHeight);
            obj.transform.localScale=Vector3.one*(100*pixelsToWorld*owner.worldScale);
            if(buffObj!=null) obj.transform.position-=camera.transform.up*(RingGlowMargin*pixelsToWorld*owner.worldScale);      // the glow margin under the ring does not move the ring
            if(buffObj!=null){ buffObj.transform.SetPositionAndRotation(position+camera.transform.up*(14f*pixelsToWorld*owner.worldScale),camera.transform.rotation); buffObj.transform.localScale=obj.transform.localScale; }
            return true;
        }
        public void Refresh(Camera camera)
        {
            if(characterSprite==null) characterSprite=BodySprite(stat);   // a visual built after this view was made
            if(characterSprite==null && !PNBodyPictures.Alive(rigActor)) rigActor=RigActor(stat);
            if(buffs!=null)
            {
                if(buffManager==null) buffManager=stat.GetComponent<PNBuffManager>();
                buffs.Bind(buffManager);buffs.Animate();
                float height=Math.Max(14,buffs.Height+(buffDocument!=null?4:18));
                if(height!=buffHeight){ buffHeight=height; (buffDocument!=null?buffDocument:document).worldSpaceSize=new Vector2(PNBuffView.Width,height); }
            }
            overhead=PNOverheadSpace.Approach(overhead,PNOverheadSpace.HeightOf(stat.gameObject),Time.unscaledDeltaTime);
            // While the views are placed after the camera each frame, placing them here too would only be done over again.
            bool later=camera!=null && camera==owner.attachedCamera && owner.syncedFrame==Time.frameCount-1 && PNViewCamera.Service!=null;
            if(!(later?shown:Place(camera))) return;
            Content(camera);
        }
        // Placing after the camera moved. A view that comes into sight gets this frame's values with it.
        public void Sync(Camera camera){ bool was=shown; if(Place(camera) && !was) Content(camera); }
        private void Content(Camera camera)
        {
            if(!player || !owner.IsLocalPlayer(stat)) Health(health,stat,false);
            if(lorica!=null) PresentLorica((PNEnemyStat)stat,camera);
            else
            {
                var manager=stat.GetComponent<PNAbilityManager>();
                var abilityInstances=manager!=null&&manager.IsReady?manager.Abilities.Instances:Array.Empty<PNAbility>();
                var bindingSkill=stat.GetComponent<PNSkill>();
                var bindingIds=bindingSkill?.BindingAbilityIds??Array.Empty<EveId>();
                var selectedBindingIds=bindingSkill?.SelectedBindingAbilityIds??Array.Empty<EveId>();
                IReadOnlyList<PNAbilityDisplay> rows=manager!=null && manager.IsReady
                    ?PNAbilityDisplay.Read(manager.Abilities)
                        .Where(row=>(!bindingIds.Contains(row.Definition.Id)||selectedBindingIds.Contains(row.Definition.Id)) && (row.IsAvailable || abilityInstances.Any(ability=>ability.Id==row.Definition.Id&&ability.CooldownRemaining>0))).ToArray()
                    :Array.Empty<PNAbilityDisplay>();
                var ids=new HashSet<EveId>(rows.Select(r=>r.Definition.Id));
                foreach(var card in cards.Values)if(!ids.Contains(card.Definition.Id))card.Hide();
                foreach(var row in rows)
                {
                    if(!cards.TryGetValue(row.Definition.Id,out var card))
                    { card=new AbilityCard(owner,row.Definition);IgnorePicking(card.Root);grid.Add(card.Root);cards.Add(row.Definition.Id,card);if(!initialSnapshot)card.Appear(); }
                    card.Refresh(row);
                }
                foreach(var pair in cards.ToArray())if(pair.Value.IsRetired)
                { pair.Value.Root.RemoveFromHierarchy();cards.Remove(pair.Key); }
                var ordered=cards.Values.OrderBy(c=>c.Definition.DisplayOrder).ThenBy(c=>c.Definition.Id).ToArray();
                float width=(owner.abilitySize+10)*owner.abilityColumns;
                float height=Math.Max(owner.abilitySize+4,(float)Math.Ceiling((double)ordered.Length/owner.abilityColumns)*(owner.abilitySize+4));
                grid.style.width=width; root.Q("world-root").style.width=width;
                grid.style.height=height;document.worldSpaceSize=new Vector2(width,height);
                for(int i=0;i<ordered.Length;i++)
                {
                    ordered[i].Place(new Vector2(5+i%owner.abilityColumns*(owner.abilitySize+10),
                        height-(i/owner.abilityColumns+1)*(owner.abilitySize+4)+2),height);
                    ordered[i].Animate();
                }
                initialSnapshot=false;
            }
        }
        public void Dispose(){buffs?.Dispose();Retire(obj);if(buffObj!=null)Retire(buffObj);}
    }
    private sealed class AbilityCard
    {
        public readonly VisualElement Root;
        public readonly PNAbilityDefinition Definition;
        private readonly Label charge,counter,time;
        private readonly VisualElement image;
        private readonly PNHudGlow flash;
        private PNAbilityDisplay previous;
        private float pulseAt=-10,numberAt=-10,hideAt=-1,moveAt=-10;
        private float appearAt=-10,appearFrom=1,hideFrom=1;
        private Vector2 target,moveFrom;
        private bool placed;
        public bool IsRetired=>hideAt>=0 && Time.unscaledTime-hideAt>=.1f;
        public AbilityCard(PNUiRuntime owner, PNAbilityDefinition definition)
        {
            Definition=definition;
            Root=new VisualElement(); Root.AddToClassList("ability-card"); Root.name=definition.Id.ToString();
            Root.style.position=Position.Absolute;Root.style.marginLeft=0;Root.style.marginRight=0;Root.style.marginTop=0;Root.style.marginBottom=0;
            Root.style.width=owner.abilitySize; Root.style.height=owner.abilitySize;
            Root.tooltip=definition.Id+" · "+definition.Kind;
            image=new VisualElement(); image.AddToClassList("ability-image");
            var sprite=owner.Image(definition.IconPath)??owner.Image("UI/Combat/AbilityPlaceholder");
            flash=new PNHudGlow(true) { name="ability-flash" };flash.style.opacity=0;Root.Add(flash);
            if(sprite!=null) image.style.backgroundImage=new StyleBackground(sprite); Root.Add(image);
            // The corner is the definition's (`countdown`, `amountSlot`), like a Buff icon's; the class says what the number is.
            var amountSlot=definition.AmountSlot??PNBuffCountdownSlot.TopRight;
            charge=AddNumber("ability-charge",amountSlot);
            counter=AddNumber("ability-counter",amountSlot);
            time=AddNumber("ability-time",definition.Countdown?.Slot??PNBuffCountdownSlot.BottomRight);
        }
        private Label AddNumber(string kind,PNBuffCountdownSlot slot)
        {
            var badge=new PNHudNumberBadge(); badge.AddToClassList(kind); badge.AddToClassList("ability-corner-"+(int)slot); Root.Add(badge);
            badge.style.transformOrigin=new TransformOrigin(Length.Percent(slot==PNBuffCountdownSlot.TopLeft||slot==PNBuffCountdownSlot.BottomLeft?100:0),Length.Percent(50),0);
            var label=new Label(); label.AddToClassList(kind); badge.Add(label); return label;
        }
        public void Refresh(PNAbilityDisplay row)
        {
            bool returning=hideAt>=0;
            hideAt=-1;
            if(returning)Appear(Root.style.opacity.value);
            if(previous!=null && (returning || !previous.IsAvailable&&row.IsAvailable ||
                row.Definition.Kind==PNAbilityKind.State&&row.ActiveInstances>previous.ActiveInstances ||
                row.Definition.Kind==PNAbilityKind.Cooldown&&previous.Remaining>0&&row.Remaining<=0&&row.IsAvailable))Pulse();
            if(previous!=null && row.Amount>previous.Amount && Time.unscaledTime-numberAt>=.3f)numberAt=Time.unscaledTime;
            previous=row;
            image.style.opacity=row.IsAvailable?1:.45f;
            SetNumber(charge,row.Definition.Kind==PNAbilityKind.Cooldown && row.Maximum>1?row.Amount.ToString():"");
            SetNumber(counter,row.Definition.Kind==PNAbilityKind.Counter && row.Maximum>0?row.Amount.ToString():"");
            SetNumber(time,row.Remaining>0&&row.Definition.Countdown!=null?Math.Ceiling(row.Remaining).ToString(CultureInfo.InvariantCulture):"");
        }
        public void Pulse(){if(Time.unscaledTime-pulseAt>=.2f)pulseAt=Time.unscaledTime;}
        public void Appear(float from=0){appearFrom=from;appearAt=Time.unscaledTime;Pulse();}
        public void Hide(){if(hideAt<0){hideFrom=Root.style.opacity.value;hideAt=Time.unscaledTime;}}
        public void Place(Vector2 next,float panelHeight)
        {
            // Track positions relative to the document bottom, which stays anchored at the head.
            var bottomRelative=new Vector2(next.x,next.y-panelHeight);
            if(!placed){target=bottomRelative;placed=true;}
            else if(bottomRelative!=target)
            {
                moveFrom=MoveOffset()+target-bottomRelative;
                moveAt=Time.unscaledTime;target=bottomRelative;
            }
            Root.style.left=next.x;Root.style.top=next.y;
        }
        public void Animate()
        {
            float pulse=Wave(pulseAt,.04f,.16f),number=Wave(numberAt,.06f,.18f);
            image.style.scale=new Scale(Vector3.one*(1+3f/35*pulse));
            flash.style.opacity=pulse;
            AnimateNumber(charge,number);AnimateNumber(counter,number);
            Root.style.opacity=hideAt<0?Mathf.Lerp(appearFrom,1,Mathf.SmoothStep(0,1,Mathf.Clamp01((Time.unscaledTime-appearAt)/.12f))):
                hideFrom*(1-Mathf.SmoothStep(0,1,Mathf.Clamp01((Time.unscaledTime-hideAt)/.1f)));
            var offset=MoveOffset();
            Root.style.translate=new Translate(offset.x,offset.y);
        }
        private Vector2 MoveOffset()=>Vector2.Lerp(moveFrom,Vector2.zero,
            Mathf.SmoothStep(0,1,Mathf.Clamp01((Time.unscaledTime-moveAt)/.2f)));
        private static float Wave(float start,float rise,float fall)
        {
            float t=Time.unscaledTime-start;
            if(t<0||t>=rise+fall)return 0;
            return t<rise?Mathf.SmoothStep(0,1,t/rise):1-Mathf.SmoothStep(0,1,(t-rise)/fall);
        }
        private static void AnimateNumber(Label label,float wave)
        {label.parent.style.scale=new Scale(Vector3.one*(1+.05f*wave));}
        private static void SetNumber(Label label,string value)
        {
            label.text=value;
            label.parent.style.display=value.Length>0?DisplayStyle.Flex:DisplayStyle.None;
        }
    }
}
#endif
