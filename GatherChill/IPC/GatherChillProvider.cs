using ECommons.ExcelServices;
using ECommons.EzIpcManager;
using GatherChill.Enums;
using GatherChill.Scheduler;
using GatherChill.Scheduler.Tasks;
using GatherChill.Utilities.GatheringHelpers.GatherListUtils;
using System.Collections.Generic;

namespace GatherChill.IPC;

/// <summary>
/// IPC that other plugins can call".
/// Bump <see cref="Version"/> whenever I update/add a new one for version protection
/// If anyone bothers with it.
/// </summary>
public class GatherChillProvider
{
    private const int Version = 7;

    public GatherChillProvider() => EzIPC.Init(this, "GatherChill");

    #region Info

    [EzIPC]
    public int ApiVersion() => Version;

    /// <summary>
    /// True while Gather n Chill is gathering, or a job is still settling.
    /// </summary>
    [EzIPC]
    public bool IsBusy() => Gather_Helper.State != IceState.Idle || GatherJobs.HasUnsettledJob;

    /// <summary>
    /// True if Gather n Chill has a route for the item, so callers only send what it can gather.
    /// </summary>
    [EzIPC]
    public bool CanGather(uint itemId) => GatherList_Util.CanGather(itemId);

    /// <summary>
    /// Items the current run (gather list or job) still needs, and how many. Empty while idle.
    /// </summary>
    [EzIPC]
    public (uint ItemId, int Remaining)[] GetProgress()
        => Gather_Helper.ItemProgress.Where(x => !x.IsComplete).Select(x => (x.ItemId, x.Remaining)).ToArray();

    /// <summary>
    /// Routes Gather n Chill would use for an item, with the next <paramref name="windows"/> uptimes (UTC) of the
    /// timed ones. Regular routes are always up, so they come back as DateTime.MinValue to MaxValue.
    /// </summary>
    [EzIPC]
    public (uint RouteId, bool Timed, uint TerritoryId, Vector3 Position, DateTime OpensAt, DateTime ClosesAt)[] GetRouteWindows(uint itemId, int windows)
        => Gather_Helper.RouteWindows(itemId, windows).ToArray();

    /// <summary>
    /// State is the scheduler state (0 idle, 1 start, 2 teleport, 3 gather, 4 manual gather). WaitingUntil is when the
    /// next timed node opens while it waits for one, WindowClosesAt when the timed route it's going for closes (UTC).
    /// Both are DateTime.MinValue otherwise.
    /// </summary>
    [EzIPC]
    public (int State, uint ItemId, uint RouteId, bool AtNode, DateTime WaitingUntil, DateTime WindowClosesAt) GetStatus()
        => Gather_Helper.Status();

    #endregion

    #region Passive assist

    /// <summary>
    /// Pauses passive assist until <see cref="ResumePassiveAssist"/> is called with the same name.
    /// Several plugins can pause it at once; it only resumes once all of them have resumed it.
    /// Pass your plugin's name, it's shown to the user as "Paused by ...".
    /// </summary>
    [EzIPC]
    public void PausePassiveAssist(string pluginName) => Task_ManualGather.AddBlocker(pluginName);

    /// <summary>Lifts your pause (same name you paused with). Safe to call when you never paused.</summary>
    [EzIPC]
    public void ResumePassiveAssist(string pluginName) => Task_ManualGather.RemoveBlocker(pluginName);

    /// <summary>True while any plugin has passive assist paused.</summary>
    [EzIPC]
    public bool IsPassiveAssistPaused() => Task_ManualGather.IsBlocked;

    /// <summary>Names of the plugins currently pausing passive assist.</summary>
    [EzIPC]
    public string[] GetPassiveAssistPausers() => Task_ManualGather.Blockers();

    /// <summary>True while passive assist is actually helping (setting on, MIN/BTN, not paused, plugin not busy).</summary>
    [EzIPC]
    public bool IsPassiveAssistActive() => Task_ManualGather.Status == Task_ManualGather.AssistStatus.Assisting;

