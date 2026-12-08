using Dalamud.Interface.Utility.Raii;
using GatherChill.Enums;
using GatherChill.Gui;
using GatherChill.Scheduler;
using GatherChill.Scheduler.Tasks;
using System;
using System.Collections.Generic;
using System.Text;

namespace GatherChill.Ui.Tabs_MainWindow.GatheringMode;

internal partial class GatheringMode_Ui
{
    private static float _autoBuffWindow = 100;
    private static float _itemGroupHeight = 60;
    private static float _generalGroupHeight = 60;
    private static float _buffGroupHeight = 60;

    private static void AssistMode_Window(float width)
    {
        using (var child_Buttons = ImRaii.Child("Assist Mode: Buttons", new(width, _autoBuffWindow), true))
        {
            if (!child_Buttons.Success)
                return;

            if (ImGuiEx.IconButtonWithText(FontAwesomeIcon.Play, "Start Assist Mode", Gather_Helper.State == IceState.Idle))
            {
                Gather_Helper.State = IceState.ManualGather;
            }
            ImGui.SameLine();
            if (ImGuiEx.IconButtonWithText(FontAwesomeIcon.Square, "Stop", Gather_Helper.State != IceState.Idle))
            {
                SchedulerMain.DisablePlugin();
            }
            _autoBuffWindow = ImGui.GetCursorPosY() + ImGui.GetStyle().WindowPadding.Y;
        }

        // Layout-only holder: no border, no background. The cards inside are the visible boxes.
        using var settingsBg = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
        using (var autoBuffSettings = ImRaii.Child("Assist Mode: Settings", ImGui.GetContentRegionAvail(), false))
        {
            if (!autoBuffSettings.Success)
                return;

            var groupWidth = ImGui.GetContentRegionAvail().X;
            ImGui_Ice.SettingsGroup("Item", groupWidth, ref _itemGroupHeight, DrawItemInfo);
            ImGui_Ice.SettingsGroup("General", groupWidth, ref _generalGroupHeight, DrawGeneralChips);
            ImGui_Ice.SettingsGroup("Buffs", groupWidth, ref _buffGroupHeight, DrawBuffChips);
        }
    }

    private static void DrawItemInfo()
    {
        var (itemId, isRemembered) = Task_ManualGather.DisplayedItem();
        if (itemId == 0)
        {
            ImGui.TextDisabled("No item yet. Pick one in the gathering window.");
            return;
        }

        if (Sheet_ItemInfo.TryGetValue(itemId, out var iteminfo))
        {
            var label = isRemembered ? "Remembered:" : "Locked:";
            ImGui_Ice.ImageButtonWithText(iteminfo.IconId, $"{label} {iteminfo.Name}", iteminfo.Name);
            if (isRemembered)
            {
                ImGui.SameLine();
                if (ImGuiEx.IconButton(FontAwesomeIcon.Times, "Clear"))
                {
                    Task_ManualGather.ClearRememberedItem();
                }
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip("Clear the remembered item");
                }
            }
        }
    }

    private static void DrawGeneralChips()
    {
        ConfigChip("Remember Item", C.RememberItem, v => C.RememberItem = v,
            "Remember the last item you gathered.");
        ImGui.SameLine();
        ConfigChip("Auto Hidden", C.AutoHidden, v => C.AutoHidden = v,
            "Automatically handle hidden nodes.");
        ImGui.SameLine();
        ConfigChip("Crystal Mode", C.CrystalMode, v => C.CrystalMode = v,
            "Gather crystals instead of regular items.");
    }

    private static void DrawBuffChips()
    {
        ConfigChip("Pre-Buff", C.PreBuff, v => C.PreBuff = v,
            "Apply buffs before starting to gather.");
        ImGui.SameLine();
        ConfigChip("Buff With Collectables", C.BuffWithCollectables, v => C.BuffWithCollectables = v,
            "Also apply buffs while gathering collectables.");
        ImGui.SameLine();

        // Only meaningful when the parent option is on
        using (ImRaii.Disabled(!C.BuffWithCollectables))
        {
            ConfigChip("Only Once", C.BuffCollectablesOnce, v => C.BuffCollectablesOnce = v,
                "Only buff once for collectables instead of every time.");
        }
    }

    // Config props can't be passed by ref, so copy to a local and write back on change
    private static void ConfigChip(string label, bool current, Action<bool> set, string tooltip)
    {
        var value = current;
        if (!ImGui_Ice.ToggleChip(label, ref value, tooltip))
            return;

        set(value);
        C.Save();
    }
}