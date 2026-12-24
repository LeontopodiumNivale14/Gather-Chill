using Dalamud.Game.Text;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using ECommons.ExcelServices;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using GatherChill.Enums;
using GatherChill.Gui;
using GatherChill.Utilities.GatheringHelpers;
using GatherChill.Utilities.GatheringHelpers.GatherListUtils;
using GatherChill.Utilities.Tools;
using GatherChill.Utilities.Utility;
using System.Collections.Generic;

namespace GatherChill.Ui.Tabs_MainWindow
{
    /// <summary>
    /// Item Viewer: filters on top, item list on the left, everything about the selected item on the right.
    /// (Details drop below the list when the window is narrow.) Filters only live for this session.
    /// </summary>
    internal class Item_Menu
    {
        private enum SortMode { LevelDown, LevelUp, Name, Uptime, ItemId }

        private sealed class Row
        {
            public required uint Id { get; init; }
            public required Gather_Util.ItemEntry Info { get; init; }
            public required string SearchText { get; init; }
            public required bool IsMin { get; init; }
            public required bool IsBtn { get; init; }
            public required bool HasFolklore { get; init; }
            public required bool IsCollectable { get; init; }

            // A normal route means it can be gathered whenever, even if it also shows up on timed nodes
            public bool IsTimed => Info.TimedSlots.Count > 0 && Info.NormalRoutes.Count == 0;
        }

        // ---- Filters ----
        private static string Search = string.Empty;
        private static bool ShowMin = true;
        private static bool ShowBtn = true;
        private static int LevelMin = 1;
        private static int LevelMax = 100;
        private static readonly HashSet<ExpansionIds> HiddenExpansions = new();
        private static bool OnlyUpNow;
        private static bool OnlyTimed;
        private static bool OnlyFolklore;
        private static bool OnlyCollectable;
        private static bool OnlyReducible;
        private static bool OnlyHidden;
        private static bool OnlyNotGathered;
        private static bool HideInPlaylist;
        private static SortMode Sort = SortMode.LevelDown;

        // ---- Cached view ----
        private static readonly List<Row> AllRows = new();
        private static List<Row> Filtered = new();
        private static Gather_Util.ItemEntry? BuiltFrom;
        private static int MaxLevel = 100;
        private static bool Dirty = true;
        private static long NextRefresh;

        // ---- Selected item ----
        private static uint SelectedId;
        private static bool ScrollToSelected;
        private static bool ShowAllRoutes;
        private static int Amount = 1;
        private const int RoutePreviewCount = 8;

        private static readonly Vector4 Green = new(0.50f, 0.88f, 0.63f, 1f);
        private static readonly Vector4 Orange = new(0.94f, 0.75f, 0.48f, 1f);
        private static readonly Vector4 Red = new(0.95f, 0.45f, 0.45f, 1f);

        public static void Draw()
        {
            // Borderless container, same as Gather Mode: the filters, the list and the details are each their own panel in it
            using var child = ImRaii.Child("Item Menu", default, false);
            if (!child.Success)
                return;

            using var colors = ImGui_Ice.PushChildBG();

            try
            {
                BuildRowsIfNeeded();
                if (AllRows.Count == 0)
                {
                    ImGui.TextDisabled("Loading items...");
                    return;
                }

                DrawFilterPanel();
                RefreshFiltered();
                DrawBody();
            }
            catch (Exception ex)
            {
                IceLogging.Error(ex.ToString(), "Drawing Item Viewer");
            }
        }

        #region Rows

        private static void BuildRowsIfNeeded()
        {
            // RebuildSheetInfo makes new entries, so a different first entry means our rows are stale
            var first = Sheet_ItemInfo.Values.FirstOrDefault();
            if (first == null || (ReferenceEquals(first, BuiltFrom) && AllRows.Count == Sheet_ItemInfo.Count))
                return;

            BuiltFrom = first;
            AllRows.Clear();

            foreach (var (id, info) in Sheet_ItemInfo)
            {
                // Everything worth searching for, so typing a zone or a folklore name works too
                var search = new HashSet<string> { info.Name, id.ToString() };
                var folklore = false;
                foreach (var routeId in info.RouteInfo)
                {
                    if (!Sheet_RouteInfo.TryGetValue(routeId, out var route))
                        continue;

                    search.Add(route.ZoneName ?? string.Empty);
                    search.Add(route.PlaceName ?? string.Empty);
                    if (route.Folklore.ItemId != 0)
                    {
                        folklore = true;
                        search.Add(route.Folklore.Name);
                    }
                }

                AllRows.Add(new Row
                {
                    Id = id,
                    Info = info,
                    SearchText = string.Join('\n', search),
                    IsMin = info.NodeTypes.Any(x => x is 0 or 1),
                    IsBtn = info.NodeTypes.Any(x => x is 2 or 3),
                    HasFolklore = folklore,
                    IsCollectable = info.IsCollectable || CollectableDatabase.TryGet(id, out _),
                });
            }

            var oldMax = MaxLevel;
            MaxLevel = Math.Max(1, AllRows.Max(x => x.Info.Level));
            if (LevelMax == oldMax || LevelMax > MaxLevel)
                LevelMax = MaxLevel;

            Dirty = true;
        }

