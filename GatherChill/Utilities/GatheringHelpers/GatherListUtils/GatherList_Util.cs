using ECommons.ExcelServices;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using GatherChill.ConfigFiles;
using GatherChill.Utilities.Tools;
using System.Collections.Generic;

namespace GatherChill.Utilities.GatheringHelpers.GatherListUtils;

/// <summary>
/// Gather list edits shared by the Gather Playlist tab and the IPC provider.
/// Callers save the config afterwards.
/// </summary>
internal static partial class GatherList_Util
{
    /// <summary>
    /// Maps an aetherial reduction item (or its sublime variant) to the item that's actually gathered.
    /// </summary>
    public static uint ResolveGatherItemId(uint itemId)
    {
        var reduceInfo = Gather_Util.ReducableItems.FirstOrDefault(x =>
               x.ResultItems.Count != 0
           && (x.ItemId == itemId || x.SublimeItemId == itemId || x.ResultItems[0].ItemId == itemId));

        return reduceInfo?.ResultItems[0].ItemId ?? itemId;
    }

    /// <summary>
    /// Other items tied to this one through aetherial reduction (reducible, sublime, result),
    /// limited to ones we can actually gather. Used so the UI can tell the user a second source exists.
    /// </summary>
    public static List<uint> GetReductionLinks(uint itemId)
    {
        var links = new List<uint>();

        foreach (var info in Gather_Util.ReducableItems)
        {
            if (info.ResultItems.Count == 0)
                continue;

            var resultId = info.ResultItems[0].ItemId;
            if (info.ItemId != itemId && info.SublimeItemId != itemId && resultId != itemId)
                continue;

            foreach (var id in new uint[] { info.ItemId, info.SublimeItemId, resultId })
            {
                if (id == 0 || id == itemId || links.Contains(id))
                    continue;

                if (Gather_Util.Sheet_ItemInfo.ContainsKey(id))
                    links.Add(id);
            }
        }

        return links;
    }

    /// <param name="resolve">
    /// true  = reducibles count as their result item (IPC / imports, old behaviour).
    /// false = exact item id only (the picker, so both sources can live in the list).
    /// </param>
    public static bool IsInList(uint itemId, bool resolve = true)
    {
        var targetId = resolve ? ResolveGatherItemId(itemId) : itemId;
        return C.GatherList.Any(x => x.ItemId == targetId);
    }

    /// <summary>
    /// True if there's at least one gathering route for the item.
    /// </summary>
    public static bool CanGather(uint itemId)
    {
        var targetId = ResolveGatherItemId(itemId);
        if (!Gather_Util.Sheet_ItemInfo.TryGetValue(targetId, out var itemInfo)
            || (itemInfo.NormalRoutes.Count == 0 && itemInfo.TimedRoutes.Count == 0))
            return false;

        // No route selection saved for it = no level restriction
        if (!C.ItemRoutes.TryGetValue(targetId, out var selection)
            && !C.ItemRoutes.TryGetValue(itemId, out selection))
            return true;

        return selection.EnabledRoutes.All(x =>
            // Custom routes (99000+) aren't in the sheet, treat them as gatherable
            !Sheet_RouteInfo.TryGetValue(x, out var routeInfo)
            || Player.GetLevel(routeInfo.Job) >= RequiredLevel(x, itemInfo.Level));
    }

    /// <summary>
    /// Lowest level that can gather from this route. <br></br>
    /// The node's level is the maximum (a Lv 25 node needs 20 and holds items 21-25).
    /// Falls back to the item's level rounded down to its band when the node level is missing.
    /// </summary>
    private static int RequiredLevel(uint routeId, int itemLevel)
    {
        // The node level is the minimum to see the node (a Lv 25 node holds items 25-29)
        if (Sheet_RouteInfo.TryGetValue(routeId, out var routeInfo) && routeInfo.Level > 0)
            return (int)routeInfo.Level - 5;

        // No node level: round the item's level down to its node band (27 -> 25)
        return itemLevel <= 5 ? 1 : ((itemLevel - 1) / 5) * 5;
    }

    public static bool CanGatherJob(uint itemId, Job job)
    {
        var targetId = ResolveGatherItemId(itemId);
        var currentRoutes = C.ItemRoutes;
        foreach (var route in currentRoutes[targetId].EnabledRoutes)
        {
            if (Gather_Util.Sheet_RouteInfo.TryGetValue(route, out var routeInfo) && routeInfo.Job == job)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Adds an item to the gather list, or raises its amount if it's already there.
    /// Returns false if the item isn't a known gatherable.
    /// </summary>
    /// <param name="resolve">See <see cref="IsInList"/>.</param>
    public static bool TryAdd(uint itemId, int amount, bool resolve = true, bool extras = false)
    {
        var targetId = resolve ? ResolveGatherItemId(itemId) : itemId;

        if (!Gather_Util.Sheet_ItemInfo.TryGetValue(targetId, out _))
            return false;

        var existing = C.GatherList.FirstOrDefault(x => x.ItemId == targetId);
        if (existing != null)
        {
            existing.GatherAmount = Math.Max(existing.GatherAmount, amount);
            return true;
        }

        C.GatherList.Add(new Config.ItemInfo { ItemId = targetId, GatherAmount = Math.Max(1, amount), Extras = extras });
        EnsureEnabledRoutes(targetId);
        return true;
    }

    /// <summary>
    /// Makes sure the item has usable routes enabled. Returns false if it has none at all.
    /// </summary>
    public static bool EnsureEnabledRoutes(uint targetId)
    {
        if (!Gather_Util.Sheet_ItemInfo.TryGetValue(targetId, out var itemInfo) ||
            !C.ItemRoutes.TryGetValue(targetId, out var itemConfig))
            return false;

        var enabled = itemConfig.EnabledRoutes;

        // If both route types exist, only normal routes should be used
        if (itemInfo.TimedRoutes.Count != 0 && itemInfo.NormalRoutes.Count != 0)
        {
            foreach (var route in itemInfo.TimedRoutes)
                enabled.Remove(route);
        }

        // Nothing enabled: fall back to the first normal route, otherwise all timed routes
        if (enabled.Count == 0)
        {
            if (itemInfo.NormalRoutes.Count != 0)
                enabled.Add(itemInfo.NormalRoutes[0]);
            else
                foreach (var route in itemInfo.TimedRoutes)
                    enabled.Add(route);
        }

        return enabled.Count != 0;
    }
}
