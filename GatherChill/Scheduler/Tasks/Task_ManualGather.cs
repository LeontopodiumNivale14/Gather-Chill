using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Game.ClientState.Objects.Enums;
using ECommons.ExcelServices;
using ECommons.GameHelpers;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using GatherChill.Enums;
using GatherChill.Scheduler.Handlers;
using GatherChill.Utilities.GatheringHelpers;
using GatherChill.Utilities.Replay;
using GatherChill.Utilities.Tools;
using GatherChill.Utilities.Utility;
using System.Collections.Generic;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;

namespace GatherChill.Scheduler.Tasks;

internal class Task_ManualGather
{
    public static void Enqueue()
    {
        P.taskManager.Enqueue(() => RegisterAddons(), "Registering Addons");
        P.taskManager.Enqueue(() => ManualGather_Task(), "Gather Task: Manual");
    }

    #region State

    private const string Tag = "Gather Mode: Manual";

    // We aren't aiming for a certain amount, so a high number solves a lot.
    // Plus, we can't go over the crystal cap with this, good cap to have.
    private const int MaxNeed = 9999;

    // A click only becomes a lock if a gathering action starts within this long after it
    private const long PendingWindowMs = 1500;

    // Hidden Finder was sent but never registered: stop waiting after this long
    private const long HiddenWaitMs = 1500;

    // Within this many yalms of a targetable node counts as "at the node" (interaction is ~3.4)
    private const float LatchRange = 6f;

    private static readonly ConditionFlag[] DontUseItems =
    {
        ConditionFlag.InCombat,
        ConditionFlag.Casting,
        ConditionFlag.Occupied,
        ConditionFlag.OccupiedInEvent,
        ConditionFlag.BetweenAreas,
        ConditionFlag.BetweenAreas51,
        ConditionFlag.Mounting,
        ConditionFlag.MountOrOrnamentTransition,
    };

    // Diadem: items change every node, so we remember the ROW the player picked instead of the item.
    // Pandora uses 939, the route list says 901... it might be latching onto old diadem. 
    // For now, gonna have both JUST in case. Going ot need to do some shit with this reguardless *-sighs-*
    private static readonly HashSet<uint> DiademTerritories = new() { 901, 939 };
    private static bool InDiadem => DiademTerritories.Contains(Player.Territory.RowId);

    // Item we're aiming to gather this node. If it still exists after the 1st gather, we keep gathering it.
    private static uint LockedItemId = 0;

    // Item we want between nodes. If it isn't in the window, we wait for the user to pick something else.
    private static uint RememberedItemId = 0;

    // Diadem version of the above: the row (0-based) instead of the item
    private static int RememberedSlot = -1;

    // A click we've seen but not yet confirmed with a gathering action
    private static uint _pendingItemId = 0;
    private static int _pendingSlot = -1;
    private static long _pendingMs = 0;

    // Gathering session
    private static bool _gatheringInitiated = false;
    private static bool _newGatherWindow = false;
    private static bool _replayStarted = false;

    // Node info, resolved from the targeted node. Cleared when the node ends so an unknown node never inherits the last one's.
    private static uint _routeId = 0;
    private static GatherNodeKind _kind = GatherNodeKind.Regular;
    private static List<uint> _hiddenItems = new();

    // Window info
    private static string _slotSignature = string.Empty;
    private static bool _questBlocked = false;

    // Pre-buff plan: the stand-in item and the lowest values across the window
    private static uint _testItemId = 0;
    private static int _minChance;
    private static int _minBoon;

    // Hidden Finder
    private static bool _hiddenSent;
    private static long _hiddenSentMs = 0;
    private static bool _hiddenUsed;

    // Shift was held while a gathering node was targeted, before the gathering condition came up. Lasts until the node ends.
    private static bool _shiftLatched = false;

    private static string LastDecision = string.Empty;

    private sealed record Slot(int Index, uint ItemId, bool Enabled, bool Collectable, Func<int> Chance, Func<int> Boon, Func<int> Amount, System.Action Gather);

    #endregion

    #region Access Stuff for Outside

