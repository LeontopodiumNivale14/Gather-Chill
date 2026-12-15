using Dalamud.Interface.Utility.Raii;
using GatherChill.Enums;
using GatherChill.Gui;
using GatherChill.Scheduler;
using GatherChill.Scheduler.Tasks;
using GatherChill.Ui.Tabs_MainWindow;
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

            // Passive now: no start button, just the on/off setting and what it's doing right now
            ConfigChip("Passive Assist", C.PassiveAssist, v => C.PassiveAssist = v,
                "On: assist runs by itself whenever you're on Miner/Botanist and Gather & Chill isn't busy with something else.\nOff: it never touches your gathering.");
            ImGui.SameLine();
            DrawAssistStatus();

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

    private static void DrawAssistStatus()
    {
        var (text, tooltip) = Task_ManualGather.StatusLabel();
        var color = Task_ManualGather.Status switch
        {
            Task_ManualGather.AssistStatus.Assisting => new Vector4(0.35f, 0.85f, 0.45f, 1f),
            Task_ManualGather.AssistStatus.Busy or Task_ManualGather.AssistStatus.Blocked => new Vector4(0.95f, 0.80f, 0.30f, 1f),
            _ => ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled],
        };

        ImGui_Ice.StatusDot(color: color);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(text);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip);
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
        ConfigChip("Crystal Mode", C.CrystalMode, v => C.CrystalMode = v,
            "Gather crystals instead of regular items.");
        ImGui.SameLine();
        ConfigChip("Auto Interact", C.AutoInteract, v => C.AutoInteract = v,
            "Open a node for your current job as soon as you're in reach of it.");
    }

    private static void DrawBuffChips()
    {
        ConfigChip("Custom Buffs", C.AssistBuffMode == AssistBuffMode.Custom,
            v => C.AssistBuffMode = v ? AssistBuffMode.Custom : AssistBuffMode.Auto,
            "On: assist mode casts exactly the buffs checked in the Custom profile (Buffs tab > Custom). Off: full auto, the planner and your buff rules decide.");
        ImGui.SameLine();
        ConfigChip("Buff With Collectables", C.BuffWithCollectables, v => C.BuffWithCollectables = v,
            "Off: no buffs on a node whose window shows a collectable.\nOn: buff the item you pick even when a collectable is in the window.");


        // Icon toggles: Auto Hidden always, plus the Custom list's buffs while Custom Buffs is on
        GatherBuffs_Tab.DrawBuffIconRow();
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