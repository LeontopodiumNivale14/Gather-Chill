using ECommons.GameHelpers;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using GatherChill.Enums;
using GatherChill.Utilities.GatheringHelpers;
using GatherChill.Utilities.Replay;
using GatherChill.Utilities.Tools;
using GatherChill.Utilities.Utility;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Text;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;
using static GatherChill.ConfigFiles.Config;

namespace GatherChill.Scheduler.Handlers
{
    /// <summary>
    /// Gathering logic that does not care where the goal came from: buff planning/casting, crystal buffs,
    /// the collectable solver loop, cordials and food/potion/manual upkeep.
    /// Holds static state, so only one gather task may drive it at a time.
    /// </summary>
    internal static class GatherCommon
    {
        #region State

        // Plan for the whole node in Gather Assist and when gathering extras.
        internal const int MaxNeed = 9999;

        private static GatherProfile SelectedProfile = null;

        // Collectables don't flag ExecutingGatheringAction during the animation, so we remember what we last sent
        private static string _lastCollectableSig = "";
        private static string _lastCrystalSig = "";   // dedupes crystal casts in the replay, same idea as the collectable one

        // Bountiful Yield bonus, read from the gathering window instead of trusting the BYII_Amount setting.
        // LearnedBYII is kept for the whole session: the first node of an item plans with the setting, later ones with what the game showed.
        private static readonly Dictionary<uint, int> LearnedBYII = new();
        private static int _byiiBaseAmount = 0;      // per-swing amount the window showed while BYII was NOT up
        private static bool _byiiReported = false;   // this cast was already measured
        private static int _plannedBYII = 0;         // bonus the current plan assumed
        private const int BountifulIILevel = 68;             // Bountiful Yield only varies by item from this level (same value as the planner's)
        private static bool _byiiMeasure = false;            // this plan should cast Bountiful Yield first and read its bonus before anything else
        private static bool _planHadBYII = false;            // the plan being followed casts Bountiful Yield
        private const long ByiiMeasureTimeoutMs = 4000;   // give up waiting for the measurement after this long, so a missing reading can never hold the gathering up
        private static long _byiiGateStartMs = 0;            // when we started waiting to measure Bountiful Yield on this node. 0 = not waiting
        private static int _byiiCredit = 0;          // the live Bountiful Yield already covers the next swing, so the re-plan counts it as free (used once)

        private static GatherBuffId BuffCounter = GatherBuffId.Unknown;
        private static Dictionary<GatherBuffId, int> CurrentUse = new()
        {
            [GatherBuffId.BoonIncrease_1] = 0,
            [GatherBuffId.BoonIncrease_2] = 0,
            [GatherBuffId.Tidings] = 0,
            [GatherBuffId.YieldI] = 0,
            [GatherBuffId.YieldII] = 0,
            [GatherBuffId.BonusIntegrity] = 0,
            [GatherBuffId.BonusIntegrity_Chance] = 0,
            [GatherBuffId.BYII] = 0,
            [GatherBuffId.FieldMasteryI] = 0,
            [GatherBuffId.FieldMasteryII] = 0,
            [GatherBuffId.FieldMasteryIII] = 0,
            [GatherBuffId.FieldMasteryTemp] = 0,
            [GatherBuffId.TwelveBounty] = 0,
            [GatherBuffId.GivingLand] = 0,
            [GatherBuffId.Scrutiny] = 0,
            [GatherBuffId.Focus] = 0,
            [GatherBuffId.Priming] = 0,
            [GatherBuffId.Scour] = 0,
            [GatherBuffId.Brazen] = 0,
            [GatherBuffId.Meticulous] = 0,
        };

        // Only these are cast at the start of the node. Ageless, Wise and Bountiful are allowed after integrity drops.
        private static readonly HashSet<GatherBuffId> FullIntegrityOnly = new()
        {
            GatherBuffId.FieldMasteryI, GatherBuffId.FieldMasteryII, GatherBuffId.FieldMasteryIII,
            GatherBuffId.YieldI, GatherBuffId.YieldII,
            GatherBuffId.BoonIncrease_1, GatherBuffId.BoonIncrease_2,
            GatherBuffId.Tidings,
        };

        private static readonly (uint Id, string Name, int GpGain)[] Cordials =
        {
            (12669, "Hi-Cordial", 400),
            (1006141, "HQ Regular Cordial", 350),
            (6141, "NQ Regular Cordial", 300),
            (1016911, "HQ Watered Cordial", 200),
            (16911, "NQ Watered Cordial", 150),
        };

        private static readonly InventoryType[] CordialContainers =
        {
            InventoryType.Inventory1, InventoryType.Inventory2,
            InventoryType.Inventory3, InventoryType.Inventory4,
        };

        internal static IEnumerable<(string Label, string Value)> DebugRows()
        {
            // x.Value > 0 means "cast at least once this plan"
            var casts = string.Join(", ", CurrentUse.Where(x => x.Value > 0).Select(x => $"{x.Key} x{x.Value}"));
            var learned = string.Join(", ", LearnedBYII.Select(x => $"{x.Key}: +{x.Value}"));

            yield return ("Plan active", (SelectedProfile != null).ToString());
            yield return ("Buff in flight", BuffCounter.ToString());
            yield return ("Casts this plan", casts.Length == 0 ? "none" : casts);
            yield return ("BYII planned / base / credit", $"+{_plannedBYII} / {_byiiBaseAmount} / {_byiiCredit}");
            yield return ("BYII measuring / reported", $"{_byiiMeasure} / {_byiiReported}");
            yield return ("Plan casts BYII", _planHadBYII.ToString());
            yield return ("Learned BYII (item: bonus)", learned.Length == 0 ? "none" : learned);
        }