    #endregion

    #region Gather list

    /// <summary>
    /// Adds items to the gather list. Items already in the list keep the larger amount.
    /// Items without a route are skipped. Returns how many items were added or updated.
    /// </summary>
    [EzIPC]
    public int AddToGatherList((uint ItemId, int Amount)[] items)
    {
        var count = 0;
        foreach (var (itemId, amount) in items)
        {
            if (GatherList_Util.CanGather(itemId) && GatherList_Util.TryAdd(itemId, amount))
                count++;
        }

        if (count != 0)
            C.Save();

        return count;
    }

    /// <summary>
    /// Clears the current gathering list, and will replace the list with its own.
    /// Items without a route are skipped. Returns how many items were added.
    /// </summary>
    [EzIPC]
    public int OverwriteGatherList((uint ItemId, int Amount)[] items)
    {
        var count = 0;
        C.GatherList.Clear();
        foreach (var (itemId, amount) in items)
        {
            if (GatherList_Util.CanGather(itemId) && GatherList_Util.TryAdd(itemId, amount))
                count++;
        }

        if (count != 0)
            C.Save();

        return count;
    }

    #endregion

    #region Direct gathering

    /// <summary>
    /// Starts gathering one item right away, ignoring the rest of the gather list. Stops once it's done.
    /// The item is added to the list (an existing entry keeps the larger amount).
    /// Returns false if Gather n Chill is busy or has no route for the item.
    /// </summary>
    [EzIPC]
    public bool GatherItem(uint itemId, int amount)
    {
        if (IsBusy())
            return false;

        if (!GatherList_Util.CanGather(itemId) || !GatherList_Util.TryAdd(itemId, amount))
            return false;

        C.Save();
        Gather_Helper.OnlyItemIds.Clear();
        Gather_Helper.OnlyItemIds.Add(GatherList_Util.ResolveGatherItemId(itemId));
        Gather_Helper.State = IceState.Start;
        return true;
    }

    /// <summary>
    /// Starts gathering several items right away, ignoring the rest of the gather list. Stops once they're done.
    /// Items are added to the list (an existing entry keeps the larger amount). Items without a route are skipped.
    /// Returns how many items will be gathered. 0 means nothing started (busy, or no item had a route).
    /// </summary>
    [EzIPC]
    public int GatherItems((uint ItemId, int Amount)[] items)
    {
        if (IsBusy())
            return 0;

        var targets = new HashSet<uint>();
        foreach (var (itemId, amount) in items)
        {
            if (!GatherList_Util.CanGather(itemId) || !GatherList_Util.TryAdd(itemId, amount))
                continue;

            targets.Add(GatherList_Util.ResolveGatherItemId(itemId));
        }

        if (targets.Count == 0)
            return 0;

        C.Save();
        Gather_Helper.OnlyItemIds.Clear();
        Gather_Helper.OnlyItemIds.UnionWith(targets);
        Gather_Helper.State = IceState.Start;
        return targets.Count;
    }

    /// <summary>
    /// Same as GatherItem, but only uses routes for the given job. Uses an enabled route for that job
    /// if there is one, otherwise the first route that works. Returns false if busy or no route fits.
    /// </summary>
    [EzIPC]
    public bool GatherJobItem(uint itemId, int amount, uint jobId)
    {
        if (IsBusy())
            return false;

        var job = (Job)jobId;
        var targetId = GatherList_Util.ResolveGatherItemId(itemId);

        if (!GatherList_Util.CanGather(itemId) || !Gather_Helper.CanGatherJob(targetId, job))
            return false;

        if (!GatherList_Util.TryAdd(itemId, amount))
            return false;

        C.Save();
        Gather_Helper.OnlyItemIds.Clear();
        Gather_Helper.OnlyItemIds.Add(targetId);
        Gather_Helper.OnlyJob = job;
        Gather_Helper.State = IceState.Start;
        return true;
    }

