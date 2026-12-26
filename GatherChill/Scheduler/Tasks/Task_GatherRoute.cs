using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.ExcelServices;
using ECommons.GameHelpers;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;
using GatherChill.Enums;
using GatherChill.GatheringInfo;
using GatherChill.Scheduler.Handlers;
using GatherChill.Utilities.GatheringHelpers;
using GatherChill.Utilities.Replay;
using GatherChill.Utilities.Tools;
using GatherChill.Utilities.Traveling;
using GatherChill.Utilities.Utility;
using System.Collections.Generic;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;

namespace GatherChill.Scheduler.Tasks
{
    internal class Task_GatherRoute
    {
        #region State

        private const float LoadRange = 75f;

        // How close do I want the matching minimap marker to be 
        // Right now from testing, it seems like it's directly 1->1 with the cordinates
        // But it never hurts to have some buffer...
        private const float MarkerMatchRadius = 10;

        private static GatheringRoute selectedRoute = null;
        private static int RouteIndex = 0;
        private static List<GatheringNode> GatherRoute = new();
        private static uint? TargetNodeId = null;
        private static int NodeCheckIndex = 0;

        // Which entry of the current node's Locations to use. 0 = default behavior.
        private static int ActiveLocationIndex = 0;

        private static bool HiddenUsed = false;
        private static bool _hiddenCast = false;      // the hidden-item skill was sent on this node
        private static bool _hiddenReported = false;  // the "item revealed" note was already written
        private static bool _toggleHidden = false;

        // Hidden goal item missing + not enough GP: we leave the node, wait for GP, and come back to it.
        private const int MaxHiddenGpWaits = 2;    // per node, so a node that never shows the item can't loop forever
        private static int _hiddenGpWaits = 0;

        #endregion

        #region Shared helpers

        private static IGameObject? FindValidNode(uint nodeId)
        {
            return Svc.Objects.FirstOrDefault(obj => obj.BaseId == nodeId
                                                  && obj.IsTargetable
                                                  && obj.ObjectKind == ObjectKind.GatheringPoint);
        }

        private static GatherNodeKind GetRouteKind(uint routeId)
        {
            return Gather_Util.Sheet_RouteInfo.TryGetValue(routeId, out var info) ? info.Kind : GatherNodeKind.Regular;
        }

        private static bool IsTimedRoute()
        {
            if (!Gather_Util.Sheet_RouteInfo.TryGetValue(Gather_Helper.GatherRoute.routeId, out var info))
                return false;

            return info.Kind == GatherNodeKind.Unspoiled || info.Kind == GatherNodeKind.Legendary;
        }

        private static bool FinishItem(GatherMode? mode, string tag)
        {
            var message = mode switch
            {
                null => "This item is no longer being tracked, so we're going back to the start",
                GatherMode.Keep => "We've hit our keep amount, so we're going to restart back to the beginning",
                _ => "We've hit our gather goal, we're resetting back to start",
            };

            IceLogging.Debug(message, tag);
            ReplayRecorder.EndNode(message);

            Gather_Helper.State = IceState.Start;
            P.taskManager.Tasks.Clear();
            UpdateGatherBuffs();
            return true;
        }

        #endregion

        #region Task

        /// <summary>
        /// For the overlay: which node group of the current route we're on (1-based) and how many there are.
        /// (0, 0) when no route is loaded or the loaded one isn't the current route.
        /// </summary>
        internal static (int Node, int Count) RouteProgress()
        {
            if (selectedRoute == null || GatherRoute.Count == 0 || selectedRoute.RouteId != Gather_Helper.GatherRoute.routeId)
                return (0, 0);

            return (Math.Min(RouteIndex, GatherRoute.Count - 1) + 1, GatherRoute.Count);
        }

        public static void NormalItem_Enqueue()
        {
            if (GenericHelpers.TryGetAddonMaster<Utilities.ExtraAddons.Gathering>("Gathering", out var gather) && gather.IsAddonReady || TryGetAddonMaster<GatheringMasterpiece>(out var masterpiece) && masterpiece.IsAddonReady)
            {
                P.taskManager.Enqueue(() => GatheringInteraction(), "Gathering Interaction");
            }
            else
            {
                P.taskManager.EnqueueMulti(
                    new(() => CheckDesynth(), "Checking for desynth items"),
                    new(() => ChangeJob(), "Checking for job change"),
                    new(() => CheckSearchBuff(), "Checking Search Buff"), 
                    new(() => CheckEquipment(), "Checking for equipment requirement"),
                    new(() => Task_SelfRepair.Enqueue(), "Self Repair Check"),
                    new(() => Task_Spiritbond.Enqueue(), "Spiritbond Check"),
                    new(() => Travel_FarCheck(), "Traveling to node group"));
            }
        }