        private static void RefreshFiltered()
        {
            // These change on their own (nodes open and close, items get gathered), so re-check them every second
            var live = OnlyUpNow || OnlyNotGathered || HideInPlaylist || Sort == SortMode.Uptime;
            var now = Environment.TickCount64;
            if (!Dirty && (!live || now < NextRefresh))
                return;

            Dirty = false;
            NextRefresh = now + 1000;

            var query = Search.Trim();
            var inPlaylist = HideInPlaylist ? C.GatherList.Select(x => x.ItemId).ToHashSet() : [];

            var rows = AllRows.Where(x =>
                ((ShowMin && x.IsMin) || (ShowBtn && x.IsBtn))
                && Math.Max(1, x.Info.Level) >= LevelMin && x.Info.Level <= LevelMax
                && !HiddenExpansions.Contains(x.Info.Expansion)
                && (!OnlyTimed || x.IsTimed)
                && (!OnlyFolklore || x.HasFolklore)
                && (!OnlyCollectable || x.IsCollectable)
                && (!OnlyReducible || x.Info.IsReducable)
                && (!OnlyHidden || x.Info.IsHidden)
                && (query.Length == 0 || x.SearchText.Contains(query, StringComparison.OrdinalIgnoreCase))
                && (!HideInPlaylist || !inPlaylist.Contains(x.Id))
                && (!OnlyUpNow || (x.IsTimed && UptimeHelper.IsUp(x.Info.TimedSlots)))
                && (!OnlyNotGathered || IsGathered(x.Info) == false));

            var sorted = Sort switch
            {
                SortMode.LevelUp => rows.OrderBy(x => x.Info.Level).ThenBy(x => x.Info.Star),
                SortMode.Name => rows.OrderBy(x => x.Info.Name),
                SortMode.ItemId => rows.OrderBy(x => x.Id),
                SortMode.Uptime => rows.OrderBy(UptimeRank).ThenBy(UptimeWait).ThenByDescending(x => x.Info.Level),
                _ => rows.OrderByDescending(x => x.Info.Level).ThenByDescending(x => x.Info.Star),
            };
            Filtered = sorted.ThenBy(x => x.Info.Name).ThenBy(x => x.Id).ToList();

            if (SelectedId == 0 && Filtered.Count > 0)
                Select(Filtered[0].Id, false);
        }

        // Up now -> opening soonest -> always available
        private static int UptimeRank(Row row)
            => !row.IsTimed ? 2 : UptimeHelper.IsUp(row.Info.TimedSlots) ? 0 : 1;

        private static TimeSpan UptimeWait(Row row)
        {
            if (!row.IsTimed)
                return TimeSpan.Zero;

            return UptimeHelper.UpFor(row.Info.TimedSlots) ?? UptimeHelper.NextUptime(row.Info.TimedSlots) ?? TimeSpan.MaxValue;
        }

        // Same rule as the Gather Logs tab: rows from 10000 up aren't part of the log
        private static bool IsInGatheringLog(Gather_Util.ItemEntry info)
            => info.GatheringRow is > 0 and < 10000;

        /// <summary>null = the item isn't in the gathering log, so there's nothing to be missing</summary>
        private static bool? IsGathered(Gather_Util.ItemEntry info)
            => !IsInGatheringLog(info) ? null : QuestManager.IsGatheringItemGathered(info.GatheringRow);

        private static void Select(uint itemId, bool scroll)
        {
            SelectedId = itemId;
            ScrollToSelected = scroll;
            ShowAllRoutes = false;
            Amount = GetPlaylistAmount(itemId) ?? 1;
        }

        #endregion

        #region Filters

        private static float _filterHeight = 100f;

