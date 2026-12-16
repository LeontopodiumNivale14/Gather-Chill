using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Component.GUI;
using GatherChill.Enums;
using GatherChill.Gui;
using GatherChill.Scheduler;
using GatherChill.Scheduler.Tasks;
using GatherChill.Ui.Tabs_MainWindow;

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

    // Ice theme pushed in PreDraw (so WindowBg applies) and popped in PostDraw
    private IDisposable? _theme;
    private IDisposable? _windowChrome;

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
            // Wider than PanelWidth only when the settings grid needs it (bigger font scale), so labels never clip
            MaximumSize = new Vector2(PanelWidth * 1.6f, 800f),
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

        _windowChrome = Theme_Colors.PushIceWindowChrome();
        _theme = Theme_Colors.PushIceTheme();
    }

    public override void PostDraw()
    {
        _theme?.Dispose();
        _theme = null;
        _windowChrome?.Dispose();
        _windowChrome = null;
    }

    public override void Draw()
    {
        // Compact layout: header (status + start/stop + window buttons), item, settings as a checkbox grid, buff icons.
        DrawHeader();

        // Assist not helping right now (off, paused, a route is running): skip its settings, keep the panel small.
        // When it's simply off, keep the switch so it can be turned back on from here.
        if (C.GatherPanel_HideInactive && Task_ManualGather.Status != Task_ManualGather.AssistStatus.Assisting)
        {
            if (!C.PassiveAssist)
            {
                DrawSeparator();
                Check("Passive Assist", C.PassiveAssist, v => C.PassiveAssist = v, PassiveTooltip);
            }
        }
        else
        {
            DrawItemRow();
            DrawSeparator();
            DrawSettingsGrid();
            DrawSeparator();
            DrawBuffSection();
        }

        if (_anchorName == "GatheringMasterpiece")
            DrawCollectableTarget();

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
        var running = Gather_Helper.State != IceState.Idle;
        var (statusText, statusTooltip) = Task_ManualGather.StatusLabel();

        // Green = assisting, yellow = paused (the plugin is running something else), grey = off / not on a gatherer
        var dotColor = Task_ManualGather.Status switch
        {
            Task_ManualGather.AssistStatus.Assisting => new Vector4(0.35f, 0.85f, 0.45f, 1f),
            Task_ManualGather.AssistStatus.Busy or Task_ManualGather.AssistStatus.Blocked => new Vector4(0.95f, 0.80f, 0.30f, 1f),
            _ => ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled],
        };
        ImGui_Ice.StatusDot(color: dotColor);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(statusTooltip);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Gather & Chill");
        ImGui.SameLine();
        ImGui.TextDisabled(statusText);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(statusTooltip);

        // Right-aligned: [stop, only while a route/run is going] [side] [lock] [main window]
        // Never closer than a gap after the status text: if there isn't room the window grows (AlwaysAutoResize) instead of overlapping.
        var size = ImGui.GetFrameHeight();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var buttonCount = running ? 4 : 3;
        var buttonsWidth = size * buttonCount + spacing * (buttonCount - 1);
        var textEnd = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + spacing * 2;
        ImGui.SameLine(MathF.Max(textEnd, ImGui.GetContentRegionMax().X - buttonsWidth));

        if (running)
        {
            if (HeaderButton(FontAwesomeIcon.Stop, "stop", "Stop the current run"))
                SchedulerMain.DisablePlugin();
            ImGui.SameLine();
        }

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

    // Item assist mode is locked to / remembers. Nothing at all when there's no item, to keep the panel short.
    private static void DrawItemRow()
    {
        var (itemId, isRemembered) = Task_ManualGather.DisplayedItem();
        if (itemId == 0 || !Sheet_ItemInfo.TryGetValue(itemId, out var item))
            return;

        ImGui_Ice.ImageButton(item.IconId, $"panel_item_{itemId}");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(isRemembered ? "Remembered item" : "Locked item");
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(item.Name);

        if (isRemembered)
        {
            // Pin the clear button to the right edge
            ImGui.SameLine(ImGui.GetContentRegionMax().X - ImGui.GetFrameHeight());
            if (ImGuiEx.IconButton(FontAwesomeIcon.Times, "##panel_clear_item"))
                Task_ManualGather.ClearRememberedItem();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Clear the remembered item");
        }
    }

    // A thin themed rule instead of the full-strength ImGui separator
    private static void DrawSeparator()
    {
        ImGui.Spacing();
        var color = C.UseIceTheme ? new Vector4(0.3f, 0.5f, 0.7f, 0.6f) : ImGui.GetStyle().Colors[(int)ImGuiCol.Separator];
        using (ImRaii.PushColor(ImGuiCol.Separator, color))
            ImGui.Separator();
        ImGui.Spacing();
    }

    /// <summary>The assist mode on/off settings as checkboxes, two per row so the panel stays short.</summary>
    private static void DrawSettingsGrid()
    {
        using var table = ImRaii.Table("##panel_settings", 2, ImGuiTableFlags.SizingFixedFit);
        if (!table.Success)
            return;

        ImGui.TableNextColumn();
        Check("Passive Assist", C.PassiveAssist, v => C.PassiveAssist = v, PassiveTooltip);
        ImGui.TableNextColumn();
        Check("Remember Item", C.RememberItem, v => C.RememberItem = v, "Remember the last item you gathered.");

        ImGui.TableNextColumn();
        Check("Crystal Mode", C.CrystalMode, v => C.CrystalMode = v, "Gather crystals instead of regular items.");
        ImGui.TableNextColumn();
        Check("Auto Interact", C.AutoInteract, v => C.AutoInteract = v,
            "Open a node for your current job as soon as you're in reach of it.");

        ImGui.TableNextColumn();
        Check("Buff Collectables", C.BuffWithCollectables, v => C.BuffWithCollectables = v,
            "Off: no buffs on a node whose window shows a collectable.\nOn: buff the item you pick even when a collectable is in the window.");
    }

    private const string PassiveTooltip =
        "On: assist runs by itself whenever you're on Miner/Botanist and Gather & Chill isn't busy with something else.\nOff: it never touches your gathering.";

    // Config props can't be passed by ref, so copy to a local and write back on change
    private static void Check(string label, bool current, Action<bool> set, string tooltip)
    {
        var value = current;
        if (ImGui.Checkbox($"{label}##panel", ref value))
        {
            set(value);
            C.Save();
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(tooltip);
    }

    /// <summary>Custom Buffs switch with Auto Hidden right beside it, then the Custom buff icons (one column per kind) while Custom is on.</summary>
    private static void DrawBuffSection()
    {
        Check("Custom Buffs", C.AssistBuffMode == AssistBuffMode.Custom,
            v => C.AssistBuffMode = v ? AssistBuffMode.Custom : AssistBuffMode.Auto,
            "On: cast exactly the buffs lit below (Buffs tab > Custom for max casts / min integrity).\nOff: full auto, the planner and your buff rules decide.");

        // Auto Hidden sits right after the label, on the same line
        ImGui.SameLine();
        GatherBuffs_Tab.DrawHiddenToggle();

        GatherBuffs_Tab.DrawCustomBuffIcons();
    }

    private static void DrawCollectableTarget()
    {
        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui_Ice.IconWithTooltip(FontAwesomeIcon.Bullseye, "Collectability breakpoint to aim for", sameLine: false);
        ImGui.SameLine();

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
}
