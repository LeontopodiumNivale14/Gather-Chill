using Dalamud.Game.Text;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using GatherChill.ConfigFiles;
using GatherChill.Enums;
using GatherChill.Gui;
using GatherChill.Gui.ImGuiTable;
using GatherChill.Utilities.GatheringHelpers;
using GatherChill.Utilities.GatheringHelpers.GatherListUtils;
using GatherChill.Utilities.Tools;
using GatherChill.Utilities.Utility;
using System.Collections.Generic;
using static GatherChill.Ui.Tables.Table_Items;

namespace GatherChill.Ui.Tables;

internal class Table_GatherPlaylist
{
    public class GatherPlaylistTable : Table<Config.ItemInfo>
    {
        public Config.ItemInfo? ItemToRemove { get; set; }

        public GatherPlaylistTable(List<Config.ItemInfo> items, ImGuiEx.RealtimeDragDrop<Config.ItemInfo> dragDrop, Action<uint> openRoutePopup, bool timed, string? idSuffix = null, bool showZone = true)
        {
            Id = (timed ? "GatherPlaylist_Timed_V1" : "GatherPlaylist_V1") + (idSuffix ?? string.Empty);
            Sortable = false;
            ScrollFreezeCols = 0;

            // Not resizable and no saved settings: every zone section is its own table, and saved/resized
            // widths per table id made the sections drift apart (and piled up in the ini)
            Flags = ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.NoSavedSettings;

            var columns = new List<Column<Config.ItemInfo>>
            {
                new OrderColumn(dragDrop, items),
                new IconColumn(),
                new ItemColumn(),
            };

            // Zone sections already say the zone in their header
            if (showZone)
                columns.Add(new ZoneColumn());

            columns.Add(new GatherModeColumn());
            columns.Add(new GatherAmountColumn());
            columns.Add(new ExtrasColumn());
            columns.Add(new HaveColumn());

            if (timed)
                columns.Add(new UptimeColumn());

            columns.Add(new RoutesColumn(openRoutePopup));
            columns.Add(new RemoveColumn(item => ItemToRemove = item));

            Columns = [.. columns];
            Rows = items;
        }

        // Just a way for me ot make sure that it's always refreshing the list when it needs to (because the list itself is dynamic)
        public void Refresh() => IsFilterDirty = true;

        public override float CalculateLineHeight()
            => ImGui.GetFrameHeight() + ImGui.GetStyle().CellPadding.Y * 2;
    }

    /// <summary>
    /// Zone of the item's first enabled route (the same route the Route(s) column shows).
    /// Used by the Zone column and by "Group by Zone" in the playlist.
    /// </summary>
    public static bool TryGetItemZone(uint itemId, out uint territoryId, out string zoneName)
    {
        territoryId = 0;
        zoneName = string.Empty;

        if (!C.ItemRoutes.TryGetValue(itemId, out var selection) || selection.EnabledRoutes.Count == 0)
            return false;

        var route = selection.EnabledRoutes.First();
        if (Gather_Util.Sheet_RouteInfo.TryGetValue(route, out var info))
        {
            territoryId = info.TerritoryId;
            zoneName = info.ZoneName ?? string.Empty;
            return territoryId != 0;
        }

        // Custom routes (99000+) aren't in the sheet, but the route file still knows its zone
        if (P.routeEditor.GetRoute(route) is { } custom)
        {
            territoryId = custom.TerritoryId;
            zoneName = custom.ZoneName ?? string.Empty;
            return territoryId != 0;
        }

        return false;
    }

    public sealed class ZoneColumn : Column<Config.ItemInfo>
    {
        public ZoneColumn()
        {
            Label = "Zone";
            SetFixedWidth(170 * ImGuiHelpers.GlobalScale);
            Flags = ImGuiTableColumnFlags.WidthFixed;
        }

        public override void DrawColumn(Config.ItemInfo row)
        {
            ImGui.AlignTextToFramePadding();
            if (TryGetItemZone(row.ItemId, out _, out var zoneName) && zoneName.Length > 0)
                ImGui.TextUnformatted(zoneName);
            else
                ImGui.TextDisabled("-");
        }
    }

    public sealed class OrderColumn : Column<Config.ItemInfo>
    {
        private readonly ImGuiEx.RealtimeDragDrop<Config.ItemInfo> _dragDrop;
        private readonly List<Config.ItemInfo> _items;

        public OrderColumn(ImGuiEx.RealtimeDragDrop<Config.ItemInfo> dragDrop, List<Config.ItemInfo> items)
        {
            _dragDrop = dragDrop;
            _items = items;
            Label = "##Order";
            SetFixedWidth(30 * ImGuiHelpers.GlobalScale);
            Flags = ImGuiTableColumnFlags.WidthFixed;
        }

        // Header is intentionally blank
        public override bool DrawFilter() => false;

