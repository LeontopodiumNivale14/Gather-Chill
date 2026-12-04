using ECommons.ExcelServices;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using GatherChill.GrandCompany.Addons;
using GatherChill.Scheduler.Handlers;
using GatherChill.Utilities;
using GatherChill.Utilities.Tools;
using System.Collections.Generic;

namespace GatherChill.GrandCompany;

public static class GCInfo
{
    public class RequestInfo
    {
        public uint ItemId { get; set; }
        public bool Bonus { get; set; }
        public int Amount { get; set; }
    }

    public static Dictionary<Job, RequestInfo> RequestedItems = new();

    public static unsafe bool OpenTimers()
    {
        var agent = AgentContentsTimer.Instance();
        if (agent == null)
            return false;

        agent->Show();
        return true;
    }

    public static unsafe bool CloseTimers()
    {
        var agent = AgentContentsTimer.Instance();
        if (agent == null)
            return false;

        agent->Hide();
        return true;
    }

    public static unsafe void CloseGcInfo()
    {
        if (GenericHelpers.TryGetAddonMaster<ContentsInfoDetail>(out var contentInfoDetails) && contentInfoDetails.IsAddonReady)
            Ecom_Handler.CloseWindow(contentInfoDetails.Base);
    }

    public static unsafe bool ReadRequest()
    {
        if (!GenericHelpers.TryGetAddonMaster<ContentsInfoDetail>(out var detail) || !detail.IsAddonReady)
            return false;

        if (!detail.TryRead(out var crafterEntries, out var gatherEntries))
        {
            IceLogging.Warning("Contents Info detail is not showing the supply/provisioning page.");
            return false;
        }

        var read = new Dictionary<Job, RequestInfo>();
        foreach (var crafter in crafterEntries)
        {
            if (crafter.ItemId == 0 || crafter.Quantity == 0)
                continue;

            read[crafter.ClassJob] = new RequestInfo
            {
                ItemId = crafter.ItemId,
                Bonus = crafter.BonusSeals,
                Amount = (int)crafter.Quantity,
            };
        }

        foreach (var gather in gatherEntries)
        {
            // if (gather.ClassJob is not (Job.MIN or Job.BTN))
                // continue;

            if (gather.ItemId == 0 || gather.Quantity == 0)
                continue;

            read[gather.ClassJob] = new RequestInfo
            {
                ItemId = gather.ItemId,
                Bonus = gather.BonusSeals,
                Amount = (int)gather.Quantity,
            };
        }

        RequestedItems = read;
        return true;
    }
}