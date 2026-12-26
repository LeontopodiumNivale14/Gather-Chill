using ECommons.GameHelpers;
using ECommons.Throttlers;
using GatherChill.IPC;
using GatherChill.Utilities.Tools;
using GatherChill.Utilities.Utility;
using System.Threading;
using System.Threading.Tasks;

namespace GatherChill.Utilities.Traveling;

// Movement and zone travel through MappingTheRealm. The travel tasks use this when the plugin is loaded, and navmesh when it isn't.
public static partial class TravelUtil
{
    /// <summary>True when MappingTheRealm does our moving, false for navmesh.</summary>
    public static bool MovesWithMappingTheRealm => UseMappingTheRealm;
    private static bool UseMappingTheRealm => P.mappingTheRealm.Installed && P.mappingTheRealm.IsAvailable;

    // Only one route runs at a time, whichever task started it.
    // Getting stuck is MappingTheRealm's job: it re-paths by itself, and cancelling the route would only get in its way.
    private static Task? route;
    private static CancellationTokenSource? routeCancel;
    private static Vector3 routeTarget;
    private static int routeFailures; // in a row
    private static bool flightArrived;
    private static long mountGiveUpAt;

    private const int MaxZoneFailures = 3;

    /// <summary>
    /// Zone MappingTheRealm couldn't get us to, so the old teleport steps are used for it instead. 0 when there isn't one.
    /// </summary>
    public static uint ZoneTravelGaveUpOn { get; set; }

    private static CancellationTokenSource? singleMoveCancel;
    private const int MaxMoveOnceTries = 4;

    /// <summary>
    /// One-off move for buttons, outside of the task managers. Replaces whatever move was started this way before.<br></br>
    /// Uses MappingTheRealm, or navmesh when it isn't loaded.
    /// </summary>
    public static void MoveOnce(Vector3 pos, bool fly)
    {
        StopRoute();

        if (UseMappingTheRealm)
        {
            P.navmesh.Stop();
            singleMoveCancel = new();
            var token = singleMoveCancel.Token;
            _ = Svc.Framework.Run(() => MoveOnceAsync(pos, fly, token));
        }
        else if (P.navmesh.Installed)
            P.navmesh.PathfindAndMoveTo(pos, fly);
        else
            Svc.Chat.PrintError("[Gather & Chill] Moving needs MappingTheRealm or vnavmesh, and neither is enabled.");
    }

    private static async Task MoveOnceAsync(Vector3 pos, bool fly, CancellationToken token)
    {
        const string tag = "MappingTheRealm: Move Once";
        try
        {
            for (int attempt = 1; ; attempt++)
            {
                // A route that just ended takes a moment to wind down, and MappingTheRealm refuses a new one until then
                for (int tick = 0; tick < 120 && P.mappingTheRealm.IsPathing(); tick++)
                    await Svc.Framework.DelayTicks(1, token);

                if (attempt == 1 && fly && !Svc.Condition[ConditionFlag.Diving])
                    pos = LandingSpot(pos);

                var startedAt = Player.Position;
                IceLogging.Debug($"{(fly ? "Flying" : "Walking")} to {pos:N2}", tag);
                try
                {
                    await P.mappingTheRealm.MoveToAsync(pos, fly, token);
                    break;
                }
                // A missed jump or drop ends the whole route, but a new one from where we ended up usually works.
                // If we didn't get anywhere, trying again won't help.
                catch (InvalidOperationException ex) when (attempt < MaxMoveOnceTries && Vector3.Distance(startedAt, Player.Position) > 1f)
                {
                    IceLogging.Warning($"Route ended early, continuing from here (try {attempt} of {MaxMoveOnceTries}): {ex.Message}", tag);
                }
            }

            IceLogging.Debug("Arrived", tag);
        }
        catch (OperationCanceledException)
        {
            IceLogging.Debug("Cancelled", tag);
        }
        catch (Exception ex)
        {
            IceLogging.Error($"Couldn't move to {pos:N2}: {ex}", tag);
        }
    }

    // Fans sit at the node's height, which can be a good bit above the ground.
    // MappingTheRealm won't fly anywhere that's more than 0.5 from ground it can land on, so aim for the ground itself.
    private static Vector3 LandingSpot(Vector3 pos)
    {
        var above = pos + new Vector3(0, 1f, 0);
        return P.mappingTheRealm.GetFloor(above, false, 0.5f)
            ?? P.mappingTheRealm.GetFloor(above, false, 2f)
            ?? pos;
    }

    /// <summary>
    /// Cancels our MappingTheRealm route and stops the character. Does nothing if we don't have one.
    /// </summary>
    public static void StopRoute()
    {
        var cancel = routeCancel;
        ClearRoute();
        routeFailures = 0;
        flightArrived = false;
        mountGiveUpAt = 0;
        cancel?.Cancel();

        singleMoveCancel?.Cancel();
        singleMoveCancel = null;
    }

    /// <summary>Stops whatever is moving us, MappingTheRealm or navmesh. Safe to call when either isn't loaded.</summary>
    public static void StopMoving()
    {
        StopRoute();
        P.navmesh.Stop();
    }

