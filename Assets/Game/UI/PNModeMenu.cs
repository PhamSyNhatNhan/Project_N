#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Linq;
using EveEngine;
using UnityEngine;
using UnityEngine.UIElements;

// Flow UI that stays on screen: the top-right row beside the pause star (Hall: pause, Character, Mode - the shooting star that opens the menu
// flow, PNMenuController: mode ring -> setup -> [rooms] -> character; lobby: pause, Character with the moon); in the lobby the party down the
// left and one action at the bottom centre; and failure notices. No cards around any of it. All actions go through PNGameFlow, so a later in-world interactable can start
// the same flow.
internal sealed class PNModeMenu : IDisposable
{
    private readonly PNUiRuntime owner;
    private readonly PNMenuController controller;
    private readonly VisualElement team, toast;
    private readonly Button action;
    private readonly Label toastLabel;
    private string peerSignature = "", shownMessage;
    // A continued run with seats nobody holds: the first press of Start only warns, a second one (same missing seats, within ConfirmSeconds) starts.
    private bool armed; private int armedMissing; private double armedAt;
    internal const double ConfirmSeconds = 10;
    private double messageAt, lastCharacterSend;
    private bool disposed;
    private long noticeSequence=-1;
    internal const double ToastSeconds = 6;

    // Top-right row, right to left: the pause star, Character, Mode (Hall only). Icons are baked the first time they show and freed with the
    // menu. Character opens the character screen: in the Hall without the moon (Continue reloads the Hall with the pick, a temporary test
    // path), in the lobby with it (Continue changes the seat's character). A mouse over a button grows it (x1.13 in .18 s, back in .22 s on the
    // menus' curve) and pushes the buttons to its left away; a finger gets only a press (x.94), no push.
    private readonly PNPauseMenu pause;
    private readonly Button characterToggle, modeToggle;
    private readonly VisualElement characterIcon, modeIcon;
    private Texture2D lobbyCharacterTexture, hallCharacterTexture, modeTexture;
    private bool lobbyCharacterTried, hallCharacterTried, modeTried;
    private readonly RowItem pauseItem, characterItem, modeItem;
    private double rowClock = -1;
    internal const float HoverScale = 1.13f, PressScale = .94f, HoverIn = .18f, HoverOut = .22f, PressTime = .08f, RowMargin = 12, RowGap = 4;
    private sealed class RowItem
    {
        public Button Button; public bool Hovered, Pressed; public float Hover, Press;
        public float HoverEased => PNMenuMotion.Curve(Hover, .22f, .72f, .18f, 1f);
        public float PressEased => PNMenuMotion.Curve(Press, .22f, .72f, .18f, 1f);
    }