        private static unsafe bool CheckDesynth()
        {
            const string tag = "Task Gather: Desynth";
            var goalItemId = Gather_Helper.GatherRoute.itemId;

            if (Svc.Condition[ConditionFlag.Occupied39])
                return false;

            if (!Gather_Util.Sheet_ItemInfo.TryGetValue(goalItemId, out _))
            {
                IceLogging.Verbose($"No info on this item can be found??? If it's a reducable, please report itemID: {goalItemId}", tag);
                return true;
            }

            var progress = Gather_Helper.ItemProgress.FirstOrDefault(x => x.ItemId == goalItemId);
            if (progress == null || progress.IsComplete)
                return FinishItem(progress?.Mode, tag);

            return ReduceForEntry(goalItemId, tag);
        }

        private static unsafe bool CheckSearchBuff()
        {
            string tag = "Search buff";

            var job = Player.Job;
            var nodeSearch = GathActionDict[GatherBuffId.Prospect];
            var timedNodes = GathActionDict[GatherBuffId.Truth];

            bool hasNodeSearch = Utils.HasStatusId(nodeSearch.StatusId) || Utils.HasStatusId(nodeSearch.StatusId2);
            bool hasTimedSearch = Utils.HasStatusId(timedNodes.StatusId) || Utils.HasStatusId(timedNodes.StatusId2);

            if (!hasNodeSearch)
            {
                if (EzThrottler.Throttle("Applying status", 2000))
                {
                    IceLogging.Verbose("Applying search buff", tag);
                    ActionManager.Instance()->UseAction(ActionType.Action, nodeSearch.ClassAction[job].ActionId);
                }
                return false;
            }
            if (!hasTimedSearch && Player.GetLevel(job) >= timedNodes.RequiredLv)
            {
                if (EzThrottler.Throttle("Applying status", 2000))
                {
                    IceLogging.Verbose("Applying timed buff", tag);
                    ActionManager.Instance()->UseAction(ActionType.Action, timedNodes.ClassAction[job].ActionId);
                }
                return false;
            }

            return true;
        }