        #endregion

        #region Lifecycle

        /// <summary>Runs when the node/item is done. Clears the learned-per-node state but keeps LearnedBYII and the plan.</summary>
        internal static void Reset()
        {
            _lastCollectableSig = "";
            _lastCrystalSig = "";
            _byiiBaseAmount = 0;
            _byiiReported = false;
            _byiiCredit = 0;
            _byiiGateStartMs = 0;
            _byiiMeasure = false;
            _planHadBYII = false;
            ResetCasts();
            ResetConsumableAttempts();
        }

        /// <summary>Forgets the current buff plan so the next gathering window re-plans.</summary>
        internal static void ClearPlan()
        {
            SelectedProfile = null;
        }

        /// <summary>Counts the buff that was just sent once the game reports the action finished.</summary>
        internal static void CountCompletedCast()
        {
            if (BuffCounter == GatherBuffId.Unknown)
                return;

            CurrentUse[BuffCounter] += 1;
            BuffCounter = GatherBuffId.Unknown;
        }

        /// <summary>Zeroes the per-plan cast counters. Runs every time a plan is made, so a revisit never inherits the old plan's casts.</summary>
        private static void ResetCasts()
        {
            foreach (var key in CurrentUse.Keys.ToList())
                CurrentUse[key] = 0;

            BuffCounter = GatherBuffId.Unknown;
        }

        #endregion

        #region Collectables

        internal static void HandleCollectable(GatheringMasterpiece gatherMaster, int remaining)
        {
            const string tag = "Gather Route: Interaction";

            // Reducible items count toward the goal through the reduction, not 1:1 per Collect, so the remaining count doesn't apply
            var collectableId = gatherMaster.ItemID;
            var isReducible = Gather_Util.ReducableItems.Any(x => x.ItemId == collectableId || x.SublimeItemId == collectableId);
            var remainingNeeded = isReducible ? 0 : remaining;

            // Fresh state every tick: progression, integrity, GP and buffs all change after each action
            var state = Gather_Util.BuildState(gatherMaster, remainingNeeded, C.Collectable_Target);

            // Only built when something actually logs it, so ticks that do nothing stay cheap
            string Status() =>
                $"Prog: {state.Progression} | Min: {state.MinCollectability} | Att: {state.Attempts}/{state.MaxAttempts} | GP: {state.AvailableGp} | " +
                $"Need: {state.RemainingNeeded} | Inv: {Utils.GetItemCount(collectableId)} | Scrutiny: {state.HasScrutiny} | Priming: {state.HasPriming} | Star: {state.HasCollectorStandard} | Swirl: {state.HasHighStandard}";

            ReplayRecorder.MarkCollectable();
            ReplayRecorder.SetState(state.AvailableGp, state.Attempts, state.MaxAttempts);

            // The planner replans every tick, so there's no per-node preset to pick or store.
            // Log the plan (throttled) so you can see what it's aiming for.
            if (EzThrottler.Throttle("Collectable plan log", 2000))
            {
                var plan = Gather_Util.CollectableSolver.GetPlan(state);
                IceLogging.Debug(
                    $"Collectable plan: Setting {C.Collectable_Target} -> state target {state.TargetTier} (index {state.TargetIndex} of {state.Tiers.Length}) | " +
                    $"Plan target {plan.TargetTier} (Feasible: {plan.Feasible}) | Planned GP: {plan.GpCost} | Next: {plan.NextAction} | " +
                    $"Item: {gatherMaster.ItemName} | Reducible: {isReducible} | Tiers: {state.MinCollectability}/{state.MidCollectability}/{state.HighCollectability} | " +
                    $"Scour: {state.ScourPower} | Met: {state.MeticulousPower} | Brazen: {state.BrazenPowerMin} | {Status()}",
                    tag);

                // Only written when the plan's reason changes, so this doesn't flood the replay
                ReplayRecorder.Decision(
                    "Plan",
                    $"target {plan.TargetTier}, feasible {plan.Feasible}, next {plan.NextAction}",
                    $"GP cost {plan.GpCost}, setting {C.Collectable_Target}, tiers {state.MinCollectability}/{state.MidCollectability}/{state.HighCollectability}");
            }

            var nextAction = Gather_Util.CollectableSolver.GetNextAction(state);
            if (nextAction is null)
            {
                if (EzThrottler.Throttle("Collectable no action"))
                    IceLogging.Debug($"Solver returned no action | {Status()}", tag);
                return;
            }

            var actionId = Gather_Util.CollectableSolver.GetActionId(nextAction.Value, Player.Job);
            if (actionId is null)
            {
                if (EzThrottler.Throttle("Collectable no action id"))
                    IceLogging.Warning($"No action id for {nextAction.Value} on job {Player.Job}", tag);
                return;
            }

            // Sending is exactly as before: every pass the throttle allows. The game ignores the repeats while the action animates.
            if (!UseGatheringAction(actionId.Value))
                return;

            IceLogging.Verbose($"Collectable: {nextAction.Value} | {Status()} | Scour: {state.ScourPower} | Met: {state.MeticulousPower}", tag);

            // Only the replay is deduped: one entry per real action, not one per resend
            var sig = $"{nextAction.Value}|{state.Progression}|{state.Attempts}|{state.AvailableGp}|{state.RemainingNeeded}|{state.HasScrutiny}|{state.HasPriming}|{state.HasCollectorStandard}|{state.HasHighStandard}";
            if (sig == _lastCollectableSig)
                return;

            _lastCollectableSig = sig;
            ReplayRecorder.BuffCast(nextAction.Value.ToString(), Status(), state.Progression);
        }

