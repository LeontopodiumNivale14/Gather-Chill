using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Client.Game;
using GatherChill.Utilities.Utility;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using static GatherChill.Scheduler.Tasks.Task_GatherRoute;

namespace GatherChill.Ui.Tabs_Debug
{
    internal class CordialTesting
    {
        private const string Tag = "Debug: Cordial Test";

        // Simulator state
        private static int _simGp = 400;
        private static int _simMaxGp = 1000;
        private static readonly Dictionary<uint, int> _simCounts = new();

        private static readonly (uint Id, string Name, int GpGain)[] Cordials =
        {
            (12669, "Hi-Cordial", 400),
            (1006141, "HQ Regular Cordial", 350),
            (6141, "NQ Regular Cordial", 300),
            (1016911, "HQ Watered Cordial", 200),
            (16911, "NQ Watered Cordial", 150),
        };

        public static unsafe void Draw()
        {
            var actionManager = ActionManager.Instance();

            ImGui.TextUnformatted("Cordial Simulator");
            ImGui.Separator();

            ImGui.SetNextItemWidth(150);
            ImGui.InputInt("Current GP", ref _simGp);
            ImGui.SetNextItemWidth(150);
            ImGui.InputInt("Max GP", ref _simMaxGp);

            ImGui.SameLine();
            if (ImGui.Button("Use my real GP"))
            {
                _simGp = (int)Utils.GetGp();
                _simMaxGp = (int)Utils.MaxGp();
            }

            ImGui.TextUnformatted($"Threshold: {C.Cordial_Amount:N0} | PreventOvercap: {C.Cordial_PreventOvercap} | Inverse: {C.Cordial_Inverse}");

            // GP is ABOVE the threshold -> no cordial
            var belowThreshold = _simGp <= C.Cordial_Amount;
            if (belowThreshold)
                ImGui.TextColored(new Vector4(0.4f, 1f, 0.4f, 1f), "GP gate: PASS (GP <= threshold)");
            else
                ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), "GP gate: BLOCKED (GP > threshold), nothing would be used");

            ImGui.Spacing();

            var chosenFound = false;
            using (var table = ImRaii.Table("##CordialSim", 8, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
            {
                if (!table.Success)
                    return;

                ImGui.TableSetupColumn("Cordial");
                ImGui.TableSetupColumn("Sim Count");
                ImGui.TableSetupColumn("GP Gain");
                ImGui.TableSetupColumn("GP After");
                ImGui.TableSetupColumn("Sim Verdict");
                ImGui.TableSetupColumn("Live Count");
                ImGui.TableSetupColumn("Live Status");
                ImGui.TableSetupColumn("Use");
                ImGui.TableHeadersRow();

                var ordered = C.Cordial_Inverse ? Enumerable.Reverse(Cordials) : Cordials;

                foreach (var (id, name, gpGain) in ordered)
                {
                    _simCounts.TryAdd(id, 0);

                    var count = _simCounts[id];
                    var gain = (int)gpGain;
                    var verdict = EvaluateCordial(id, gain, count, _simGp, _simMaxGp, C.Cordial_PreventOvercap);

                    ImGui.TableNextRow();

                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"{name} ({id})");

                    ImGui.TableNextColumn();
                    ImGui.SetNextItemWidth(80);
                    if (ImGui.InputInt($"##count{id}", ref count))
                        _simCounts[id] = Math.Max(0, count);

                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(gain.ToString());

                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted((_simGp + gain).ToString());

                    ImGui.TableNextColumn();
                    if (verdict == CordialVerdict.Eligible && belowThreshold && !chosenFound)
                    {
                        chosenFound = true;
                        ImGui.TextColored(new Vector4(0.4f, 1f, 0.4f, 1f), "USE THIS");
                    }
                    else if (verdict == CordialVerdict.Eligible)
                    {
                        ImGui.TextUnformatted(belowThreshold ? "Eligible (an earlier one wins)" : "Eligible (GP gate blocks)");
                    }
                    else
                    {
                        ImGui.TextColored(new Vector4(1f, 0.7f, 0.3f, 1f), verdict.ToString());
                    }

                    var liveCount = GetCordialCount(id);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(liveCount.ToString());

                    var status = actionManager->GetActionStatus(ActionType.Item, id);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(status == 0 ? "Usable" : $"Blocked ({status})");

                    // Bypasses the GP gate and overcap check on purpose, this tests the item-use path itself
                    ImGui.TableNextColumn();
                    var canUse = liveCount > 0 && status == 0;
                    using (ImRaii.Disabled(!canUse))
                    {
                        if (ImGui.Button($"Use##{id}"))
                            TryUseCordial(id, name, Tag);
                    }
                }
            }

            if (!chosenFound)
                ImGui.TextUnformatted("Result: no cordial would be used.");
        }
    }
}