        public override void DrawColumn(Config.ItemInfo row)
        {
            var index = _items.IndexOf(row);
            if (index < 0)
                return;

            var uniqueId = row.ItemId.ToString();

            _dragDrop.NextRow();
            _dragDrop.SetRowColor(uniqueId);
            _dragDrop.DrawButtonDummy(uniqueId, _items, index);
        }
    }

    // Item icon on its own, so the name column can stretch cleanly
    public sealed class IconColumn : Column<Config.ItemInfo>
    {
        public IconColumn()
        {
            Label = "##Icon";
            // Table.Draw multiplies by GlobalScale again, so undo it here to land on exactly the button size
            SetFixedWidth((ImGui.GetFrameHeight() + 4f) / ImGuiHelpers.GlobalScale);
            Flags = ImGuiTableColumnFlags.WidthFixed;
        }

        // Header is intentionally blank
        public override bool DrawFilter() => false;

        public override void DrawColumn(Config.ItemInfo row)
        {
            if (!Gather_Util.Sheet_ItemInfo.TryGetValue(row.ItemId, out var sheetInfo))
                return;

            ImGui_Ice.ImageButton(sheetInfo.IconId, $"ItemIcon_{row.ItemId}");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(sheetInfo.Name);
        }
    }

    public sealed class ItemColumn : Column<Config.ItemInfo>
    {
        private static readonly uint LockedRowColor = ImGui.GetColorU32(new Vector4(0.9f, 0.1f, 0.1f, 0.7f));

        public ItemColumn()
        {
            Label = "Item";
            // Takes whatever width the fixed columns leave. (Used to be overwritten to WidthFixed with a
            // width of 1, which only looked right because the saved/resized width hid it.)
            SetStretchWidth();
        }