        #endregion

        #region Gathering Buffs

        /// <param name="assistMode">True when assist mode is the caller. Only then can the Custom buff mode apply; routes always plan.</param>
        internal static bool PlanAndCheckBuffs(Utilities.ExtraAddons.Gathering gather, GatherNodeKind kind, uint windowItemId, int gatherChance, int boonChance, int gatherAmount, int remaining, bool assistMode = false)
        {
            // Custom buff mode: a fixed cast list, so there's nothing to re-plan and no Bountiful bonus to measure
            if (assistMode && C.AssistBuffMode == AssistBuffMode.Custom)
            {
                SelectedProfile ??= CustomProfile(gather, kind, gatherChance, boonChance, gatherAmount, remaining);
                return CheckGatheringBuffs(gather, windowItemId);
            }

            SelectedProfile ??= PlanProfile(gather, kind, windowItemId, gatherChance, boonChance, gatherAmount, remaining);

            // Runs before the buff check, so the amount remembered is the one from before this tick's cast.
            // When the game's bonus differs from what the plan assumed, plan again right now (same tick, so no swing happens on the old plan).
            if (LearnBYII(windowItemId, gatherAmount))
                SelectedProfile = PlanProfile(gather, kind, windowItemId, gatherChance, boonChance, gatherAmount, remaining);

            return CheckGatheringBuffs(gather, windowItemId);
        }

        /// <summary>
        /// Bountiful Yield raises the per-swing amount the window shows. So: remember the amount while BYII is down,
        /// and once the status is up the difference is the real bonus for this node.
        /// Returns true when that bonus is different from what the plan assumed, meaning the plan should be redone.
        /// </summary>
        private static bool LearnBYII(uint windowItemId, int shownAmount)
        {
            var byii = Gather_Util.GathActionDict[GatherBuffId.BYII];
            var statusUp = Utils.HasStatusId(byii.StatusId)
                        || (byii.StatusId2 != 0 && Utils.HasStatusId(byii.StatusId2));

            // Not buffed: this is the plain amount, and the next cast can be measured again
            if (!statusUp)
            {
                _byiiBaseAmount = shownAmount;
                _byiiReported = false;
                return false;
            }

            // Already measured this cast, or we never saw a plain amount to compare against
            if (_byiiReported || _byiiBaseAmount <= 0)
                return false;

            // bonus <= 0 means the shown amount has NOT gone up yet (the window hasn't refreshed), so check again next tick
            var bonus = shownAmount - _byiiBaseAmount;
            if (bonus <= 0)
                return false;

            _byiiReported = true;
            LearnedBYII[windowItemId] = bonus;

            IceLogging.Debug($"Bountiful Yield gave +{bonus} (plan assumed +{_plannedBYII}) | shown {_byiiBaseAmount} -> {shownAmount}", "Gather: BYII");
            ReplayRecorder.BYIIObserved(_plannedBYII, bonus);

            // Same as assumed AND the plan already casts it = the plan is right, nothing to redo
            if (bonus == _plannedBYII && _planHadBYII)
                return false;

            // The buff that's up right now already covers the next swing, so that bonus counts as free in the new plan
            _byiiCredit = bonus;
            return true;
        }

