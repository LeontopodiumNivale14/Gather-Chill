using GatherChill.Scheduler;
using GatherChill.Scheduler.Tasks;
using GatherChill.Utilities.Traveling;
using GatherChill.Utilities.Utility;
using System;
using System.Collections.Generic;
using System.Text;

namespace GatherChill.Ui.Tabs_Debug;

internal class TaskInfo
{
    public static void Draw()
    {
        ImGui.Text($"Running task: {P.taskManager.NumQueuedTasks != 0} | Amount of queue'd task: {P.taskManager.NumQueuedTasks}");
        string currentTask = P.taskManager.CurrentTask?.Name ?? "";
        ImGui.Text($"Current task running: {currentTask}");
        ImGui.Text($"Current State: {Gather_Helper.State}");
        ImGui.Text($"ItemId set: {Gather_Helper.GatherRoute.itemId}");
        ImGui.Text($"Current Route: {Gather_Helper.GatherRoute.routeId}");
        ImGui.Text($"Task Count: {P.taskManager.Tasks.Count}");
        ImGui.Text($"Current Free Slot Count: {Utils.GetFreeSlotCount()}");
        if (ImGui.Button("Abort Task"))
        {
            P.taskManager.Abort();
            P.navTask.Abort();
            TravelUtil.StopMoving();
        }

        ImGui.Separator();

        var timedList = string.Join(", ", Gather_Helper.GatheredTimedRoutes);
        ImGui.Text($"Current timed banned: {timedList}");
        if (ImGui.Button("Queue Return Test"))
        {
            P.taskManager.Enqueue(() => Task_Return.Lifestream_FinishedList(), "Lifestream Test");
        }
        if (ImGui.Button("Test Spiritbond Extraction"))
        {
            P.taskManager.Enqueue(() => Task_Spiritbond.Enqueue(), "Extracting Spiritbond");
        }
    }
}
