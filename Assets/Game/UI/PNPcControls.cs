#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

// Display-only: the buttons of the player's body with their keys. The skill owns input; this view owns visuals.
// A roguelite body has its five slots at fixed places. A sandbox body (PNSandboxSkill) has a row of its hand buttons at the bottom right, only those the thing in the hand gives something to do; the
// buttons are equal, so the row says nothing about what each does.
internal sealed class PNPcControls : IDisposable
{
    private sealed class Slot
    {
        internal VisualElement Button;
        internal Label Key;
        internal PNMobileIconView Icon;
        internal PNHudSparkles Sparkles;
        internal readonly PNPcBindingLabel Binding=new PNPcBindingLabel();
        internal EveId Id;
        internal bool Held;
        internal float NextShimmer;
    }
    private readonly PNUiRuntime owner;
    private readonly VisualElement root,cluster;
    private readonly PNSparkleGlyph centreStar;
    private readonly Slot[] slots=new Slot[5];
    private readonly List<Slot> hands=new List<Slot>();
    private IReadOnlyList<PNHandButtonDefinition> handButtons=Array.Empty<PNHandButtonDefinition>();
    private const float RowRight=390,RowY=372,RowStep=76,RowKey=47;
    private bool disposed;
    // One of the body's actions: another one means another body, or a body that made its input again.
    private InputAction boundInput;
    internal PNPcControls(PNUiRuntime owner,VisualElement host)
    {
        this.owner=owner;
        root=new VisualElement{name="pc-controls",pickingMode=PickingMode.Ignore};root.AddToClassList("pc-controls");host.Insert(0,root);
        cluster=new VisualElement{name="pc-action-cluster",pickingMode=PickingMode.Ignore};cluster.AddToClassList("pc-action-cluster");root.Add(cluster);
        var font=Resources.Load<Font>("PNFont/Philosopher-Regular");if(font!=null)root.style.unityFontDefinition=FontDefinition.FromFont(font);
        // Same rounded star/owned halo as the pause toggle; no separate artwork lease.
        centreStar=new PNSparkleGlyph(true){name="pc-centre-star",pickingMode=PickingMode.Ignore};
        centreStar.style.position=Position.Absolute;centreStar.style.left=295;centreStar.style.top=255;
        centreStar.style.width=30;centreStar.style.height=40;centreStar.style.opacity=.78f;
        centreStar.SetGlow(new Color(.8f,.9f,1));cluster.Add(centreStar);
        Add(0,"attack",372,275,323,275);Add(1,"skill",310,194,310,243);
        Add(2,"ulti",248,275,297,275);Add(3,"dash",310,356,310,307);Add(4,"burst",370,109,370,158);
        PNSettingsService.Changed+=ApplyStyle;PNMobileStyleCatalog.Changed+=ApplyStyle;
        InputSystem.onActionChange+=ActionChanged;root.style.display=DisplayStyle.None;ApplyStyle();
    }
    private void Add(int index,string name,float x,float y,float kx,float ky){slots[index]=Make(name,x,y,kx,ky);slots[index].Id=PNSkillSlots.Player[index];}
    private Slot Make(string name,float x,float y,float kx,float ky)
    {
        var button=new VisualElement{name="pc-"+name,pickingMode=PickingMode.Ignore};button.AddToClassList("mobile-button");button.AddToClassList("pc-action-button");
        button.style.left=x-30;button.style.top=y-30;cluster.Add(button);
        var glow=new PNHudGlow(true){pickingMode=PickingMode.Ignore};glow.style.left=-11;glow.style.right=-11;glow.style.top=-11;glow.style.bottom=-11;button.Add(glow);
        var ring=new VisualElement{pickingMode=PickingMode.Ignore};ring.AddToClassList("mobile-outer-ring");button.Add(ring);
        // Dedicated viewport: 20% smaller than the mobile 68% viewport, leaving rings untouched.
        var icon=new PNMobileIconView();icon.AddToClassList("pc-action-icon");button.Add(icon);
        var key=new Label("—"){name="pc-"+name+"-binding",pickingMode=PickingMode.Ignore};key.AddToClassList("pc-action-binding");key.style.left=kx-10;key.style.top=ky-10;cluster.Add(key);
        return new Slot{Button=button,Key=key,Icon=icon,Sparkles=new PNHudSparkles(button,"pc-"+name+"-sparkles",16)};
    }
    private void ActionChanged(object value,InputActionChange change)
    {if(change==InputActionChange.BoundControlsChanged)foreach(var slot in slots.Concat(hands))slot.Binding.Invalidate();}
    // The row of a session's hand buttons (content: known when the first sandbox body comes).
    private void BuildHands(IReadOnlyList<PNHandButtonDefinition> buttons)
    {
        if(ReferenceEquals(handButtons,buttons)||handButtons.SequenceEqual(buttons)){handButtons=buttons;return;}
        foreach(var slot in hands){slot.Binding.Bind(null);slot.Sparkles.Clear();slot.Button.RemoveFromHierarchy();slot.Key.RemoveFromHierarchy();}
        hands.Clear();handButtons=buttons;
        foreach(var button in buttons){var slot=Make(button.Id.Path.Replace('_','-'),0,RowY,0,RowY-RowKey);slot.Id=button.Id;hands.Add(slot);}
        ApplyStyle();
    }
    private void ApplyStyle()
    {
        var prefs=PNSettingsService.Current;var icons=PNMobileStyleCatalog.ResolveIconSet(prefs.MobileIconSet);var palette=PNMobileStyleCatalog.ResolvePalette(prefs.MobilePalette);
        for(int i=0;i<slots.Length;i++)slots[i].Icon.Set(icons.Icons[i],palette.Colors[i]);
        for(int i=0;i<hands.Count;i++)hands[i].Icon.Set(PNHandButtonIcons.Of(handButtons[i].Icon),palette.Colors[i%palette.Colors.Count]);
    }
    internal void Reset()
    {foreach(var slot in slots.Concat(hands)){slot.Held=false;slot.NextShimmer=0;slot.Button.RemoveFromClassList("mobile-pressed");slot.Sparkles.Clear();}}
    internal void Refresh(PNStat player)
    {
        if(disposed)return;
        var skill=player!=null?player.GetComponent<PNPlayerSkill>():null;var input=skill!=null&&skill.Slots.Count>0?skill.ActionOf(skill.Slots[0]):null;
        if(!ReferenceEquals(boundInput,input)){Reset();boundInput=input;}
        bool dead=PNVitals.TryRead(player,PNContentIds.Health,out _,out _,out var isDead)&&isDead;
        bool show=PNSettingsService.Current.ShowPcControls&&!PNMobilePlatform.IsMobile(PNMobilePlatform.UsesSimulatedScreen)&&!owner.ShowMobileControls&&
            player!=null&&input!=null&&skill.CanInput&&!dead&&!owner.MenuOpen&&!owner.BagOpen&&!owner.TestExpanded&&Time.timeScale>0&&Application.isFocused;
        bool labels=PNSettingsService.Current.ShowPcBindingLabels;
        var hand=skill as PNSandboxSkill;if(hand!=null)BuildHands(hand.Buttons);
        centreStar.style.display=hand==null&&!labels?DisplayStyle.Flex:DisplayStyle.None;
        int row=hand==null||owner.Controls==null?0:hands.Count(x=>owner.Controls.Shows(x.Id)),place=0;
        foreach(var slot in slots.Concat(hands))
        {
            // A control layout hides the slots it takes away; a slot that became a command button shows that button's key.
            bool own=skill!=null&&skill.Slots.Contains(slot.Id),shown=skill==null?hands.IndexOf(slot)<0:own&&(owner.Controls==null||owner.Controls.Shows(slot.Id));
            slot.Button.style.display=shown?DisplayStyle.Flex:DisplayStyle.None;slot.Key.style.display=shown&&labels?DisplayStyle.Flex:DisplayStyle.None;
            slot.Binding.Bind(owner.Controls?.ActionFor(slot.Id)??(skill!=null?skill.ActionOf(slot.Id):null));
            if(!shown||hand==null)continue;
            float x=RowRight-(row-1-place++)*RowStep;slot.Button.style.left=x-30;slot.Key.style.left=x-10;
        }
        root.style.display=show?DisplayStyle.Flex:DisplayStyle.None;
        if(!show){Reset();return;}
        float now=Time.unscaledTime;
        foreach(var slot in hand!=null?(IEnumerable<Slot>)hands:slots)
        {
            bool held=slot.Binding.Refresh();
            if(slot.Key.text!=slot.Binding.Text){slot.Key.text=slot.Binding.Text;slot.Key.tooltip=slot.Binding.FullText;slot.Key.style.fontSize=slot.Key.text.Length>1?Mathf.Clamp(28f/slot.Key.text.Length,4,10):13;}
            if(held!=slot.Held)
            {
                slot.Held=held;slot.Button.EnableInClassList("mobile-pressed",held);
                if(held)slot.NextShimmer=now;else slot.Sparkles.CancelPending(now);
            }
            if(held&&now>=slot.NextShimmer){slot.Sparkles.Ring(3,new Color(1,1,1,.67f),now,true);slot.NextShimmer=now+.43f;}
            slot.Sparkles.Tick(now);
        }
        float width=owner.HudRoot.resolvedStyle.width,height=owner.HudRoot.resolvedStyle.height;
        if(!float.IsFinite(width)||!float.IsFinite(height)||width<=0||height<=0||Screen.width<=0||Screen.height<=0)return;
        var area=Screen.safeArea;if(area.width<=0||area.height<=0)area=new Rect(0,0,Screen.width,Screen.height);
        root.style.left=width*area.xMin/Screen.width;root.style.right=width*(1-area.xMax/Screen.width);
        root.style.top=height*(1-area.yMax/Screen.height);root.style.bottom=height*area.yMin/Screen.height;
        float scale=Mathf.Min(1,width*area.width/Screen.width*.48f/430,height*area.height/Screen.height*.68f/430);
        cluster.style.scale=new Scale(new Vector2(scale,scale));
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;PNSettingsService.Changed-=ApplyStyle;PNMobileStyleCatalog.Changed-=ApplyStyle;InputSystem.onActionChange-=ActionChanged;
        Reset();boundInput=null;foreach(var slot in slots.Concat(hands))slot.Binding.Bind(null);root.RemoveFromHierarchy();
    }
}