        private static GatherProfile PlanProfile(Utilities.ExtraAddons.Gathering gather, GatherNodeKind kind, uint windowItemId, int gatherChance, int boonChance, int gatherAmount, int remaining)
        {
            const string tag = "Gather: Plan";

            ResetCasts();

            // Rules match on the node's MAX integrity at window open, not whatever Ageless has done to it since
            var maxIntegrity = (int)gather.TotalIntegrity;
            var integrity = (int)gather.CurrentIntegrity;
            var gp = Utils.GetGp();

            var ruleReasons = new List<string>();
            foreach (var rule in C.User_BuffRules)
            {
                var why = Gather_Util.RuleMatcher.WhyNot(rule, kind, maxIntegrity);
                var line = why is null ? $"Rule '{rule.Name}' matches" : $"Rule '{rule.Name}' skipped: {why}";

                IceLogging.Verbose(line, tag);
                ruleReasons.Add(line);
            }

            var (settings, matched) = Gather_Util.RuleMatcher.Resolve(C.User_AutoProfile, C.User_BuffRules, kind, maxIntegrity);
            var profileName = matched?.Name ?? "Default";
            IceLogging.Debug($"Using profile '{profileName}' | Kind: {kind} | Max integrity: {maxIntegrity}", tag);

            // A bonus the game showed on an earlier node of this item beats the BYII_Amount setting.
            // The profile is copied first, so the user's saved profile is never changed.
            if (LearnedBYII.TryGetValue(windowItemId, out var learned) && learned != settings.BYII_Amount)
            {
                var copy = JsonConvert.DeserializeObject<Gather_Util.ProfileClass>(JsonConvert.SerializeObject(settings));
                if (copy != null)
                {
                    copy.BYII_Amount = learned;
                    settings = copy;
                    IceLogging.Debug($"Using the learned Bountiful Yield bonus +{learned} for this item", tag);
                }
            }

            _plannedBYII = settings.BYII_Amount;

            // After a mid-node re-plan the live Bountiful Yield will pay out on the next swing without a new cast,
            // so the planner only has to find the rest. Max(...,0) keeps the need from going below zero.
            var credit = _byiiCredit;
            _byiiCredit = 0;
            var planNeed = Math.Max(remaining - credit, 0);

            // The window's amount already includes the live Bountiful Yield bonus. That bonus is counted once, as the credit above,
            // so the per-swing yield the planner sees has to be the plain amount, or every swing would be overestimated by it.
            var baseYield = Math.Max(gatherAmount - credit, 1);

            var result = Gather_Util.PlanBuffs(
                Player.Level,
                gp,
                integrity,
                maxIntegrity,
                gatherChance,
                boonChance,
                planNeed,
                settings,
                baseYield,
                profileName);

            // The planner only saw the need minus the free bonus, so add it back to show the true total for this node
            var expectedTotal = result.ExpectedYield + credit;

            _planHadBYII = result.Profile.BuffPriority.Contains(GatherBuffId.BYII);
            _byiiMeasure = false;

            // Only worth casting Bountiful Yield early just to read it when ALL of these are true:
            //  - this item's bonus isn't known yet (and this isn't already the re-plan after measuring)
            //  - the profile allows Bountiful Yield on this node
            //  - the level has a variable bonus
            //  - at least one possible bonus (+1, +2 or +3) would lead to a plan that actually casts it
            if (credit == 0
                && !LearnedBYII.ContainsKey(windowItemId)
                && Player.Level >= BountifulIILevel
                && settings.IsAllowed(GatherBuffId.BYII, maxIntegrity))
            {
                for (var possibleBonus = 1; possibleBonus <= 3 && !_byiiMeasure; possibleBonus++)
                {
                    // The plan above already covers the bonus the setting assumed
                    if (possibleBonus == settings.BYII_Amount)
                    {
                        _byiiMeasure = _planHadBYII;
                        continue;
                    }

                    var variant = JsonConvert.DeserializeObject<Gather_Util.ProfileClass>(JsonConvert.SerializeObject(settings));
                    if (variant == null)
                        continue;

                    variant.BYII_Amount = possibleBonus;

                    var variantResult = Gather_Util.PlanBuffs(
                        Player.Level, gp, integrity, maxIntegrity, gatherChance, boonChance, planNeed, variant, baseYield, profileName);

                    _byiiMeasure = variantResult.Profile.BuffPriority.Contains(GatherBuffId.BYII);
                }

                IceLogging.Debug(_byiiMeasure
                    ? "Some possible Bountiful Yield bonus would use it, so it's cast first to read the real bonus"
                    : "No possible Bountiful Yield bonus would use it on this node, so it isn't measured", tag);
            }

            var buffs = result.Profile.BuffPriority
                .Select(buff =>
                {
                    var count = result.Profile.MaxUses.GetValueOrDefault(buff);
                    return count == 0 ? $"{buff} (proc)" : $"{buff} x{count}";
                })
                .ToList();

            IceLogging.Debug(
                $"Plan: [{string.Join(", ", buffs)}] | Expected: {expectedTotal:F1} / need {remaining} | GP: {result.Gp} | Meets need: {result.MeetsNeed}" + (credit > 0 ? $" | re-planned after Bountiful Yield gave +{credit}" : ""),
                tag);

            var active = Gather_Util.GathActionDict
                .Where(kv => kv.Value.StatusId != 0 && Utils.HasStatusId(kv.Value.StatusId))
                .Select(kv => kv.Key.ToString())
                .ToList();

            ReplayRecorder.AddPlan(new ReplayPlan
            {
                Level = Player.Level,
                Gp = (int)gp,
                Attempts = integrity,
                MaxIntegrity = maxIntegrity,
                GatherChance = gatherChance,
                BoonChance = boonChance,
                BaseYield = baseYield,
                Need = remaining,
                ProfileName = profileName,
                RuleReasons = ruleReasons,
                ProfileJson = JsonConvert.SerializeObject(settings),
                Buffs = buffs,
                ExpectedYield = expectedTotal,
                PlannedGp = result.Gp,
                MeetsNeed = result.MeetsNeed,
                ActiveBuffs = active,
            }, $"Expected {expectedTotal:F1} / need {remaining}, GP {result.Gp}" + (credit > 0 ? $" (re-planned: Bountiful Yield gave +{credit})" : ""));

            return result.Profile;
        }

