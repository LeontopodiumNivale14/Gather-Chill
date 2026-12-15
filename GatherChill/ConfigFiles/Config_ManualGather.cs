using GatherChill.Enums;

namespace GatherChill.ConfigFiles;

public partial class Config
{
    /// <summary>Assist mode runs by itself whenever you're on MIN/BTN and the plugin isn't busy. Off = never touches your gathering.</summary>
    public bool PassiveAssist { get; set; } = true;
    public bool RememberItem { get; set; } = true;
    public bool AutoHidden { get; set; } = false;
    public bool CrystalMode { get; set; } = false;

    /// <summary>Off: no buffs on a node whose window shows a collectable (yield buffs would be wasted if you switch to it).</summary>
    public bool BuffWithCollectables { get; set; } = false;

    /// <summary>Passive assist opens a node for your current job as soon as you're in reach of it.</summary>
    public bool AutoInteract { get; set; } = false;

    /// <summary>Auto = planner + buff rules. Custom = cast exactly what User_CustomProfile has checked. Assist mode only, routes always use Auto.</summary>
    public AssistBuffMode AssistBuffMode { get; set; } = Enums.AssistBuffMode.Auto;
}
