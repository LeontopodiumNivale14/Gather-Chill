using GatherChill.Scheduler;
using GatherChill.Scheduler.Tasks;

namespace GatherChill.Ui.Tabs_Debug
{
    internal class ManualGather_Debug
    {
        public static void Draw()
        {
            var passive = C.PassiveAssist;
            if (ImGui.Checkbox("Passive assist", ref passive))
            {
                C.PassiveAssist = passive;
                C.Save();
            }

            ImGui.SameLine();
            ImGui.Text($"Status: {Task_ManualGather.Status}");

            ImGui.SameLine();
            if (ImGui.Button("Clear remembered item"))
            {
                Task_ManualGather.ClearRememberedItem();
            }

            // Same calls the IPC makes, to test pausing without another plugin
            if (ImGui.Button("Pause (debug)"))
                Task_ManualGather.AddBlocker("Debug");
            ImGui.SameLine();
            if (ImGui.Button("Resume (debug)"))
                Task_ManualGather.RemoveBlocker("Debug");
            ImGui.SameLine();
            if (ImGui.Button("Clear all pauses"))
                Task_ManualGather.ClearBlockers();

            ImGui.Separator();
            ImGui.Text("Settings");

            var rememberItem = C.RememberItem;
            if (ImGui.Checkbox("Remember item", ref rememberItem))
            {
                C.RememberItem = rememberItem;
                C.Save();
            }

            var autoHidden = C.AutoHidden;
            if (ImGui.Checkbox("Auto hidden (cast Hidden Finder)", ref autoHidden))
            {
                C.AutoHidden = autoHidden;
                C.SaveDebounced();
            }

            var autoInteract = C.AutoInteract;
            if (ImGui.Checkbox("Auto interact with nodes in reach", ref autoInteract))
            {
                C.AutoInteract = autoInteract;
                C.Save();
            }

            var buffCollectables = C.BuffWithCollectables;
            if (ImGui.Checkbox("Buff with a collectable in the window", ref buffCollectables))
            {
                C.BuffWithCollectables = buffCollectables;
                C.Save();
            }

            var crystalMode = C.CrystalMode;
            if (ImGui.Checkbox("Crystal mode", ref crystalMode))
            {
                C.CrystalMode = crystalMode;
                C.Save();
            }

            ImGui.Separator();
            ImGui.Text("State");

            foreach (var (label, value) in Task_ManualGather.DebugRows())
                ImGui.Text($"{label}: {value}");
        }
    }
}