        private static void DrawFilterPanel()
        {
            // Height is measured last frame, so the panel grows when the filters wrap onto more lines
            using var panel = ImRaii.Child("##ItemFilters", new Vector2(0, _filterHeight), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
            if (!panel.Success)
                return;

            DrawFilters();
            _filterHeight = ImGui.GetCursorPosY() + ImGui.GetStyle().WindowPadding.Y;
        }

        private static void DrawFilters()
        {
            var scale = ImGuiHelpers.GlobalScale;

            ImGui.SetNextItemWidth(MathF.Min(240f * scale, ImGui.GetContentRegionAvail().X));
            Dirty |= ImGui.InputTextWithHint("##ItemSearch", "Search name, zone, folklore...", ref Search, 64);

            Chip("MIN", ref ShowMin);
            Chip("BTN", ref ShowBtn);

            NextItem(150f * scale);
            ImGui.SetNextItemWidth(150f * scale);
            if (ImGui.DragIntRange2("##ItemLevel", ref LevelMin, ref LevelMax, 0.25f, 1, MaxLevel, "Lv %d", "to %d"))
            {
                LevelMin = Math.Clamp(LevelMin, 1, MaxLevel);
                LevelMax = Math.Clamp(LevelMax, LevelMin, MaxLevel);
                Dirty = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Item level. Drag, or Ctrl+Click to type.");

            var myLevel = GetMyLevel();
            var myLabel = $"My level ({(myLevel > 0 ? myLevel : "-")})";
            NextItem(ButtonWidth(myLabel));
            using (ImRaii.Disabled(myLevel <= 0))
            {
                if (ImGui.Button($"{myLabel}##ItemMyLevel"))
                {
                    LevelMin = 1;
                    LevelMax = Math.Clamp(myLevel, 1, MaxLevel);
                    Dirty = true;
                }
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Only show items up to your level.\nUses your current job if it's a gatherer, otherwise your highest ticked job.");

            DrawExpansionFilter();

            // Second line: narrow it down. Several ticked = the item has to match all of them.
            ImGui.AlignTextToFramePadding();
            Theme_Colors.HeaderText("Only");
            Chip("Up now", ref OnlyUpNow, "Timed items you can gather right now");
            Chip("Timed", ref OnlyTimed, "Items that are only on timed nodes");
            Chip("Folklore", ref OnlyFolklore);
            Chip("Collectable", ref OnlyCollectable);
            Chip("Reducible", ref OnlyReducible, "Items you can reduce into something else");
            Chip("Hidden", ref OnlyHidden);
            Chip("Not gathered yet", ref OnlyNotGathered, "Gathering log items you haven't gathered yet.\nItems that aren't in the log are left out.");
            Chip("Hide in playlist", ref HideInPlaylist, "Hide items that are already in your playlist");

            if (AnyFilterOn())
            {
                NextItem(ButtonWidth("Clear filters"));
                if (ImGui.Button("Clear filters"))
                    ClearFilters();
            }
        }

        private static void DrawExpansionFilter()
        {
            var width = 110f * ImGuiHelpers.GlobalScale;
            NextItem(width);
            ImGui.SetNextItemWidth(width);

            var preview = HiddenExpansions.Count == 0 ? "Expansion" : "Expansion *";
            using var combo = ImRaii.Combo("##ItemExpansion", preview, ImGuiComboFlags.HeightLargest);
            if (!combo.Success)
                return;

            foreach (var expansion in Enum.GetValues<ExpansionIds>())
            {
                if (expansion == ExpansionIds.Unk)
                    continue;

                var name = Sheet_Expansion.TryGetValue(expansion, out var info) && info.Name.Length > 0 ? info.Name : expansion.ToString();
                var shown = !HiddenExpansions.Contains(expansion);
                if (ImGui.Checkbox($"{name}##{expansion}", ref shown))
                {
                    if (shown) HiddenExpansions.Remove(expansion);
                    else HiddenExpansions.Add(expansion);
                    Dirty = true;
                }

                // Picking a single expansion is the common case, save them unticking the other five
                ImGui.SameLine();
                if (ImGui.SmallButton($"Only##{expansion}"))
                {
                    HiddenExpansions.Clear();
                    foreach (var other in Enum.GetValues<ExpansionIds>())
                    {
                        if (other != expansion)
                            HiddenExpansions.Add(other);
                    }
                    Dirty = true;
                }
            }

            if (ImGui.Button("Show all"))
            {
                HiddenExpansions.Clear();
                Dirty = true;
            }
        }

        private static bool AnyFilterOn()
            => Search.Length > 0 || !ShowMin || !ShowBtn || LevelMin != 1 || LevelMax != MaxLevel || HiddenExpansions.Count > 0
            || OnlyUpNow || OnlyTimed || OnlyFolklore || OnlyCollectable || OnlyReducible || OnlyHidden || OnlyNotGathered || HideInPlaylist;

        private static void ClearFilters()
        {
            Search = string.Empty;
            ShowMin = ShowBtn = true;
            LevelMin = 1;
            LevelMax = MaxLevel;
            HiddenExpansions.Clear();
            OnlyUpNow = OnlyTimed = OnlyFolklore = OnlyCollectable = OnlyReducible = OnlyHidden = OnlyNotGathered = HideInPlaylist = false;
            Dirty = true;
        }

        private static int GetMyLevel()
        {
            if (!Player.Available)
                return 0;
            if (Player.Job is Job.MIN or Job.BTN)
                return Player.GetLevel(Player.Job);

            return Math.Max(ShowMin ? Player.GetLevel(Job.MIN) : 0, ShowBtn ? Player.GetLevel(Job.BTN) : 0);
        }

        private static void Chip(string label, ref bool value, string? tooltip = null)
        {
            NextItem(ImGui.CalcTextSize(label).X + 24f * ImGuiHelpers.GlobalScale);
            Dirty |= ToggleChip(label, ref value, tooltip);
        }

        /// <summary>Same line if the next item fits, otherwise it wraps to a new one.</summary>
        private static void NextItem(float width)
        {
            var right = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
            if (ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X + width <= right)
                ImGui.SameLine();
        }

        private static float ButtonWidth(string label)
            => ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2;

        #endregion

        #region Layout + list

        private static void DrawBody()
        {
            var scale = ImGuiHelpers.GlobalScale;
            var avail = ImGui.GetContentRegionAvail();

            if (avail.X < 620f * scale)
            {
                // Narrow window: list on top, details underneath
                DrawList(new Vector2(0, MathF.Max(140f * scale, avail.Y * 0.42f)));
                DrawDetails();
                return;
            }

            DrawList(new Vector2(Math.Clamp(avail.X * 0.4f, 270f * scale, 430f * scale), 0));
            ImGui.SameLine();
            DrawDetails();
        }

        private static void DrawList(Vector2 size)
        {
            using var panel = ImRaii.Child("##ItemListPanel", size, true);
            if (!panel.Success)
                return;

            var footer = ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y;
            using (var list = ImRaii.Child("##ItemList", new Vector2(0, -footer)))
            {
                if (list.Success)
                    DrawListRows();
            }

            ImGui.Separator();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled($"{Filtered.Count:N0} of {AllRows.Count:N0}");

            var sortWidth = 130f * ImGuiHelpers.GlobalScale;
            ImGui.SameLine(MathF.Max(ImGui.GetItemRectSize().X + 10f, ImGui.GetContentRegionMax().X - sortWidth));
            ImGui.SetNextItemWidth(sortWidth);
            using var combo = ImRaii.Combo("##ItemSort", SortName(Sort));
            if (!combo.Success)
                return;

            foreach (var mode in Enum.GetValues<SortMode>())
            {
                if (ImGui.Selectable(SortName(mode), mode == Sort))
                {
                    Sort = mode;
                    Dirty = true;
                }
            }
        }

        private static string SortName(SortMode mode) => mode switch
        {
            SortMode.LevelDown => "Highest level",
            SortMode.LevelUp => "Lowest level",
            SortMode.Name => "Name",
            SortMode.ItemId => "Item ID",
            _ => "Up soonest",
        };

        private static void DrawListRows()
        {
            if (Filtered.Count == 0)
            {
                ImGui.TextDisabled("Nothing matches these filters.");
                return;
            }

            var rowHeight = ImGui.GetFrameHeight();
            var lineHeight = rowHeight + ImGui.GetStyle().ItemSpacing.Y;

            if (ScrollToSelected)
            {
                ScrollToSelected = false;
                var index = Filtered.FindIndex(x => x.Id == SelectedId);
                if (index >= 0)
                    ImGui.SetScrollY(MathF.Max(0, index * lineHeight - ImGui.GetWindowHeight() * 0.5f));
            }

            var clipper = ImGui.ImGuiListClipper();
            clipper.Begin(Filtered.Count, lineHeight);
            while (clipper.Step())
            {
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                    DrawListRow(Filtered[i], rowHeight);
            }
            clipper.End();
            clipper.Destroy();
        }

        // The selectable is the only real item in the row. Everything else is painted on top of it,
        // so the whole row stays clickable and the row height never changes.
        private static void DrawListRow(Row row, float height)
        {
            var scale = ImGuiHelpers.GlobalScale;
            var min = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            var max = min + new Vector2(width, height);

            if (ImGui.Selectable($"##item{row.Id}", row.Id == SelectedId, ImGuiSelectableFlags.None, new Vector2(width, height)))
                Select(row.Id, false);

            var inList = GatherList_Util.IsInList(row.Id, resolve: false);
            DrawRowMenu(row, inList);

            var draw = ImGui.GetWindowDrawList();
            var textY = min.Y + (height - ImGui.GetTextLineHeight()) * 0.5f;
            var textColor = ImGui.GetColorU32(ImGuiCol.Text);
            var dimColor = ImGui.GetColorU32(ImGuiCol.TextDisabled);

            // Icon
            if (row.Info.IconId != 0 && GameIcons.TryGetScaledIcon(row.Info.IconId, (int)MathF.Round(height), out var texture) && texture != null)
                draw.AddImage(texture.Handle, min, min + new Vector2(height));

            // Level, right aligned (or the ID while sorting by it, so the order makes sense)
            var byId = Sort == SortMode.ItemId;
            var right = max.X - 4f * scale;
            var number = byId ? $"{row.Id}" : $"{row.Info.Level}";
            draw.AddText(new Vector2(right - ImGui.CalcTextSize(number).X, textY), dimColor, number);
            right -= ImGui.CalcTextSize(byId ? "00000" : "100").X + 10f * scale;

            // Uptime, left of the number
            if (row.IsTimed)
            {
                var (text, color) = UptimeText(row.Info.TimedSlots, true);
                right -= ImGui.CalcTextSize(text).X;
                draw.AddText(new Vector2(right, textY), ImGui.GetColorU32(color), text);
                right -= 8f * scale;
            }

            // In playlist tick
            if (inList)
            {
                var check = FontAwesomeIcon.Check.ToIconString();
                ImGui.PushFont(UiBuilder.IconFont);
                right -= ImGui.CalcTextSize(check).X;
                draw.AddText(new Vector2(right, textY), ImGui.GetColorU32(Green), check);
                ImGui.PopFont();
                right -= 6f * scale;
            }

            // Name gets whatever is left, cut off instead of running into the uptime
            var nameX = min.X + height + 6f * scale;
            draw.PushClipRect(new Vector2(nameX, min.Y), new Vector2(MathF.Max(nameX, right), max.Y), true);
            draw.AddText(new Vector2(nameX, textY), textColor, row.Info.Name);
            draw.PopClipRect();
        }

        private static void DrawRowMenu(Row row, bool inList)
        {
            using var popup = ImRaii.ContextPopupItem($"##ItemMenu{row.Id}");
            if (!popup.Success)
                return;

            ImGui.TextDisabled(row.Info.Name);
            ImGui.Separator();

            if (inList)
            {
                if (ImGui.MenuItem("Remove from playlist"))
                    RemoveFromPlaylist(row.Id);
            }
            else if (ImGui.MenuItem("Add to playlist"))
            {
                SetPlaylistAmount(row.Id, 1);
            }

            if (ImGui.MenuItem("Copy item name"))
                ImGui.SetClipboardText(row.Info.Name);
        }

        private static (string Text, Vector4 Color) UptimeText(List<UptimeHelper.UptimeEntry> slots, bool compact)
        {
            if (UptimeHelper.UpFor(slots) is { } left)
                return ($"{(compact ? "Up" : "Up now,")} {UptimeHelper.FormatCountdown(left)}{(compact ? "" : " left")}", Green);

            var next = UptimeHelper.NextUptime(slots) ?? TimeSpan.Zero;
            var color = next.TotalMinutes < 15 ? Orange : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];
            return ($"{(compact ? "in" : "Opens in")} {UptimeHelper.FormatCountdown(next)}", color);
        }

        #endregion

        #region Details

        private static void DrawDetails()
        {
            using var panel = ImRaii.Child("##ItemDetails", Vector2.Zero, true);
            if (!panel.Success)
                return;

            if (!Sheet_ItemInfo.TryGetValue(SelectedId, out var info))
            {
                ImGui.TextDisabled("Pick an item to see its details.");
                return;
            }

            // Own id scope per item, so half-typed amounts don't carry over to the next item
            using var id = ImRaii.PushId((int)SelectedId);

            DrawHeader(info);
            DrawUptime(info);
            DrawNeeds(info);
            DrawPlaces(info);
            DrawCollectable();
            DrawReduction(info);
        }

        private static void DrawHeader(Gather_Util.ItemEntry info)
        {
            var scale = ImGuiHelpers.GlobalScale;
            var iconSize = ImGui.GetTextLineHeightWithSpacing() * 2f;

            if (!GameIcons.Draw(info.IconId, iconSize))
                ImGui.Dummy(new Vector2(iconSize));
            ImGui.SameLine();

            using (ImRaii.Group())
            {
                Theme_Colors.HeaderText(info.IsCollectable ? $"{info.Name} {SeIconChar.Collectible.ToIconString()}" : info.Name);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"Item ID: {SelectedId}\nClick to copy the name");
                if (ImGui.IsItemClicked())
                    ImGui.SetClipboardText(info.Name);

                var jobs = new List<string>();
                if (info.NodeTypes.Any(x => x is 0 or 1)) jobs.Add("Miner");
                if (info.NodeTypes.Any(x => x is 2 or 3)) jobs.Add("Botanist");
                var stars = info.Star switch { 0 => "", 1 => " (1 star)", _ => $" ({info.Star} stars)" };
                ImGui.TextDisabled($"{string.Join(" / ", jobs)}  ·  Lv {info.Level}{stars}  ·  Have {Utils.GetItemCount(SelectedId):N0}");
            }

            // Playlist controls
            var existing = GetPlaylistAmount(SelectedId);
            ImGui.SetNextItemWidth(110f * scale);
            if (ImGui.InputInt("##Amount", ref Amount, 1, 10))
                Amount = Math.Max(1, Amount);

            ImGui.SameLine();
            using (ImRaii.Disabled(existing == Amount))
            {
                if (ImGui.Button(existing == null ? "+ Add to playlist" : "Update amount"))
                    SetPlaylistAmount(SelectedId, Amount);
            }

            if (existing != null)
            {
                NextItem(ButtonWidth("Remove"));
                if (ImGui.Button("Remove"))
                    RemoveFromPlaylist(SelectedId);
                NextItem(ImGui.CalcTextSize($"In playlist: {existing:N0}").X);
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(Green, $"In playlist: {existing:N0}");
            }
        }

        private static void DrawUptime(Gather_Util.ItemEntry info)
        {
            Section("Uptime");

            if (info.TimedSlots.Count == 0)
            {
                ImGui.TextUnformatted("Always available");
                return;
            }

            if (info.NormalRoutes.Count > 0)
            {
                ImGui.TextUnformatted("Always available");
                ImGui.SameLine();
                ImGui.TextDisabled("and also on timed nodes:");
            }

            var (text, color) = UptimeText(info.TimedSlots, false);
            ImGui.TextColored(color, text);
            DrawUptimeChart(info.TimedSlots);
        }

        /// <summary>One row of the uptime chart: a zone (or a single node, when a zone's own windows overlap).</summary>
        private sealed record UptimeLane(string Name, List<UptimeHelper.UptimeEntry> Slots);

        // Keeps zones apart so overlapping windows don't melt into one long green block
        private static List<UptimeLane> BuildLanes(List<UptimeHelper.UptimeEntry> slots)
        {
            var lanes = new List<UptimeLane>();
            var byZone = slots
                .SelectMany(slot => slot.RouteIds.Select(routeId => (RouteId: routeId, slot.Window)))
                .GroupBy(x => Sheet_RouteInfo.TryGetValue(x.RouteId, out var route) ? route.ZoneName : $"Route {x.RouteId}");

            foreach (var zone in byZone)
            {
                var merged = ToEntries(zone);
                if (!AnyOverlap(merged))
                {
                    lanes.Add(new UptimeLane(zone.Key, merged));
                    continue;
                }

                // Two nodes in the same zone are up at the same time: one row each
                foreach (var node in zone.GroupBy(x => x.RouteId))
                {
                    var place = Sheet_RouteInfo.TryGetValue(node.Key, out var route) ? route.PlaceName : null;
                    var name = string.IsNullOrEmpty(place) || place == zone.Key ? zone.Key : $"{zone.Key}, {place}";
                    lanes.Add(new UptimeLane(name, ToEntries(node)));
                }
            }

            // Up now first (most time left on top), then whichever opens soonest
            return lanes
                .OrderByDescending(x => UptimeHelper.UpFor(x.Slots) ?? TimeSpan.Zero)
                .ThenBy(x => UptimeHelper.NextUptime(x.Slots) ?? TimeSpan.MaxValue)
                .ThenBy(x => x.Name)
                .ToList();

            static List<UptimeHelper.UptimeEntry> ToEntries(IEnumerable<(uint RouteId, Gather_Util.EorzeaTimeWindow Window)> source)
            {
                var result = new List<UptimeHelper.UptimeEntry>();
                foreach (var (routeId, window) in source)
                    UptimeHelper.Add(result, new UptimeHelper.UptimeEntry(window, [routeId]));
                return result;
            }
        }

        private static int StartMinute(Gather_Util.EorzeaTimeWindow window) => window.Start / 100 * 60 + window.Start % 100;

        private static bool AnyOverlap(List<UptimeHelper.UptimeEntry> slots)
        {
            const int day = Utils.EorzeaMinutesPerDay;
            for (var i = 0; i < slots.Count; i++)
            {
                for (var j = 0; j < slots.Count; j++)
                {
                    // j opens while i is still up (wraps around midnight)
                    if (i != j && (StartMinute(slots[j].Window) - StartMinute(slots[i].Window) + day) % day < slots[i].Window.DurationEt)
                        return true;
                }
            }
            return false;
        }

        /// <summary>One Eorzean day, one row per zone, green where it's up, with a line at the current time.</summary>
        private static void DrawUptimeChart(List<UptimeHelper.UptimeEntry> slots)
        {
            var scale = ImGuiHelpers.GlobalScale;
            var draw = ImGui.GetWindowDrawList();
            var lanes = BuildLanes(slots);
            var avail = ImGui.GetContentRegionAvail().X;
            var gap = 8f * scale;

            // A single zone doesn't need a name or its own countdown, the line above already says it
            var single = lanes.Count <= 1;
            var nameWidth = single ? 0 : MathF.Min(lanes.Max(x => ImGui.CalcTextSize(x.Name).X), avail * 0.34f) + gap;
            var timeWidth = single || avail < 340f * scale ? 0 : ImGui.CalcTextSize("Up 00m 00s").X + gap;
            var barWidth = MathF.Max(40f * scale, avail - nameWidth - timeWidth);

            var rowHeight = MathF.Max(16f * scale, ImGui.GetTextLineHeight());
            var barLeft = ImGui.GetCursorScreenPos().X + nameWidth;
            var barRight = barLeft + barWidth;
            var top = ImGui.GetCursorScreenPos().Y;
            var bottom = top;
            var rounding = 3f * scale;

            float ToX(double minutes) => barLeft + (float)(minutes / Utils.EorzeaMinutesPerDay) * barWidth;

            foreach (var lane in lanes)
            {
                var min = ImGui.GetCursorScreenPos();
                var maxY = min.Y + rowHeight;
                ImGui.Dummy(new Vector2(avail, rowHeight));
                bottom = maxY;

                var (text, color) = UptimeText(lane.Slots, true);
                var isUp = UptimeHelper.IsUp(lane.Slots);

                draw.AddRectFilled(new Vector2(barLeft, min.Y), new Vector2(barRight, maxY), ImGui.GetColorU32(ImGuiCol.FrameBg), rounding);

                foreach (var slot in lane.Slots)
                {
                    // Bright = open right now, dim = later
                    var fill = ImGui.GetColorU32(Green with { W = slot.Window.IsUp() ? 0.85f : 0.4f });
                    var start = StartMinute(slot.Window);
                    var end = start + slot.Window.DurationEt;
                    draw.AddRectFilled(new Vector2(ToX(start), min.Y), new Vector2(ToX(Math.Min(end, Utils.EorzeaMinutesPerDay)), maxY), fill, rounding);

                    // Runs past midnight: the rest is at the start of the bar
                    if (end > Utils.EorzeaMinutesPerDay)
                        draw.AddRectFilled(new Vector2(barLeft, min.Y), new Vector2(ToX(end - Utils.EorzeaMinutesPerDay), maxY), fill, rounding);
                }

                var textY = min.Y + (rowHeight - ImGui.GetTextLineHeight()) * 0.5f;
                if (nameWidth > 0)
                {
                    draw.PushClipRect(min, new Vector2(barLeft - gap * 0.5f, maxY), true);
                    draw.AddText(new Vector2(min.X, textY), ImGui.GetColorU32(isUp ? ImGuiCol.Text : ImGuiCol.TextDisabled), lane.Name);
                    draw.PopClipRect();
                }
                if (timeWidth > 0)
                    draw.AddText(new Vector2(barRight + gap, textY), ImGui.GetColorU32(color), text);

                if (ImGui.IsItemHovered())
                    DrawLaneTooltip(lane, text, color);
            }

            // Faint line every 6 hours, and one line for "now" through every row so they're easy to compare
            for (var hour = 6; hour < 24; hour += 6)
                draw.AddLine(new Vector2(ToX(hour * 60), top), new Vector2(ToX(hour * 60), bottom), ImGui.GetColorU32(ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled] with { W = 0.25f }), 1f);

            var nowX = ToX(Utils.CurrentEorzeaMinutes());
            draw.AddLine(new Vector2(nowX, top), new Vector2(nowX, bottom), ImGui.GetColorU32(ImGuiCol.Text), 2f * scale);

            // Hour labels
            var labelY = ImGui.GetCursorScreenPos().Y;
            ImGui.Dummy(new Vector2(avail, ImGui.GetTextLineHeight()));
            for (var hour = 0; hour <= 24; hour += 6)
            {
                var label = hour == 0 ? "0 ET" : $"{hour}";
                var width = ImGui.CalcTextSize(label).X;
                var x = Math.Clamp(ToX(hour * 60) - width * 0.5f, barLeft, MathF.Max(barLeft, barRight - width));
                draw.AddText(new Vector2(x, labelY), ImGui.GetColorU32(ImGuiCol.TextDisabled), label);
            }
        }

