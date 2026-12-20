using Dalamud.Game;
using ECommons.Throttlers;
using GatherChill.Enums;
using GatherChill.Scheduler.Handlers;
using GatherChill.Utilities.GatheringHelpers;
using GatherChill.Utilities.GatheringHelpers.GatherListUtils;
using GatherChill.Utilities.Tools;
using GatherChill.Utilities.Utility;
using System.Collections.Generic;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;

namespace GatherChill.Scheduler.Tasks
{
    internal class Task_Start
    {
        public static void Enqueue()
        {
            if (Svc.Condition[ConditionFlag.Gathering])
            {
                P.taskManager.Enqueue(() => CheckInteraction(), "Checking Gathering Interaction");
            }
            else
            {
                P.taskManager.Enqueue(() => CheckList(), "Checking for items");
            }
        }

        /// <summary>
        /// Which still-needed list entry does this item serve? Exact match first, then through reduction.
        /// entryId is the ENTRY's id (what GatherRoute.itemId must hold), not the id of the item in the window.
        /// Same matching as Task_GatherRoute.IsGoalItem.
        /// </summary>
        private static bool TryGetWantedEntry(uint gatheredItemId, out uint entryId)
        {
            entryId = 0;

            if (Utils.GetFreeSlotCount() <= 1)
                return false;

            var open = Gather_Helper.ItemProgress.Where(p => !p.IsComplete).ToList();

            var exact = open.FirstOrDefault(p => p.ItemId == gatheredItemId);
            if (exact != null)
            {
                entryId = exact.ItemId;
                return true;
            }

            foreach (var progress in open)
            {
                if (!Gather_Util.Sheet_ItemInfo.TryGetValue(progress.ItemId, out var info))
                    continue;

                if (!info.ReducedFromItemIds.Contains(gatheredItemId))
                    continue;

                entryId = progress.ItemId;
                return true;
            }

            return false;
        }

        private static unsafe bool CheckInteraction()
        {
            string tag = "Task: Start Process";

            // Not gathering at all, nothing to check
            if (!Svc.Condition[ConditionFlag.Gathering])
                return true;

            if (GenericHelpers.TryGetAddonMaster<SelectYesno>(out var yesNo) && yesNo.IsAddonReady)
            {
                if (EzThrottler.Throttle("Selecting yes"))
                    yesNo.Yes();
            }

            var target = Svc.Targets.Target;
            if (target == null)
                return false;

            var nodeId = target.BaseId;
            var route = Gather_Util.Sheet_RouteInfo
                .Where(x => x.Value.NodeIds.Contains(nodeId))
                .FirstOrNull();

            if (route != null)
            {
                if (GenericHelpers.TryGetAddonMaster<Gathering>(out var gathering) && gathering.IsAddonReady)
                {
                    foreach (var item in gathering.GatheredItems)
                    {
                        if (!TryGetWantedEntry(item.ItemID, out var entryId))
                            continue;

                        IceLogging.Verbose($"We found an item that is contained in the route we're in! Time to just gather it. Window item: {item.ItemID} | Entry: {entryId}", tag);
                        Gather_Helper.GatherRoute = new() { itemId = entryId, routeId = route.Value.Key };
                        Gather_Helper.State = IceState.Gather;
                        return true;
                    }

                    // If we got this far, the item we need isn't here so we're just leaving
                    if (EzThrottler.Throttle("Closing window"))
                        Ecom_Handler.CloseWindow(gathering.Base);
                }
                else if (GenericHelpers.TryGetAddonMaster<GatheringMasterpiece>(out var gatherMaster) && gatherMaster.IsAddonReady)
                {
                    if (TryGetWantedEntry(gatherMaster.ItemID, out var entryId))
                    {
                        IceLogging.Verbose($"We found an item that is contained in the route we're in! Time to just gather it. Window item: {gatherMaster.ItemID} | Entry: {entryId}", tag);
                        Gather_Helper.GatherRoute = new() { itemId = entryId, routeId = route.Value.Key };
                        Gather_Helper.State = IceState.Gather;
                        return true;
                    }

                    if (EzThrottler.Throttle("Closing window"))
                        Ecom_Handler.CloseWindow(gatherMaster.Base);
                }
            }

            return false;
        }

