using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using ECommons.ExcelServices;
using ECommons.GameHelpers;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using GatherChill.Scheduler;
using GatherChill.Utilities.GatheringHelpers;
using GatherChill.Utilities.Tools;
using System.Collections.Generic;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;
using static GatherChill.ConfigFiles.Config;
using static GatherChill.Ui.Tables.Table_Items;

namespace GatherChill.Utilities.Utility;

public static partial class Utils
{
    public static unsafe void MountAction()
    {
        bool useMount = C.MountId != 0 && PlayerState.Instance()->IsMountUnlocked(C.MountId);

        if (!Player.IsCasting && !Player.Mounting)
        {
            if (useMount)
            {
                ActionManager.Instance()->UseAction(ActionType.Mount, C.MountId);
                IceLogging.Info($"Attempting to mount: {C.MountName}");
            }
            else
            {
                ActionManager.Instance()->UseAction(ActionType.GeneralAction, 9);
                IceLogging.Info($"Resorting to using the mount roulette");
            }
        }
        /*
        if (!Player.IsCasting && !Player.Mounting)
        {
            ActionManager.Instance()->UseAction(ActionType.GeneralAction, 9);
        }
        */
    }
    public static unsafe void Dismount()
    {
        if (Player.Mounted)
        {
            ActionManager.Instance()->UseAction(ActionType.GeneralAction, 9);
        }
    }
    private const uint EventItemStart = 2_000_000;
    internal static bool TryResolveQuality(uint itemId, ItemQuality quality, out bool hq)
    {
        hq = false;
        var hqCount = GetItemCount(itemId, includeHq: true, includeNq: false);
        var nqCount = GetItemCount(itemId, includeHq: false, includeNq: true);

        if (quality == ItemQuality.HQOnly)
        {
            hq = true;
            return hqCount != 0;
        }

        if (quality == ItemQuality.NQOnly)
            return nqCount != 0;

        // PreferHQ
        if (hqCount != 0)
        {
            hq = true;
            return true;
        }

        return nqCount != 0;
    }
    public static unsafe int GetItemCount(uint itemID, bool includeHq = true, bool includeNq = true)
    {
        var inventory = InventoryManager.Instance();
        if (inventory == null)
            return 0;

        if (itemID >= EventItemStart)
            return inventory->GetItemCountInContainer(itemID, InventoryType.KeyItems);

        itemID = itemID >= 1_000_000 ? itemID - 1_000_000 : itemID;

        var count = 0;
        if (includeHq)
            count += inventory->GetInventoryItemCount(itemID, true);
        if (includeNq)
            count += inventory->GetInventoryItemCount(itemID, false);

        count += inventory->GetInventoryItemCount(itemID + 500_000);
        return count;
    }
    public static IPlayerCharacter? LocalPlayer => Svc.Objects.LocalPlayer;
    public static bool HasStatusId(params uint[] statusIDs)
    {
        if (LocalPlayer == null)
            return false;

        var statusID = LocalPlayer.StatusList
            .Select(se => se.StatusId)
            .ToList().Intersect(statusIDs)
            .FirstOrDefault();

        return statusID != default;
    }
    internal static uint GetItemStatusId(uint itemId)
    {
        itemId = itemId >= 1_000_000 ? itemId - 1_000_000 : itemId;
        if (itemId == 0)
            return 0;

        var item = ExcelHelper.Sheet_Item[itemId];
        if (!item.ItemAction.IsValid)
            return 0;

        return item.ItemAction.Value.Data[0];
    }
    public static float? GetStatusRemaining(uint statusId)
    {
        var player = LocalPlayer;
        if (player == null)
            return null;

        foreach (var status in player.StatusList)
        {
            if (status.StatusId != statusId)
                continue;

            return status.RemainingTime;
        }

        return null;
    }
    public static int GetGp()
    {
        if (Player.Available)
        {
            uint gp = LocalPlayer.CurrentGp;
            if (Player.Job is Job.MIN or Job.BTN or Job.FSH)
                return (int)gp;
            else
                return 0;
        }
        else
        {
            return 0;
        }
    }
    public static int MaxGp()
    {
        if (Player.Available)
        {
            uint gp = LocalPlayer.MaxGp;
            if (Player.Job is Job.MIN or Job.BTN or Job.FSH)
                return (int)gp;
            else
                return 0;
        }
        else
        {
            return 0;
        }
    }
    public static unsafe bool IsItemEquipped(uint ItemId) => InventoryManager.Instance()->GetItemCountInContainer(ItemId, InventoryType.EquippedItems) > 0;
    public unsafe static void TaskClassChange(Job job)
    {
        string tag = "Task: Equip Gearset";

        if (job == Player.Job || !EzThrottler.Throttle("Gearset", 250) || Player.IsBusy)
            return;
        var gearsets = RaptureGearsetModule.Instance();
        foreach (ref var gs in gearsets->Entries)
        {
            if (!RaptureGearsetModule.Instance()->IsValidGearset(gs.Id)) continue;
            if ((Job)gs.ClassJob == job)
            {
                if (gs.Flags.HasFlag(RaptureGearsetModule.GearsetFlag.MainHandMissing))
                {
                    if (GenericHelpers.TryGetAddonMaster<SelectYesno>("SelectYesno", out var select) && select.IsAddonReady)
                    {
                        select.Yes();
                    }
                    else
                    {
                        gearsets->EquipGearset(gs.Id);
                    }
                }

                var result = gearsets->EquipGearset(gs.Id);
                IceLogging.Debug($"Tried to equip gearset {gs.Id} for {job}, result={result}, flags={gs.Flags}", tag);
                return;
            }
        }

        if (EzThrottler.Throttle("No gearsets"))
            IceLogging.Verbose($"Hewwo. We have gotten thiws faw, which means thawt the geawset fow {job.ToString()} doesn't exist. Pwease make owne", tag);
        return;
    }
    public unsafe static int GetGearsetId(Job job)
    {
        var gearsets = RaptureGearsetModule.Instance();
        foreach (ref var gs in gearsets->Entries)
        {
            if (!RaptureGearsetModule.Instance()->IsValidGearset(gs.Id)) continue;
            if ((Job)gs.ClassJob == job)
            {
                if (gs.Flags.HasFlag(RaptureGearsetModule.GearsetFlag.MainHandMissing))
                {
                    if (GenericHelpers.TryGetAddonMaster<SelectYesno>("SelectYesno", out var select) && select.IsAddonReady)
                    {
                        select.Yes();
                    }
                    else
                    {
                        gearsets->EquipGearset(gs.Id);
                    }
                }

                var result = gearsets->EquipGearset(gs.Id);
                return result;
            }
        }

        return -1;
    }