    public PNModeMenu(PNUiRuntime owner, VisualElement root, PNPauseMenu pause)
    {
        this.owner = owner; this.pause = pause; controller = new PNMenuController(owner);
        // Like the pause star, neither takes the pad's focus (a pad's South would press it in the middle of play); Escape / Start open menus.
        characterToggle = new Button(OpenCharacter) { name = "toggle-character", focusable = false };
        characterToggle.AddToClassList("pn-character-toggle");
        characterIcon = new VisualElement { name = "toggle-character-icon", pickingMode = PickingMode.Ignore }; characterIcon.AddToClassList("pn-character-icon");
        characterToggle.Add(characterIcon); pause.SafeArea.Add(characterToggle);
        modeToggle = new Button(() => controller.OpenHall()) { name = "pn-mode-toggle", focusable = false };
        modeToggle.AddToClassList("pn-character-toggle"); modeToggle.AddToClassList("pn-mode-toggle");
        modeIcon = new VisualElement { name = "pn-mode-icon", pickingMode = PickingMode.Ignore }; modeIcon.AddToClassList("pn-character-icon");
        modeToggle.Add(modeIcon); pause.SafeArea.Add(modeToggle);
        pauseItem = Row(pause.ToggleButton); characterItem = Row(characterToggle); modeItem = Row(modeToggle);
        // Lobby: the party down the left side, one action at the bottom centre in the pause buttons' look (host: Bắt đầu, others: Sẵn sàng /
        // Huỷ sẵn sàng). Leaving the room is the pause menu's "Rời phòng".
        team = new VisualElement { name = "pn-lobby-team", pickingMode = PickingMode.Ignore }; team.AddToClassList("pn-lobby-team"); root.Add(team);
        action = new Button(OnAction) { name = "pn-lobby-action" }; action.AddToClassList("pause-choice"); action.AddToClassList("pause-primary"); action.AddToClassList("pn-lobby-action"); root.Add(action);
        AddHalo(action, 21, true);
        toast = new VisualElement { name = "pn-flow-toast", pickingMode = PickingMode.Ignore }; toast.AddToClassList("pn-flow-toast");
        toastLabel = new Label(); toastLabel.AddToClassList("pn-flow-label"); toast.Add(toastLabel); root.Add(toast);
    }
    // The soft glow and thin white rim the pause buttons have; `radius` is the halo's corner radius (button radius + the 4 px it extends).
    private static void AddHalo(Button button, float radius, bool ring = false)
    {
        var halo = new PNPauseDrawing(PNPauseDrawing.Shape.ButtonHalo) { HaloRadius = radius }; halo.AddToClassList("pause-button-halo"); button.Insert(0, halo);
        // The lobby action: a clear white ring kept a few px away from the button.
        if (ring) { halo.RingAlpha = .9f; halo.RingWidth = .6f; halo.HaloRadius = radius + 2; halo.style.left = halo.style.right = halo.style.top = halo.style.bottom = -6; }
    }
    private static RowItem Row(Button button)
    {
        var item = new RowItem { Button = button };
        // Hover is a mouse's (or pen's); a finger's touch only presses. Trickle-down: the button's clickable captures the pointer.
        button.RegisterCallback<PointerEnterEvent>(e => { if (e.pointerType != UnityEngine.UIElements.PointerType.touch) item.Hovered = true; });
        button.RegisterCallback<PointerLeaveEvent>(e => { item.Hovered = false; item.Pressed = false; });
        button.RegisterCallback<PointerDownEvent>(e => { if (e.pointerType == UnityEngine.UIElements.PointerType.touch) item.Pressed = true; }, TrickleDown.TrickleDown);
        button.RegisterCallback<PointerUpEvent>(e => item.Pressed = false, TrickleDown.TrickleDown);
        button.RegisterCallback<PointerCancelEvent>(e => item.Pressed = false, TrickleDown.TrickleDown);
        return item;
    }
    private void OpenCharacter()
    {
        if (PNGameFlow.Phase == PNFlowPhase.Hall) controller.OpenHallCharacter(); else controller.OpenCharacterChange();
    }
    private IPNLobbyDriver Driver => PNGameBootstrap.LobbyDriver;
    // The host starts the run; anyone else toggles ready.
    private void OnAction()
    {
        var info = Driver?.Lobby; if (info == null) return;
        if (!PNGameFlow.IsHost) { Driver.SetReady(!info.LocalReady); return; }
        int missing = PNGameFlow.MissingSeats().Count; double now = Time.realtimeSinceStartupAsDouble;
        if (missing > 0 && !(armed && armedMissing == missing && now - armedAt < ConfirmSeconds))
        {
            armed = true; armedMissing = missing; armedAt = now; PNGameFlow.Warn("project_n:ui.seats_missing"); return;
        }
        armed = false; PNGameFlow.StartRun();
    }

