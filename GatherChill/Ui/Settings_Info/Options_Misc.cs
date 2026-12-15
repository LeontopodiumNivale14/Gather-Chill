using Dalamud.Interface.Utility;
using ECommons.Logging;
using GatherChill.Ui.RouteWindowTabs;

namespace GatherChill.Ui.Settings_Info;

public static partial class SettingsUi
{
    private static readonly string MiscOption = "Misc Options";
    private static SettingEntry ColorTheme = new()
    {
        Label = "Use Custom Theme",
        Category = MiscOption,
        Keywords = new[] { "Theme", "Color", "Ice Theme" },
        Draw = () =>
        {
            var v = C.UseIceTheme;
            if (ImGui.Checkbox("Use Ice Theme", ref v))
            {
                C.UseIceTheme = v;
                C.Save();
            }
        }
    };

    private static SettingEntry CompactOverlay = new()
    {
        Label = "Compact Sidebar",
        Category = MiscOption,
        Keywords = new[] { "Main Window", "Main", "Window", "Compact" },
        Draw = () =>
        {
            var v = C.Compact_Ui;
            if (ImGui.Checkbox("Compact Tabs on Sidebar", ref v))
            {
                C.Compact_Ui = v;
                C.Save();
            }
        }
    };

    private static SettingEntry CompactSidebar = new()
    {
        Label = "Icon-Only Sidebar",
        Category = MiscOption,
        Keywords = new[] { "Main Window", "Main", "Window", "Compact", "Sidebar", "Icons" },
        Draw = () =>
        {
            var v = C.Compact_Icons;
            if (ImGui.Checkbox("Icon-only sidebar (names shown on hover)", ref v))
            {
                C.Compact_Icons = v;
                C.Save();
            }
        }
    };

    private static SettingEntry Overlay_AutoShow = new()
    {
        Label = "Open Overlay upon start",
        Category = MiscOption,
        Keywords = new[] { "Overlay", "Auto Open", "Start" },
        Draw = () =>
        {
            var v = C.Overlay_OpenUponRun;
            if (ImGui.Checkbox("Open overlay when running", ref v))
            {
                C.Overlay_OpenUponRun = v;
                C.Save();
            }
        }
    };

    private static SettingEntry Overlay_AutoClose = new()
    {
        Label = "Close Overlay upon idle",
        Category = MiscOption,
        Keywords = new[] { "Overlay", "Auto Open", "Start" },
        Draw = () =>
        {
            var v = C.Overlay_CloseUponStop;
            if (ImGui.Checkbox("Close overlay when not running", ref v))
            {
                C.Overlay_CloseUponStop = v;
                C.Save();
            }
        }
    };

    private static SettingEntry GatherPanel_Show = new()
    {
        Label = "Gathering Window Panel",
        Category = MiscOption,
        Keywords = new[] { "Panel", "Side", "Dock", "Gathering Window", "Addon", "Collectable", "Overlay" },
        Draw = () =>
        {
            var v = C.GatherPanel_Show;
            if (ImGui.Checkbox("Show settings panel beside the gathering window", ref v))
            {
                C.GatherPanel_Show = v;
                C.Save();
            }
        }
    };

    private static SettingEntry GatherPanel_Lock = new()
    {
        Label = "Lock Gathering Window Panel",
        Category = MiscOption,
        Keywords = new[] { "Panel", "Side", "Dock", "Lock", "Snap", "Left", "Right", "Hide", "Assist" },
        Draw = () =>
        {
            using (Dalamud.Interface.Utility.Raii.ImRaii.Disabled(!C.GatherPanel_Show))
            {
                var v = C.GatherPanel_Locked;
                if (ImGui.Checkbox("Snap the panel to the gathering window", ref v))
                {
                    C.GatherPanel_Locked = v;
                    C.Save();
                }

                ImGui.SameLine();
                var left = C.GatherPanel_LeftSide;
                if (ImGui.Checkbox("Left side", ref left))
                {
                    C.GatherPanel_LeftSide = left;
                    C.Save();
                }

                var hide = C.GatherPanel_HideInactive;
                if (ImGui.Checkbox("Hide assist settings while assist isn't active", ref hide))
                {
                    C.GatherPanel_HideInactive = hide;
                    C.Save();
                }
                ImGuiEx.HelpMarker("When Passive Assist is off, paused, or Gather & Chill is running something else, the panel only shows its header, the Passive Assist switch (when off) and the collectable target.");
            }
        }
    };

    private static SettingEntry SafetyGatherDelay = new()
    {
        Label = "Safety Delay [Gather]",
        Category = MiscOption,
        Keywords = new[] { "Safety", "Delay", "Gathering" },
        Draw = () =>
        {
            var v = C.SafetyDelay_Gather;
            if (ImGui.Checkbox("Add a delay between gathering attempts", ref v))
            {
                C.SafetyDelay_Gather = v;
                C.Save();
            }

            if (v)
            {
                var d = C.Gather_DelayTimer;
                ImGui.SetNextItemWidth(150 * ImGuiHelpers.GlobalScale);
                if (ImGui.SliderInt("Gathering delay", ref d, 250, 2500))
                {
                    C.Gather_DelayTimer = d;
                    C.SaveDebounced();
                }
            }
        }
    };
}
