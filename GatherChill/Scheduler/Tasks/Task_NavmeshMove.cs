using Dalamud.Game.ClientState.Conditions;
using ECommons.GameHelpers;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using GatherChill.Utilities.Tools;
using GatherChill.Utilities.Traveling;
using GatherChill.Utilities.Utility;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;

namespace GatherChill.Scheduler.Tasks
{
    internal class Task_NavmeshMove
    {
        public static bool TeleportToArea(uint aetheryteId)
        {
            const string tag = "Navmesh: Teleporting";

            if (TravelUtil.Aethernet.TryGetValue(aetheryteId, out var aetherInfo))
            {
                var territoryId = aetherInfo.TerritoryId;
                var currentTerritory = Player.Territory.RowId;
                if (Player.Available)
                {
                    if (currentTerritory == territoryId)
                    {
                        IceLogging.Verbose("We are currently in the correct territory, continuing on", tag);
                        return true;
                    }
                    else
                    {
                        bool isBusy = Player.IsBusy;
                        bool inBetweenAreas = Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51];

                        if (!isBusy && !inBetweenAreas)
                        {
                            InvokeTeleport(aetheryteId, territoryId, tag);
                        }
                        else
                        {
                            if (EzThrottler.Throttle("Waiting for teleport", 1000))
                                IceLogging.Verbose("Waiting for teleport to finish so we can check the state..", tag);
                        }
                    }
                }
            }
            else
            {
                if (EzThrottler.Throttle("Aethernet Teleport Error", 2000))
                    IceLogging.Error($"No aetheryte was found under ID: [{aetheryteId}]", tag);
            }

            return false;
        }
        private static unsafe void InvokeTeleport(uint aetheryteId, uint territoryId, string tag)
        {
            if (EzThrottler.Throttle("Attempting to teleport"))
            {
                IceLogging.Verbose($"Initializing the teleport to: {territoryId}", tag);
                Telepo.Instance()->Teleport(aetheryteId, 0);
            }
        }
        public static bool Task_GroundToAetheryte(Vector3 pos, Vector3 aetheryte, bool waitForBusy = true, float distance = 2.0f)
        {
            const string tag = "Navmesh: Ground Move";

            if (TravelUtil.MovesWithMappingTheRealm)
            {
                if (Player.DistanceTo(aetheryte) <= distance)
                {
                    TravelUtil.StopRoute();
                    return true;
                }

                TravelUtil.MoveNear(aetheryte, false, distance);
                return false;
            }

            if (!P.navmesh.Installed)
            {
                IceLogging.Info("We seem to be missing navmesh... so we're just going to exit here", tag);
                return true;
            }
            else if (P.navmesh.IsRunning())
            {
                if (Player.IsMoving && waitForBusy)
                {
                    if (EzThrottler.Throttle("Throttle message tehe"))
                        IceLogging.Verbose("We're currently moving, and we were told to wait for us to NOT be moving so... yeah, we waiting", tag);

                    return false;
                }
                else if (!waitForBusy && (Player.DistanceTo(aetheryte) <= distance))
                {
                    if (EzThrottler.Throttle("Telling navmesh to stop"))
                    {
                        IceLogging.Verbose("We're within stopping distance, so stopping navmesh", tag);
                        P.navmesh.PathStop();
                    }
                }
            }
            else if (!P.navmesh.IsReady())
            {
                if (EzThrottler.Throttle("Waiting on navmesh", 1000))
                {
                    var navProgress = P.navmesh.BuildProgress();
                    IceLogging.Debug($"Waiting for navmesh to finish building. Currently at: {navProgress:N2}", tag);
                }
            }
            else if (!P.navmesh.IsRunning())
            {
                if (Player.DistanceTo(aetheryte) <= distance)
                {
                    IceLogging.Verbose("We've met the distance threshold, continuing on", tag);
                    return true;
                }
                else
                {
                    if (EzThrottler.Throttle("Telling navmesh to start"))
                    {
                        P.navmesh.SetTolerance(0.25f);
                        IceLogging.Verbose("We're setting the tolerance to 0.25f here", tag);
                        P.navmesh.PathfindAndMoveTo(pos, false);
                    }
                }
            }

            return false;
        }
        public const uint ElysionTerritory = 1073;

