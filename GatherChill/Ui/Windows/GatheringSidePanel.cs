using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Component.GUI;
using GatherChill.Enums;
using GatherChill.Gui;
using GatherChill.Scheduler;
using GatherChill.Scheduler.Tasks;

namespace GatherChill.Ui.Windows;

/// <summary>
/// Small settings panel that sits beside the game's gathering window (Gathering / GatheringMasterpiece),
/// the same way Artisan docks its craft menu beside RecipeNote:<br></br>
/// - plain ImGui window, always "open", but DrawConditions only lets it draw while the addon is visible<br></br>
/// - every frame (PreDraw) read the addon's screen position + size off its root node and move the window there<br></br>
/// No KTK, no native nodes: we never touch the addon, we only read where it is.
/// </summary>
internal unsafe class GatheringSidePanel : Window
{
    // Fixed width so the window never "breathes" as text changes. Height follows the content.
    private const float PanelWidth = 260f;
    // Gap between the game window and ours (screen pixels)
    private const float Gap = 6f;

    // Gathering = normal nodes, GatheringMasterpiece = the collectable window
    private static readonly string[] AnchorAddons = ["GatheringMasterpiece", "Gathering"];

    // What we docked to this frame. Filled in DrawConditions, used by PreDraw/Draw.
    private string _anchorName = string.Empty;
    private Vector2 _anchorPos;
    private Vector2 _anchorSize;

    // Our own size from last frame, needed to dock on the left side
    private Vector2 _lastSize;

    public GatheringSidePanel() : base("Gather & Chill: Gathering Panel###GatherChillGatheringPanel",
        ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoScrollbar
        | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNavFocus)
    {
        // Always "open"; DrawConditions decides whether it actually shows
        IsOpen = true;
        ShowCloseButton = false;
        RespectCloseHotkey = false; // Esc shouldn't kill it, the game window owns that
        DisableWindowSounds = true;
        AllowPinning = false;
        AllowClickthrough = false;

        // Dalamud scales these by the global font scale for us
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(PanelWidth, 0f),
            MaximumSize = new Vector2(PanelWidth, 800f),
        };

