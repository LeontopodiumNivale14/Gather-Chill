using ChillCore.Gui.Settings;
using Dalamud.Interface.ImGuiFileDialog;
using ECommons.GameHelpers;
using GatherChill.ConfigFiles;
using GatherChill.Utilities.Utility;
using System;
using System.Collections.Generic;
using System.Text;
using static FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentFishGuide;

namespace GatherChill.Ui.Settings_Info;

public static partial class SettingsUi
{
    // ---- Character context ----------------------------------------------------

    // null = use the logged-in character. Set this later if you add a character picker.
    private static ulong? _selectedCid;

    // Resolved once at the top of Draw(); character entries read it through CharacterEntry.
    private static Config.CharacterInformation? _character;

    private static void ResolveCharacter()
    {
        var cid = _selectedCid ?? Player.CID;
        _character = C.GetOrCreateCharacterInfo(cid); // swap C for your config instance
    }

    // Same as a normal SettingEntry, but it gets the active character's info. Just shows a greyed out line if nobody is logged in
    private static SettingEntry CharacterEntry(string label, string category, Action<Config.CharacterInformation> draw, string[]? keywords = null)
        => SettingEntry.For(label, category, () => _character, draw, keywords);

    private static List<SettingEntry> BuildRegistry() =>
    [
        // Mount, Fly, and Fan Options
        UseMount,
        OptionalFly,
        MountMinDistance,
        MountDismountDistance,
        FlyMinDistance,
        MountSelection,
        FanSelection,

        // Consumables: Cordials
        Cordial_Use,
        Cordial_MinGp,
        Cordial_Inverse,
        Cordial_Overcap,

        // Consumables: Food
        Food_Usage,
        Food_Kind,
        Food_Quality,
        Food_Refresh,

        // Consumables: Spiritbond Potions
        Potion_Usage,
        Potion_Kind,
        Potion_Quality,
        Potion_Refresh,

        // Consumables: Manuals
        Manual_Usage,
        Manual_Kind,
        Manual_Refresh,

        // Gather Buff Holding
        HoldGP_TimedNodes,
        TimedNodes_HoldTime,
        HoldGP_Crystals,
        Crystal_HoldTime,
        TimedNode_MinGP,
        WaitForGP_Collectables,
        WaitForGP_CollectableAmount,
        WaitForGP_HiddenItem,
        CollectabilityGoal,
        Reduce_IncludeCrystals,

        // Player Options
        SelfRepair,
        DarkMatter,
        RepairAmount,
        Spiritbond_Extract,
        StylistEquip,

        // Misc
        // (all of the theme / sidebar / animation ones come from ChillCore)
        .. IceUiSettings.All(MiscOption),
        Overlay_AutoShow,
        Overlay_AutoClose,
        GatherPanel_Show,
        GatherPanel_Lock,
        SafetyGatherDelay,

        // Character Specific
        Wait_ReturnPoint,
        Post_ReturnPoint,

        // Route Editor
        Startup_LocalFiles,
        Route_SaveLoc,
        Node_SaveLoc,
        Route_UpdateAll,
        LoadExternal,
        Node_Recording,
        Route_PictoColors
    ];

    // Only need to make this once, the search + drawing is all handled by ChillCore
    private static SettingsPanel? _panel;

    private static FileDialogManager fileDialogManager = new FileDialogManager();
    private static bool _TestExport = false;

    // For some joke ideas on what to put in the search bar
    // 67 -> "You're stupid"
    // 69 -> "See, you got class"

    public static void Draw()
    {
        ResolveCharacter();

        (_panel ??= new SettingsPanel(BuildRegistry(), "Settings Ui: Window")).Draw();

        fileDialogManager.Draw();
    }

    private static void DrawItemEffectTooltip(uint itemId)
    {
        if (!ImGui.IsItemHovered())
            return;

        var text = Utils.GetItemEffectText(itemId);
        if (text.Length == 0)
            return;

        ImGui.BeginTooltip();
        ImGui.TextUnformatted(text);
        ImGui.EndTooltip();
    }
}