        private static DateTime elysionDeadline;
        private static DateTime elysionInteractedAt;

        public static void BeginElysionEntry()
        {
            elysionDeadline = DateTime.Now.AddMinutes(3);
            elysionInteractedAt = DateTime.MinValue;
        }

        // Elysion has no aetheryte; it's entered through an object at Base Omicron in Ultima Thule
        public static bool EnterElysion()
        {
            const string tag = "Navmesh: Entering Elysion";
            const uint UltimaThule = 960;
            const uint EntryObjectId = 2013074;
            const float interactDistance = 4;
            var standPos = new Vector3(304.34f, 483.48f, 143.11f);

            if (Player.Territory.RowId == ElysionTerritory)
                return true;

            if (Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51])
                return false;

            if (DateTime.Now > elysionDeadline)
            {
                IceLogging.Error("Couldn't get into Elysion in time, stopping", tag);
                SchedulerMain.Fail("Couldn't get into Elysion");
                return true;
            }

            // Only our own prompt: an unrelated Yes/No (party invite etc.) must not be confirmed
            if (DateTime.Now - elysionInteractedAt < TimeSpan.FromSeconds(10)
                && GenericHelpers.TryGetAddonMaster<SelectYesno>(out var yesNo) && yesNo.IsAddonReady)
            {
                if (EzThrottler.Throttle("Confirming Elysion travel"))
                    yesNo.Yes();
                return false;
            }

            if (Player.Territory.RowId != UltimaThule || Player.IsBusy)
                return false;

            var entry = Svc.Objects.FirstOrDefault(x => x.BaseId == EntryObjectId);
            if (entry != null && Player.DistanceTo(entry) <= interactDistance)
            {
                TravelUtil.StopMoving();

                if (Player.Mounted)
                {
                    Utils.Dismount();
                    return false;
                }

                if (EzThrottler.Throttle("Interacting with Elysion entry", 1000))
                {
                    IceLogging.Verbose("Interacting with the Elysion entry", tag);
                    Utils.TargetgameObject(entry);
                    Utils.InteractWithObject(entry);
                    elysionInteractedAt = DateTime.Now;
                }
                return false;
            }