    /// <summary>
    /// Stops gathering, same as the Stop button.
    /// </summary>
    [EzIPC]
    public void Stop() => SchedulerMain.DisablePlugin();

    #endregion

    #region Jobs

    /// <summary>
    /// Starts a job that gathers <paramref name="amount"/> more of one item, without touching the saved gather list.
    /// Result is a <see cref="GatherJobStartResult"/>; JobId is empty unless it started.
    /// </summary>
    [EzIPC]
    public (int Result, Guid JobId, string Message) StartJob(string owner, uint itemId, int amount)
    {
        var result = GatherJobs.Start(owner, itemId, amount, out var jobId, out var message);
        return ((int)result, jobId, message);
    }

    /// <summary>
    /// Same as StartJob, but only uses routes for the given job (falls back to the first route that works).
    /// </summary>
    [EzIPC]
    public (int Result, Guid JobId, string Message) StartJobForJob(string owner, uint itemId, int amount, uint jobId)
    {
        var result = GatherJobs.Start(owner, itemId, amount, out var newJobId, out var message, (Job)jobId);
        return ((int)result, newJobId, message);
    }

    /// <summary>
    /// Starts one job that gathers every item in the list, in the order given, without touching the saved gather list.
    /// Duplicate items are merged. If any item has no route, nothing starts and the message names it.
    /// Result is a <see cref="GatherJobStartResult"/>; JobId is empty unless it started.
    /// </summary>
    [EzIPC]
    public (int Result, Guid JobId, string Message) StartListJob(string owner, (uint ItemId, int Amount)[] items)
    {
        var result = GatherJobs.Start(owner, items, out var jobId, out var message);
        return ((int)result, jobId, message);
    }

    /// <summary>
    /// Same as StartListJob, but only uses routes for the given job (falls back to the first route that works).
    /// </summary>
    [EzIPC]
    public (int Result, Guid JobId, string Message) StartListJobForJob(string owner, (uint ItemId, int Amount)[] items, uint jobId)
    {
        var result = GatherJobs.Start(owner, items, out var newJobId, out var message, (Job)jobId);
        return ((int)result, newJobId, message);
    }

    /// <summary>
    /// State is a <see cref="GatherJobState"/>. A job stays Stopping until travel and the gathering window
    /// have settled, then reports Succeeded, Failed or Cancelled. Unknown means the id isn't known (anymore).
    /// </summary>
    [EzIPC]
    public (int State, int Gathered, int Wanted, string Message) GetJob(Guid jobId) => GatherJobs.Get(jobId);

    /// <summary>
    /// Cancels the job if it is still running and belongs to <paramref name="owner"/>. Never stops other gathering.
    /// </summary>
    [EzIPC]
    public bool CancelJob(string owner, Guid jobId) => GatherJobs.Cancel(owner, jobId);

    #endregion

    #region UI

    /// <summary>
    /// Opens the main window, e.g. after adding items to the gather list. Leaves it open if it already is.
    /// </summary>
    [EzIPC]
    public void OpenWindow() => P.mainWindow.IsOpen = true;

    /// <summary>
    /// Closes the main window. Keeps it closed if it already is.
    /// </summary>
    [EzIPC]
    public void CloseWindow() => P.mainWindow.IsOpen = false;

    /// <summary>
    /// Opens the gathering overlay (current item, GP, what's next), e.g. while a job runs. Leaves it open if it already is.
    /// </summary>
    [EzIPC]
    public void OpenOverlay() => P.gatherOverlay.IsOpen = true;

    /// <summary>
    /// Closes the gathering overlay. Keeps it closed if it already is.
    /// </summary>
    [EzIPC]
    public void CloseOverlay() => P.gatherOverlay.IsOpen = false;

    #endregion
}