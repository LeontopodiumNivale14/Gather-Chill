using ECommons.ExcelServices;
using ECommons.GameHelpers;
using GatherChill.ConfigFiles;
using GatherChill.Enums;
using GatherChill.IPC;
using GatherChill.Scheduler.Handlers;
using GatherChill.Utilities.GatheringHelpers.GatherListUtils;
using GatherChill.Utilities.Tools;
using System.Collections.Generic;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;

namespace GatherChill.Scheduler;

/// <summary>
/// Job states reported over IPC. Numbered like the owned-operation states other plugins already use.
/// </summary>
public enum GatherJobState
{
    Unknown = 0,
    Running = 1,
    Stopping = 2,
    Succeeded = 3,
    Failed = 4,
    Cancelled = 5,
}

public enum GatherJobStartResult
{
    Started = 0,
    Busy = 1,
    NoRoute = 2,
    Invalid = 3,
    NotReady = 4,
}

/// <summary>
/// Gathers started over IPC. A job gathers from its own list, so the saved gather list is never touched,
/// and it only reports its outcome once travel and the gathering window have settled.
/// </summary>
internal static class GatherJobs
{
    private const int FinishedToKeep = 16;

    private static JobEntry? current;
    private static readonly List<JobEntry> finished = new();

    /// <summary>
    /// The list the scheduler gathers from: the running job's, otherwise the saved gather list.
    /// </summary>
    public static List<Config.ItemInfo> ActiveList => current is { State: GatherJobState.Running } job ? job.Items : C.GatherList;

    /// <summary>
    /// True while a job is running or still settling.
    /// </summary>
    public static bool HasUnsettledJob => current != null;

    public static GatherJobStartResult Start(string owner, uint itemId, int amount, out Guid jobId, out string message, Job? onlyJob = null)
        => Start(owner, [(itemId, amount)], out jobId, out message, onlyJob);

    public static GatherJobStartResult Start(string owner, (uint ItemId, int Amount)[] items, out Guid jobId, out string message, Job? onlyJob = null)
    {
        jobId = Guid.Empty;
        if (string.IsNullOrWhiteSpace(owner) || items == null || items.Length == 0)
        {
            message = "An owner and at least one item are required";
            return GatherJobStartResult.Invalid;
        }

        if (items.Any(x => x.ItemId == 0 || x.Amount <= 0))
        {
            message = "Every item needs an id and an amount above zero";
            return GatherJobStartResult.Invalid;
        }

        if (!Player.Available)
        {
            message = "Not logged in";
            return GatherJobStartResult.NotReady;
        }

        if (Gather_Helper.State != IceState.Idle || current != null || Svc.Condition[ConditionFlag.Gathering])
        {
            message = "Gather n Chill is busy";
            return GatherJobStartResult.Busy;
        }

        // Resolve ids and merge duplicates, keeping the caller's order (it decides priority)
        var targets = new List<(uint ItemId, int Amount)>();
        foreach (var (itemId, amount) in items)
        {
            if (!GatherList_Util.CanGather(itemId))
            {
                message = $"No gathering route for item {itemId}";
                return GatherJobStartResult.NoRoute;
            }

            var targetId = GatherList_Util.ResolveGatherItemId(itemId);
            var index = targets.FindIndex(x => x.ItemId == targetId);
            if (index != -1)
                targets[index] = (targetId, targets[index].Amount + amount);
            else
                targets.Add((targetId, amount));
        }

        foreach (var (targetId, _) in targets)
        {
            if (onlyJob is { } requestedJob)
            {
                // GetRoutes falls back to the first usable route for that job, so no config changes are needed
                if (!Gather_Helper.CanGatherJob(targetId, requestedJob))
                {
                    message = $"No {requestedJob} route for item {targetId}";
                    return GatherJobStartResult.NoRoute;
                }
            }
            else if (!GatherList_Util.EnsureEnabledRoutes(targetId))
            {
                message = $"No gathering route for item {targetId}";
                return GatherJobStartResult.NoRoute;
            }
        }

        var job = new JobEntry(Guid.NewGuid(), owner.Trim(), targets);
        current = job;
        jobId = job.Id;
        message = job.Message;

        Gather_Helper.OnlyItemIds.Clear();
        foreach (var (targetId, _) in targets)
            Gather_Helper.OnlyItemIds.Add(targetId);

        Gather_Helper.OnlyJob = onlyJob;
        Gather_Helper.State = IceState.Start;
        IceLogging.Info($"{job.Owner} started job {job.Id}: {job.Summary}", "IPC");
        return GatherJobStartResult.Started;
    }

    public static (int State, int Gathered, int Wanted, string Message) Get(Guid jobId)
    {
        var job = current?.Id == jobId ? current : finished.FirstOrDefault(x => x.Id == jobId);
        if (job == null)
            return ((int)GatherJobState.Unknown, 0, 0, "Unknown job");

        return ((int)job.State, job.Gathered, job.Wanted, job.Message);
    }