    // Called every frame from PNUiRuntime.RefreshUI.
    public void Tick()
    {
        if (disposed) return;
        var phase = PNGameFlow.Phase;
        TickRow(phase); TickLobby(phase); TickToast();
    }
    // The lobby's own controls hide under any open menu (pause or flow), and once the run started.
    private bool LobbyVisible(PNFlowPhase phase, out PNLobbyInfo info)
    {
        info = Driver?.Lobby;
        return phase == PNFlowPhase.Lobby && EveRegistrySession.IsReady && !owner.MenuOpen && info != null && !info.Started;
    }
    private void TickRow(PNFlowPhase phase)
    {
        bool hall = phase == PNFlowPhase.Hall && EveRegistrySession.IsReady && !owner.MenuOpen, lobby = LobbyVisible(phase, out _);
        Show(modeToggle, hall); Show(characterToggle, hall || lobby);
        if (hall && !modeTried) { modeTried = true; modeTexture = PNCharacterIconArt.BuildMode(); if (modeTexture != null) modeIcon.style.backgroundImage = modeTexture; }
        if (hall && !hallCharacterTried) { hallCharacterTried = true; hallCharacterTexture = PNCharacterIconArt.Build(false); }
        if (lobby && !lobbyCharacterTried) { lobbyCharacterTried = true; lobbyCharacterTexture = PNCharacterIconArt.Build(true); }
        var icon = hall ? hallCharacterTexture : lobby ? lobbyCharacterTexture : null;
        if (icon != null && characterIcon.style.backgroundImage.value.texture != icon) characterIcon.style.backgroundImage = icon;
        double now = Time.realtimeSinceStartupAsDouble;
        float dt = rowClock < 0 ? 0 : (float)Math.Min(.1, now - rowClock); rowClock = now;
        // In a run the pause star keeps its own place and size and only grows in place, by the same rule as the Hall's row (user 2026-12-06).
        if (!hall && !lobby)
        {
            if (phase == PNFlowPhase.Run && !owner.MenuOpen && pause.ToggleButton.style.display != DisplayStyle.None) { TickRunStar(dt); return; }
            ResetRow(); return;
        }
        // Right to left from the 12 px margin: each button keeps its own fixed slot and only grows in place on hover (user 2026-12-06: no pushing).
        float side = pause.ToggleSize, cursor = RowMargin;
        characterIcon.style.scale = modeIcon.style.scale = new Scale(new Vector2(owner.TopScale, owner.TopScale));
        var items = hall ? new[] { pauseItem, characterItem, modeItem } : new[] { pauseItem, characterItem };
        foreach (var item in items)
        {
            if (item.Button.style.display == DisplayStyle.None) { item.Hovered = item.Pressed = false; item.Hover = item.Press = 0; continue; }
            item.Hover = PNMenuMotion.Clamp01(item.Hover + (item.Hovered ? dt / HoverIn : -dt / HoverOut));
            item.Press = PNMenuMotion.Clamp01(item.Press + (item.Pressed ? dt : -dt) / PressTime);
            float grow = 1 + (HoverScale - 1) * item.HoverEased, scale = grow * (1 + (PressScale - 1) * item.PressEased), slot = side;
            float right = cursor;
            item.Button.style.right = right; item.Button.style.width = side; item.Button.style.height = side;
            item.Button.style.scale = new Scale(new Vector2(scale, scale));
            // The pause star keeps its stylesheet margin, so the gap is counted from its real edge.
            cursor += slot + RowGap + Margin(item.Button.resolvedStyle.marginLeft) + Margin(item.Button.resolvedStyle.marginRight);
        }
    }
    private void TickRunStar(float dt)
    {
        var item = pauseItem;
        item.Hover = PNMenuMotion.Clamp01(item.Hover + (item.Hovered ? dt / HoverIn : -dt / HoverOut));
        item.Press = PNMenuMotion.Clamp01(item.Press + (item.Pressed ? dt : -dt) / PressTime);
        float scale = (1 + (HoverScale - 1) * item.HoverEased) * (1 + (PressScale - 1) * item.PressEased);
        item.Button.style.scale = new Scale(new Vector2(scale, scale));
    }
    private static float Margin(float value) => float.IsFinite(value) ? value : 0;
    private static void Show(VisualElement element, bool show) => element.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
    // Outside the Hall and the lobby the pause star goes back to its own stylesheet place and size.
    private void ResetRow()
    {
        foreach (var item in new[] { pauseItem, characterItem, modeItem }) { item.Hovered = item.Pressed = false; item.Hover = item.Press = 0; }
        var star = pause.ToggleButton; star.style.right = StyleKeyword.Null; star.style.scale = StyleKeyword.Null;
    }
    // Test hooks: the row's live layout.
    internal VisualElement ModeButton => modeToggle;
    internal VisualElement CharacterButton => characterToggle;
    private void TickLobby(PNFlowPhase phase)
    {
        bool show = LobbyVisible(phase, out var info);
        team.style.display = action.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
        if (!show) { peerSignature = ""; return; }
        bool host = PNGameFlow.IsHost;
        SendCharacter(info);
        string signature = string.Join(";", info.Peers.Select(p => p.Owner + (p.Ready ? "r" : "w") + p.Character)) + "|" + string.Join(",", info.EmptySeats);
        if (signature != peerSignature)
        {
            peerSignature = signature; team.Clear();
            int index = 0; foreach (var peer in info.Peers) team.Add(PeerRow(peer, index++));
            // The seats of a saved run that nobody holds yet: the character, grey, "Chưa vào".
            foreach (var character in info.EmptySeats) team.Add(PeerRow(new PNLobbyPeerInfo { Character = character }, index++, empty: true));
        }
        string nextAction=host?"project_n:ui.start":info.LocalReady?"project_n:ui.unready":"project_n:ui.ready";
        if(actionKey!=nextAction){actionKey=nextAction;PNLocalizationUI.Bind(action,nextAction);}
        action.SetEnabled(!host || PNGameFlow.CanStartRun(out _));
    }
    // Each player's avatar rim (pastel): the host white, then pale blue, pink, green, so the same character twice is still told apart.
    private static readonly Color[] PlayerTints =
    {
        Color.white, new Color(191 / 255f, 227 / 255f, 1f), new Color(1f, 201 / 255f, 220 / 255f), new Color(201 / 255f, 240 / 255f, 192 / 255f)
    };
    private static readonly Color ReadyGold = new Color(231 / 255f, 185 / 255f, 143 / 255f);
    private string actionKey;
    // The ready mark beside a row: a dim hollow star while waiting, the same plump star filled warm gold with a soft glow when ready. The host is
    // always waiting (it starts the run, it does not ready).
    private static VisualElement ReadyMark(bool ready)
    {
        var holder = new VisualElement { pickingMode = PickingMode.Ignore }; holder.AddToClassList("pn-lobby-mark");
        var star = ready ? new PNSparkleGlyph(true, true, ReadyGold) : new PNSparkleGlyph(true, false, new Color(1f, 1f, 1f, .6f));
        star.style.position = Position.Absolute; star.style.left = 0; star.style.right = 0; star.style.top = 0; star.style.bottom = 0;
        if (ready) star.SetGlow(new Color(1f, .8f, .55f, 1f));
        holder.Add(star);
        return holder;
    }
    // One party member as on the HUD: the character's avatar (a star until it has one) with the soft glow and the thin white ring just outside,
    // then the character name over "Sẵn sàng" / "Đang chờ" (the host never readies, it only waits).
    private VisualElement PeerRow(PNLobbyPeerInfo peer, int index, bool empty = false)
    {
        var row = new VisualElement { pickingMode = PickingMode.Ignore }; row.AddToClassList("pn-lobby-row");
        var host = new VisualElement { pickingMode = PickingMode.Ignore }; host.AddToClassList("pn-lobby-avatar-host");
        var tint = empty ? new Color(.72f, .72f, .72f, 1f) : PlayerTints[index % PlayerTints.Length];
        host.Add(new PNHudGlow(true, tint));
        var ring = new VisualElement { pickingMode = PickingMode.Ignore }; ring.AddToClassList("pn-lobby-avatar-ring"); host.Add(ring);
        var avatar = new VisualElement { pickingMode = PickingMode.Ignore }; avatar.AddToClassList("pn-lobby-avatar"); host.Add(avatar);
        ring.style.borderTopColor = ring.style.borderBottomColor = ring.style.borderLeftColor = ring.style.borderRightColor = new Color(tint.r, tint.g, tint.b, .6f);
        avatar.style.borderTopColor = avatar.style.borderBottomColor = avatar.style.borderLeftColor = avatar.style.borderRightColor = new Color(tint.r, tint.g, tint.b, .92f);
        string name = "Chưa chọn"; Sprite sprite = null; Texture2D texture = null;
        if (!string.IsNullOrEmpty(peer.Character))
        {
            try
            {
                var definition = EveRegistrySession.Current.Characters.Get(EveId.Parse(peer.Character));
                var playable = PNPlayableSettings.Parse(definition.Data);
                name = playable != null ? playable.Name : peer.Character;
                // The round head icon (portraitPath) first; the full-body art is for the character screen and only a fallback here.
                if (!string.IsNullOrEmpty(definition.PortraitPath)) sprite = Resources.Load<Sprite>(definition.PortraitPath);
                if (sprite == null && playable != null && !string.IsNullOrEmpty(playable.Art)) texture = Resources.Load<Texture2D>(playable.Art);
                avatar.style.backgroundColor = PNAvatarArt.Background(playable);
            }
            catch (Exception e) when (e is KeyNotFoundException || e is FormatException || e is ArgumentException) { name = peer.Character; }
        }
        if (sprite != null) avatar.style.backgroundImage = new StyleBackground(sprite);
        else if (texture != null) avatar.style.backgroundImage = texture;
        else { var star = new PNPauseDrawing(PNPauseDrawing.Shape.Star); star.AddToClassList("pn-lobby-avatar-star"); avatar.Add(star); }
        var text = new VisualElement { pickingMode = PickingMode.Ignore }; text.AddToClassList("pn-lobby-text");
        var top = new Label(name) { pickingMode = PickingMode.Ignore }; top.AddToClassList("pn-lobby-name");
        if(!string.IsNullOrEmpty(peer.Character))PNLocalizationUI.Content(top,peer.Character,"character","name",name);else PNLocalizationUI.Bind(top,"project_n:ui.no_character");
        var bottom = new Label(empty ? "Chưa vào" : !peer.Host && peer.Ready ? "Sẵn sàng" : "Đang chờ") { pickingMode = PickingMode.Ignore }; bottom.AddToClassList("pn-lobby-status");
        PNLocalizationUI.Bind(bottom, empty ? "project_n:ui.seat_empty" : !peer.Host && peer.Ready ? "project_n:ui.ready" : "project_n:ui.waiting");
        text.Add(top); text.Add(bottom); row.Add(host); row.Add(text);
        if (empty) { row.AddToClassList("pn-lobby-row-empty"); row.style.opacity = .62f; return row; }
        row.Add(ReadyMark(!peer.Host && peer.Ready));
        return row;
    }
    // The pick made in the menu is told to the host until the room shows it (the host may be slower than the first frames of the lobby).
    private void SendCharacter(PNLobbyInfo info)
    {
        string wanted = PNPlayerProfileService.Current.LastCharacter;
        if (string.IsNullOrEmpty(wanted) || info.Started) return;
        foreach (var peer in info.Peers) if (peer.Local && peer.Character == wanted) return;
        double now = Time.realtimeSinceStartupAsDouble;
        if (now - lastCharacterSend < 1) return;
        lastCharacterSend = now; Driver?.SetCharacter(wanted);
    }
    private void TickToast()
    {
        string message = PNGameFlow.Message;
        if (message != shownMessage) { shownMessage = message; if(noticeSequence!=PNGameFlow.NoticeSequence){messageAt = Time.realtimeSinceStartupAsDouble;noticeSequence=PNGameFlow.NoticeSequence;}toastLabel.text = message ?? ""; }
        bool visible = !string.IsNullOrEmpty(shownMessage) && !owner.PauseOpen && Time.realtimeSinceStartupAsDouble - messageAt < ToastSeconds;
        toast.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        ResetRow();
        foreach (var element in new VisualElement[] { modeToggle, characterToggle, team, action, toast }) element?.RemoveFromHierarchy();
        foreach (var texture in new[] { lobbyCharacterTexture, hallCharacterTexture, modeTexture }) if (texture != null) UnityEngine.Object.Destroy(texture);
        lobbyCharacterTexture = hallCharacterTexture = modeTexture = null;
    }
}
#endif