        private static bool TryGetEntryWithReducibles(out uint entryId)
        {
            entryId = 0;

            foreach (var progress in Gather_Helper.ItemProgress.Where(p => !p.IsComplete))
            {
                if (!Task_GatherRoute.TryFindReducible(progress.ItemId, out _))
                    continue;

                entryId = progress.ItemId;
                return true;
            }

            return false;
        }

        private static unsafe bool CheckList()
        {
            string tag = "Task Start: Check List";

            IceLogging.Verbose("Starting check list process", tag);

            // Reduce first: no node is needed for it, and a timed route that isn't up would otherwise leave these sitting in the bags
            if (Utils.GetFreeSlotCount() > 0 && TryGetEntryWithReducibles(out var reduceEntryId))
            {
                IceLogging.Debug($"We have reducibles in the bags for entry {reduceEntryId}, reducing those first", tag);
                P.taskManager.Enqueue(() => Task_GatherRoute.ReduceForEntry(reduceEntryId, "Task Start: Reduce Pocket"), "Reducing items in bags");
                return true;
            }

            // ItemProgress is kept in sync by the tick, so "still needs gathering" is "tracked and not complete"
            var itemList = GatherJobs.ActiveList
                .Where(x => Gather_Helper.ItemProgress.Any(p => p.ItemId == x.ItemId && !p.IsComplete))
                .Where(x => GatherList_Util.CanGather(x.ItemId))
                .Where(x => !Utils.IsMapOnCooldown(x.ItemId))
                .Where(x => !Utils.IsTimedSkippedOffHomeWorld(x.ItemId))
                .ToList();

            if (!Utils.IsOnHomeWorld() && EzThrottler.Throttle("TimedOffHomeWorldLog", 30000))
                IceLogging.Info("Not on our home world, so timed node items are being skipped", tag);

            if (itemList.Count != 0 && Utils.GetFreeSlotCount() > 1)
            {
                var routeSheet = Gather_Util.Sheet_RouteInfo;

                List<Gather_Helper.SelectedRoute> LegendaryItems = new();
                List<Gather_Helper.SelectedRoute> EphemeralItems = new();
                List<Gather_Helper.SelectedRoute> NormalItems = new();

                foreach (var item in itemList)
                {
                    foreach (var route in Gather_Helper.GetRoutes(item.ItemId))
                    {
                        var routeInfo = routeSheet[route];
                        var gatherRoute = P.routeEditor.GetRoute(route);
                        if (gatherRoute == null || gatherRoute.AetheryteId == 0)
                            continue;

                        if (routeInfo.Kind is GatherNodeKind.Legendary or GatherNodeKind.Unspoiled)
                        {
                            LegendaryItems.Add(new() { routeId = route, itemId = item.ItemId });
                        }
                        else if (routeInfo.Kind is GatherNodeKind.Ephemeral)
                        {
                            EphemeralItems.Add(new() { routeId = route, itemId = item.ItemId });
                        }
                        else
                        {
                            NormalItems.Add(new() { routeId = route, itemId = item.ItemId });
                        }
                    }
                }

                if (LegendaryItems.Count != 0)
                {
                    // TODO: add a check here for the current last checked nodes
                    // What i'm thinking is
                    // -> Keep a list of routes that has been actually gathered at
                    // -> Once the route has been sucessfuly gathered, add it to the list
                    // -> I'd say... every so often (could just run this on the main tick thread, but could have it check every x amount of seconds)
                    // -> Once the timed route has passed it's slot, clear it from the recently gathered list
                    // -> Thay way, the route can be gathered at again

                    if (Gather_Helper.AnyTimedNodes(out var currentlyUp) && LegendaryItems.Any(x => currentlyUp.Contains(x.routeId)))
                    {
                        IceLogging.Verbose("We currently have some legendary timed routes that are up! Checking to make sure if any are legendary/not gathered...", tag);
                        foreach (var route in LegendaryItems.Where(x => currentlyUp.Contains(x.routeId)))
                        {
                            IceLogging.Verbose("We found a legendary item to gather! So we gonna just skip out of here and go do it", tag);

                            Gather_Helper.GatherRoute = route;
                            Gather_Helper.State = IceState.Teleport;
                            return true;
                        }
                    }
                }

                if (EphemeralItems.Count != 0)
                {
                    // TODO: Really just need to see the first one that is up in the list
                    // REALLY could just... make it check for the shortest time, but I know users are going to want to organize which one they have a higher prio for 
                    // So just going to run down the list and see which one is active
                    // First one we find, teleport -> Start gathering
                    // Might be worth making a setting to either reduce after X amount of items gathered, or do it between nodes....
                    // Decisions decisions tch

                    if (Gather_Helper.AnyTimedNodes(out var currentlyUp) && EphemeralItems.Any(x => currentlyUp.Contains(x.routeId)))
                    {
                        IceLogging.Verbose("We have some items we need to desynth, so going to go gather some to desynth", tag);
                        foreach (var route in EphemeralItems.Where(x => currentlyUp.Contains(x.routeId)))
                        {
                            IceLogging.Debug("We found a ephemerial item to gather -> desynth! So we're gonna get out of here and go gather that", tag);

                            Gather_Helper.GatherRoute = route;
                            Gather_Helper.State = IceState.Teleport;
                            return true;
                        }
                    }
                }

                if (NormalItems.Count != 0)
                {
                    // This is the "Hey, we wanna gather just normal items"
                    // Will find the first one on the list and have it go from there
                    // IDEALLY, this will be checked between gathering hits
                    // Partially because we might wanna exit out of the gathering screen if we don't see the item we're gathering
                    var first = NormalItems.First();

                    IceLogging.Debug("Found an item that we need to gather in the normal item route", tag);
                    IceLogging.Debug($"Route: {first.routeId} | ItemID: {first.itemId}");

                    Gather_Helper.GatherRoute = first;
                    Gather_Helper.State = IceState.Teleport;
                    return true;
                }

                if (LegendaryItems.Count != 0 || EphemeralItems.Count != 0)
                {
                    IceLogging.Verbose("We have a timed node of some sort that we're waiting for. (And no normal items to gather it seems)", tag);
                    IceLogging.Verbose("If we have a spot to return to, we're going to do so. Otherwise, we just gonna wait where we are", tag);
                    if (!Gather_Helper.AnyTimedNodes(out _, out var nextUp))
                    {
                        if (nextUp != null && nextUp.Value.TotalSeconds > 60)
                        {
                            P.taskManager.Enqueue(() => Task_Return.Lifestream_ItemWait(), "Using Lifestream");
                        }
                        P.taskManager.Enqueue(() => Task_Wait.Enqueue(), "Waiting for timed node");
                    }
                }
            }
            else
            {
                if (GenericHelpers.TryGetAddonMaster<Gathering>(out var gathering) && gathering.IsAddonReady)
                {
                    if (EzThrottler.Throttle("Closing gathering window"))
                        Ecom_Handler.CloseWindow(gathering.Base);

                    return false;
                }

                var freeSlots = Utils.GetFreeSlotCount();
                if (freeSlots <= 1 && itemList.Count != 0)
                {
                    // Unable to gather. Insufficient inventory space.
                    string InventoryWarning(ClientLanguage language) =>
                        $"{Svc.SeStringEvaluator.EvaluateFromLogMessage(1057, language: language).ExtractText()} ({freeSlots}/2)";

                    var language = Svc.ClientState.ClientLanguage;
                    var english = InventoryWarning(ClientLanguage.English);
                    Svc.Toasts.ShowError(language == ClientLanguage.English ? english : InventoryWarning(language));
                    IceLogging.Info(english, tag);
                }
                else
                    IceLogging.Info("We've ran out of items to gather, so we're going to stop", tag);
                // The IPC caller carries on from here, so only the user's own list goes to the return point
                var endedIpcJob = GatherJobs.EndNaturally();
                Gather_Helper.State = IceState.Idle;
                Gather_Helper.ClearTargeting();
                if (!endedIpcJob)
                    P.taskManager.Enqueue(() => Task_Return.Lifestream_FinishedList(), "Checking for return post");
                return true;
            }

            return true;
        }
    }
}