    /// <summary>
    /// Stops the job if it is still running and belongs to the owner. Never stops other gathering.
    /// </summary>
    public static bool Cancel(string owner, Guid jobId)
    {
        if (current is not { State: GatherJobState.Running } job || job.Id != jobId ||
            !string.Equals(job.Owner, owner?.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;

        SchedulerMain.DisablePlugin(GatherJobState.Cancelled, $"Cancelled by {job.Owner}");
        return true;
    }

    /// <summary>
    /// Records why gathering stopped. The job reports it once <see cref="Tick"/> sees everything settled.
    /// </summary>
    public static void End(GatherJobState outcome, string message)
    {
        if (current is not { State: GatherJobState.Running } job)
            return;

        job.Outcome = outcome;
        job.Message = message;
        // DisablePlugin clears the route and queues; retain only the node owned at the time of stopping.
        if (Svc.Condition[ConditionFlag.Gathering] && job.Contains(Gather_Helper.GatherRoute.itemId))
            job.StoppingNodeId = Svc.Targets.Target?.GameObjectId;
        job.State = GatherJobState.Stopping;
        IceLogging.Info($"Job {job.Id} for {job.Owner} is ending: {outcome}, {message}", "IPC");
    }

    /// <summary>
    /// Called when the scheduler runs out of things to gather. Returns true if it ended an IPC job.
    /// </summary>
    public static bool EndNaturally()
    {
        if (current is not { State: GatherJobState.Running } job)
            return false;

        if (job.Remaining == 0)
            End(GatherJobState.Succeeded, $"Gathered {job.Summary}");
        else
            End(GatherJobState.Failed, "Nothing left to gather on the enabled routes");
        return true;
    }

    public static void Tick()
    {
        if (current is not { State: GatherJobState.Stopping } job)
            return;

        CloseGatheringWindow(job);
        if (!HandsFree())
            return;

        job.State = job.Outcome;
        current = null;
        Gather_Helper.ClearTargeting();

        finished.Add(job);
        if (finished.Count > FinishedToKeep)
            finished.RemoveAt(0);
    }

    private static unsafe void CloseGatheringWindow(JobEntry job)
    {
        if (job.StoppingNodeId == null)
            return;

        if (!Player.Available || !Svc.Condition[ConditionFlag.Gathering] ||
            Gather_Helper.State != IceState.Idle || Svc.Targets.Target?.GameObjectId != job.StoppingNodeId)
        {
            // Do not acquire a later manual interaction while waiting for travel to settle.
            job.StoppingNodeId = null;
            return;
        }

        if (P.taskManager.IsBusy || P.navTask.IsBusy)
            return;

        // Close the collectable first if both addons exist. CloseWindow already throttles callbacks.
        if (GenericHelpers.TryGetAddonMaster<GatheringMasterpiece>(out var collectable))
        {
            if (collectable.IsAddonReady && job.Contains(collectable.ItemID))
                Ecom_Handler.CloseWindow(collectable.Base);
        }
        else if (GenericHelpers.TryGetAddonMaster<Gathering>(out var gathering) && gathering.IsAddonReady &&
            gathering.GatheredItems.Any(x => job.Contains(x.ItemID)))
        {
            Ecom_Handler.CloseWindow(gathering.Base);
        }
    }

    private static bool HandsFree()
    {
        if (!Player.Available || Player.IsBusy || Svc.Condition[ConditionFlag.Gathering])
            return false;

        if (Gather_Helper.State != IceState.Idle || P.taskManager.IsBusy || P.navTask.IsBusy)
            return false;

        return !IsBusy(NavmeshIPC.Name, "Path.IsRunning", "Nav.PathfindInProgress")
            && !IsBusy(MappingTheRealmIPC.Name, "IsPathing")
            && !IsBusy(LifestreamIPC.Name, "IsBusy");
    }

    // Only a confirmed absent/unloaded plugin is idle; unreadable state must keep the job stopping.
    private static bool IsBusy(string pluginName, params string[] endpoints)
    {
        try
        {
            if (!Svc.PluginInterface.InstalledPlugins.Any(x => x.InternalName == pluginName && x.IsLoaded))
                return false;

            // Read directly: the EzIPC safe wrappers can turn failed bool reads into false.
            return endpoints.Any(x => Svc.PluginInterface.GetIpcSubscriber<bool>($"{pluginName}.{x}").InvokeFunc());
        }
        catch
        {
            return true;
        }
    }

    private sealed class JobEntry
    {
        private readonly record struct Target(uint ItemId, int Wanted, int StartCount);

        private readonly List<Target> targets = new();

        public JobEntry(Guid id, string owner, IReadOnlyList<(uint ItemId, int Amount)> wanted)
        {
            Id = id;
            Owner = owner;

            foreach (var (itemId, amount) in wanted)
            {
                targets.Add(new Target(itemId, amount, GetItemCount(itemId)));
                Items.Add(new Config.ItemInfo { ItemId = itemId, GatherAmount = amount });
            }

            Message = $"Gathering {Summary}";
        }

        public Guid Id { get; }
        public string Owner { get; }
        public List<Config.ItemInfo> Items { get; } = new();
        public GatherJobState State { get; set; } = GatherJobState.Running;
        public GatherJobState Outcome { get; set; }
        public ulong? StoppingNodeId { get; set; }
        public string Message { get; set; }

        public int Wanted => targets.Sum(x => x.Wanted);
        public int Gathered => targets.Sum(x => Math.Min(GatheredOf(x), x.Wanted));
        public int Remaining => targets.Sum(x => Math.Max(x.Wanted - GatheredOf(x), 0));

        public bool Contains(uint itemId) => targets.Any(x => x.ItemId == itemId);

        public string Summary => targets.Count == 1
            ? $"{targets[0].Wanted}x {targets[0].ItemId}"
            : $"{targets.Count} items";

        private static int GatheredOf(Target target) => Math.Max(GetItemCount(target.ItemId) - target.StartCount, 0);
    }
}