        public override void DrawColumn(Config.ItemInfo row)
        {
            if (!Gather_Util.Sheet_ItemInfo.TryGetValue(row.ItemId, out var sheetInfo))
            {
                ImGui.TextDisabled($"Unknown item {row.ItemId}");
                return;
            }

            var nameText = sheetInfo.IsCollectable
                ? $"{sheetInfo.Name} {SeIconChar.Collectible.ToIconString()}"
                : sheetInfo.Name;

            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(nameText);

            foreach (var route in sheetInfo.RouteInfo)
            {
                var folklore = Gather_Util.Sheet_RouteInfo[route].Folklore;
                if (folklore.ItemId == 0)
                    continue;

                var unlocked = Svc.UnlockState.IsItemUnlocked(folklore.SheetInfo);

                ImGui.SameLine();
                ImGui_Ice.ImageButton(folklore.IconId, folklore.Name, unlocked);

                if (unlocked)
                    continue;

                
                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, LockedRowColor);
                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, LockedRowColor);

                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip($"We don't have the following folklore unlocked: {folklore.Name}\n" +
                                     $"This item will not be able to be gathered");
                }
            }

            if (!GatherList_Util.CanGather(row.ItemId))
            {
                ImGui.SameLine();
                ImGui_Ice.IconWithTooltip(FontAwesomeIcon.ExclamationTriangle, "Can't gather, not high enough level", false);
            }

            // Timed nodes only spawn on the home world
            if (Utils.IsTimedSkippedOffHomeWorld(row.ItemId))
            {
                ImGui.SameLine();
                ImGui_Ice.IconWithTooltip(FontAwesomeIcon.Globe,
                    "Timed node: you're not on your home world.\nThis item is skipped until you go back home", false);
            }

            // Treasure maps (Item FilterGroup 18) share the 18h map allowance
            if (sheetInfo.IsMap)
            {
                var canGather = Utils.CanGatherMap(out var remaining, out var known);
                if (!known)
                {
                    ImGui.SameLine();
                    ImGui_Ice.IconWithTooltip(FontAwesomeIcon.QuestionCircle,
                        "Map cooldown not loaded yet.\nIt's requested on login, or open the Timers window to load it.", false);
                }
                else if (!canGather)
                {
                    ImGui.SameLine();
                    ImGui_Ice.IconWithTooltip(FontAwesomeIcon.Clock,
                        $"Map on cooldown, next one in {(int)remaining.TotalHours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}\n" +
                        "This map can't be gathered until then", false);
                }
            }
        }
    }

    public sealed class GatherModeColumn : Column<Config.ItemInfo>
    {
        private static readonly string[] ModeNames = Enum.GetNames<GatherMode>();

        public GatherModeColumn()
        {
            Label = "Mode";

            var textWidth = 0f;
            foreach (var name in ModeNames)
                textWidth = Math.Max(textWidth, ImGui.CalcTextSize(name).X);

            var style = ImGui.GetStyle();
            var comboWidth = textWidth + style.FramePadding.X * 2 + ImGui.GetFrameHeight();

            SetFixedWidth(comboWidth + style.CellPadding.X * 2);
            Flags = ImGuiTableColumnFlags.WidthFixed;
        }

        public override void DrawColumn(Config.ItemInfo row)
        {
            ImGui.SetNextItemWidth(-1);
            using var combo = ImRaii.Combo("##GatherMode", row.Mode.ToString());
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Gather: collect this many more from your current inventory.\nKeep: gather until your inventory holds this many.");

            if (!combo.Success)
                return;

            foreach (var mode in Enum.GetValues<GatherMode>())
            {
                if (!ImGui.Selectable(mode.ToString(), row.Mode == mode))
                    continue;

                row.Mode = mode;
                C.SaveDebounced();
            }
        }
    }

    public sealed class GatherAmountColumn : Column<Config.ItemInfo>
    {
        public GatherAmountColumn()
        {
            Label = "Amount";
            SetFixedWidth(110 * ImGuiHelpers.GlobalScale);
            Flags = ImGuiTableColumnFlags.WidthFixed;
        }

        public override void DrawColumn(Config.ItemInfo row)
        {
            var isKeep = row.Mode == GatherMode.Keep;
            var amount = isKeep ? row.KeepAmount : row.GatherAmount;

            ImGui.SetNextItemWidth(100 * ImGuiHelpers.GlobalScale);
            if (!ImGui.InputInt("##Amount", ref amount, 1, 10))
                return;

            // Clamping this so a user can't go negative (I know there is people that will
            amount = Math.Max(amount, 0);

            if (isKeep)
                row.KeepAmount = amount;
            else
                row.GatherAmount = amount;

            C.SaveDebounced();
        }
    }

    public sealed class ExtrasColumn : Column<Config.ItemInfo>
    {
        public ExtrasColumn()
        {
            Label = "Extras?";
            SetFixedWidth(60 * ImGuiHelpers.GlobalScale);
            Flags = ImGuiTableColumnFlags.WidthFixed;
        }

        public override void DrawColumn(Config.ItemInfo row)
        {
            var extras = row.Extras;
            if (ImGui.Checkbox("##Extras", ref extras))
            {
                row.Extras = extras;
                C.SaveDebounced();
            }

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Finish the current node even after reaching the requested amount.");
        }
    }

    public sealed class HaveColumn : Column<Config.ItemInfo>
    {
        public HaveColumn()
        {
            Label = "Have";
            SetFixedWidth(70 * ImGuiHelpers.GlobalScale);
            Flags = ImGuiTableColumnFlags.WidthFixed;
        }

        public override void DrawColumn(Config.ItemInfo row)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.Text($"{Utils.GetItemCount(row.ItemId):N0}");
        }
    }

    public sealed class RoutesColumn : Column<Config.ItemInfo>
    {
        private readonly Action<uint> _openRoutePopup;

        public RoutesColumn(Action<uint> openRoutePopup)
        {
            _openRoutePopup = openRoutePopup;
            Label = "Route(s)";
            SetFixedWidth(120 * ImGuiHelpers.GlobalScale);
            Flags = ImGuiTableColumnFlags.WidthFixed;
        }

        public override void DrawColumn(Config.ItemInfo row)
        {
            var enabledRoutes = C.ItemRoutes[row.ItemId].EnabledRoutes;
            var count = enabledRoutes.Count();
            if (count == 0)
            {
                ImGui.TextDisabled("None");
                return;
            }

            var firstRoute = enabledRoutes.First();
            var routeText = count > 1 ? $"{firstRoute} + {count - 1}" : $"{firstRoute}";

            if (ImGui.Button(routeText))
                _openRoutePopup(row.ItemId);

            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.Text("Select which routes you would like to do");
                ImGui.EndTooltip();
            }

            var routeDetails = P.routeEditor.GetRoute(firstRoute);
            if (routeDetails.AetheryteId != 0)
                return;

            ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(EColor.Red));
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.Text("We don't have an aetheryte for this currently set, so you'll need to tp here yourself");
                ImGui.EndTooltip();
            }
        }
    }

    public sealed class UptimeColumn : Column<Config.ItemInfo>
    {
        public UptimeColumn()
        {
            Label = "Uptime";
            SetFixedWidth(170 * ImGuiHelpers.GlobalScale);
            Flags = ImGuiTableColumnFlags.WidthFixed;
        }

        public override void DrawColumn(Config.ItemInfo row)
        {
            var windows = Gather_Util.UptimeHelper.GetEnabledWindows(row.ItemId);
            Gather_Util.UptimeHelper.Draw(windows, "No routes enabled");
        }
    }

    public sealed class RemoveColumn : Column<Config.ItemInfo>
    {
        private readonly Action<Config.ItemInfo> _onRemove;

        public RemoveColumn(Action<Config.ItemInfo> onRemove)
        {
            _onRemove = onRemove;
            Label = "Remove";
            SetFixedWidth(70 * ImGuiHelpers.GlobalScale);
            Flags = ImGuiTableColumnFlags.WidthFixed;
        }

        public override void DrawColumn(Config.ItemInfo row)
        {
            if (ImGuiEx.IconButton(FontAwesomeIcon.Trash, $"Remove_{row.ItemId}"))
            {
                _onRemove(row);
            }
        }
    }
}