    /// <summary>
    /// The item the UI should show: the remembered one wins, otherwise whatever is locked right now.
    /// ItemId is 0 when neither exists.
    /// </summary>
    internal static (uint ItemId, bool IsRemembered) DisplayedItem()
    {
        if (RememberedItemId != 0)
            return (RememberedItemId, true);

        return (LockedItemId, false);
    }

    /// <summary>
    /// The remembered row (0-based, so show +1) while in the Diadem, -1 when there isn't one or we're elsewhere.
    /// The UI should show this instead of the item there, since the item changes every node.
    /// </summary>
    internal static int DisplayedRow() => InDiadem ? RememberedSlot : -1;

    /// <summary>Plain item name for the UI (DescribeItem includes the id, which is more for debugging).</summary>
    internal static string ItemName(uint itemId)
    {
        if (itemId == 0)
            return "none";

        return ExcelHelper.Sheet_Item.TryGetRow(itemId, out var row) ? $"{row.Name}" : itemId.ToString();
    }

    /// <summary>Forgets the remembered item and row so the next window waits for a click again.</summary>
    internal static void ClearRememberedItem()
    {
        RememberedItemId = 0;
        RememberedSlot = -1;
        DecisionLog("Remembered item cleared");
    }

    public static void Unregister()
    {
        if (!Gather_Helper.ManualAddonRegistered)
            return;

        Svc.AddonLifecycle.UnregisterListener(OnGatheringEvent);
        Svc.AddonLifecycle.UnregisterListener(OnGatheringSetup);
        IceLogging.Verbose("Addon should be unregistered now... hopefully", Tag);
        Gather_Helper.ManualAddonRegistered = false;
    }

    #endregion

    #region Task Loop

    private static bool ManualGather_Task()
    {
        if (!Player.Available)
            return false;

        if (!IsGatherer())
            return false;

        if (Svc.Condition[ConditionFlag.Gathering])
            GatheringMode();
        else
            WaitingForGathering();

        // Never finishes by itself: the user stops it
        return false;
    }

    // Between nodes: close out the last one, watch for Shift, and keep the upkeep running
    private static void WaitingForGathering()
    {
        ResetAfterNode();
        LatchShift();

        if (!CanUseItems())
            return;

        // UseConsumables returns true while it's using or waiting on something, so cordials wait their turn.
        // refreshOnly: false means food/potions/manuals may start from nothing. Flip it to true for "only top up what's running".
        if (GatherCommon.UseConsumables(GatherNodeKind.ManualGather, refreshOnly: false))
            return;

        GatherCommon.UseCordial(GatherNodeKind.ManualGather);
    }

    private static void GatheringMode()
    {
        var executing = Svc.Condition[ConditionFlag.ExecutingGatheringAction];

        if (!_gatheringInitiated)
        {
            _gatheringInitiated = true;
            ResolveHiddenItems();
        }

        if (_replayStarted)
            ReplayRecorder.TrackExecuting(executing);

        if (executing)
        {
            if (_pendingItemId != 0)
            {
                // Only a click made recently counts
                if (Environment.TickCount64 - _pendingMs < PendingWindowMs)
                    LockInItem(_pendingItemId, "click", _pendingSlot);

                ClearPending();
            }

            if (_hiddenSent)
            {
                _hiddenUsed = true;
                _hiddenSent = false;
            }

            GatherCommon.CountCompletedCast();
            return;
        }

        // A click that never turned into a gathering action. Elapsed >= window means it is old enough to drop.
        if (_pendingItemId != 0 && Environment.TickCount64 - _pendingMs >= PendingWindowMs)
            ClearPending();

        if (GenericHelpers.TryGetAddonMaster<Utilities.ExtraAddons.Gathering>(out var gather) && gather.IsAddonReady)
        {
            HandleGatherWindow(gather);
            return;
        }

        if (GenericHelpers.TryGetAddonMaster<GatheringMasterpiece>(out var masterpiece) && masterpiece.IsAddonReady)
        {
            HandleCollectable(masterpiece);
            return;
        }

        if (EzThrottler.Throttle("Clearing Plan"))
            GatherCommon.ClearPlan();
    }