        /// <summary>
        /// Assist mode's Custom buff mode: the checked buffs in C.User_CustomProfile, in the planner's cast order.
        /// No rules and no planner. The executor (CheckGatheringBuffs) still does the GP / status / start-of-node checks.
        /// </summary>
        private static GatherProfile CustomProfile(Utilities.ExtraAddons.Gathering gather, GatherNodeKind kind, int gatherChance, int boonChance, int gatherAmount, int remaining)
        {
            const string tag = "Gather: Plan";

            ResetCasts();

            // Nothing to measure or credit: the list doesn't change with the Bountiful bonus
            _byiiMeasure = false;
            _byiiCredit = 0;

            var maxIntegrity = (int)gather.TotalIntegrity;
            var integrity = (int)gather.CurrentIntegrity;
            var gp = Utils.GetGp();

            var (profile, skipped) = Gather_Util.BuildCustomProfile(C.User_CustomProfile, Player.Level, maxIntegrity, boonChance);
            _planHadBYII = profile.BuffPriority.Contains(GatherBuffId.BYII);

            var buffs = profile.BuffPriority
                .Select(buff =>
                {
                    var count = profile.MaxUses.GetValueOrDefault(buff);
                    return count == 0 ? $"{buff} (no cap)" : $"{buff} x{count}";
                })
                .ToList();

            foreach (var line in skipped)
                IceLogging.Verbose($"Custom: skipped {line}", tag);

            IceLogging.Debug($"Custom buff list: [{string.Join(", ", buffs)}] | Kind: {kind} | Max integrity: {maxIntegrity} | GP: {gp}", tag);

            var reasons = new List<string> { "Custom buff mode: rules and planner skipped" };
            reasons.AddRange(skipped.Select(x => $"Skipped {x}"));

            ReplayRecorder.AddPlan(new ReplayPlan
            {
                Level = Player.Level,
                Gp = (int)gp,
                Attempts = integrity,
                MaxIntegrity = maxIntegrity,
                GatherChance = gatherChance,
                BoonChance = boonChance,
                BaseYield = gatherAmount,
                Need = remaining,
                ProfileName = "Custom",
                RuleReasons = reasons,
                ProfileJson = JsonConvert.SerializeObject(C.User_CustomProfile),
                Buffs = buffs,
                ExpectedYield = 0,
                PlannedGp = 0,
                MeetsNeed = false,
                ActiveBuffs = Gather_Util.GathActionDict
                    .Where(kv => kv.Value.StatusId != 0 && Utils.HasStatusId(kv.Value.StatusId))
                    .Select(kv => kv.Key.ToString())
                    .ToList(),
            }, $"Custom buff list: {(buffs.Count == 0 ? "nothing checked" : string.Join(", ", buffs))}");

            return profile;
        }

        /// <summary>
        /// True while we're waiting to see how much Bountiful Yield gives on this item. The plan uses a guess for that bonus,
        /// so nothing else is cast until the real number is in and the rest of the plan has been redone with it.
        /// Only applies when the plan uses Bountiful Yield and this item's bonus isn't known yet.
        /// </summary>
        private static bool IsMeasuringBYII(GatherProfile profile, uint windowItemId)
        {
            if (!_byiiMeasure || _byiiReported || LearnedBYII.ContainsKey(windowItemId))
            {
                _byiiGateStartMs = 0;
                return false;
            }

            var now = Environment.TickCount64;
            if (_byiiGateStartMs == 0)
                _byiiGateStartMs = now;

            // Waited this long and still no reading: stop holding things up and carry on with the plan as it is
            return now - _byiiGateStartMs < ByiiMeasureTimeoutMs;
        }

        private static bool CheckGatheringBuffs(Utilities.ExtraAddons.Gathering gathering, uint windowItemId)
        {
            const string tag = "Gather: Check Buffs";

            var profile = SelectedProfile;
            if (profile is null)
                return false;

            var job = Player.Job;
            var currentGp = Utils.GetGp();
            var missingDur = gathering.CurrentIntegrity != gathering.TotalIntegrity;

            // Measuring comes first: Bountiful Yield is cast and its bonus read before anything else is spent or any swing is made.
            // Once the bonus is in, the plan is redone and this stops applying.
            if (IsMeasuringBYII(profile, windowItemId))
            {
                var byiiInfo = Gather_Util.GathActionDict[GatherBuffId.BYII];
                var byiiUp = Utils.HasStatusId(byiiInfo.StatusId) || (byiiInfo.StatusId2 != 0 && Utils.HasStatusId(byiiInfo.StatusId2));

                // Already cast (or sent): just wait for the window to show the new amount
                if (byiiUp || BuffCounter == GatherBuffId.BYII || CurrentUse[GatherBuffId.BYII] > 0)
                {
                    ReplayRecorder.Decision("Gather", "waiting: reading the Bountiful Yield bonus first");
                    return true;
                }

                // Can't cast it right now (not enough GP or level), so there's nothing to measure
                if (currentGp < byiiInfo.RequiredGp || Player.Level < byiiInfo.RequiredLv)
                {
                    _byiiMeasure = false;
                    ReplayRecorder.Decision("BYII", "skipped: can't measure, not enough GP or level");
                }
                else
                {
                    if (!UseGatheringAction(byiiInfo.ClassAction[job].ActionId))
                    {
                        ReplayRecorder.Decision("BYII", "waiting: previous cast still on cooldown");
                        return true;
                    }

                    IceLogging.Verbose("Casting Bountiful Yield first to read its bonus", tag);
                    ReplayRecorder.BuffCast(GatherBuffId.BYII.ToString(), $"GP {currentGp}, integrity {gathering.CurrentIntegrity}/{gathering.TotalIntegrity} (measuring bonus)");
                    BuffCounter = GatherBuffId.BYII;
                    return true;
                }
            }

            foreach (var buff in profile.BuffPriority)
            {
                var label = buff.ToString();
                var actionInfo = Gather_Util.GathActionDict[buff];
                var maxUse = profile.MaxUses.GetValueOrDefault(buff);

                // 0 means no cap; otherwise skip once we've used it as many times as planned
                if (maxUse != 0 && CurrentUse[buff] >= maxUse)
                {
                    IceLogging.Verbose($"Skipping: {buff} due to reaching max use ({maxUse})", tag);
                    ReplayRecorder.Decision(label, "skipped: planned casts used up", $"{CurrentUse[buff]}/{maxUse}");
                    continue;
                }

                // GP on hand is BELOW the cost -> can't cast
                if (currentGp < actionInfo.RequiredGp)
                {
                    IceLogging.Verbose($"Skipping: {buff} due to not enough GP", tag);
                    ReplayRecorder.Decision(label, "skipped: not enough GP", $"have {currentGp}, need {actionInfo.RequiredGp}");
                    continue;
                }

                if (!IsBuffDue(buff, actionInfo, missingDur, out var reason))
                {
                    IceLogging.Verbose($"Skipping: {buff} is not due ({reason})", tag);
                    ReplayRecorder.Decision(label, $"skipped: {reason}");
                    continue;
                }

                // The cast was throttled, so a buff is still due. Report "busy" so the caller waits instead of gathering without it.
                if (!UseGatheringAction(actionInfo.ClassAction[job].ActionId))
                {
                    IceLogging.Verbose($"Waiting: {buff} is due but a cast is still on cooldown", tag);
                    ReplayRecorder.Decision(label, "waiting: previous cast still on cooldown");
                    return true;
                }

                IceLogging.Verbose($"Used buff: {buff}", tag);
                ReplayRecorder.BuffCast(label, $"GP {currentGp}, integrity {gathering.CurrentIntegrity}/{gathering.TotalIntegrity}");
                BuffCounter = buff;

                // Wise and Bountiful don't end the check, so the gather itself can follow right away
                if (buff is GatherBuffId.BonusIntegrity_Chance or GatherBuffId.BYII)
                    continue;

                return true;
            }

            return false;
        }

