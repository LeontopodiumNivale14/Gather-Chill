using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using ECommons.ExcelServices;
using ECommons.GameHelpers;
using GatherChill.Gui;
using GatherChill.Utilities.GatheringHelpers.GatherListUtils;
using Lumina.Excel.Sheets;
using System.Collections.Generic;

namespace GatherChill.Ui.Tabs_MainWindow
{
    /// <summary>
    /// Every collectable that can be turned in for scrips, filtered by job / scrip / level.
    /// Data comes from <see cref="CollectableDatabase"/>; filters only live for this session.
    /// </summary>
    internal static class CollectablesTab_Ai
    {
        private enum SortMode { Scrips, Exp, Level }

        // ---- Filters ----
        private static bool ShowMin = true;
        private static bool ShowBtn = true;
        private static bool ShowFsh = false;
        private static bool ShowPurple = true;
        private static bool ShowOrange = true;
        private static bool HideInPlaylist = false;
        private static string Search = string.Empty;
        private static int LevelMin = 1;
        private static int LevelMax = 100;
        private static SortMode Sort = SortMode.Scrips;

        // ---- Cached view ----
        private static readonly List<Row> Filtered = new();
        private static readonly HashSet<uint> Selected = new();
        private static int MaxLevel = 100;
        private static bool LevelInit = false;
        private static bool Dirty = true;
        private static int LastPlaylistCount = -1;

        private static readonly Vector4 PurpleColor = new(0.65f, 0.48f, 0.91f, 1f);
        private static readonly Vector4 OrangeColor = new(0.94f, 0.63f, 0.29f, 1f);
        private static readonly Vector4 HighColor = new(0.50f, 0.88f, 0.63f, 1f);

        private sealed record Row(CollectableInfo Info, string Name, uint IconId);

        public static void Draw()
        {
            CollectableDatabase.Build();
            if (CollectableDatabase.Items.Count == 0)
            {
                ImGui.TextDisabled("Loading collectables...");
                return;
            }

            if (!LevelInit)
            {
                LevelInit = true;
                MaxLevel = Math.Max(1, CollectableDatabase.Items.Values.Max(x => x.LevelMax));
                LevelMax = MaxLevel;
            }

            // The playlist changed elsewhere (added / removed): "Hide in playlist" needs a refresh
            if (C.GatherList.Count != LastPlaylistCount)
            {
                LastPlaylistCount = C.GatherList.Count;
                Dirty = true;
            }

            using var colors = ImGui_Ice.PushChildBG();
            using var child = ImRaii.Child("Collectables Tab", default, true);
            if (!child.Success)
                return;

            DrawFilters();

            if (Dirty)
                RebuildFiltered();

            var footerHeight = ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y;
            DrawTable(new Vector2(0, -footerHeight));
            DrawFooter();
        }

        #region Filters