    public static unsafe void TaskEquipItem(uint itemId)
    {
        string tag = "Task: Equip Item";
        var itemSheet = ExcelHelper.Sheet_Item[itemId];

        var pos = FindItemInInventory(itemId, [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4, InventoryType.ArmoryMainHand, InventoryType.ArmoryHands]);
        if (pos == null)
        {
            IceLogging.ChatError($"Failed to find the item: {itemSheet.Name} [ID: {itemId}] in inventory", tag);
            SchedulerMain.Fail($"{itemSheet.Name} isn't in the inventory");
            return;
        }

        InventoryManager.Instance()->MoveItemSlot(pos.Value.inv, pos.Value.slot, InventoryType.EquippedItems, (ushort)(itemSheet.EquipSlotCategory.RowId - 1), true);
    }
    private static unsafe (InventoryType inv, ushort slot)? FindItemInInventory(uint ItemId, IEnumerable<InventoryType> inventories)
    {
        foreach (var inv in inventories)
        {
            var cont = InventoryManager.Instance()->GetInventoryContainer(inv);
            for (ushort i = 0; i < cont->Size; ++i)
            {
                if (cont->GetInventorySlot(i)->ItemId == ItemId)
                {
                    return (inv, i);
                }
            }
        }
        return null;
    }
    public static unsafe bool NeedsRepair()
    {
        string tag = "Needs Repair";
        float below = C.Repair_Amount;

        var im = InventoryManager.Instance();
        if (im == null)
        {
            IceLogging.Error("InventoryManager was null", tag);
            return false;
        }

        var equipped = im->GetInventoryContainer(InventoryType.EquippedItems);
        if (equipped == null)
        {
            IceLogging.Error("InventoryContainer was null", tag);
            return false;
        }

        if (!equipped->IsLoaded)
        {
            IceLogging.Error($"InventoryContainer is not loaded", tag);
            return false;
        }

        for (var i = 0; i < equipped->Size; i++)
        {
            var item = equipped->GetInventorySlot(i);
            if (item == null)
                continue;

            var itemCondition = Convert.ToInt32(Convert.ToDouble(item->Condition) / 30000.0 * 100.0);

            if (itemCondition <= below)
            {
                IceLogging.Debug($"Found an item that needed repair. Condition: {itemCondition}", tag);
                return true;
            }
        }

        return false;
    }
    public static unsafe int GetFreeSlotCount()
    {
        var manager = InventoryManager.Instance();
        if (manager == null)
            return 0;

        return (int)manager->GetEmptySlotsInBag();
    }

    private static int _mapRequestCount;
    private static long _mapRequestAt;
    // The game doesn't refresh NextMapAllowanceTimestamp when you gather a map, so we track it ourselves
    private static long _localMapNext;
    private static int _lastMapCount = -1;
    private static long _lastGatheringSeen;
    private static uint[]? _mapIds;