        private static void DrawLaneTooltip(UptimeLane lane, string status, Vector4 color)
        {
            using var tooltip = ImRaii.Tooltip();
            Theme_Colors.HeaderText(lane.Name);
            ImGui.SameLine();
            ImGui.TextColored(color, status);
            ImGui.Separator();

            foreach (var slot in lane.Slots.OrderBy(x => x.Window.Start))
            {
                var places = slot.RouteIds
                    .Select(x => Sheet_RouteInfo.TryGetValue(x, out var route) && !string.IsNullOrEmpty(route.PlaceName) ? route.PlaceName : $"Route {x}")
                    .Distinct();
                ImGui.TextUnformatted($"{slot.Window}   {string.Join(", ", places)}");
            }
        }

        private static void DrawNeeds(Gather_Util.ItemEntry info)
        {
            var routes = info.RouteInfo.Where(Sheet_RouteInfo.ContainsKey).Select(x => Sheet_RouteInfo[x]).ToList();
            var folklore = routes.Where(x => x.Folklore.ItemId != 0).Select(x => x.Folklore).DistinctBy(x => x.ItemId).ToList();
            var someRoutesFree = routes.Any(x => x.Folklore.ItemId == 0);

            // CanGather looks at the reduction result for reducible items, so only trust it when it's about this item
            var tooLow = Player.Available
                      && GatherList_Util.ResolveGatherItemId(SelectedId) == SelectedId
                      && !GatherList_Util.CanGather(SelectedId);

            if (folklore.Count == 0 && info.RequiredQuest == 0 && info.ItemRequired == 0 && !info.IsHidden && !tooLow)
                return;

            Section("Needs");

            if (tooLow)
                NeedLine(false, "Your level is too low for the places turned on for this item");

            foreach (var book in folklore)
            {
                var unlocked = Svc.UnlockState.IsItemUnlocked(book.SheetInfo);
                NeedLine(unlocked, someRoutesFree ? $"{book.Name} (only for some places)" : book.Name);
            }

            if (info.RequiredQuest != 0)
            {
                var name = ExcelHelper.Sheet_Quest.TryGetRow(info.RequiredQuest, out var quest) ? quest.Name.ToString() : $"Quest {info.RequiredQuest}";
                NeedLine(QuestManager.IsQuestComplete(info.RequiredQuest), $"Quest: {name}");
            }

            if (info.ItemRequired != 0)
            {
                var name = ExcelHelper.Sheet_Item.TryGetRow(info.ItemRequired, out var tool) ? tool.Name.ToString() : $"Item {info.ItemRequired}";
                NeedLine(Player.Available && Utils.IsItemEquipped(info.ItemRequired), $"Equipped: {name}");
            }

            if (info.IsHidden)
                ImGui.TextDisabled("Hidden item, it might not show up on the node every time.");
        }

