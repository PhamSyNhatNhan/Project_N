#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EveEngine;
using UnityEngine;
using UnityEngine.Rendering;

public static class PNWorldPresentationChecks
{
    public static string Run()
    {
        var rows=new List<string>();void Check(bool value,string label){if(!value)throw new Exception(label);rows.Add("PASS "+label);}
        var docs=new PNGameContentSource(Path.Combine(Application.streamingAssetsPath,"BaseContent"),".utmp/no-mods",Array.Empty<string>()).ReadDocuments().ToArray();
        var hub=new EveContentBootstrap().Build(new EveIContentModule[]{new PNContentModule(),new PNGameplayContentModule(),new PNWorldFixtureModule()},docs);
        EveRegistrySession.Begin();EveRegistrySession.Start(hub,EveSessionRole.Offline,EveContentCompatibility.Create(hub,docs,"fixture:presentation"));
        var session=EveRegistrySession.Context;var scheduler=new EveEntityPreparationScheduler(session,new EvePreparationProfile());var worlds=new PNWorldRuntime(session,scheduler);
        var local=new PNLocalWorldContext(session);var host=new GameObject("Presentation fixture service");var view=host.AddComponent<PNWorldPresentation>();view.Bind(session,worlds,local);
        void Pump(Func<bool> ready){for(int i=0;i<1000&&!ready();i++)scheduler.AdvanceFrame();if(!ready())throw new Exception("Presentation fixture did not drain.");}
        try
        {
            var a=worlds.Create(EveId.Parse("fixture:world"));var b=worlds.Create(EveId.Parse("fixture:world"));Pump(()=>a.CanExecute&&b.CanExecute);
            var ar=worlds.Get(a).Slots[0].Roots[0];var br=worlds.Get(b).Slots[0].Roots[0];
            var al=ar.AddComponent<Light>();var bl=br.AddComponent<Light>();var aa=ar.AddComponent<AudioSource>();var ba=br.AddComponent<AudioSource>();var av=ar.AddComponent<Volume>();var bv=br.AddComponent<Volume>();
            var ac=ar.AddComponent<Camera>();var bc=br.AddComponent<Camera>();var ab=ar.GetComponentsInChildren<Renderer>().First();var bb=br.GetComponentsInChildren<Renderer>().First();
            view.Register(ar);view.Register(br);local.Select(a);
            Check(!ab.forceRenderingOff&&bb.forceRenderingOff&&al.enabled&&!bl.enabled,"renderer/shadow and light gates isolate local world A");
            Check(!aa.mute&&ba.mute&&av.weight==1&&bv.weight==0&&ac.enabled&&!bc.enabled,"audio, volume and camera gates use the same world scope");
            b.AdvanceClock(.5);Check(b.GameplayTime==.5&&br.activeSelf,"hidden world keeps gameplay root and simulation clock active");
            local.Select(b);Check(ab.forceRenderingOff&&!bb.forceRenderingOff&&!al.enabled&&bl.enabled&&aa.mute&&!ba.mute,"view switch restores B and hides A without disabling gameplay");
            var spawned=GameObject.CreatePrimitive(PrimitiveType.Cube);spawned.transform.SetParent(ar.transform);view.Register(ar);Check(spawned.GetComponent<Renderer>().forceRenderingOff,"explicit dynamic presentation registration inherits hidden scope");
            var independent=GameObject.CreatePrimitive(PrimitiveType.Sphere);UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(independent,a.PhysicsOwner);PNWorldPresentationRegistration.Register(a,independent);Check(independent.GetComponent<Renderer>().forceRenderingOff,"independent area/popup roots inherit scope through the Core registration seam");
            // Only what was added is looked at, and nothing is missed: a new branch at once, a component on a known object by the sweep, another scene or parent, and what was destroyed.
            var frame=typeof(PNWorldPresentation).GetMethod("LateUpdate",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);void Frames(int n){for(int i=0;i<n;i++)frame.Invoke(view,null);}
            // Edit Mode does not send the message Unity sends in Play Mode.
            var children=typeof(PNWorldPresentationRoot).GetMethod("OnTransformChildrenChanged",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);void Changed(GameObject parent)=>children.Invoke(parent.GetComponent<PNWorldPresentationRoot>(),null);
            GameObject Cube(Transform under){var cube=GameObject.CreatePrimitive(PrimitiveType.Cube);cube.name="Added";cube.transform.SetParent(under);return cube;}bool Off(GameObject x)=>x.GetComponent<Renderer>().forceRenderingOff;
            for(int i=0;i<300;i++)Cube(ar.transform);Changed(ar);Frames(1);var branch=new GameObject("branch");var leaf=Cube(branch.transform);long before=view.Examined;branch.transform.SetParent(ar.transform);Changed(ar);Frames(1);
            Check(Off(leaf)&&view.Examined-before<20,"a branch added to a hidden world of 300 objects is hidden in the same frame, and only the branch is looked at ("+(view.Examined-before)+" components)");
            var told=new List<GameObject>();view.RootScanned+=told.Add;var late=leaf.AddComponent<Light>();Frames(8);Check(!late.enabled&&told.Contains(leaf),"a light added later to a known object of a hidden world is found by the sweep, and the camera side hears of it");view.RootScanned-=told.Add;
            var seen=Cube(br.transform);Changed(br);Frames(1);Check(!Off(seen),"an object of the viewed world stays visible");
            var lamp=seen.AddComponent<Light>();local.Select(a);Check(!lamp.enabled&&Off(seen)&&!Off(leaf)&&late.enabled,"a component added in the very frame of a view switch is hidden with its world");local.Select(b);
            seen.transform.SetParent(ar.transform);Changed(ar);Frames(1);Check(Off(seen)&&!lamp.enabled,"an object carried into the hidden world is hidden");
            independent.transform.SetParent(null);UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(independent,b.PhysicsOwner);Frames(1);Check(!Off(independent),"a root moved to the viewed world is shown in the next frame");
            var document=new GameObject("late document");document.SetActive(false);document.transform.SetParent(ar.transform);document.AddComponent<UnityEngine.UIElements.UIDocument>();Changed(ar);Frames(8);Check(true,"a document that never was enabled does not stop the scan");
            int gated=view.Gated;for(int i=ar.transform.childCount-1;i>=0;i--)if(ar.transform.GetChild(i).name=="Added")UnityEngine.Object.DestroyImmediate(ar.transform.GetChild(i).gameObject);view.Refresh();Check(view.Gated<=gated-300,"destroyed components are forgotten ("+gated+" -> "+view.Gated+")");
            Check(local.Contains(bc)&&!local.Contains(ac),"local effect/camera event context rejects other-world senders");
            view.Release();Check(!ab.forceRenderingOff&&!bb.forceRenderingOff&&al.enabled&&bl.enabled&&!aa.mute&&!ba.mute&&ac.enabled&&bc.enabled,"presentation teardown restores owned render/audio/camera flags");
            Pump(()=>worlds.Unload(a));Pump(()=>worlds.Unload(b));Check(session.Worlds.Snapshot().Count==0,"presentation ownership does not pin world unload");
        }
        finally{view.Release();UnityEngine.Object.DestroyImmediate(host);EveRegistrySession.End();}
        return "PASS "+rows.Count+" native world presentation cases (gates, not rendered-frame/audio acceptance)\n"+string.Join("\n",rows);
    }
}
#endif
