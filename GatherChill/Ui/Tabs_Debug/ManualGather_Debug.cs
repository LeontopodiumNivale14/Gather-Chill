using GatherChill.Scheduler;
using GatherChill.Scheduler.Tasks;

namespace GatherChill.Ui.Tabs_Debug
{
    internal class ManualGather_Debug
    {
        public static void Draw()
        {
            if (ImGui.Button("Queue Manual Gathering"))
            {
                Task_ManualGather.Enqueue();
            }

            ImGui.SameLine();
            if (ImGui.Button("Stop Manual Gather"))
            {
                SchedulerMain.DisablePlugin();
            }

            ImGui.SameLine();
            if (ImGui.Button("Clear remembered item"))
            {
                Task_ManualGather.ClearRememberedItem();
            }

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

            var preBuff = C.PreBuff;
            if (ImGui.Checkbox("Pre-buff on lowest values", ref preBuff))
            {
                C.PreBuff = preBuff;
                C.Save();
            }

            var crystalMode = C.CrystalMode;
            if (ImGui.Checkbox("Crystal mode", ref crystalMode))
            {
                C.CrystalMode = crystalMode;
                C.Save();
            }

            var buffWithCollectable = C.BuffWithCollectables;
            if (ImGui.Checkbox("Pre-buff even with collectables in the window", ref buffWithCollectable))
            {
                C.BuffWithCollectables = buffWithCollectable;
                C.SaveDebounced();
            }
            ImGui.SameLine();
            ImGui.Text("(hold Shift while clicking the node to flip this for that node)");

            if (ImGui.Button("Buff collectable nodes: this node only"))
            {
                C.BuffCollectablesOnce = true;
                C.Save();
            }

            if (C.BuffCollectablesOnce)
            {
                ImGui.SameLine();
                ImGui.Text("armed, clears when the node ends");
            }

            ImGui.Separator();
            ImGui.Text("State");

            foreach (var (label, value) in Task_ManualGather.DebugRows())
                ImGui.Text($"{label}: {value}");
        }
    }
}