    private static void ClearRoute()
    {
        route = null;
        routeCancel = null;
    }

    private static bool StartRoute(Vector3 target, string tag, Func<CancellationToken, Task> start, bool needsMesh = true)
    {
        if (needsMesh && !P.mappingTheRealm.IsReady())
        {
            if (EzThrottler.Throttle("Waiting on MappingTheRealm", 1000))
                IceLogging.Debug($"Waiting for MappingTheRealm to be ready: {P.mappingTheRealm.GetNavigationStatus()}", tag);

            return false;
        }

        // A route that was just cancelled takes a moment to wind down, and a new one is refused until then
        if (P.mappingTheRealm.IsPathing())
        {
            if (EzThrottler.Throttle("Waiting on the previous route", 1000))
                IceLogging.Debug("Waiting for the previous route to end", tag);

            return false;
        }

        if (!EzThrottler.Throttle("Starting MappingTheRealm route"))
            return false;

        IceLogging.Debug($"Starting route to {target:N2}", tag);
        routeTarget = target;
        routeCancel = new();
        route = start(routeCancel.Token);
        return true;
    }

    // True when the route reached its end. A failed one is only logged, the caller starts a new one on a later tick.
    private static bool FinishRoute(string tag)
    {
        var finished = route!;
        ClearRoute();

        if (finished.IsCompletedSuccessfully)
        {
            routeFailures = 0;
            return true;
        }

        routeFailures++;
        IceLogging.Warning($"Route to {routeTarget:N2} ended early (attempt {routeFailures}): {finished.Exception?.GetBaseException().Message ?? "cancelled"}", tag);
        return false;
    }

    /// <summary>Walks to a spot, or swims there when we're underwater.</summary>
    private static bool MoveTo_MappingTheRealm(Vector3 pos, bool swim, bool waitForBusy, float distance)
    {
        string tag = swim ? "MappingTheRealm: Swim -> Destination" : "MappingTheRealm: Ground -> Destination";

        float DistanceTo(Vector3 target) => swim ? Player.DistanceTo(target) : Player.DistanceTo(new Vector2(target.X, target.Z));

        if (route == null)
        {
            var startDistance = DistanceTo(pos);
            if (startDistance < distance)
            {
                IceLogging.Verbose("We're already close enough to our destination, continuing on", tag);
                StopRoute();
                return true;
            }

            // Mounting up halfway can end the route early, so get it out of the way first
            bool wantMount = C.UseMount && Player.CanMount && !MountBlacklist && !Player.Mounted
                && startDistance > C.Mount_MinDistance && startDistance >= C.Mount_DismountDistance;
            if (wantMount)
            {
                if (mountGiveUpAt == 0)
                    mountGiveUpAt = Environment.TickCount64 + 5000;

                if (Environment.TickCount64 < mountGiveUpAt)
                {
                    if (EzThrottler.Throttle("Mounting before the route"))
                        Utils.MountAction();

                    return false;
                }
            }

            if (StartRoute(pos, tag, token => P.mappingTheRealm.MoveToAsync(pos, swim, token)))
                mountGiveUpAt = 0;

            return false;
        }

        // The caller picks a new random spot every tick, so measure against the one we started with
        var currentDistance = DistanceTo(routeTarget);

        if (route.IsCompleted)
        {
            if (FinishRoute(tag) && currentDistance <= distance)
            {
                IceLogging.Debug($"Route finished {currentDistance:N2} from the destination, continuing on", tag);
                return true;
            }

            return false;
        }

        // Only told to get within range, so don't wait for the route to finish
        if (!waitForBusy && currentDistance <= distance)
        {
            IceLogging.Debug("We're within stopping distance, so stopping the route", tag);
            StopRoute();
            return true;
        }

        if (currentDistance < C.Mount_DismountDistance && Player.Mounted)
            Utils.Dismount();

        return false;
    }

    private static bool FlyTo_MappingTheRealm(Vector3 pos, bool waitForBusy, float distance, bool stayMounted)
    {
        const string tag = "MappingTheRealm: Flying -> Destination";

        if (MountBlacklist)
        {
            StopRoute();
            return true;
        }

        if (route == null)
        {
            // pos is a new random spot every tick, so once we've arrived that's settled
            if (flightArrived || Player.DistanceTo(new Vector2(pos.X, pos.Z)) < distance)
            {
                flightArrived = true;

                if (Player.Mounted && !stayMounted)
                {
                    Utils.Dismount();
                    return false;
                }

                if (Player.IsJumping)
                    return false;

                StopRoute();
                return true;
            }

            if (!Player.Mounted)
            {
                if (EzThrottler.Throttle("Telling us to mount"))
                    Utils.MountAction();

                return false;
            }

            var target = Svc.Condition[ConditionFlag.Diving] || !P.mappingTheRealm.IsReady() ? pos : LandingSpot(pos);
            if (StartRoute(target, tag, token => P.mappingTheRealm.MoveToAsync(target, true, token)))
                IceLogging.DestinationLogs.Log(target);

            return false;
        }

        if (route.IsCompleted)
        {
            if (FinishRoute(tag))
                flightArrived = true;

            return false;
        }

        if (!waitForBusy && Player.DistanceTo(routeTarget) <= distance)
        {
            StopRoute();
            flightArrived = true;
            return false;
        }

        // Off the mount: either we've just landed, or something knocked us off and we start over (which mounts us up again)
        if (!Player.Mounted)
        {
            bool landed = Player.DistanceTo(new Vector2(routeTarget.X, routeTarget.Z)) < 5f;
            StopRoute();
            flightArrived = landed;
        }

        return false;
    }