// The fixed pictures of the hand buttons: one to four dots, the same for every item. An icon id this does not know shows a ring.
internal static class PNHandButtonIcons
{
    private static readonly Dictionary<EveId,PNMobileIconGeometry> made=new Dictionary<EveId,PNMobileIconGeometry>();
    private static readonly (float X,float Y)[][] Dots=
    {
        new[]{(.5f,.5f)},new[]{(.3f,.5f),(.7f,.5f)},new[]{(.5f,.29f),(.27f,.68f),(.73f,.68f)},new[]{(.3f,.3f),(.7f,.3f),(.3f,.7f),(.7f,.7f)},
    };
    internal static PNMobileIconGeometry Of(EveId icon)
    {
        if(made.TryGetValue(icon,out var known))return known;
        int dots=0;for(int i=1;i<=Dots.Length;i++)if(icon==EveId.Parse("project_n:ui_hand_"+i))dots=i;
        var paths=dots==0?new[]{Circle(.5f,.5f,.3f,false)}:Dots[dots-1].Select(d=>Circle(d.X,d.Y,dots==1?.19f:.135f,true)).ToArray();
        return made[icon]=new PNMobileIconGeometry(paths);
    }
    private static PNIconPath Circle(float x,float y,float r,bool fill)
    {
        const float k=.5523f;PNIconCommand C(float ax,float ay,float bx,float by,float cx,float cy)=>new PNIconCommand(PNIconCommandKind.Cubic,x+ax*r,y+ay*r,x+bx*r,y+by*r,x+cx*r,y+cy*r);
        return new PNIconPath(new[]{new PNIconCommand(PNIconCommandKind.Move,x+r,y),C(1,k,k,1,0,1),C(-k,1,-1,k,-1,0),C(-1,-k,-k,-1,0,-1),C(k,-1,1,-k,1,0),new PNIconCommand(PNIconCommandKind.Close)},fill,fill?0:.055f);
    }
}
#endif