        P.windowSystem.AddWindow(this);
    }

    #region Docking

    /// <summary>
    /// Finds the first visible gathering addon and records where it is on screen.
    /// </summary>
    private bool TryFindAnchor()
    {
        foreach (var name in AnchorAddons)
        {
            if (!TryGetAddonByName<AtkUnitBase>(name, out var addon))
                continue;
            if (!addon->IsVisible || addon->RootNode == null)
                continue;

            var root = addon->RootNode;
            // Root node X/Y are screen coords; Width/Height are unscaled, so apply the addon's scale
            _anchorPos = new Vector2(addon->X, addon->Y);
            _anchorSize = new Vector2(root->Width * root->ScaleX, root->Height * root->ScaleY);
            _anchorName = name;
            return true;
        }

        _anchorName = string.Empty;
        return false;
    }

    public override bool DrawConditions()
    {
        if (!IsReady || !C.GatherPanel_Show)
            return false;

        return TryFindAnchor();
    }

    public override void PreDraw()
    {
        // Locked = snapped to the game window every frame and can't be dragged.
        // Unlocked = placed beside it the first time, then wherever you drag it (ImGui remembers).
        ForceMainWindow = C.GatherPanel_Locked;

        if (C.GatherPanel_Locked)
        {
            Flags |= ImGuiWindowFlags.NoMove;
            PositionCondition = ImGuiCond.Always;
        }
        else
        {
            Flags &= ~ImGuiWindowFlags.NoMove;
            PositionCondition = ImGuiCond.FirstUseEver;
        }

        Position = GetDockedPosition();
    }

    public override void Draw()
    {
        DrawHeader();
        ImGui.Separator();

        DrawAssistControls();
        DrawGeneralGroup();
        DrawBuffGroup();

        if (_anchorName == "GatheringMasterpiece")
            DrawCollectableGroup();

        _lastSize = ImGui.GetWindowSize();
    }

    private Vector2 GetDockedPosition()
    {
        var viewport = ImGui.GetMainViewport().Size;
        var ourWidth = _lastSize.X > 0 ? _lastSize.X : PanelWidth * ImGuiHelpers.GlobalScale;

        var right = new Vector2(_anchorPos.X + _anchorSize.X + Gap, _anchorPos.Y);
        var left = new Vector2(_anchorPos.X - ourWidth - Gap, _anchorPos.Y);

        // Use the side the user picked, but flip if it would run off the screen
        var useLeft = C.GatherPanel_LeftSide;
        if (!useLeft && right.X + ourWidth > viewport.X)
            useLeft = true;
        else if (useLeft && left.X < 0)
            useLeft = false;

        var pos = useLeft ? left : right;

        // Keep the bottom on screen too
        if (_lastSize.Y > 0 && pos.Y + _lastSize.Y > viewport.Y)
            pos.Y = MathF.Max(0, viewport.Y - _lastSize.Y);

        return pos;
    }

    #endregion

    #region Header

    private static void DrawHeader()
    {
        ImGui_Ice.StatusDot();
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.Text("Gather & Chill");

        // Right-aligned: [side] [lock] [main window]
        var size = ImGui.GetFrameHeight();
        var buttonsWidth = size * 3 + ImGui.GetStyle().ItemSpacing.X * 2;
        ImGui.SameLine(ImGui.GetContentRegionMax().X - buttonsWidth);

        var sideIcon = C.GatherPanel_LeftSide ? FontAwesomeIcon.ArrowRight : FontAwesomeIcon.ArrowLeft;
        if (HeaderButton(sideIcon, "side", C.GatherPanel_LeftSide ? "Dock on the right" : "Dock on the left"))
        {
            C.GatherPanel_LeftSide = !C.GatherPanel_LeftSide;
            C.Save();
        }

        ImGui.SameLine();
        var lockIcon = C.GatherPanel_Locked ? FontAwesomeIcon.Lock : FontAwesomeIcon.LockOpen;
        if (HeaderButton(lockIcon, "lock", C.GatherPanel_Locked ? "Locked to the gathering window (click to drag freely)" : "Free to drag (click to snap back to the gathering window)"))
        {
            C.GatherPanel_Locked = !C.GatherPanel_Locked;
            C.Save();
        }

        ImGui.SameLine();
        if (HeaderButton(FontAwesomeIcon.Cog, "main", "Open Gather & Chill"))
        {
            P.mainWindow.IsOpen = true;
            P.mainWindow.BringToFront();
        }
    }

    private static bool HeaderButton(FontAwesomeIcon icon, string id, string tooltip)
    {
        bool clicked;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            clicked = ImGui.Button($"{icon.ToIconString()}##panel_{id}", new Vector2(ImGui.GetFrameHeight()));

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip);

        return clicked;
    }

    #endregion

    #region Sections

    private static void DrawAssistControls()
    {
        var state = Gather_Helper.State;

        if (state == IceState.Idle)
        {
            if (ImGuiEx.IconButtonWithText(FontAwesomeIcon.Play, "Start Assist Mode"))
                Gather_Helper.State = IceState.ManualGather;
        }
        else
        {
            if (ImGuiEx.IconButtonWithText(FontAwesomeIcon.Square, "Stop"))
                SchedulerMain.DisablePlugin();
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(state == IceState.ManualGather ? "Assisting" : "Running");
        }

        // Item the assist mode is locked to / remembers
        var (itemId, isRemembered) = Task_ManualGather.DisplayedItem();
        if (itemId != 0 && Sheet_ItemInfo.TryGetValue(itemId, out var item))
        {
            ImGui_Ice.ImageButton(item.IconId, $"panel_item_{itemId}");
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(isRemembered ? "Remembered:" : "Locked:");
            ImGui.SameLine();
            ImGui.Text(item.Name);
            if (isRemembered)
            {
                ImGui.SameLine();
                if (ImGuiEx.IconButton(FontAwesomeIcon.Times, "##panel_clear_item"))
                    Task_ManualGather.ClearRememberedItem();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Clear the remembered item");
            }
        }

        ImGui.Spacing();
    }

    private static void DrawGeneralGroup()
    {
        Theme_Colors.HeaderText("General");
        var row = new ChipRow();
        row.Chip("Remember Item", C.RememberItem, v => C.RememberItem = v, "Remember the last item you gathered.");
        row.Chip("Auto Hidden", C.AutoHidden, v => C.AutoHidden = v, "Automatically handle hidden nodes.");
        row.Chip("Crystal Mode", C.CrystalMode, v => C.CrystalMode = v, "Gather crystals instead of regular items.");
        ImGui.Spacing();
    }

    private static void DrawBuffGroup()
    {
        Theme_Colors.HeaderText("Buffs");
        var row = new ChipRow();
        row.Chip("Pre-Buff", C.PreBuff, v => C.PreBuff = v, "Apply buffs before starting to gather.");
        row.Chip("Buff Collectables", C.BuffWithCollectables, v => C.BuffWithCollectables = v, "Also apply buffs while gathering collectables.");
        using (ImRaii.Disabled(!C.BuffWithCollectables))
            row.Chip("Only Once", C.BuffCollectablesOnce, v => C.BuffCollectablesOnce = v, "Only buff once for collectables instead of every time.");
        ImGui.Spacing();
    }

    private static void DrawCollectableGroup()
    {
        Theme_Colors.HeaderText("Collectables");

        var names = Enum.GetNames<CollectableTarget>();
        var current = (int)C.Collectable_Target;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.Combo("##panel_collect_target", ref current, names, names.Length))
        {
            C.Collectable_Target = (CollectableTarget)current;
            C.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Collectability breakpoint to aim for");
    }

    #endregion

    /// <summary>
    /// Toggle chips that wrap to the next line when the panel runs out of width
    /// (the main window's version puts them all on one line, which doesn't fit here).
    /// </summary>
    private struct ChipRow
    {
        private bool _any;

        public void Chip(string label, bool current, Action<bool> set, string tooltip)
        {
            if (_any)
            {
                // Same width math as ImGui_Ice.ToggleChip (text + 12px padding each side)
                var chipWidth = ImGui.CalcTextSize(label).X + 24f * ImGuiHelpers.GlobalScale;
                var spacing = ImGui.GetStyle().ItemSpacing.X;
                var lineEnd = ImGui.GetItemRectMax().X + spacing + chipWidth;
                var windowRight = ImGui.GetWindowPos().X + ImGui.GetContentRegionMax().X;
                if (lineEnd <= windowRight)
                    ImGui.SameLine();
            }
            _any = true;

            var value = current;
            if (!ImGui_Ice.ToggleChip(label, ref value, tooltip))
                return;

            set(value);
            C.Save();
        }
    }
}
