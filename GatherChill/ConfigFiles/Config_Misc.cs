using ChillCore.Gui;
using GatherChill.Enums;
using System;
using System.Collections.Generic;
using System.Text;

namespace GatherChill.ConfigFiles;

public partial class Config : IIceUiConfig
{
    // Ui / Overlay
    public WindowSelection SelectedTab { get; set; } = WindowSelection.ItemViewer;
    public GatherModeSelected SelectedMode { get; set; } = GatherModeSelected.Playlist;
    public bool UseIceTheme { get; set; } = true;
    public bool Compact_Ui { get; set; } = false;
    public bool Compact_Icons { get; set; } = false;
    public bool Animations_Enabled { get; set; } = true; // sliding highlight on the sidebar + tabs fading in
    public bool Animations_Slide { get; set; } = true; // tabs slide in as well
    public bool Overlay_OpenUponRun { get; set; } = true;
    public bool Overlay_CloseUponStop { get; set; } = true;
    public OverlaySize Overlay_Size { get; set; } = OverlaySize.Full; // run overlay: Full / Minimized / Super minimized (one line)
    public bool Playlist_ZoneView { get; set; } = false; // Gather playlist: show the in-order list as collapsible zone sections

    // Side panel docked to the game's gathering window
    public bool GatherPanel_Show { get; set; } = true;
    public bool GatherPanel_Locked { get; set; } = true;
    public bool GatherPanel_LeftSide { get; set; } = false;
    public bool GatherPanel_HideInactive { get; set; } = true; // hide the assist settings while assist isn't helping (off, paused, plugin busy)

    // Safety Settings
    public bool SafetyDelay_Gather { get; set; } = false;
    public int Gather_DelayTimer { get; set; } = 250;

    // Stylist Equip
    public bool StylistEquip { get; set; } = false;
}