        /// <summary>
        /// A reducible in the bags that feeds this entry.
        /// First what the entry says feeds it, then the reduction table (covers sublime variants and non-first result slots).
        /// </summary>
        internal static unsafe bool TryFindReducible(uint entryId, out uint reducibleId)
        {
            reducibleId = 0;

            if (Gather_Util.Sheet_ItemInfo.TryGetValue(entryId, out var itemInfo))
            {
                foreach (var id in itemInfo.ReducedFromItemIds)
                {
                    if (!Utils.HasPurifyItem(id))
                        continue;

                    reducibleId = id;
                    return true;
                }
            }

            foreach (var reduce in Gather_Util.ReducableItems)
            {
                if (!reduce.ResultItems.Any(x => x.ItemId == entryId))
                    continue;

                if (Utils.HasPurifyItem(reduce.ItemId))
                {
                    reducibleId = reduce.ItemId;
                    return true;
                }

                if (reduce.SublimeItemId != 0 && Utils.HasPurifyItem(reduce.SublimeItemId))
                {
                    reducibleId = reduce.SublimeItemId;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Reduces whatever is in the bags that feeds this entry.
        /// false = still working, true = nothing left to reduce (and the result window is closed).
        /// Shared by the gather flow and Task_Start, so both go through the same code and the replay.
        /// </summary>
        internal static unsafe bool ReduceForEntry(uint entryId, string tag)
        {
            if (Svc.Condition[ConditionFlag.Occupied39])
                return false;

            if (TryFindReducible(entryId, out var reducibleId))
            {
                if (Player.Mounted)
                {
                    if (EzThrottler.Throttle("Dismount to reduce", 1000))
                    {
                        IceLogging.Verbose("Dismounting so we can reduce", tag);
                        Utils.Dismount();
                    }
                    return false;
                }

                if (EzThrottler.Throttle("Purifying item"))
                {
                    IceLogging.Verbose($"Purifying item {reducibleId}", tag);
                    ReplayRecorder.Desynth(reducibleId);
                    Utils.PurifyItem(reducibleId);
                }

                return false;
            }

            IceLogging.Verbose("Finishing desynth task", tag);

            if (GenericHelpers.TryGetAddonMaster<PurifyResult>(out var purify) && purify.IsAddonReady)
            {
                if (EzThrottler.Throttle("Close purify"))
                    Ecom_Handler.CloseWindow(purify.Base);

                IceLogging.Verbose("Closing purify window", tag);
                return false;
            }

            IceLogging.Debug("Finished Desynthing, continuing on", tag);
            return true;
        }

        private static bool ChangeJob()
        {
            const string tag = "Task Gather: Change Job";

            var routeId = Gather_Helper.GatherRoute.routeId;
            var job = Gather_Util.Sheet_RouteInfo[routeId].Job;

            if (Player.Job == (Job)job)
            {
                if (P.stylist.Installed && C.StylistEquip)
                {
                    IceLogging.Verbose("We were asked to make sure stylist equipped our gearset, so going to do so before doing anything else", tag);
                    P.stylist.UpdateCurrentGearsetEx(null, true);

                    P.taskManager.Insert(() => StylistEquip(), "Equipping gearset via stylist");
                }
                return true;
            }

            if (EzThrottler.Throttle("Swapping jobs", 2000))
            {
                IceLogging.Verbose("We need to swap jobs to even be able to do this, so that's what we're going to do. *-I hope you have one unlocked-*", tag);
                Utils.TaskClassChange((Job)job);
            }

            return false;
        }

        private static bool StylistEquip()
        {
            string tag = "Gather: Stylist is running";

            if (P.stylist.IsBusy())
            {
                if (EzThrottler.Throttle("Waiting for stylist to finish", 1000))
                    IceLogging.Verbose("Waiting for stylist to finish equipping", tag);

                return false;
            }
            else
            {
                IceLogging.Debug("Stylist is finished equipping, continuing on", tag);
                return true;
            }
        }

        private static bool CheckEquipment()
        {
            const string tag = "Gather: Equipment Check";

            var itemId = Gather_Helper.GatherRoute.itemId;
            var requiredItem = Sheet_ItemInfo[itemId].ItemRequired;

            if (requiredItem == 0)
            {
                IceLogging.Debug("No item is required to be equipped for this gathering node, continuing", tag);
                return true;
            }

            if (Utils.IsItemEquipped(requiredItem))
            {
                IceLogging.Debug("We found the item! ./ it's equipped currently. So we're continuing on", tag);
                return true;
            }

            if (EzThrottler.Throttle("Equipping item attempt"))
                Utils.TaskEquipItem(requiredItem);

            return false;
        }

        #endregion

        #region Travel

        private static bool TryGetTimedRouteIndex(out int routeIndex, out int locationIndex)
        {
            routeIndex = -1;
            locationIndex = 0;

            var markers = Gather_Util.GetActiveWorldXZ();
            if (markers.Count == 0)
                return false;

            var bestDist = MarkerMatchRadius;

            for (var i = 0; i < GatherRoute.Count; i++)
            {
                var node = GatherRoute[i];

                for (var j = 0; j < node.Locations.Count; j++)
                {
                    var pos = node.Locations[j].Position;
                    var pos2D = new Vector2(pos.X, pos.Z);

                    foreach (var marker in markers)
                    {
                        var dist = Vector2.Distance(pos2D, marker);

                        // dist >= bestDist means NOT closer than the best so far -> skip.
                        // Only a dist SMALLER than bestDist gets past this line.
                        if (dist >= bestDist)
                            continue;

                        bestDist = dist;
                        routeIndex = i;
                        locationIndex = j;
                    }
                }
            }

            if (routeIndex != -1 && EzThrottler.Throttle("TimedMarkerChosen", 2000))
                IceLogging.Debug($"Timed marker chose route index {routeIndex} (node {GatherRoute[routeIndex].NodeId}), location {locationIndex}, dist {bestDist:F2}", "Timed Marker");

            return routeIndex != -1;
        }

        private static bool Travel_FarCheck()
        {
            const string tag = "Task: Gather Travel";

            // Checking to see if we even have a route to begin with
            var route = P.routeEditor.GetRoute(Gather_Helper.GatherRoute.routeId);
            if (route != null && (selectedRoute != route || GatherRoute.Count == 0))
            {
                IceLogging.Verbose("No route was loaded/old route did not match/no nodes yet. Updating to current", tag);
                selectedRoute = route;

                // GetNodes follows route.NodeIds order, OrderBy is stable so the order within a group is the same as before
                GatherRoute.Clear();
                // Groups are per route now (falls back to the node file's old GroupId)
                GatherRoute.AddRange(P.routeEditor.GetNodes(route).OrderBy(n => P.routeEditor.GetGroup(route, n)));

                var order = string.Join(", ", GatherRoute.Select(n => $"{n.NodeId} (G{P.routeEditor.GetGroup(route, n)})"));
                IceLogging.Verbose($"GatherRoute order: {order}", tag);
            }

            if (GatherRoute.Count == 0)
            {
                if (EzThrottler.Throttle("No nodes diagnostic", 5000))
                {
                    if (route == null)
                        IceLogging.Warning($"Route {Gather_Helper.GatherRoute.routeId} isn't loaded", tag);
                    else if (!P.routeEditor.Territories.ContainsKey(route.TerritoryId))
                        IceLogging.Warning($"Route {route.RouteId}: no node file is loaded for territory {route.TerritoryId}", tag);
                    else
                        IceLogging.Warning($"Route {route.RouteId}: none of its {route.NodeIds.Count} node(s) have data in territory {route.TerritoryId}. Map them in the route editor", tag);
                }
                return true;
            }

            // RouteIndex >= Count means we ran past the end of the list -> wrap to 0
            if (RouteIndex >= GatherRoute.Count)
                RouteIndex = 0;

            // Timed route + a marker on one of our node locations: retarget, and cancel any path to a different spot.
            // Runs BEFORE the IsBusy check so it can interrupt travel.
            if (IsTimedRoute() && TryGetTimedRouteIndex(out var timedIndex, out var timedLocation))
            {
                if (timedIndex != RouteIndex || timedLocation != ActiveLocationIndex)
                {
                    IceLogging.Debug($"Switching to route index {timedIndex} (node {GatherRoute[timedIndex].NodeId}), location {timedLocation}", tag);
                    RouteIndex = timedIndex;
                    ActiveLocationIndex = timedLocation;

                    if (P.navTask.IsBusy)
                    {
                        P.navTask.Abort();
                        TravelUtil.StopMoving();
                    }
                }
            }
            else
            {
                // No marker -> normal behavior
                ActiveLocationIndex = 0;
            }

            // Still pathing to the current target, so wait for the next pass
            if (P.navTask.IsBusy)
                return false;

            var currentNode = GatherRoute[RouteIndex];
            if (currentNode.Locations.Count == 0)
            {
                IceLogging.Warning($"Node {currentNode.NodeId} has no locations", tag);
                return true;
            }

            // Guard against a stale index when the node has fewer locations
            var locationIndex = ActiveLocationIndex < currentNode.Locations.Count ? ActiveLocationIndex : 0;
            var location = currentNode.Locations[locationIndex];

            TargetNodeId = currentNode.NodeId;

            // Distance > LoadRange means we're FARTHER than the load range, so keep traveling
            if (Player.DistanceTo(location.Position) > LoadRange)
            {
                TravelUtil.Gathering_TravelCheck(location);
                return false;
            }

            IceLogging.Debug("We're within range of all nodes, continuing on", tag);
            TravelUtil.StopMoving();

            var validNode = FindValidNode(currentNode.NodeId);

            if (EzThrottler.Throttle("IsNodeValid"))
                IceLogging.Debug($"Is Node Valid: {validNode != null}");

            if (validNode != null)
            {
                IceLogging.Debug("we're within range, checking travel kind now");
                P.taskManager.Enqueue(() => Travel_MoveAndInteract(validNode), "Checking Travel Kind");
                return true;
            }

            NodeCheckIndex = 0;
            IceLogging.Debug("We can't seem to find a node that is valid, so we're going to do an individual check in turn JUST to make sure");
            P.taskManager.Enqueue(() => Travel_IndividualCheck(), "Checking individual nodes");
            return true;
        }

        private static bool Travel_IndividualCheck()
        {
            const string tag = "Travel: Individual Check";

            var currentNode = GatherRoute[RouteIndex];
            TargetNodeId = currentNode.NodeId;
            var navtask = P.navTask;

            // Checked every location of this node group and none had a node up
            if (NodeCheckIndex >= currentNode.Locations.Count)
            {
                if (IsTimedRoute())
                {
                    IceLogging.Debug("We seem to have traveled to the route, and realized that there is no nodes existing whatsoever", tag);
                    IceLogging.Debug("Going to add it to the checked list and not look again till the next time window", tag);
                    Gather_Helper.GatheredTimedRoutes.Add(Gather_Helper.GatherRoute.routeId);

                    Gather_Helper.State = IceState.Start;
                    return true;
                }

                IceLogging.Debug("Checked all locations for this node group, moving to next route index", tag);
                TargetNodeId = null;
                RouteIndex += 1;
                NodeCheckIndex = 0;

                if (EzThrottler.Throttle("Else statement"))
                {
                    IceLogging.Debug($"Gather route count: {GatherRoute.Count}");
                    IceLogging.Debug("Moving to the next node");
                    IceLogging.Debug($"Route Index: {RouteIndex}");
                }

                return true;
            }

            if (navtask.IsBusy)
                return false;

            IceLogging.Verbose($"Checking location: {NodeCheckIndex}");
            var location = currentNode.Locations[NodeCheckIndex];
            var distanceToLoc = Player.DistanceTo(location.Position);

            if (EzThrottler.Throttle("Location message throttle"))
                IceLogging.Debug($"Distance to location: {distanceToLoc:N2}", tag);

            // Farther than the load range, so travel there first
            if (distanceToLoc > LoadRange)
            {
                TravelUtil.Gathering_TravelCheck(location);
                return false;
            }

            TravelUtil.StopMoving();

            // If we're here, that means that we're within load range. 
            var validNode = FindValidNode(currentNode.NodeId);
            if (validNode != null)
            {
                IceLogging.Debug("We've found a valid node! Time to pathfind/interact with it", tag);
                NodeCheckIndex = 0; // Reset for next time
                P.taskManager.Enqueue(() => Travel_MoveAndInteract(validNode), "Checking Travel Kind");
                return true;
            }

            IceLogging.Debug($"No valid node [ID: {currentNode.NodeId}] at location {NodeCheckIndex}, moving to next location", tag);
            NodeCheckIndex += 1;
            return false;
        }

        private static bool Travel_MoveAndInteract(IGameObject node)
        {
            const string tag = "Travel: Move -> Interact";

            if (P.navTask.IsBusy)
                return false;

            var currentNode = GatherRoute[RouteIndex];
            var targetLocation = currentNode.Locations.FirstOrDefault(x => x.Position == node.Position);

            if (targetLocation is null)
            {
                IceLogging.Error("We seem to be getting an invalid node???", tag);
                IceLogging.Error($"Current node: {currentNode.NodeId} doesn't seem to have a valid location. Please report this and the item you were trying to gather", tag);
                SchedulerMain.Fail($"Node {currentNode.NodeId} has no valid location");
                return true;
            }

            if (Player.DistanceTo(node) < 3.4)
            {
                _hiddenGpWaits = 0; // fresh approach to a node
                P.taskManager.Enqueue(() => InteractWithNode(currentNode.NodeId), "Interacting with node");
                return true;
            }

            // We still need to move closer to the node, so we're going to do that
            TravelUtil.Gathering_TravelToNode(targetLocation, currentNode.NodeId);
            return false;
        }

        private static bool InteractWithNode(uint nodeId)
        {
            GatherCommon.ClearPlan();

            var targetNode = Svc.Objects.FirstOrDefault(x => x.BaseId == nodeId && x.IsTargetable);

            var normalWindowReady = Svc.Condition[ConditionFlag.Gathering]
                && GenericHelpers.TryGetAddonMaster<Utilities.ExtraAddons.Gathering>("Gathering", out var gather)
                && gather.IsAddonReady;

            var collectableWindowReady = GenericHelpers.TryGetAddonMaster<GatheringMasterpiece>("GatheringMasterpiece", out var collectable)
                && collectable.IsAddonReady;

            if (normalWindowReady || collectableWindowReady)
            {
                Gather_Helper.HiddenRevealWait = null; // back in the node, the overlay can stop showing the wait
                IceLogging.Info($"Gathering window is now visible, continuing onto GatheringInteraction Task");
                RouteIndex += 1;
                return true;
            }

            if (targetNode == null)
            {
                IceLogging.Debug("Somehow we've gotten here, and we shouldn't be here. Adding 1 to the counter and returning");
                RouteIndex += 1;
                return true;
            }

            if (Player.IsJumping)
                return false;

            var nodeKind = Gather_Util.Sheet_RouteInfo[Gather_Helper.GatherRoute.routeId].Kind;

            if (GatherCommon.UseConsumables(nodeKind))
                return false;

            if (GatherCommon.UseCordial(nodeKind))
                return false;

            var requirement = Gather_Helper.GetGpRequirement();
            var allowedToInteract = requirement is not { } req || req.IsMet(Utils.GetGp());

            if (!allowedToInteract)
            {
                if (EzThrottler.Throttle("Waiting for gp???"))
                    IceLogging.Debug($"Waiting for gp to refill currently. . . currently at: {Utils.GetGp()}");

                return false;
            }

            if (EzThrottler.Throttle("Target + Interaction throttle"))
            {
                Utils.TargetgameObject(targetNode);
                Utils.InteractWithObject(targetNode);
            }

            return false;
        }

        #endregion

        #region Gathering

        private static unsafe bool GatheringInteraction()
        {
            const string tag = "Gather Route: Interaction";

            var routeSelected = Gather_Helper.GatherRoute;
            var routeId = routeSelected.routeId;
            var itemId = routeSelected.itemId;

            if (C.SafetyDelay_Gather && !EzThrottler.Throttle("Safety Throttle", C.Gather_DelayTimer))
                return false;

            if (EzThrottler.Throttle("Stopping movement, cause we shouldn't be running"))
                TravelUtil.StopMoving();

            // Progress is locked in by SyncProgress and only holds targeted items.
            // Not tracked (removed from the list mid-run) is treated the same as done.
            var progress = Gather_Helper.ItemProgress.FirstOrDefault(x => x.ItemId == itemId);
            if (progress == null || progress.IsComplete || Utils.GetFreeSlotCount() <= 1)
                return FinishItem(progress?.Mode, tag);

            if (!Svc.Condition[ConditionFlag.Gathering])
            {
                ReplayRecorder.EndNode("Gathering window closed");
                UpdateGatherBuffs();

                if (IsTimedRoute())
                    Gather_Helper.GatheredTimedRoutes.Add(routeId);

                return true;
            }

            ReplayRecorder.EnsureNode(itemId, routeId, GetRouteKind(routeId));
            ReplayRecorder.TrackExecuting(Svc.Condition[ConditionFlag.ExecutingGatheringAction]);

            // A gathering action is in flight, so nothing else can be sent. Count whatever we just cast and wait.
            if (Svc.Condition[ConditionFlag.ExecutingGatheringAction])
            {
                CountCompletedCast();
                return false;
            }

            if (GenericHelpers.TryGetAddonMaster<Utilities.ExtraAddons.Gathering>(out var gather) && gather.IsAddonReady)
                return HandleNormalGather(gather, itemId, progress.Remaining);

            if (GenericHelpers.TryGetAddonMaster<GatheringMasterpiece>(out var masterpiece) && masterpiece.IsAddonReady)
            {
                GatherCommon.HandleCollectable(masterpiece, progress.Remaining);
                return false;
            }

            if (GenericHelpers.TryGetAddonMaster<SelectYesno>(out var yesNo) && yesNo.IsAddonReady)
            {
                yesNo.Yes();
                return false;
            }

            // No window at all: the node closed or is transitioning (a revisit does this). Next window re-plans.
            GatherCommon.ClearPlan();
            return false;
        }

        private static unsafe bool HandleNormalGather(Utilities.ExtraAddons.Gathering gather, uint itemId, int remaining)
        {
            const string tag = "Gather Route: Interaction";

            var routeId = Gather_Helper.GatherRoute.routeId;

            if (EzThrottler.Throttle("Gathering Log Time"))
                IceLogging.Debug("Currently in a gathering state! And the gathering window is open", tag);

            // We're targeting a node that belongs to a different route, so close the window
            var currentTarget = Svc.Objects.LocalPlayer?.TargetObject;
            if (currentTarget != null)
            {
                var targetRoute = Gather_Util.Sheet_RouteInfo.FirstOrDefault(x => x.Value.NodeIds.Contains(currentTarget.BaseId));
                if (targetRoute.Key != routeId)
                {
                    if (EzThrottler.Throttle("Exiting Wrong Route"))
                    {
                        IceLogging.Verbose("We seem to be in a gathering window that doesn't contain this item, so we're just gonna get out of this...", tag);
                        Ecom_Handler.CloseWindow(gather.Base);
                    }
                    return false;
                }
            }

            ReplayRecorder.SetState((int)Utils.GetGp(), (int)gather.CurrentIntegrity, (int)gather.TotalIntegrity);
            RecordWindowItems(gather);

            if (gather.CurrentIntegrity == 0)
                return false;

            var goalItem = gather.GatheredItems.FirstOrDefault(x => x.ItemID == itemId && x.IsEnabled)
                           ?? gather.GatheredItems.FirstOrDefault(x => x.IsEnabled && IsGoalItem(x.ItemID, itemId))
                           // fallback to anything else on list that could be gathered.
                           ?? gather.GatheredItems.FirstOrDefault(x => x.IsEnabled && ItemInQueueList(x.ItemID));
            if (goalItem == null)
                return HandleMissingGoalItem(gather, itemId);

            // The skill was cast earlier and the goal item is in the window now, so it worked
            if (_hiddenCast && !_hiddenReported)
            {
                _hiddenReported = true;
                ReplayRecorder.Note("Hidden item is now in the window");
            }

            // Buff -> gather. Collectables have their own system, and timed nodes may be holding GP.
            if (!Gather_Helper.ShouldHoldGpForTimedNode() && !goalItem.IsCollectable)
            {
                var buffing = Utils.IsCrystal(itemId)
                    ? GatherCommon.Crystal_BuffCheck(gather.TotalIntegrity == gather.CurrentIntegrity)
                    : GatherCommon.PlanAndCheckBuffs(gather, GetRouteKind(routeId), goalItem.ItemID, goalItem.GatherChance, goalItem.BoonChance, goalItem.GatherAmount, remaining);

                if (buffing)
                    return false;
            }

            // One gather call per tick
            if (EzThrottler.Throttle($"Gathering Item: {goalItem.ItemID}"))
            {
                ReplayRecorder.NoteGather(goalItem.ItemID);
                goalItem.Gather();
            }

            return false;
        }

        /// <summary>Writes the window's item list to the replay. Only does real work when an item appears or disappears.</summary>
        private static void RecordWindowItems(Utilities.ExtraAddons.Gathering gather)
        {
            // ItemID is cheap to read, so the ids decide whether anything changed. The text nodes are only read when it did.
            var items = gather.GatheredItems.Where(x => x.ItemID != 0).ToList();
            var signature = string.Join(",", items.Select(x => x.ItemID));

            ReplayRecorder.WindowItems(signature, () => items.Select(x =>
            {
                try
                {
                    return new ReplayItemSlot
                    {
                        ItemId = x.ItemID,
                        Name = x.ItemName,
                        GatherChance = x.GatherChance,
                        BoonChance = x.BoonChance,
                        Amount = x.GatherAmount,
                        Hidden = x.IsHidden,
                        Rare = x.IsRare,
                        Collectable = x.IsCollectable,
                        Enabled = x.IsEnabled,
                    };
                }
                catch (Exception ex)
                {
                    // A text node that isn't there must never break gathering
                    IceLogging.Verbose($"Couldn't read window item {x.ItemID}: {ex.Message}", "Replay");
                    return new ReplayItemSlot { ItemId = x.ItemID, Name = $"Item {x.ItemID}" };
                }
            }).ToList());
        }

        private static bool IsGoalItem(uint gatheredItemId, uint goalItemId)
        {
            if (gatheredItemId == goalItemId)
                return true;

            if (!Gather_Util.Sheet_ItemInfo.TryGetValue(goalItemId, out var goalInfo))
                return false;

            // goalInfo is the reduce result; ReducedFromItemIds holds every source that feeds it
            return goalInfo.ReducedFromItemIds.Contains(gatheredItemId);
        }

        /// <summary>
        /// fallback to another item on the list if original item not there
        /// </summary>
        private static bool ItemInQueueList(uint gatheredItemId) =>
            Gather_Helper.ItemProgress.Any(p => !p.IsComplete && IsGoalItem(gatheredItemId, p.ItemId));

        private static bool HandleMissingGoalItem(Utilities.ExtraAddons.Gathering gather, uint itemId)
        {
            const string tag = "Gather Route: Interaction";

            var routeInfo = Gather_Util.Sheet_RouteInfo[Gather_Helper.GatherRoute.routeId];
            var hiddenItems = routeInfo.ItemIds.Where(x => Gather_Util.Sheet_ItemInfo[x].IsHidden).ToList();

            if (!HiddenUsed && gather.GatheredItems.Any(x => hiddenItems.Contains(x.ItemID)))
            {
                HiddenUsed = true;
                ReplayRecorder.Decision("HiddenFinder", "skipped: a hidden item is already in the window");
            }

            if (!Gather_Util.Sheet_ItemInfo.TryGetValue(itemId, out var itemInfo))
                return false;

            if (EzThrottler.Throttle("Throttle: Hidden Item"))
                IceLogging.Verbose("Hidden item wasn't found. .. and it exist in the sheets", tag);

            if (itemInfo.IsHidden)
            {
                if (CanCheckHidden(out var reason, out var detail))
                {
                    UseHiddenSkill();
                    return false;
                }

                ReplayRecorder.Decision("HiddenFinder", $"skipped: {reason}", detail);

                if (EzThrottler.Throttle("Hidden skill skipped log", 2000))
                    IceLogging.Debug($"Hidden goal item missing, skill not used: {reason} {detail}", tag);

                // Only short on GP: leave the node, wait for it, then come back and use the skill
                if (reason == NotEnoughGpReason && TryLeaveNodeForGp(gather))
                    return true;
            }

            // For some reason or another, we need to just gather the crystals (probably not available)
            // Skip any we're capped on as its a hard cap and can gather
            var crystal = gather.GatheredItems.FirstOrDefault(x => Utils.IsCrystal(x.ItemID) && x.IsEnabled && !Utils.IsCrystalCapped(x.ItemID));
            if (crystal != null)
            {
                ReplayRecorder.Decision("Goal item", "missing: gathering a crystal instead");

                if (EzThrottler.Throttle($"Gathering Backup: {crystal.ItemID}"))
                    crystal.Gather();

                IceLogging.Verbose($"We found a crystal to fallback on, gathering that ({crystal.ItemID})", tag);
                return false;
            }

            // WELL WE NEED TO GATHER SOMETHING... OR. HERE ME OUT. We just abandon and error
            ReplayRecorder.Note("No goal item, hidden item or crystal available, stopping");
            IceLogging.Error("No backup item could be found (aka crystals?) and no actual. . . hidden item can be found. So we gonna skeet out :fguns:", tag);
            SchedulerMain.DisablePlugin();
            return true;
        }

        #endregion

        #region Gathering Buffs

        /// <summary>Runs when the node/item is done.</summary>
        private static void UpdateGatherBuffs()
        {
            HiddenUsed = false;
            _toggleHidden = false;
            _hiddenCast = false;
            _hiddenReported = false;
            GatherCommon.Reset();
        }

        private static void CountCompletedCast()
        {
            if (_toggleHidden)
            {
                HiddenUsed = true;
                _toggleHidden = false;
            }

            GatherCommon.CountCompletedCast();
        }

        private static unsafe bool CanCheckHidden(out string reason, out string detail)
        {
            reason = "";
            detail = "";

            if (HiddenUsed)
            {
                reason = "already used on this node";
                return false;
            }

            var am = ActionManager.Instance();
            if (am is null)
            {
                reason = "action manager unavailable";
                return false;
            }

            var actionInfo = Gather_Util.GathActionDict[GatherBuffId.HiddenFinder];
            var actionId = actionInfo.ClassAction[Player.Job].ActionId;

            // GP first: the game's action status also fails on low GP, which would hide the real reason
            var gp = Utils.GetGp();

            // gp < RequiredGp reads "we have less than the cost"
            if (gp < actionInfo.RequiredGp)
            {
                reason = NotEnoughGpReason;
                detail = $"have {gp}, need {actionInfo.RequiredGp}";
                return false;
            }

            var status = am->GetActionStatus(ActionType.Action, actionId, checkRecastActive: false, checkCastingActive: false);
            if (status != 0)
            {
                reason = "action not usable right now";
                detail = $"status {status}";
                return false;
            }

            return true;
        }

        private const string NotEnoughGpReason = "not enough GP";

        /// <summary>
        /// Closes the node and queues: wait for the window to close -> wait for the hidden skill's GP -> interact with the same node again.
        /// False (and nothing queued) when waiting can't help: max GP is below the cost, we already waited too often here, or there's no target.
        /// </summary>
        private static unsafe bool TryLeaveNodeForGp(Utilities.ExtraAddons.Gathering gather)
        {
            const string tag = "Gather Route: Hidden GP wait";

            var needGp = (float)Gather_Util.GathActionDict[GatherBuffId.HiddenFinder].RequiredGp;
            var maxGp = Utils.MaxGp();

            if (maxGp < needGp)
            {
                ReplayRecorder.Decision("HiddenFinder", "won't wait for GP: max GP is below the cost", $"max {maxGp}, need {needGp}");
                return false;
            }

            if (_hiddenGpWaits >= MaxHiddenGpWaits)
            {
                ReplayRecorder.Decision("HiddenFinder", "won't wait for GP again", $"already waited {_hiddenGpWaits} times on this node");
                return false;
            }

            var target = Svc.Objects.LocalPlayer?.TargetObject;
            if (target == null || target.ObjectKind != ObjectKind.GatheringPoint)
                return false;

            var nodeId = target.BaseId;
            var nodeKind = GetRouteKind(Gather_Helper.GatherRoute.routeId);

            _hiddenGpWaits += 1;

            // Lets the overlay show why we're standing here (GetGpRequirement picks it up)
            Gather_Helper.HiddenRevealWait = (Gather_Helper.GatherRoute.routeId, Gather_Helper.GatherRoute.itemId, needGp);

            IceLogging.Info($"Hidden goal item isn't showing and we only have {Utils.GetGp()} GP. Leaving node {nodeId} to wait for {needGp} GP, then coming back", tag);
            ReplayRecorder.Decision("HiddenFinder", "leaving node to wait for GP", $"have {Utils.GetGp()}, need {needGp}");
            ReplayRecorder.EndNode("Left node to wait for hidden-item GP");

            // Not the normal "window closed" path on purpose: that would mark a timed route as gathered.
            UpdateGatherBuffs();
            Ecom_Handler.CloseWindow(gather.Base);

            // InteractWithNode moves RouteIndex forward once the window opens, and it already did on the first visit.
            // Step back so the re-visit lands on this same node group instead of skipping the next one.
            if (RouteIndex > 0)
                RouteIndex -= 1;

            P.taskManager.EnqueueMulti(
                new(() => WaitForNodeExit(), "Hidden GP wait: leaving node"),
                new(() => WaitForHiddenGp(needGp, nodeKind), "Hidden GP wait: waiting for GP"),
                new(() => InteractWithNode(nodeId), "Hidden GP wait: re-interacting with node"));

            return true;
        }

        private static unsafe bool WaitForNodeExit()
        {
            if (!Svc.Condition[ConditionFlag.Gathering])
                return true;

            // Close request got eaten (throttle/transition), try again
            if (GenericHelpers.TryGetAddonMaster<Utilities.ExtraAddons.Gathering>(out var gather) && gather.IsAddonReady)
                Ecom_Handler.CloseWindow(gather.Base);

            return false;
        }

        private static bool WaitForHiddenGp(float needGp, GatherNodeKind nodeKind)
        {
            // Max GP can drop (gear swap), don't wait for something we'll never reach
            var target = Math.Min(needGp, Utils.MaxGp());

            if (Utils.GetGp() >= target)
            {
                Gather_Helper.HiddenRevealWait = null;
                IceLogging.Debug($"GP is back up to {Utils.GetGp()}, going back into the node", "Gather Route: Hidden GP wait");
                return true;
            }

            // Same cordial rules as walking up to a node
            GatherCommon.UseCordial(nodeKind);

            if (EzThrottler.Throttle("Hidden GP wait log", 5000))
                IceLogging.Debug($"Waiting for GP for the hidden skill: {Utils.GetGp()}/{target}", "Gather Route: Hidden GP wait");

            return false;
        }

        private static unsafe void UseHiddenSkill()
        {
            var actionInfo = Gather_Util.GathActionDict[GatherBuffId.HiddenFinder];
            var actionId = actionInfo.ClassAction[Player.Job].ActionId;

            if (EzThrottler.Throttle("Use buff", 100))
            {
                IceLogging.Verbose("Using the hidden skill", "Gathering Action");

                if (!_hiddenCast)
                {
                    _hiddenCast = true;
                    ReplayRecorder.BuffCast(GatherBuffId.HiddenFinder.ToString(), $"GP {Utils.GetGp()}");
                }

                ActionManager.Instance()->UseAction(ActionType.Action, actionId);
            }

            _toggleHidden = true;
        }

        #endregion

    }
}