        private static void NeedLine(bool ok, string text)
        {
            ImGui_Ice.Icon(ok ? FontAwesomeIcon.Check : FontAwesomeIcon.Times, ok ? Green : Red);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextWrapped(text);
        }

        private static void DrawPlaces(Gather_Util.ItemEntry info)
        {
            Section("Where to find it");

            var routes = info.RouteInfo
                .Where(Sheet_RouteInfo.ContainsKey)
                .Select(x => (Id: x, Info: Sheet_RouteInfo[x]))
                .OrderBy(x => x.Info.Kind != GatherNodeKind.Regular)
                .ThenBy(x => x.Info.ZoneName)
                .ThenBy(x => x.Id)
                .ToList();

            if (routes.Count == 0)
            {
                ImGui.TextDisabled("No known places.");
                return;
            }

            var shown = ShowAllRoutes ? routes.Count : Math.Min(RoutePreviewCount, routes.Count);

            using (var table = ImRaii.Table("##Places", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.NoSavedSettings))
            {
                if (table.Success)
                {
                    ImGui.TableSetupColumn("##Type");
                    ImGui.TableSetupColumn("Place", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Node");
                    ImGui.TableSetupColumn("##Map");

                    foreach (var (routeId, route) in routes.Take(shown))
                        DrawPlaceRow(routeId, route);
                }
            }

            if (routes.Count > RoutePreviewCount && ImGui.SmallButton(ShowAllRoutes ? "Show less" : $"Show all {routes.Count} places"))
                ShowAllRoutes = !ShowAllRoutes;
        }

        private static void DrawPlaceRow(uint routeId, Gather_Util.GatherPointEntry route)
        {
            using var id = ImRaii.PushId((int)routeId);
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            if (Icons_AssignmentType.TryGetValue(route.NodeType, out var type))
            {
                GameIcons.Draw(type.IconId, ImGui.GetFrameHeight());
                if (ImGui.IsItemHovered() && type.Name.Length > 0)
                    ImGui.SetTooltip(type.Name);
            }

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(route.ZoneName);
            if (!string.IsNullOrEmpty(route.PlaceName) && route.PlaceName != route.ZoneName)
            {
                ImGui.SameLine();
                ImGui.TextDisabled(route.PlaceName);
            }

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(route.Kind is GatherNodeKind.Regular or GatherNodeKind.None ? $"Lv {route.Level}" : $"Lv {route.Level} {route.Kind}");
            if (ImGui.IsItemHovered())
            {
                var times = route.TimedInfo.Count == 0 ? "" : $"\n{string.Join("\n", route.TimedInfo)}";
                ImGui.SetTooltip($"Route {routeId}{times}");
            }

            ImGui.TableNextColumn();
            using (ImRaii.Disabled(route.Map.TerritoryId == 0))
            {
                if (ImGui.Button("Map"))
                    route.Map.OpenMap($"Route {routeId}");
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(route.Map.TerritoryId == 0 ? "No map location for this one" : "Show this place on the map");
        }

        private static void DrawCollectable()
        {
            if (!CollectableDatabase.TryGet(SelectedId, out var collectable))
                return;

            Section("Collectable turn-in");

            using var table = ImRaii.Table("##Tiers", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.NoSavedSettings);
            if (!table.Success)
                return;

            ImGui.TableSetupColumn("Collectability");
            ImGui.TableSetupColumn($"{collectable.ScripType} scrips");
            ImGui.TableSetupColumn("EXP");
            ImGui.TableHeadersRow();

            foreach (var reward in collectable.Rewards)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(reward.MaxQuality is int max ? $"{reward.MinQuality}-{max}" : $"{reward.MinQuality}+");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{reward.Scrips}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{reward.Experience:N0}");
            }
        }

        private static void DrawReduction(Gather_Util.ItemEntry info)
        {
            if (info.ReducesIntoItemId != 0)
            {
                Section("Reduces into");
                DrawItemLink(info.ReducesIntoItemId);
            }

            // Only sources we have a page for
            var sources = info.ReducedFromItemIds.Where(Sheet_ItemInfo.ContainsKey).Distinct().ToList();
            if (sources.Count == 0)
                return;

            Section("Get it by reducing");
            foreach (var source in sources)
                DrawItemLink(source);
        }

        private static void DrawItemLink(uint itemId)
        {
            if (!Sheet_ItemInfo.TryGetValue(itemId, out var info))
                return;

            if (ImageButtonWithText(info.IconId, info.Name, $"link{itemId}"))
                Select(itemId, true);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Click to open this item");
        }

        private static void Section(string title)
        {
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
            Theme_Colors.HeaderText(title);
        }

        #endregion

        #region Playlist

        /// <summary>The amount the playlist has for this exact item, or null if it isn't in there.</summary>
        private static int? GetPlaylistAmount(uint itemId)
        {
            var entry = C.GatherList.FirstOrDefault(x => x.ItemId == itemId);
            if (entry == null)
                return null;

            return entry.Mode == GatherMode.Keep ? entry.KeepAmount : entry.GatherAmount;
        }

        // resolve: false = this exact item, same as the playlist search (reducibles stay their own entry)
        private static void SetPlaylistAmount(uint itemId, int amount)
        {
            var entry = C.GatherList.FirstOrDefault(x => x.ItemId == itemId);
            if (entry == null)
            {
                if (!GatherList_Util.TryAdd(itemId, amount, resolve: false))
                    return;
            }
            else if (entry.Mode == GatherMode.Keep)
                entry.KeepAmount = amount;
            else
                entry.GatherAmount = amount;

            C.SaveDebounced();
            Dirty = true;
        }

        private static void RemoveFromPlaylist(uint itemId)
        {
            C.GatherList.RemoveAll(x => x.ItemId == itemId);
            C.SaveDebounced();
            Dirty = true;
        }

        #endregion
    }
}