        private static void DrawFilters()
        {
            // Row 1: jobs, scrips, search
            Label("Job");
            Dirty |= ToggleChip("MIN", ref ShowMin);
            ImGui.SameLine();
            Dirty |= ToggleChip("BTN", ref ShowBtn);
            ImGui.SameLine();
            Dirty |= ToggleChip("FSH", ref ShowFsh);

            Separator();
            Label("Scrip");
            Dirty |= ToggleChip("Purple", ref ShowPurple, "Below level cap scrips");
            ImGui.SameLine();
            Dirty |= ToggleChip("Orange", ref ShowOrange, "Level cap scrips");

            Separator();
            ImGui.SetNextItemWidth(200f * ImGuiHelpers.GlobalScale);
            Dirty |= ImGui.InputTextWithHint("##CollectableSearch", "Search name...", ref Search, 64);

            // Row 2: level range, my level, sort, hide
            Label("Level");
            ImGui.SetNextItemWidth(160f * ImGuiHelpers.GlobalScale);
            if (ImGui.DragIntRange2("##CollectableLevel", ref LevelMin, ref LevelMax, 0.25f, 1, MaxLevel, "Min %d", "Max %d"))
            {
                LevelMin = Math.Clamp(LevelMin, 1, MaxLevel);
                LevelMax = Math.Clamp(LevelMax, LevelMin, MaxLevel);
                Dirty = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Drag or Ctrl+Click to type. Shows items whose level range overlaps this one.");

            ImGui.SameLine();
            var myLevel = GetMyLevel(out var levelSource);
            using (ImRaii.Disabled(myLevel <= 0))
            {
                if (ImGui.Button($"My level ({levelSource} {myLevel})##MyLevel") && myLevel > 0)
                {
                    LevelMin = myLevel;
                    LevelMax = myLevel;
                    Dirty = true;
                }
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Snap the range to your level.\nUses your current job if it's a gatherer, otherwise your highest ticked job.");

            Separator();
            Label("Sort");
            Dirty |= SegmentedControl("CollectableSort", ref Sort, s => s switch
            {
                SortMode.Scrips => "Scrips",
                SortMode.Exp => "EXP",
                _ => "Level",
            });

            Separator();
            Dirty |= ToggleChip("Hide in playlist", ref HideInPlaylist, "Hide items that are already in your playlist");

            ImGui.Spacing();
        }

        private static void Label(string text)
        {
            ImGui.AlignTextToFramePadding();
            Theme_Colors.HeaderText(text);
            ImGui.SameLine();
        }

        private static void Separator()
        {
            ImGui.SameLine();
            ImGui.TextDisabled("|");
            ImGui.SameLine();
        }

        private static int GetMyLevel(out string source)
        {
            var current = Player.Job;
            if (current is Job.MIN or Job.BTN or Job.FSH)
            {
                source = current.ToString();
                return Player.GetLevel(current);
            }

            var best = 0;
            source = "-";
            foreach (var job in EnabledJobs())
            {
                var level = Player.GetLevel(job);
                if (level > best)
                {
                    best = level;
                    source = job.ToString();
                }
            }
            return best;
        }

        private static IEnumerable<Job> EnabledJobs()
        {
            if (ShowMin) yield return Job.MIN;
            if (ShowBtn) yield return Job.BTN;
            if (ShowFsh) yield return Job.FSH;
        }

        private static void RebuildFiltered()
        {
            Dirty = false;
            Filtered.Clear();

            var itemSheet = Svc.Data.GetExcelSheet<Item>();
            var jobs = EnabledJobs().ToHashSet();

            foreach (var info in CollectableDatabase.Items.Values)
            {
                if (!jobs.Contains(info.ClassJob)) continue;
                if (info.ScripType == ScripType.Purple && !ShowPurple) continue;
                if (info.ScripType == ScripType.Orange && !ShowOrange) continue;

                // Overlap: item range [LevelMin, LevelMax] touches the slider range
                if (info.LevelMax < LevelMin || info.LevelMin > LevelMax) continue;
                if (HideInPlaylist && GatherList_Util.IsInList(info.ItemId, resolve: false)) continue;

                var item = itemSheet.GetRowOrDefault(info.ItemId);
                var name = item?.Name.ToString() ?? info.ItemId.ToString();
                if (Search.Length > 0 && !name.Contains(Search, StringComparison.OrdinalIgnoreCase)) continue;

                Filtered.Add(new Row(info, name, (uint)(item?.Icon ?? 0)));
            }

            // Best first, then by level, then name so the order is stable
            IOrderedEnumerable<Row> sorted = Sort switch
            {
                SortMode.Exp => Filtered.OrderByDescending(x => x.Info.MaxExperience),
                SortMode.Level => Filtered.OrderByDescending(x => x.Info.LevelMax),
                _ => Filtered.OrderByDescending(x => x.Info.ScripType).ThenByDescending(x => x.Info.MaxScrips),
            };
            var result = sorted.ThenByDescending(x => x.Info.LevelMax).ThenBy(x => x.Name).ToList();

            Filtered.Clear();
            Filtered.AddRange(result);

            // Drop selections that are filtered out, so "Add selected" only adds what you can see
            Selected.IntersectWith(Filtered.Select(x => x.Info.ItemId));
        }

        #endregion

        #region Table

        private static void DrawTable(Vector2 size)
        {
            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY
                      | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.NoSavedSettings;

            using var table = ImRaii.Table("CollectablesTable", 8, flags, size);
            if (!table.Success)
                return;

            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("##Select", ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Job");
            ImGui.TableSetupColumn("Lv");
            ImGui.TableSetupColumn("Scrip");
            ImGui.TableSetupColumn("Low");
            ImGui.TableSetupColumn("Mid");
            ImGui.TableSetupColumn("High");
            ImGui.TableHeadersRow();

            var iconSize = ImGui.GetFrameHeight();

            var clipper = ImGui.ImGuiListClipper();
            clipper.Begin(Filtered.Count, iconSize + ImGui.GetStyle().CellPadding.Y * 2);
            while (clipper.Step())
            {
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                    DrawRow(Filtered[i], iconSize);
            }
            clipper.End();
            clipper.Destroy();
        }

        private static void DrawRow(Row row, float iconSize)
        {
            var info = row.Info;
            var inList = GatherList_Util.IsInList(info.ItemId, resolve: false);

            ImGui.TableNextRow(ImGuiTableRowFlags.None, iconSize);
            ImGui.PushID((int)info.ItemId);

            // Select column. The row-wide selectable goes first (hover tooltip + right-click menu),
            // the checkbox is drawn on top of it afterwards so it still gets the click.
            ImGui.TableNextColumn();
            var cellStart = ImGui.GetCursorPos();
            ImGui.Selectable("##row", false, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowItemOverlap, new Vector2(0, iconSize));
            var hovered = ImGui.IsItemHovered();
            DrawContextMenu(row, inList);

            ImGui.SetCursorPos(cellStart);
            var selected = Selected.Contains(info.ItemId);
            if (ImGui.Checkbox("##sel", ref selected))
            {
                if (selected) Selected.Add(info.ItemId);
                else Selected.Remove(info.ItemId);
            }

            // Item (icon + name)
            ImGui.TableNextColumn();
            if (row.IconId != 0 && GameIcons.TryGetScaledIcon(row.IconId, (int)MathF.Round(iconSize), out var texture) && texture != null)
                ImGui.Image(texture.Handle, new Vector2(iconSize));
            else
                ImGui.Dummy(new Vector2(iconSize));
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(row.Name);
            if (inList)
            {
                ImGui.SameLine();
                ImGui.TextColored(HighColor, "(in playlist)");
            }

            // Job
            ImGui.TableNextColumn();
            Table_VertCenterText(info.JobAbbreviation);

            // Level
            ImGui.TableNextColumn();
            Table_VertCenterText(info.LevelMin == info.LevelMax ? $"{info.LevelMax}" : $"{info.LevelMin}-{info.LevelMax}");

            // Scrip
            ImGui.TableNextColumn();
            StatusDot(4.5f, ScripColor(info.ScripType));
            ImGui.SameLine();
            Table_VertCenterText(info.ScripType.ToString());

            // Tiers
            ImGui.TableNextColumn();
            DrawTier(info.Low, false);
            ImGui.TableNextColumn();
            DrawTier(info.Mid, false);
            ImGui.TableNextColumn();
            DrawTier(info.High, true);

            ImGui.PopID();

            if (hovered && !ImGui.IsPopupOpen(string.Empty, ImGuiPopupFlags.AnyPopupId))
                DrawTooltip(row);
        }

        private static void DrawTier(CollectableReward reward, bool high)
        {
            ImGui.AlignTextToFramePadding();
            if (high) ImGui.TextColored(HighColor, $"{reward.MinQuality}");
            else ImGui.TextUnformatted($"{reward.MinQuality}");
            ImGui.SameLine(0, 4f * ImGuiHelpers.GlobalScale);
            ImGui.TextDisabled($"-> {reward.Scrips} / {ShortExp(reward.Experience)}");
        }

        private static void DrawTooltip(Row row)
        {
            var info = row.Info;
            using var tooltip = ImRaii.Tooltip();

            Theme_Colors.HeaderText($"{row.Name}  ·  {info.JobAbbreviation}  ·  Lv {(info.LevelMin == info.LevelMax ? $"{info.LevelMax}" : $"{info.LevelMin}-{info.LevelMax}")}");
            ImGui.Separator();

            using (var table = ImRaii.Table("##TierTip", 4, ImGuiTableFlags.SizingFixedFit))
            {
                if (table.Success)
                {
                    ImGui.TableSetupColumn("Tier");
                    ImGui.TableSetupColumn("Collectability");
                    ImGui.TableSetupColumn("Scrips");
                    ImGui.TableSetupColumn("EXP");
                    ImGui.TableHeadersRow();

                    TipRow("Low", info.Low, info.ScripType, false);
                    TipRow("Mid", info.Mid, info.ScripType, false);
                    TipRow("High", info.High, info.ScripType, true);
                }
            }

            ImGui.TextDisabled("Right-click for options");
        }

        private static void TipRow(string tier, CollectableReward reward, ScripType scrip, bool high)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (high) ImGui.TextColored(HighColor, tier);
            else ImGui.TextUnformatted(tier);

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(reward.MaxQuality is int max ? $"{reward.MinQuality}-{max}" : $"{reward.MinQuality}+");

            ImGui.TableNextColumn();
            ImGui.TextColored(ScripColor(scrip), $"{reward.Scrips}");

            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{reward.Experience:N0}");
        }

        private static void DrawContextMenu(Row row, bool inList)
        {
            using var popup = ImRaii.ContextPopupItem("##CollectableMenu");
            if (!popup.Success)
                return;

            var canGather = Sheet_ItemInfo.ContainsKey(row.Info.ItemId);
            if (inList)
            {
                if (ImGui.MenuItem("Remove from playlist"))
                {
                    C.GatherList.RemoveAll(x => x.ItemId == row.Info.ItemId);
                    C.SaveDebounced();
                    Dirty = true;
                }
            }
            else if (ImGui.MenuItem("Add to playlist", string.Empty, false, canGather))
            {
                if (GatherList_Util.TryAdd(row.Info.ItemId, 1, resolve: false, extras: true))
                {
                    C.SaveDebounced();
                    Dirty = true;
                }
            }

            if (!canGather && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("No gathering route for this item yet (fish aren't supported by the playlist).");

            if (ImGui.MenuItem("Copy item name"))
                ImGui.SetClipboardText(row.Name);
        }

        #endregion

        #region Footer

        private static void DrawFooter()
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled($"{Filtered.Count:N0} of {CollectableDatabase.Items.Count:N0} collectables shown  ·  {Selected.Count} selected");

            if (Selected.Count > 0)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Clear selection"))
                    Selected.Clear();
            }

            const string addLabel = "+ Add selected to playlist";
            var width = ImGui.CalcTextSize(addLabel).X + ImGui.GetStyle().FramePadding.X * 2;
            ImGui.SameLine(ImGui.GetContentRegionMax().X - width);

            using (ImRaii.Disabled(Selected.Count == 0))
            {
                if (ImGui.Button(addLabel))
                {
                    var added = 0;
                    foreach (var id in Selected)
                    {
                        if (GatherList_Util.TryAdd(id, 1, resolve: false, extras: true))
                            added++;
                    }

                    if (added > 0)
                        C.SaveDebounced();

                    Selected.Clear();
                    Dirty = true;
                }
            }
        }

        #endregion

        #region Helpers

        private static Vector4 ScripColor(ScripType type) => type switch
        {
            ScripType.Purple => PurpleColor,
            ScripType.Orange => OrangeColor,
            _ => ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled],
        };

        private static string ShortExp(long exp) => exp >= 1000 ? $"{exp / 1000d:0.#}k" : exp.ToString();

        #endregion
    }
}