    /// <summary>
    /// Called from Tick while logged in.<br></br>
    /// - Asks the server for the map allowance timestamp once per login (same request the Timers window makes).<br></br>
    /// - Watches the inventory: when a map shows up while gathering, the cooldown is set to now + 18h and the server is asked again.
    /// </summary>
    internal static unsafe void EnsureMapTimer()
    {
        var state = UIState.Instance();
        if (state is null)
            return;

        // Ask the server while the value is still unknown: up to 3 tries, 10s apart (the first one can go out too early after login)
        var now = Environment.TickCount64;
        if (state->NextMapAllowanceTimestamp <= 0 && _mapRequestCount < 3 && now - _mapRequestAt >= 10_000)
        {
            _mapRequestCount++;
            _mapRequestAt = now;
            state->RequestResetTimestamps();
        }

        if (Svc.Condition[ConditionFlag.Gathering] || Svc.Condition[ConditionFlag.ExecutingGatheringAction])
            _lastGatheringSeen = Environment.TickCount64;

        if (!EzThrottler.Throttle("GatherChill_MapWatch", 1000))
            return;

        _mapIds ??= Gather_Util.Sheet_ItemInfo.Where(x => x.Value.IsMap).Select(x => x.Key).ToArray();

        var count = 0;
        foreach (var id in _mapIds)
            count += GetItemCount(id);

        // Only counts as "gathered a map" if we were at a node in the last few seconds (not a trade / market buy)
        var gatheredRecently = Environment.TickCount64 - _lastGatheringSeen < 5000;
        if (_lastMapCount >= 0 && count > _lastMapCount && gatheredRecently)
        {
            _localMapNext = DateTimeOffset.UtcNow.AddHours(18).ToUnixTimeSeconds();
            IceLogging.Debug("Gathered a map, map allowance set to 18h from now", "Map Timer");
            state->RequestResetTimestamps();
        }

        _lastMapCount = count;
    }

    /// <summary>
    /// Call on logout so the next login asks again (and another character doesn't inherit this one's timer)
    /// </summary>
    internal static void ResetMapTimer()
    {
        _mapRequestCount = 0;
        _mapRequestAt = 0;
        _localMapNext = 0;
        _lastMapCount = -1;
    }

    /// <summary>
    /// True if a map can be gathered right now.<br></br>
    /// <paramref name="known"/> is false while the server hasn't sent the timestamp yet (it reads 0), in that case this returns true
    /// so nothing gets blocked on a value we don't have.
    /// </summary>
    public static unsafe bool CanGatherMap(out TimeSpan remaining, out bool known)
    {
        remaining = TimeSpan.Zero;
        known = false;
        var state = UIState.Instance();
        if (state is null)
            return true;

        // Whichever is later: what the server told us, or what we saw ourselves after gathering one
        var timestamp = Math.Max(state->NextMapAllowanceTimestamp, _localMapNext);
        if (timestamp <= 0)
            return true;

        known = true;
        var next = DateTimeOffset.FromUnixTimeSeconds(timestamp);
        remaining = next - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            remaining = TimeSpan.Zero;
            return true;
        }
        return false;
    }

    public static bool CanGatherMap(out TimeSpan remaining) => CanGatherMap(out remaining, out _);

    /// <summary>
    /// True if this item is a treasure map and the 18h allowance hasn't reset yet.
    /// Unknown (timestamp still 0) counts as not blocked.
    /// </summary>
    public static bool IsMapOnCooldown(uint itemId)
        => Gather_Util.Sheet_ItemInfo.TryGetValue(itemId, out var info)
           && info.IsMap
           && !CanGatherMap(out _);

    /// <summary>
    /// True if we're on our home world. While the player isn't loaded (zoning, login) this returns true,
    /// so nothing gets dropped on a value we don't have.
    /// </summary>
    public static bool IsOnHomeWorld()
        => !Player.Available || Player.IsInHomeWorld;

    /// <summary>
    /// Timed routes (legendary / unspoiled / ephemeral) only spawn on the home world.
    /// </summary>
    public static bool IsTimedRoute(uint routeId)
        => Gather_Util.Sheet_RouteInfo.TryGetValue(routeId, out var info)
           && info.Kind is not global::GatherChill.Enums.GatherNodeKind.Regular;

    /// <summary>
    /// True if we're off our home world and every route enabled for this item is timed, so the run will skip it.
    /// </summary>
    public static bool IsTimedSkippedOffHomeWorld(uint itemId)
    {
        if (IsOnHomeWorld())
            return false;

        if (!C.ItemRoutes.TryGetValue(itemId, out var selection) || selection.EnabledRoutes.Count == 0)
            return false;

        return selection.EnabledRoutes.All(IsTimedRoute);
    }
}