    #endregion

    #region Shift Latch

    // Shift held with a gathering node in reach and no window yet = "flip the collectable pre-buff check for this node".
    // Latched so letting go of Shift mid-plan, or a revisit window, doesn't change the answer.
    private static void LatchShift()
    {
        // Only look for a node while Shift is held or a latch needs checking, so the object scan isn't every frame
        if (!Svc.KeyState[VirtualKey.SHIFT])
        {
            if (_shiftLatched && !NodeInReach())
                SetShiftLatch(false, "no gathering node in reach");

            return;
        }

        if (NodeInReach())
            SetShiftLatch(true, "Shift held with a node in reach");
    }

    private static bool NodeInReach()
    {
        if (Svc.Objects.LocalPlayer?.TargetObject is { ObjectKind: ObjectKind.GatheringPoint })
            return true;

        // Shift+click can make the node the FOCUS target instead of the target
        if (Svc.Targets.FocusTarget is { ObjectKind: ObjectKind.GatheringPoint })
            return true;

        // Nothing targeted: any node within reach counts. Distance < LatchRange means closer than the limit.
        return Svc.Objects.Any(x => x.ObjectKind == ObjectKind.GatheringPoint && x.IsTargetable && Player.DistanceTo(x) < LatchRange);
    }

    // Logs only when the latch actually changes, so the log shows when and why it flipped
    private static void SetShiftLatch(bool value, string why)
    {
        if (_shiftLatched == value)
            return;

        _shiftLatched = value;
        IceLogging.Verbose($"Shift latch {(value ? "on" : "off")}: {why}", Tag);
    }

    // May we pre-buff in a window that has a collectable in it?
    private static bool CollectableBuffsAllowed()
    {
        var allowed = C.BuffWithCollectables;

        // A latched Shift flips whatever the setting says, so it works both ways: bypass when the setting is off, skip when it is on
        if (_shiftLatched)
            allowed = !allowed;

        // The one-node flag always allows
        if (C.BuffCollectablesOnce)
            allowed = true;

        return allowed;
    }

    #endregion

    #region Addon Listeners