    /// <summary>
    /// Gets within range of a point in the zone we're in, without teleporting. Call every tick, true once we're there.
    /// </summary>
    private static bool MoveNear_MappingTheRealm(Vector3 pos, float range, bool stayOnFoot, string tag)
    {
        if (Player.DistanceTo(pos) < range)
        {
            StopRoute();
            return true;
        }

        if (route == null)
        {
            // Underwater there's no ground to plan over, so swim at it and stop once we're in range (check above)
            if (Svc.Condition[ConditionFlag.Diving])
            {
                StartRoute(pos, tag, token => P.mappingTheRealm.MoveToAsync(pos, true, token));
                return false;
            }

            var territory = Player.Territory.RowId;
            var options = MountOptions() with
            {
                UseMount = C.UseMount && !stayOnFoot && !MountBlacklist,
                UseFlight = stayOnFoot ? false : null,
                UseAetherytes = false,
                UseAethernet = false,
                UseWarps = false,
                UseChocoboPorter = false,
            };

            // A bit inside of the range, so stopping right on the edge still counts
            StartRoute(pos, tag, token => P.mappingTheRealm.PathToAreaAsync(territory, pos, range * 0.85f, true, token, options));
            return false;
        }

        if (route.IsCompleted)
            FinishRoute(tag);

        return false;
    }

    // Our own mount settings, so MappingTheRealm uses the same mount we would
    private static MovementOptions MountOptions() => new()
    {
        UseMount = C.UseMount,
        UseMountRoulette = C.MountId == 0,
        MountId = C.MountId == 0 ? null : C.MountId,
        MinMountDistance = (uint)Math.Max(0, C.Mount_MinDistance),
    };

    /// <summary>
    /// True when MappingTheRealm should take us to this zone, false to use the old teleport steps.
    /// </summary>
    public static bool CanTravelToZone(uint territory) => UseMappingTheRealm && ZoneTravelGaveUpOn != territory;

    /// <summary>
    /// Goes to another zone: teleports, aethernet, zone borders and whatever else MappingTheRealm needs.<br></br>
    /// Heads for the given spot, so it picks the aetheryte that's best for it, but only until we're in the zone. Gathering takes over from there.
    /// </summary>
    public static bool Task_TravelToZone(uint territory, Vector3? headFor)
    {
        const string tag = "MappingTheRealm: Zone Travel";

        if (Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51] || !Player.Available)
            return false;

        if (Player.Territory.RowId == territory)
        {
            IceLogging.Debug("We've arrived in the right zone", tag);
            StopRoute();
            return true;
        }

        // Unloaded while we were on our way: Task_Teleport picks the old steps on its next pass
        if (!UseMappingTheRealm)
        {
            StopRoute();
            return true;
        }

        if (route == null)
        {
            if (routeFailures >= MaxZoneFailures)
            {
                IceLogging.Error($"MappingTheRealm couldn't get us to zone {territory} after {routeFailures} tries, using the normal teleport instead", tag);
                ZoneTravelGaveUpOn = territory;
                StopRoute();
                return true;
            }

            // Give a failed try a moment before the next one
            if (Player.IsBusy || (routeFailures > 0 && !EzThrottler.Check("Zone travel retry")))
                return false;

            // The zone we're leaving might not have a mesh, and a teleport doesn't need one
            var options = MountOptions();
            if (headFor is { } spot)
                StartRoute(spot, tag, token => P.mappingTheRealm.PathToAreaAsync(territory, spot, 50f, false, token, options), needsMesh: false);
            else
                StartRoute(Vector3.Zero, tag, token => P.mappingTheRealm.PathToTerritoryAsync(territory, token, options), needsMesh: false);

            return false;
        }

        // Ended without us being in the zone, so that's a failed try even if it says it's done
        if (route.IsCompleted)
        {
            if (FinishRoute(tag))
                routeFailures = MaxZoneFailures;

            EzThrottler.Throttle("Zone travel retry", 3000, true);
        }

        return false;
    }

    /// <summary>
    /// Gets within range of something in the zone we're in, with MappingTheRealm or navmesh. Call every tick until you're close enough.
    /// </summary>
    public static void MoveNear(Vector3 pos, bool fly, float range)
    {
        if (UseMappingTheRealm)
        {
            MoveNear_MappingTheRealm(pos, range, false, "MappingTheRealm: Move Near");
            return;
        }

        StopRoute();
        if (P.navmesh.Installed && P.navmesh.IsReady() && !P.navmesh.IsRunning() && EzThrottler.Throttle("Navmesh: Move Near", 1000))
            P.navmesh.PathfindAndMoveCloseTo(pos, fly, range);
    }
}
