#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Unity.Cinemachine;
using UnityEngine.UIElements;

// Render/audio gates never disable actor roots, physics or gameplay behaviours.
// EN: Every object under a registered root carries a watcher. What is added to a world costs what was added, not the world: a watcher whose children changed is looked at once in the same frame and only its new children
//     are taken; a registered root that changed scene is taken again; a component added to a known object is found by a sweep that passes every watcher within about a second, and always before the view changes world.
// VI: Mỗi vật dưới một gốc đã đăng ký có một bộ canh. Thêm gì chỉ tốn công của phần vừa thêm, không quét lại cả thế giới: con mới được nhận ngay trong khung đó, gốc đổi scene được nhận lại, component gắn thêm vào vật cũ
//     được một lượt đi vòng tìm ra trong khoảng một giây và luôn trước khi đổi thế giới đang xem.
[DefaultExecutionOrder(31990)]
public sealed class PNWorldPresentation : MonoBehaviour
{
    private static readonly Dictionary<EveSessionContext,PNWorldPresentation> services=new Dictionary<EveSessionContext,PNWorldPresentation>();
    public static void RegisterActor(EveSessionContext session,GameObject actor){if(services.TryGetValue(session,out var service))service.Register(actor);}
    private readonly HashSet<Component> hidden=new HashSet<Component>();
    private readonly Dictionary<Component,EveWorldContext> staging=new Dictionary<Component,EveWorldContext>();
    public static void StageScene(EveSessionContext session,EveWorldContext world,UnityEngine.SceneManagement.Scene scene)
    {
        if(!services.TryGetValue(session,out var service))return;
        foreach(var root in scene.GetRootGameObjects())
        {
            foreach(var component in root.GetComponentsInChildren<Component>(true))if(component is Renderer||component is AudioSource||component is Volume||component is UIDocument||component is Camera||component is Light||component is AudioListener||component is ReflectionProbe||component is Canvas||component is CinemachineVirtualCameraBase||component is IPNWorldPresentationPart)service.staging[component]=world;
            service.Register(root);
        }
    }
    private EveSessionContext session;
    private PNWorldRuntime worlds;
    private PNLocalWorldContext local;
    private readonly Dictionary<Component,Action> restore=new Dictionary<Component,Action>();
    private readonly List<PNWorldPresentationRoot> roots=new List<PNWorldPresentationRoot>(), watched=new List<PNWorldPresentationRoot>(), changed=new List<PNWorldPresentationRoot>();
    private const int SweepAtLeast=64, SweepFrames=60, PruneAtLeast=1024;
    private int sweep, pruneAt=PruneAtLeast;
    private bool environmentDue;
    // How many components were looked at since the service was bound, and how many are gated now (checks and measurements read them).
    public long Examined { get; private set; }
    public int Gated=>restore.Count;
    private PNWorldEnvironment initialEnvironment;
    private EveEventSubscription registration;
    public void Bind(EveSessionContext value,PNWorldRuntime runtime,PNLocalWorldContext context)
    {
        Release();session=value;services.Add(value,this);worlds=runtime;local=context;initialEnvironment=PNWorldEnvironment.Capture(UnityEngine.SceneManagement.SceneManager.GetActiveScene());context.Changed+=ViewChanged;runtime.WorldReady+=RegisterWorld;runtime.WorldUnloading+=Unloading;
        registration=EveEventManager.Global.Subscribe<PNWorldPresentationAdded>(PNWorldPresentationAdded.Event,(_,notice)=>{if(ReferenceEquals(notice.World.Session,session))Register(notice.Root);});value.RegisterCleanup(Release);
    }
    public void RegisterWorld(EveWorldContext world)
    {
        foreach(var slot in worlds.Get(world).Slots)foreach(var root in slot.Roots.Where(x=>x!=null))Register(root);
        if(local.World==null&&world==worlds.DefaultWorld)local.Select(world);Refresh();
    }
    public void Register(GameObject root)
    {
        if(root==null)return;var watcher=root.GetComponent<PNWorldPresentationRoot>()??root.AddComponent<PNWorldPresentationRoot>();watcher.Owner=this;if(watcher.RootOf!=this){watcher.RootOf=this;roots.Add(watcher);}Take(root.transform);
    }
    // Components handed to another owner (the camera director). Presentation neither gates nor restores them until released.
    private readonly Dictionary<Component,PNPresentationClaim> claimed=new Dictionary<Component,PNPresentationClaim>();
    public event Action<GameObject> RootScanned;
    public EveWorldContext WorldOf(Component component)
    {
        if(component==null||session==null)return null;
        var world=PNWorldGameplay.ForScene(session,component.gameObject.scene);
        if(world==null)staging.TryGetValue(component,out world);
        return world;
    }
    // Atomic over validation: nothing is handed over unless every component is valid and unclaimed. The original state is the record
    // presentation holds from before gating (not the current enabled value, which presentation may have set to false).
    public PNPresentationClaim Claim(params Component[] group)
    {
        if(group==null||group.Length==0)throw new ArgumentException("A claim needs components.",nameof(group));
        if(session?.IsActive!=true)throw new InvalidOperationException("Presentation is not bound to an active session.");
        var records=new List<PNPresentationClaim.Record>(group.Length);
        foreach(var component in group)
        {
            if(component==null)throw new ArgumentException("Claim component is destroyed.",nameof(group));
            if(claimed.ContainsKey(component)||records.Exists(x=>x.Component==component))throw new InvalidOperationException("Component is already claimed: "+component.name);
            if(!(component is Behaviour))throw new ArgumentException("Only behaviours can be claimed: "+component.GetType().Name,nameof(group));
            if(!restore.TryGetValue(component,out var original))original=Capture(component);
            records.Add(new PNPresentationClaim.Record(component,original,WorldOf(component),hidden.Contains(component)));
        }
        var claim=new PNPresentationClaim(this,records);
        foreach(var record in records){restore.Remove(record.Component);hidden.Remove(record.Component);staging.Remove(record.Component);claimed.Add(record.Component,claim);}
        return claim;
    }
    internal void ReleaseClaim(PNPresentationClaim claim)
    {
        foreach(var record in claim.Records)
        {
            var component=record.Component;
            if(component==null)continue;
            if(claimed.TryGetValue(component,out var owner)&&ReferenceEquals(owner,claim))claimed.Remove(component);
            try
            {
                bool visible=session?.IsActive!=true||record.World==null||local?.World==record.World;
                // The component returns under presentation gating either way; a not-yet-world-owned scene keeps its staged world.
                if(session?.IsActive==true&&record.World!=null&&PNWorldGameplay.ForScene(session,component.gameObject.scene)==null)staging[component]=record.World;
                if(visible){record.Original();if(session?.IsActive==true)restore[component]=Capture(component);}
                else{restore[component]=record.Original;hidden.Add(component);Hide(component);}
            }
            catch(Exception error){Debug.LogException(error);}
        }
    }
    // The world of a scene for a run of components: nearly all of them are in the same scene, so the list of worlds is read once.
    private struct SceneWorlds
    {
        private readonly EveSessionContext session;
        private IReadOnlyList<EveWorldContext> all;
        private Scene last;
        private EveWorldContext world;
        public SceneWorlds(EveSessionContext session){this.session=session;all=null;last=default;world=null;}
        public EveWorldContext Of(Scene scene)
        {
            if(all!=null&&scene==last)return world;
            all??=session.Worlds.Snapshot();last=scene;world=null;
            for(int i=0;i<all.Count;i++)if(all[i].PhysicsOwner==scene){world=all[i];break;}
            return world;
        }
    }
    // Remembers how a component was before any gating. True when it is new. A document that never was enabled has no element to read yet: its watcher stays `Again`, so the sweep comes back to it.
    private bool Keep(Component item)
    {
        if(item is Transform||restore.ContainsKey(item)||claimed.ContainsKey(item)||item is UIDocument document&&document.rootVisualElement==null)return false;
        if(item is IPNWorldPresentationPart||item is Renderer||item is AudioSource||item is Volume||item is UIDocument||item is CinemachineVirtualCameraBase||item is Light||item is Camera||item is AudioListener||item is ReflectionProbe||item is Canvas)
        { restore.Add(item,Capture(item));return true; }
        return false;
    }
    // Everything on `top` and below it: remembered, gated by the world it is in, watched.
    internal void Take(Transform top)
    {
        if(top==null)return;
        using(UnityEngine.Pool.ListPool<Component>.Get(out var components))
        {
            top.GetComponentsInChildren(true,components);Collect(components);
            if(session?.IsActive==true){var scenes=new SceneWorlds(session);foreach(var item in components)if(item!=null&&restore.ContainsKey(item))Gate(item,ref scenes);environmentDue=true;}
            Told(top.gameObject);
            foreach(var item in components)if(item is Transform part&&part!=null)Watch(part);
        }
    }
    private bool Collect(List<Component> components)
    {
        bool added=false;Examined+=components.Count;
        foreach(var item in components)if(item!=null&&Keep(item))added=true;
        return added;
    }
    private void Told(GameObject root)
    {
        foreach(Action<GameObject> observer in RootScanned?.GetInvocationList()??Array.Empty<Delegate>())try{observer(root);}catch(Exception error){Debug.LogException(error);}
    }
    private void Watch(Transform part)
    {
        if(!part.TryGetComponent<PNWorldPresentationRoot>(out var watcher))watcher=part.gameObject.AddComponent<PNWorldPresentationRoot>();
        watcher.Owner=this;watcher.Remember();
        if(watcher.WatchedBy!=this){watcher.WatchedBy=this;watched.Add(watcher);}
    }
    internal void ChildrenChanged(PNWorldPresentationRoot watcher){if(watcher.Dirty)return;watcher.Dirty=true;changed.Add(watcher);}
    // Only the children that are new here: without a watcher of this service, or known under another parent.
    private void TakeNewChildren(PNWorldPresentationRoot watcher)
    {
        var parent=watcher.transform;
        for(int i=0;i<parent.childCount;i++)
        {
            var child=parent.GetChild(i);
            if(child.TryGetComponent<PNWorldPresentationRoot>(out var known)&&known.Owner==this&&ReferenceEquals(known.Parent,parent))continue;
            Take(child);
        }
        watcher.Children=parent.childCount;
    }
    private void Sweep()
    {
        for(int left=Math.Min(watched.Count,Math.Max(SweepAtLeast,watched.Count/SweepFrames+1));left>0&&watched.Count>0;left--)
        {
            if(sweep>=watched.Count)sweep=0;
            var watcher=watched[sweep];
            if(watcher==null){int end=watched.Count-1;watched[sweep]=watched[end];watched.RemoveAt(end);continue;}
            sweep++;
            if(watcher.transform.childCount!=watcher.Children)ChildrenChanged(watcher);
            if(!watcher.Again&&watcher.gameObject.GetComponentCount()==watcher.Components&&watcher.gameObject.scene==watcher.Scene)continue;
            using(UnityEngine.Pool.ListPool<Component>.Get(out var components))
            {
                watcher.GetComponents(components);bool added=Collect(components);var scenes=new SceneWorlds(session);
                foreach(var item in components)if(item!=null&&restore.ContainsKey(item))Gate(item,ref scenes);
                watcher.Remember();if(added)Told(watcher.gameObject);
            }
        }
    }
    // The view goes to another world: nothing on a known object may be missed now, whatever was added to it since.
    private void ViewChanged()
    {
        if(session?.IsActive==true)
            using(UnityEngine.Pool.ListPool<Component>.Get(out var components))
                foreach(var root in roots.ToArray())if(root!=null){components.Clear();root.GetComponentsInChildren(true,components);if(Collect(components))Take(root.transform);}
        Refresh();
    }
    private void Unloading(EveWorldContext world){if(local.World==world)local.Select(null);}
    public void Refresh()
    {
        if(session?.IsActive!=true)return;
        Prune();var scenes=new SceneWorlds(session);
        foreach(var component in restore.Keys.ToArray())if(component!=null&&restore.ContainsKey(component))Gate(component,ref scenes);
        ApplyEnvironment();
    }
    private void ApplyEnvironment(){environmentDue=false;if(local.World!=null)worlds.Get(local.World).Environment?.Apply();}
    private void Prune()
    {
        using(UnityEngine.Pool.ListPool<Component>.Get(out var gone))
        {
            foreach(var component in restore.Keys)if(component==null)gone.Add(component);
            foreach(var component in gone){restore.Remove(component);hidden.Remove(component);staging.Remove(component);}
        }
        pruneAt=Math.Max(PruneAtLeast,restore.Count*2);
    }
    private void Gate(Component component,ref SceneWorlds scenes)
    {
        var world=scenes.Of(component.gameObject.scene);
        if(world==null)staging.TryGetValue(component,out world);else staging.Remove(component);
        bool visible=world==null||local.World==world;
        // Restore only on a view boundary/registration, not every frame: gameplay
        // may change enabled/mute while visible without being reset by this service.
        if(visible){if(hidden.Remove(component))restore[component]();return;}
        if(hidden.Add(component))restore[component]=Capture(component);
        Hide(component);
    }
    private static Action Capture(Component component)
    {
        if(component is IPNWorldPresentationPart part){bool value=part.PresentationVisible;return ()=>part.PresentationVisible=value;}
        if(component is Renderer r){bool value=r.forceRenderingOff;return ()=>r.forceRenderingOff=value;}
        if(component is AudioSource audio){bool value=audio.mute;return ()=>audio.mute=value;}
        if(component is Volume volume){float value=volume.weight;return ()=>volume.weight=value;}
        if(component is UIDocument document){var value=document.rootVisualElement.style.display;return ()=>document.rootVisualElement.style.display=value;}
        var behaviour=(Behaviour)component;bool enabled=behaviour.enabled;return ()=>behaviour.enabled=enabled;
    }
    private static void Hide(Component component)
    {
            if(component is IPNWorldPresentationPart part)part.PresentationVisible=false;
            else if(component is Renderer r)r.forceRenderingOff=true;
            else if(component is AudioSource audio)audio.mute=true;
            else if(component is Volume volume)volume.weight=0;
            else if(component is UIDocument document)document.rootVisualElement.style.display=DisplayStyle.None;
            else ((Behaviour)component).enabled=false;
    }
    private void LateUpdate()
    {
        // After Release (session ended) the component stays on the runtime object but has nothing to gate; HEAD threw a NullReferenceException every frame here.
        if(session==null)return;
        if(local?.Actor!=null&&!local.Actor.IsReady)local.Select(null);
        foreach(var world in session.Worlds.Snapshot())
            if(world.State==EveWorldState.Loading&&world.PhysicsOwner.IsValid())foreach(var root in world.PhysicsOwner.GetRootGameObjects())if(root.GetComponent<PNWorldPresentationRoot>()?.Owner!=this)Register(root);
        if(hidden.Count>0)
            using(UnityEngine.Pool.ListPool<Component>.Get(out var gated))
            {
                gated.AddRange(hidden);
                foreach(var component in gated)if(component!=null)Hide(component);else{hidden.Remove(component);restore.Remove(component);}
            }
        for(int i=roots.Count-1;i>=0;i--)
        {
            var root=roots[i];
            if(root==null){int end=roots.Count-1;roots[i]=roots[end];roots.RemoveAt(end);}
            else if(root.gameObject.scene!=root.Scene)Take(root.transform);
        }
        for(int i=0;i<changed.Count;i++){var watcher=changed[i];if(watcher==null)continue;watcher.Dirty=false;if(watcher.Owner==this)TakeNewChildren(watcher);}
        changed.Clear();Sweep();
        if(restore.Count>pruneAt)Prune();
        if(environmentDue&&session?.IsActive==true)ApplyEnvironment();
    }
    public void Release()
    {
        if(local!=null)local.Changed-=ViewChanged;if(worlds!=null){worlds.WorldReady-=RegisterWorld;worlds.WorldUnloading-=Unloading;}
        registration?.Dispose();registration=null;
        // The camera director releases before presentation; anything still claimed gets its original state back so no camera stays disabled.
        foreach(var claim in claimed.Values.Distinct().ToArray())claim.Abandon();claimed.Clear();RootScanned=null;
        foreach(var pair in restore)if(pair.Key!=null&&hidden.Contains(pair.Key))pair.Value();restore.Clear();hidden.Clear();staging.Clear();foreach(var watcher in watched)if(watcher!=null){watcher.Owner=null;watcher.WatchedBy=watcher.RootOf=null;watcher.Dirty=false;}foreach(var root in roots)if(root!=null)root.Owner=root.RootOf=null;watched.Clear();roots.Clear();changed.Clear();sweep=0;pruneAt=PruneAtLeast;environmentDue=false;initialEnvironment?.Apply();initialEnvironment=null;if(session!=null)services.Remove(session);session=null;worlds=null;local=null;
    }
    private void OnDestroy()=>Release();
}
public sealed class PNPresentationClaim : IPNPresentationClaim
{
    internal readonly struct Record
    {
        public readonly Component Component;
        public readonly Action Original;
        public readonly EveWorldContext World;
        public readonly bool WasHidden;
        public Record(Component component,Action original,EveWorldContext world,bool wasHidden){Component=component;Original=original;World=world;WasHidden=wasHidden;}
    }
    private PNWorldPresentation owner;
    internal readonly IReadOnlyList<Record> Records;
    internal PNPresentationClaim(PNWorldPresentation presentation,IReadOnlyList<Record> records){owner=presentation;Records=records;}
    public bool Active=>owner!=null;
    public EveWorldContext World=>Records.Count>0?Records[0].World:null;
    public bool WasHidden=>Records.Count>0&&Records[0].WasHidden;
    public IReadOnlyList<Component> Components=>Records.Select(x=>x.Component).ToArray();
    // Releasing twice is a no-op. A failed per-component restore is logged and the rest still release.
    public void Release(){var presentation=owner;owner=null;presentation?.ReleaseClaim(this);}
    // Presentation teardown: give every component back exactly as claimed, without view visibility (session is ending).
    internal void Abandon()
    {
        if(owner==null)return;owner=null;
        foreach(var record in Records)if(record.Component!=null)try{record.Original();}catch(Exception error){Debug.LogException(error);}
    }
}
public sealed class PNWorldPresentationRoot : MonoBehaviour
{
    internal PNWorldPresentation Owner, RootOf, WatchedBy;
    internal bool Dirty, Again;
    // How the object was when it was last taken: what differs is looked at again.
    internal Transform Parent;
    internal Scene Scene;
    internal int Children, Components;
    internal void Remember(){var self=transform;Parent=self.parent;Children=self.childCount;Scene=gameObject.scene;Components=gameObject.GetComponentCount();Again=TryGetComponent<UIDocument>(out var document)&&document.rootVisualElement==null;}
    public void RefreshRegistration(){if(Owner!=null)Owner.Take(transform);}
    private void OnTransformChildrenChanged(){if(Owner!=null)Owner.ChildrenChanged(this);}
}
#endif