        private static bool IsBuffDue(GatherBuffId buff, Gather_Util.GatheringActions actionInfo, bool missingDur, out string reason)
        {
            reason = "";

            // Ageless Words only helps if we're actually missing integrity
            if (buff == GatherBuffId.BonusIntegrity)
            {
                if (missingDur)
                    return true;

                reason = "integrity is full";
                return false;
            }

            // Wise is a free proc: it needs the status to be up, and it's wasted at full integrity
            if (buff == GatherBuffId.BonusIntegrity_Chance)
            {
                if (!missingDur)
                {
                    reason = "integrity is full";
                    return false;
                }

                if (!Utils.HasStatusId(actionInfo.StatusId))
                {
                    reason = "Wise proc is not up";
                    return false;
                }

                return true;
            }

            // Field Mastery, Gift, Yield and Tidings are start-of-node buffs only
            if (missingDur && FullIntegrityOnly.Contains(buff))
            {
                reason = "start-of-node buff and integrity has already dropped";
                return false;
            }

            // everything else is due when its status isn't already up
            var statusUp = Utils.HasStatusId(actionInfo.StatusId)
                        || (actionInfo.StatusId2 != 0 && Utils.HasStatusId(actionInfo.StatusId2));

            if (statusUp)
            {
                reason = "status is already up";
                return false;
            }

            return true;
        }

        private static unsafe bool UseGatheringAction(uint ActionId)
        {
            if (!EzThrottler.Throttle("Using Gathering Action", 500))
                return false;

            ActionManager.Instance()->UseAction(ActionType.Action, ActionId);
            return true;
        }

        internal static unsafe bool Crystal_BuffCheck(bool maxDurability)
        {
            var job = Player.Job;
            var level = Player.Level;
            var gp = Utils.GetGp();

            var givingLand = Gather_Util.GathActionDict[GatherBuffId.GivingLand];
            var twelveBounty = Gather_Util.GathActionDict[GatherBuffId.TwelveBounty];

            bool CanCast(Gather_Util.GatheringActions action) => gp >= action.RequiredGp && level >= action.RequiredLv;

            string CostDetail(Gather_Util.GatheringActions action) => $"have {gp} GP at level {level}, need {action.RequiredGp} GP at level {action.RequiredLv}";

            void Cast(GatherBuffId id, Gather_Util.GatheringActions action)
            {
                if (!EzThrottler.Throttle("Using Action", 100))
                    return;

                var actionId = action.ClassAction[job].ActionId;
                ActionManager.Instance()->UseAction(ActionType.Action, actionId);

                // The same cast can be resent before the game registers it. GP drops once it lands, so action + GP is one real cast.
                var sig = $"{actionId}|{gp}";
                if (sig == _lastCrystalSig)
                    return;

                _lastCrystalSig = sig;
                ReplayRecorder.BuffCast(id.ToString(), $"GP {gp}");
            }

            if (maxDurability)
            {
                var cooldown = BuffCooldown(givingLand.ClassAction[job].ActionId);

                // Hold window: Giving Land is about to come off cooldown, so don't burn Twelve's Bounty yet
                if (cooldown < C.CrystalBuff_HoldSeconds)
                {
                    if (Utils.HasStatusId(givingLand.StatusId))
                    {
                        ReplayRecorder.Decision(nameof(GatherBuffId.GivingLand), "skipped: status is already up");
                        return false;
                    }

                    // Not ready yet (cooldown != 0), so keep going without a buff
                    if (cooldown != 0)
                    {
                        ReplayRecorder.Decision(nameof(GatherBuffId.GivingLand), "waiting: coming off cooldown soon, holding Twelve's Bounty", $"{cooldown:F1}s left, hold window {C.CrystalBuff_HoldSeconds}s");
                        return false;
                    }

                    if (!CanCast(givingLand))
                    {
                        ReplayRecorder.Decision(nameof(GatherBuffId.GivingLand), "skipped: not enough GP or level", CostDetail(givingLand));
                        return false;
                    }

                    Cast(GatherBuffId.GivingLand, givingLand);
                    return true;
                }

                if (Utils.HasStatusId(twelveBounty.StatusId))
                {
                    ReplayRecorder.Decision(nameof(GatherBuffId.TwelveBounty), "skipped: status is already up");
                    return false;
                }

                if (!CanCast(twelveBounty))
                {
                    ReplayRecorder.Decision(nameof(GatherBuffId.TwelveBounty), "skipped: not enough GP or level", CostDetail(twelveBounty));
                    return false;
                }

                Cast(GatherBuffId.TwelveBounty, twelveBounty);
                return true;
            }

            var wise = Gather_Util.GathActionDict[GatherBuffId.BonusIntegrity_Chance];
            var ageless = Gather_Util.GathActionDict[GatherBuffId.BonusIntegrity];

            // Wise is a free proc, so use it whenever the status is up
            if (Utils.HasStatusId(wise.StatusId))
            {
                Cast(GatherBuffId.BonusIntegrity_Chance, wise);
                return true;
            }

            // Ageless only while Giving Land is running
            if (!Utils.HasStatusId(givingLand.StatusId))
            {
                ReplayRecorder.Decision(nameof(GatherBuffId.BonusIntegrity), "skipped: Giving Land is not running");
                return false;
            }

            if (!CanCast(ageless))
            {
                ReplayRecorder.Decision(nameof(GatherBuffId.BonusIntegrity), "skipped: not enough GP or level", CostDetail(ageless));
                return false;
            }

            Cast(GatherBuffId.BonusIntegrity, ageless);
            return true;
        }