    private static bool RegisterAddons()
    {
        // Queueing twice must not register twice
        if (Gather_Helper.ManualAddonRegistered)
            return true;

        IceLogging.Verbose("Registering Addon for Gathering Interactions: Manual Gathering", Tag);

        Svc.AddonLifecycle.RegisterListener(AddonEvent.PostReceiveEvent, "Gathering", OnGatheringEvent);
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "Gathering", OnGatheringSetup);
        Gather_Helper.ManualAddonRegistered = true;
        return true;
    }

    // A fresh Gathering window opened (first open or a revisit)
    private static void OnGatheringSetup(AddonEvent type, AddonArgs args)
    {
        _newGatherWindow = true;
    }

    private static void OnGatheringEvent(AddonEvent type, AddonArgs args)
    {
        if (args is not AddonReceiveEventArgs a)
            return;

        if ((AtkEventType)a.AtkEventType is not AtkEventType.ButtonClick)
            return;

        var index = a.EventParam;
        if (index < 0 || index > 7)
            return;

        if (!GenericHelpers.TryGetAddonMaster<Utilities.ExtraAddons.Gathering>("Gathering", out var gather) || !gather.IsAddonReady)
            return;

        // Slot index, NOT the filtered list: empty slots have to stay in so the index lines up with the click
        var items = gather.GatheredItems.ToList();
        if (index >= items.Count)
            return;

        var item = items[index];
        if (item.ItemID == 0 || !item.IsEnabled)
            return;

        // Our own gather click on the item we already hold
        if (item.ItemID == LockedItemId)
            return;

        // Only a lock once a gathering action actually starts (see GatheringMode). A stray button with a slot-like param just expires.
        _pendingItemId = item.ItemID;
        _pendingSlot = index;
        _pendingMs = Environment.TickCount64;
    }

    #endregion

    #region Gathering Window

    private static void HandleGatherWindow(Utilities.ExtraAddons.Gathering gather)
    {
        if (_newGatherWindow)
        {
            _newGatherWindow = false;
            ResetWindowState();
            ResolveHiddenItems();
        }

        var slots = gather.GatheredItems
            .Select((x, i) => new Slot(i, x.ItemID, x.IsEnabled, x.IsCollectable,
                () => x.GatherChance, () => x.BoonChance, () => x.GatherAmount, () => x.Gather()))
            .ToList();

        // Quest items can soft-lock the quest if we keep gathering them. Only looks again when the item list changes.
        var signature = string.Join(",", slots.Select(x => x.ItemId));
        if (signature != _slotSignature)
        {
            _slotSignature = signature;
            var wasBlocked = _questBlocked;
            _questBlocked = HasQuestItem(slots);

            if (_questBlocked && !wasBlocked)
            {
                IceLogging.Warning("This node has a quest item in it, so manual gathering is leaving it alone for this window", Tag);
                DecisionLog("Quest item in window, not helping");
            }
        }

        if (_questBlocked)
        {
            if (LockedItemId != 0)
                Unlock("Quest item in window");

            return;
        }

        if (gather.CurrentIntegrity == 0)
            return;

        ReplayRecorder.SetState((int)Utils.GetGp(), (int)gather.CurrentIntegrity, (int)gather.TotalIntegrity);

        // One or fewer free slots left = full enough that we stop
        if (Utils.GetFreeSlotCount() <= 1)
        {
            DecisionLog("Inventory is full, not gathering");
            return;
        }

        if (LockedItemId == 0)
            TryAutoLock(slots);

        if (LockedItemId == 0)
        {
            Armed(gather, slots);
            return;
        }

        Locked(gather, slots);
    }

    private static void HandleCollectable(GatheringMasterpiece masterpiece)
    {
        // Opening a collectable doesn't start a gathering action, so the window itself is the lock
        if (LockedItemId != masterpiece.ItemID)
            LockInItem(masterpiece.ItemID, "collectable window");

        StartReplayNode(masterpiece.ItemID);
        GatherCommon.HandleCollectable(masterpiece, MaxNeed);
    }

    private static void TryAutoLock(List<Slot> slots)
    {
        if (C.CrystalMode)
        {
            var crystal = slots.FirstOrDefault(x => x.ItemId != 0 && x.Enabled && Utils.IsCrystal(x.ItemId) && !Utils.IsCrystalCapped(x.ItemId));
            if (crystal != null)
            {
                LockInItem(crystal.ItemId, "crystal mode");
                return;
            }
        }

        if (!C.RememberItem)
            return;

        // Diadem: follow the row, whatever item is in it this node
        if (InDiadem)
        {
            // Nothing remembered yet, or the row is past the last slot
            if (RememberedSlot < 0 || RememberedSlot >= slots.Count)
                return;

            var row = slots[RememberedSlot];
            if (row.ItemId != 0 && row.Enabled)
                LockInItem(row.ItemId, $"remembered row {RememberedSlot}", RememberedSlot);

            return;
        }

        if (RememberedItemId == 0)
            return;

        var remembered = slots.FirstOrDefault(x => x.ItemId == RememberedItemId && x.Enabled);
        if (remembered != null)
            LockInItem(remembered.ItemId, "remembered", remembered.Index);
    }

    // No item locked yet: reveal hidden items, pre-buff on the lowest values, and wait for a click
    private static void Armed(Utilities.ExtraAddons.Gathering gather, List<Slot> slots)
    {
        if (C.AutoHidden && TryRevealHidden(slots))
            return;

        if (!C.PreBuff || C.CrystalMode)
        {
            DecisionLog("Armed: waiting for a click");
            return;
        }

        // Yield buffs are wasted on collectables, so a node with one in it gets no pre-buffs (same idea as Pandora's CollectibleStop).
        // The setting, the one-node flag or Shift can bypass this.
        if (!CollectableBuffsAllowed() && slots.Any(x => x.ItemId != 0 && x.Collectable))
        {
            DecisionLog("Armed: collectable in window, no pre-buffs (setting, Shift or the one-node flag overrides)");
            return;
        }

        // Collectable slots never feed the lowest-value plan: their chance/boon/amount mean nothing for yield buffs
        var eligible = slots.Where(x => x.ItemId != 0 && x.Enabled && !x.Collectable && !Utils.IsCrystal(x.ItemId)).ToList();
        if (eligible.Count == 0)
        {
            DecisionLog("Armed: nothing to plan on yet");
            return;
        }

        // Pick the stand-in once per window. The text nodes are only read here, then the amount per tick for this one slot.
        if (_testItemId == 0 || eligible.All(x => x.ItemId != _testItemId))
        {
            _testItemId = eligible.OrderBy(x => x.Amount()).ThenBy(x => x.Chance()).First().ItemId;
            _minChance = eligible.Min(x => x.Chance());
            _minBoon = eligible.Min(x => x.Boon());

            DecisionLog($"Pre-buff plan on lowest values: chance {_minChance}, boon {_minBoon} (stand-in item {_testItemId})");
        }

        var provisional = eligible.First(x => x.ItemId == _testItemId);
        StartReplayNode(_testItemId);

        if (GatherCommon.PlanAndCheckBuffs(gather, _kind, _testItemId, _minChance, _minBoon, provisional.Amount(), MaxNeed))
            return;

        DecisionLog("Armed: waiting for a click");
    }

    // Item locked: buff, then gather it until it's gone
    private static void Locked(Utilities.ExtraAddons.Gathering gather, List<Slot> slots)
    {
        var goal = slots.FirstOrDefault(x => x.ItemId == LockedItemId && x.Enabled);
        if (goal == null)
        {
            // Capped, gone, or the window changed. Hand control back instead of falling back to something else.
            Unlock("Locked item is no longer available, waiting for a click");
            return;
        }

        StartReplayNode(goal.ItemId);

        // Buff -> gather. Collectables have their own system.
        if (!goal.Collectable)
        {
            var buffing = Utils.IsCrystal(goal.ItemId)
                ? GatherCommon.Crystal_BuffCheck(gather.TotalIntegrity == gather.CurrentIntegrity)
                : GatherCommon.PlanAndCheckBuffs(gather, _kind, goal.ItemId, goal.Chance(), goal.Boon(), goal.Amount(), MaxNeed);

            if (buffing)
                return;
        }

        // One gather call per tick
        if (EzThrottler.Throttle($"Manual Gather Item: {goal.ItemId}"))
        {
            ReplayRecorder.NoteGather(goal.ItemId);
            goal.Gather();
        }
    }

    private static bool HasQuestItem(List<Slot> slots)
    {
        var sheet = ExcelHelper.Sheet_EventItem;
        if (sheet == null)
            return false;

        // Direct row lookup per slot, not a scan of the whole sheet
        foreach (var slot in slots)
        {
            if (slot.ItemId != 0 && sheet.TryGetRow(slot.ItemId, out var row) && row.Quest.RowId > 0)
                return true;
        }

        return false;
    }

    #endregion

    #region Lock State

    private static void LockInItem(uint itemId, string how, int slot = -1)
    {
        LockedItemId = itemId;
        ClearPending();
        GatherCommon.ClearPlan();

        // Crystals aren't remembered: crystal mode picks those itself
        if (C.RememberItem && !Utils.IsCrystal(itemId))
        {
            RememberedItemId = itemId;

            // slot >= 0 means "a real row". The collectable window has no row, so it leaves the remembered row alone.
            if (slot >= 0)
                RememberedSlot = slot;
        }

        DecisionLog($"Locked item {itemId} ({how})");
    }

    private static void Unlock(string why)
    {
        LockedItemId = 0;
        GatherCommon.ClearPlan();
        DecisionLog(why);
    }

    private static void ClearPending()
    {
        _pendingItemId = 0;
        _pendingSlot = -1;
    }

    #endregion

    #region Hidden Items

    // Looks the targeted node up in the route sheet, for its kind and hidden items
    private static void ResolveHiddenItems()
    {
        var target = Svc.Objects.LocalPlayer?.TargetObject;
        if (target == null)
            return;

        var entry = Gather_Util.Sheet_RouteInfo.Where(x => x.Value.NodeIds.Contains(target.BaseId)).FirstOrDefault();

        // Key == 0 (default) means no route owns this node
        if (entry.Key == default)
            return;

        // Same route as the one already loaded: nothing to redo.
        // (== is "already loaded, skip". The old != skipped the very first load, since _routeId starts at 0.)
        if (_routeId == entry.Key)
            return;

        _routeId = entry.Key;
        _kind = entry.Value.Kind;

        _hiddenItems.Clear();
        foreach (var itemId in entry.Value.ItemIds)
        {
            if (Gather_Util.Sheet_ItemInfo.TryGetValue(itemId, out var info) && info.IsHidden)
                _hiddenItems.Add(itemId);
        }
    }

    private static bool TryRevealHidden(List<Slot> slots)
    {
        if (_hiddenUsed)
            return false;

        // Cast was sent, wait for the action to register
        if (_hiddenSent)
        {
            // Registered (action running) or sent more than HiddenWaitMs ago: either way, don't wait on it any longer
            if (Svc.Condition[ConditionFlag.ExecutingGatheringAction] || Environment.TickCount64 - _hiddenSentMs > HiddenWaitMs)
            {
                _hiddenSent = false;
                _hiddenUsed = true;
            }

            return true;
        }

        var hidden = new List<uint>(_hiddenItems);

        // The remembered item can be a hidden one even when the node lookup found nothing.
        // Not in the Diadem though: there the remembered item is just whatever sat in that row last node.
        if (hidden.Count == 0 && !InDiadem && C.RememberItem && RememberedItemId != 0
            && Gather_Util.Sheet_ItemInfo.TryGetValue(RememberedItemId, out var rememberedInfo) && rememberedInfo.IsHidden)
            hidden.Add(RememberedItemId);

        if (hidden.Count == 0)
            return false;

        if (slots.Any(x => hidden.Contains(x.ItemId)))
        {
            _hiddenUsed = true;
            DecisionLog("Hidden item is already in the window");
            return false;
        }

        return TryCastHidden();
    }

    private static unsafe bool TryCastHidden()
    {
        var am = ActionManager.Instance();
        if (am is null)
            return false;

        var info = Gather_Util.GathActionDict[GatherBuffId.HiddenFinder];
        var actionId = info.ClassAction[Player.Job].ActionId;

        if (am->GetActionStatus(ActionType.Action, actionId, checkRecastActive: false, checkCastingActive: false) != 0)
        {
            DecisionLog("Hidden Finder isn't usable right now");
            return false;
        }

        var gp = Utils.GetGp();

        // gp < RequiredGp reads "we have less than the cost"
        if (gp < info.RequiredGp)
        {
            DecisionLog($"Not enough GP for Hidden Finder (have {gp}, need {info.RequiredGp})");
            return false;
        }

        if (!EzThrottler.Throttle("Manual: hidden finder", 500))
            return true;

        am->UseAction(ActionType.Action, actionId);
        _hiddenSent = true;
        _hiddenSentMs = Environment.TickCount64;

        DecisionLog("Casting Hidden Finder");
        return true;
    }

    #endregion

    #region Node Lifecycle

    // Per-window leftovers. A revisit opens a new window on the same node, so this is what it resets.
    private static void ResetWindowState()
    {
        _testItemId = 0;
        _hiddenUsed = false;
        _hiddenSent = false;
        GatherCommon.ClearPlan();
    }

    // Runs while idle: if a node was in progress and the gathering condition dropped, close it out
    private static void ResetAfterNode()
    {
        if (!_gatheringInitiated)
            return;

        if (_replayStarted)
        {
            ReplayRecorder.EndNode("Gathering window closed");
            _replayStarted = false;
        }

        GatherCommon.Reset();
        ResetWindowState();
        ClearPending();

        LockedItemId = 0;
        C.BuffCollectablesOnce = false;
        SetShiftLatch(false, "node finished");

        // Without this an unknown node (Diadem, say) would inherit the last node's kind and hidden items
        _routeId = 0;
        _kind = GatherNodeKind.Regular;
        _hiddenItems.Clear();

        _gatheringInitiated = false;
    }

    private static void StartReplayNode(uint itemId)
    {
        ReplayRecorder.EnsureNode(itemId, _routeId, _kind);
        _replayStarted = true;
    }

    #endregion

    #region Helpers

    private static void DecisionLog(string message)
    {
        if (message == LastDecision)
            return;

        LastDecision = message;
        IceLogging.Verbose(message, Tag);
    }

    private static bool CanUseItems()
    {
        if (Svc.Objects.LocalPlayer == null)
            return false;

        foreach (var flag in DontUseItems)
        {
            if (Svc.Condition[flag])
                return false;
        }

        return true;
    }

    private static bool IsGatherer() => Player.Job is Job.MIN or Job.BTN;

    private static string DescribeItem(uint itemId)
    {
        if (itemId == 0)
            return "none";

        return ExcelHelper.Sheet_Item.TryGetRow(itemId, out var row) ? $"{itemId} ({row.Name})" : itemId.ToString();
    }

    #endregion

    #region Debug

    /// <summary>Everything worth watching while testing, as label/value pairs for the debug tab.</summary>
    internal static IEnumerable<(string Label, string Value)> DebugRows()
    {
        yield return ("Gathering condition", Svc.Condition[ConditionFlag.Gathering].ToString());
        yield return ("Executing action", Svc.Condition[ConditionFlag.ExecutingGatheringAction].ToString());
        yield return ("Is gatherer (MIN/BTN)", IsGatherer().ToString());
        yield return ("Can use items", CanUseItems().ToString());
        yield return ("Listeners registered", Gather_Helper.ManualAddonRegistered.ToString());
        yield return ("Gathering initiated", _gatheringInitiated.ToString());
        yield return ("New window flag", _newGatherWindow.ToString());
        yield return ("Territory", Player.Territory.RowId.ToString());
        yield return ("In Diadem", InDiadem.ToString());
        yield return ("Locked item", DescribeItem(LockedItemId));
        yield return ("Remembered item", DescribeItem(RememberedItemId));
        yield return ("Remembered row", RememberedSlot < 0 ? "none" : $"{RememberedSlot} (row {RememberedSlot + 1})");
        yield return ("Pending click", _pendingItemId == 0 ? "none" : $"{DescribeItem(_pendingItemId)} row {_pendingSlot} ({Environment.TickCount64 - _pendingMs} ms ago)");
        yield return ("Pre-buff stand-in", DescribeItem(_testItemId));
        yield return ("Lowest chance / boon", $"{_minChance} / {_minBoon}");
        yield return ("Node kind", _kind.ToString());
        yield return ("Route id", _routeId.ToString());
        yield return ("Hidden items", _hiddenItems.Count == 0 ? "none" : string.Join(", ", _hiddenItems));
        yield return ("Hidden sent / used", $"{_hiddenSent} / {_hiddenUsed}");
        yield return ("Quest blocked", _questBlocked.ToString());
        yield return ("Collectable buffs: setting / once / shift latched", $"{C.BuffWithCollectables} / {C.BuffCollectablesOnce} / {_shiftLatched}");
        yield return ("Shift held right now", Svc.KeyState[VirtualKey.SHIFT].ToString());
        yield return ("Target", Svc.Objects.LocalPlayer?.TargetObject is { } target ? $"{target.ObjectKind} {target.BaseId}" : "none");
        yield return ("Focus target", Svc.Targets.FocusTarget is { } focus ? $"{focus.ObjectKind} {focus.BaseId}" : "none");
        yield return ("Node in latch reach", NodeInReach().ToString());
        yield return ("Collectable buffs allowed now", CollectableBuffsAllowed().ToString());
        yield return ("Slot signature", _slotSignature.Length == 0 ? "none" : _slotSignature);
        yield return ("Replay node started", _replayStarted.ToString());
        yield return ("Last decision", LastDecision.Length == 0 ? "none" : LastDecision);

        foreach (var row in GatherCommon.DebugRows())
            yield return row;
    }

    #endregion
}