            TravelUtil.MoveNear(entry?.Position ?? standPos, true, interactDistance - 1);
            return false;
        }

        /*
        public static unsafe bool EnterElysion()
        {
            const string tag = "Navmesh: Entering Elysion";
            const uint UltimaThule = 960;
            const uint EntryObjectId = 2013074;
            const float interactDistance = 4;
            var standPos = new Vector3(304.34f, 483.48f, 143.11f);

            if (Player.Territory.RowId == ElysionTerritory)
                return true;

            if (Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51])
                return false;

            // Only our own prompt: an unrelated Yes/No (party invite etc.) must not be confirmed
            if (DateTime.Now - elysionInteractedAt < TimeSpan.FromSeconds(10) && GenericHelpers.TryGetAddonMaster<SelectYesno>(out var yesNo) && yesNo.IsAddonReady)
            {
                if (EzThrottler.Throttle("Confirming Elysion travel"))
                    yesNo.Yes();
                return false;
            }

            var entry = Svc.Objects.FirstOrDefault(x => x.BaseId == EntryObjectId);
            if (entry != null && Player.DistanceTo(entry) <= interactDistance)
            {
                if (P.navmesh.IsRunning())
                    P.navmesh.Stop();

                if (Player.Mounted)
                {
                    Utils.Dismount();
                    return false;
                }

                if (EzThrottler.Throttle("Interacting with Elysion entry", 1000))
                {
                    IceLogging.Verbose("Interacting with the Elysion entry", tag);
                    Utils.TargetgameObject(entry);
                    Utils.InteractWithObject(entry);
                    elysionInteractedAt = DateTime.Now;
                }
                return false;
            }

            if (!P.navmesh.IsReady() || P.navmesh.IsRunning())
                return false;

            if (EzThrottler.Throttle("Moving to Elysion Entry", 1000))
            {
                IceLogging.Verbose("We're not close enough to the elysion person, so we're queueing it up moving to", tag);
                P.navmesh.PathfindAndMoveCloseTo(entry?.Position ?? standPos, true, interactDistance - 1);
            }
        }
        */

        public static unsafe bool LeaveIdyllshire(uint aetherShard)
        {
            const string tag = "Navmesh: Using Aethernet";

            var DrivanianHinterlands = 399;
            var destinationShard = 92;
            var interactDistance = 11;

            if (TravelUtil.Aethernet.TryGetValue(aetherShard, out var goalShard))
            {
                var agent = AgentTelepotTown.Instance();
                if (Player.Territory.RowId == DrivanianHinterlands)
                {
                    IceLogging.Debug("We've reached our destination", tag);
                    return true;
                }
                if (agent != null && agent->Data != null)
                {
                    if (EzThrottler.Throttle("Finding proper aethernet", 1000))
                    {
                        var data = agent->Data;

                        for (byte i = 0; i < data->AetheryteCount; i++)
                        {
                            var entry = data->Entries[i];
                            if (entry.AetheryteId == destinationShard)
                            {
                                IceLogging.Verbose($"We found the destination we were looking for: [{aetherShard}]. Initializing teleport", tag);
                                agent->TeleportToAetheryte(i);
                            }
                        }
                    }
                }
                else if (GenericHelpers.TryGetAddonMaster<SelectString>(out var selectString) && selectString.IsAddonReady)
                {
                    // This is always going to be the top entry for aethernet travel, so can just hardcode this (can't wait for evercold to bite me in the ass for this)
                    var menu = selectString.Entries[0];
                    if (EzThrottler.Throttle("Selecting entry"))
                    {
                        IceLogging.Verbose("Selecting the aethernet selection from the select string", tag);
                        menu.Select();
                    }

                }
                else
                {
                    var aethernet = Svc.Objects.Where(x => x.BaseId == aetherShard).FirstOrDefault();
                    bool validShard = aethernet != null;
                    bool interactable = validShard && Player.DistanceTo(aethernet.Position) <= interactDistance;

                    if (aethernet != null && Player.DistanceTo(aethernet) <= 11)
                    {
                        TravelUtil.StopRoute();

                        if (Player.Mounted || Player.IsJumping)
                        {
                            Utils.Dismount();
                            return false;
                        }
                        else if (!Player.IsBusy)
                        {
                            if (EzThrottler.Throttle("Selecting aetheryte"))
                                IceLogging.Verbose("Selecting the aetheryte for travel", tag);

                            Utils.TargetgameObject(aethernet);
                            Utils.InteractWithObject(aethernet);
                        }
                    }
                    else
                    {
                        if (EzThrottler.Throttle("Targeting aethershard"))
                        {
                            IceLogging.Debug($"Waiting... Shard Valid? {validShard} | Interact Distance? {interactable}", tag);
                            if (aethernet != null)
                            {
                                IceLogging.Debug($"{Player.DistanceTo(aethernet)} <= {interactDistance}", tag);
                            }
                        }
                        if (aethernet != null && !Player.IsBusy)
                            TravelUtil.MoveNear(aethernet.Position, false, interactDistance);
                    }
                }
            }
            else
            {
                bool goalValid = TravelUtil.Aethernet.ContainsKey(aetherShard);

                if (EzThrottler.Throttle("Error Aethernet", 1000))
                    IceLogging.Error($"We... seem to be missing aethernet info. Goal Shard [MoveTo] = {goalValid}", tag);
            }

            return false;
        }
    }
}