        private static unsafe float BuffCooldown(uint actionId)
        {
            var am = ActionManager.Instance();
            var recast = am->GetRecastGroupDetail(am->GetRecastGroup(1, actionId));

            return recast == null ? 0 : recast->Total - recast->Elapsed;
        }

        #endregion

        #region Cordials

        internal enum CordialVerdict
        {
            Eligible,
            NoStock,
            WouldOvercap,
            OnCooldown, // live only, the simulator never sets this
        }

        internal static CordialVerdict EvaluateCordial(uint id, int gpGain, int count, int currentGp, int maxGp, bool preventOvercap)
        {
            if (count <= 0)
                return CordialVerdict.NoStock;

            // Overcap when GP after the cordial would be ABOVE max
            if (preventOvercap && currentGp + gpGain > maxGp)
                return CordialVerdict.WouldOvercap;

            return CordialVerdict.Eligible;
        }

        // HQ ids (>= 1,000,000) only count HQ stock, NQ ids only count NQ stock
        internal static int GetCordialCount(uint id)
        {
            var hq = id >= 1_000_000;
            return Utils.GetItemCount(id, includeHq: hq, includeNq: !hq);
        }

        internal static unsafe bool UseCordial(GatherNodeKind nodeKind)
        {
            const string tag = "Gather: Cordial Check";

            if (!C.CordialConfig.Enable)
                return false;

            if (!C.CordialConfig.AllowedNodes.HasFlag(nodeKind))
                return false;

            var currentGp = Utils.GetGp();

            if (EzThrottler.Throttle("Use Cordial At"))
                IceLogging.Verbose($"Reporting GP: {currentGp:N0} | Minimum GP: {C.Cordial_Amount:N0}");

            // GP is ABOVE the threshold -> we don't need one yet
            if (currentGp > C.Cordial_Amount)
                return false;

            var maxGp = Utils.MaxGp();
            var ordered = C.Cordial_Inverse ? Enumerable.Reverse(Cordials) : Cordials;
            var actionManager = ActionManager.Instance();

            foreach (var (id, name, gpGain) in ordered)
            {
                IceLogging.Verbose($"Checking Cordial: {name}", tag);

                var verdict = EvaluateCordial(id, (int)gpGain, GetCordialCount(id), currentGp, maxGp, C.Cordial_PreventOvercap);
                if (verdict != CordialVerdict.Eligible)
                {
                    IceLogging.Verbose($"Skipping {name}: {verdict} | GP: {currentGp} | Gain: {gpGain} | Max GP: {maxGp}", tag);
                    continue;
                }

                // Per-item check using the exact ID. Status is also non-zero if the item isn't owned,
                // which is why this can't be a single check on Hi-Cordial.
                if (actionManager->GetActionStatus(ActionType.Item, id) != 0)
                {
                    IceLogging.Verbose($"Skipping {name}: on cooldown / unusable", tag);
                    continue;
                }

                if (TryUseCordial(id, name, tag))
                    return true;
            }

            return false;
        }

        internal static unsafe bool TryUseCordial(uint cordialId, string name, string tag)
        {
            var hq = cordialId >= 1_000_000;
            var baseId = hq ? cordialId - 1_000_000 : cordialId;
            var inventory = InventoryManager.Instance();

            foreach (var type in CordialContainers)
            {
                var container = inventory->GetInventoryContainer(type);
                if (container == null)
                    continue;

                for (var i = 0; i < container->Size; i++)
                {
                    var item = container->GetInventorySlot(i);
                    if (item == null || item->ItemId != baseId)
                        continue;

                    // The slot's quality has to match the cordial we decided on, otherwise the GP gain is wrong
                    var slotIsHq = item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality);
                    if (hq != slotIsHq)
                        continue;

                    // The cordial takes a moment to register. Returning true below while this is throttled makes the caller wait, instead of using another one.
                    if (EzThrottler.Throttle("Cordial Usage", 1500))
                    {
                        IceLogging.Verbose($"We're using a cordial: ID: {cordialId} | Name: {name}", tag);
                        AgentInventoryContext.Instance()->UseItem(cordialId, type, (uint)i, 0);
                        ReplayRecorder.Note($"Used {name}");
                    }

                    return true;
                }
            }

            return false;
        }

        #endregion

        #region Food/Potion/Manual Usage

        private enum ConsumableKind
        {
            Food,
            Potion,
            Manual,
        }

        private const int MaxConsumableAttempts = 3;   // uses sent without the status showing up before we give up for now
        private const int ConsumableRetryMs = 2500;    // how long we wait for a use to register before trying again

        private static readonly Dictionary<ConsumableKind, int> ConsumableAttempts = new()
        {
            [ConsumableKind.Food] = 0,
            [ConsumableKind.Potion] = 0,
            [ConsumableKind.Manual] = 0,
        };

        private static void ResetConsumableAttempts()
        {
            foreach (var key in ConsumableAttempts.Keys.ToList())
                ConsumableAttempts[key] = 0;
        }

        // True while we're using or waiting on a consumable, so the caller holds off on interacting.
        // refreshOnly: only top up a food/potion that is already running, never start one from nothing. Manuals ignore it.
        internal static bool UseConsumables(GatherNodeKind nodeKind, bool refreshOnly = false)
        {
            return UseConsumable(ConsumableKind.Food, C.FoodConfig, nodeKind, refreshOnly)
                || UseConsumable(ConsumableKind.Potion, C.PotionConfig, nodeKind, refreshOnly)
                || UseConsumable(ConsumableKind.Manual, C.ManualConfig, nodeKind, false);
        }

        private static bool UseConsumable(ConsumableKind consumable, ConsumableConfig c, GatherNodeKind nodeKind, bool refreshOnly)
        {
            var tag = $"Gather: {consumable} Check";

            if (!c.Enable || c.ItemId == 0)
                return false;

            if (!c.AllowedNodes.HasFlag(nodeKind))
                return false;

            var statusId = Utils.GetItemStatusId(c.ItemId);
            if (statusId == 0)
                return false;

            // Not up at all -> refresh. Up -> refresh once the time left is LESS than the setting.
            // remaining < SecondsRemaining: the small number is the time left, so "less than" = running low.
            // A setting of 0 means "only when it has fallen off".
            var remaining = Utils.GetStatusRemaining(statusId);
            // refreshOnly: a status that isn't up is left alone (nothing to top up). Otherwise the original rule.
            var needsRefresh = remaining == null ? !refreshOnly : remaining < c.SecondsRemaining;

            if (!needsRefresh)
            {
                ConsumableAttempts[consumable] = 0;
                return false;
            }

            if (ConsumableAttempts[consumable] >= MaxConsumableAttempts)
            {
                if (EzThrottler.Throttle($"Consumable gave up: {consumable}", 30000))
                    IceLogging.Warning($"{consumable}: used {MaxConsumableAttempts} times without the status showing up, giving up until the next node finishes", tag);

                return false;
            }

            var name = ExcelHelper.Sheet_Item[c.ItemId].Name.ToString();

            // Manuals have no HQ version; everything else follows the quality setting
            var hq = false;
            if (consumable == ConsumableKind.Manual)
            {
                if (Utils.GetItemCount(c.ItemId) == 0)
                {
                    if (EzThrottler.Throttle($"Consumable missing: {consumable}", 10000))
                        IceLogging.Verbose($"{name} needs refreshing but none are in the inventory", tag);

                    return false;
                }
            }
            else if (!Utils.TryResolveQuality(c.ItemId, c.Quality, out hq))
            {
                if (EzThrottler.Throttle($"Consumable missing: {consumable}", 10000))
                    IceLogging.Verbose($"{name} needs refreshing but nothing usable for quality mode {c.Quality}", tag);

                return false;
            }

            var itemId = hq ? c.ItemId + 1_000_000 : c.ItemId;

            // Not in the main bags (armory/etc.), so there's nothing we can use right now
            if (!TryFindInventoryItem(itemId, out var containerType, out var slot))
                return false;

            // A use takes a moment to register. Returning true while throttled makes the caller wait instead of using another.
            if (!EzThrottler.Throttle($"Consumable: {consumable}", ConsumableRetryMs))
                return true;

            IceLogging.Verbose($"Using {name}{(hq ? " (HQ)" : "")} | Time left: {remaining?.ToString("F0") ?? "none"}s | Refresh under: {c.SecondsRemaining}s", tag);

            unsafe
            {
                AgentInventoryContext.Instance()->UseItem(itemId, containerType, slot, 0);
            }

            ConsumableAttempts[consumable] += 1;
            ReplayRecorder.Note($"Used {name}{(hq ? " (HQ)" : "")}");
            return true;
        }

        // Finds an exact-quality match: an NQ lookup skips HQ stacks and an HQ lookup skips NQ ones
        private static unsafe bool TryFindInventoryItem(uint itemId, out InventoryType containerType, out uint slot)
        {
            containerType = default;
            slot = 0;

            var hq = itemId >= 1_000_000;
            var baseId = hq ? itemId - 1_000_000 : itemId;

            var inventory = InventoryManager.Instance();
            if (inventory == null)
                return false;

            foreach (var type in CordialContainers)
            {
                var container = inventory->GetInventoryContainer(type);
                if (container == null)
                    continue;

                for (var i = 0; i < container->Size; i++)
                {
                    var item = container->GetInventorySlot(i);
                    if (item == null || item->ItemId != baseId)
                        continue;

                    var isHq = item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality);
                    if (hq != isHq)
                        continue;

                    containerType = type;
                    slot = (uint)i;
                    return true;
                }
            }

            return false;
        }

        #endregion
    }
}