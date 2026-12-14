using Dalamud.Interface.Utility.Raii;
using GatherChill.ConfigFiles;
using GatherChill.Enums;
using GatherChill.Gui;
using GatherChill.Scheduler;
using GatherChill.Ui.Tables;
using GatherChill.Utilities.GatheringHelpers;
using GatherChill.Utilities.GatheringHelpers.GatherListUtils;
using System.Collections.Generic;

namespace GatherChill.Ui.Tabs_MainWindow.GatheringMode;

internal partial class GatheringMode_Ui
{
    private static float _modeWindow = 100f;

    private static readonly List<Config.ItemInfo> _normalItems = new();
    private static readonly List<Config.ItemInfo> _timedItems = new();

    private static Table_GatherPlaylist.GatherPlaylistTable? _normalTable;
    private static Table_GatherPlaylist.GatherPlaylistTable? _timedTable;

    // Keeping these separate. Partially because I want to still let users set a priority for timed nodes. And don't wanna fuck with timed vs not 
    private static readonly ImGuiEx.RealtimeDragDrop<Config.ItemInfo> _normalDragDrop = new("GatherItemOrder_Normal", id => id.ItemId.ToString());
    private static readonly ImGuiEx.RealtimeDragDrop<Config.ItemInfo> _timedDragDrop = new("GatherItemOrder_Timed", id => id.ItemId.ToString());
    private static GatherList_Util.ImportResult? lastImport;

    public static void Playlist_Window(float width)
    {
        using (var child_Buttons = ImRaii.Child("Gather Playlist: Buttons", new(width, _modeWindow), true))
        {
            if (!child_Buttons.Success)
                return;

            if (ImGuiEx.IconButtonWithText(FontAwesomeIcon.Play, "Start", Gather_Helper.State == IceState.Idle))
            {
                Gather_Helper.State = IceState.Start;
            }
            ImGui.SameLine();
            if (ImGuiEx.IconButton(FontAwesomeIcon.Square, "##StopGathering", enabled: Gather_Helper.State != IceState.Idle))
            {
                SchedulerMain.DisablePlugin();
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Stop");

            // Search box fills whatever the right-hand buttons don't use (measured last frame)
            ImGui.SameLine();
            var spacingX = ImGui.GetStyle().ItemSpacing.X;
            ImGui.SetNextItemWidth(Math.Max(150f, ImGui.GetContentRegionAvail().X - _toolbarRightWidth - spacingX));
            ImGui.InputTextWithHint("##PlaylistSearch", "Add an item by name or id...", ref _pickerSearch, 64);

            ImGui.SameLine();
            var rightStartX = ImGui.GetCursorScreenPos().X;
            var canGroup = Gather_Helper.State == IceState.Idle && C.GatherList.Count > 1;
            if (ImGuiEx.IconButtonWithText(FontAwesomeIcon.LayerGroup, "Group by Zone", canGroup))
                GroupPlaylistByZone();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Reorders the playlist so items in the same zone sit together.\n" +
                                 "Zones keep the order they first show up in, and items keep their order inside a zone.\n" +
                                 "Uses each item's selected route. Items with no route go to the bottom.");

            ImGui.SameLine();
            var view = C.Playlist_ZoneView ? PlaylistView.ByZone : PlaylistView.List;
            if (ImGui_Ice.SegmentedControl("##PlaylistView", ref view, v => v == PlaylistView.ByZone ? "By zone" : "List"))
            {
                C.Playlist_ZoneView = view == PlaylistView.ByZone;
                C.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("By zone shows the in-order list as collapsible zone sections.\n" +
                                 "The playlist is gathered top to bottom, so this also keeps each zone's items together.");

            ImGui.SameLine();
            if (ImGuiEx.IconButton(FontAwesomeIcon.EllipsisH, "##PlaylistMore"))
                ImGui.OpenPopup(MoreMenuPopupId);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("More: import, save, set all to Gather/Keep, clear");

            _toolbarRightWidth = ImGui.GetItemRectMax().X - rightStartX;

            DrawMoreMenu();
            HandleMenuRequests();

            DrawInlineSearchResults();
            DrawClearAllPopup();
            SavePopup();

            _modeWindow = ImGui.GetCursorPosY() + ImGui.GetStyle().WindowPadding.Y;
        }

        using (var child_Table = ImRaii.Child("Gather Playlist: Table", ImGui.GetContentRegionAvail(), true))
        {
            if (!child_Table.Success)
                return;

            if (C.GatherList.Count == 0)
            {
                ImGui.TextDisabled("We have no items to gather... sadge. Please add some?");
                return;
            }

            RebuildPartitions();

            if (C.Playlist_ZoneView)
            {
                DrawZoneView();
            }
            else
            {
                DrawItemTable("Gather in order", _normalItems, ref _normalTable, _normalDragDrop, timed: false);
                ImGui.Spacing();
                DrawItemTable("Timed nodes (gathered when up)", _timedItems, ref _timedTable, _timedDragDrop, timed: true);
            }

            SyncOrder();
        }

        RouteSelector_Popup();
    }
    private static void TeamcraftImporter()
    {
        {
            var result = GatherList_Util.ImportFromTeamcraft(ImGui.GetClipboardText());
            C.Save();
            lastImport = result;

            if (lastImport.Added > 0)
            {
                Notify.Success($"Gather & Chill has added: {lastImport.Added:N0} items");
            }
            else
            {
                Notify.Error($"Gather & Chill found no items to add, did you set the clipboard properly?");
            }

            foreach (var (input, matched) in result.FuzzyMatches)
                Svc.Log.Information($"Teamcraft import: '{input}' matched to '{matched}'");
            if (result.NotFound.Count != 0)
                Svc.Log.Warning($"Teamcraft import: couldn't find {string.Join(", ", result.NotFound)}");
            if (result.NotGatherable.Count != 0)
                Svc.Log.Information($"Teamcraft import: no gather route for {string.Join(", ", result.NotGatherable)}");
        }
    }

    public enum PlaylistView
    {
        List,
        ByZone,
    }

    private static float _toolbarRightWidth = 300f;

    #region Inline Search Results

    private const int InlineSearchMaxRows = 8;

    // Shows under the toolbar while something is typed in the search box. Click a row to add it.
    private static void DrawInlineSearchResults()
    {
        if (string.IsNullOrWhiteSpace(_pickerSearch))
            return;

        RebuildPickerFilterIfNeeded();

        ImGui.Separator();
        if (_pickerFiltered.Count == 0)
        {
            ImGui.TextDisabled("No gatherable items match that.");
            return;
        }

        var rowHeight = ImGui.GetFrameHeight();
        foreach (var (itemId, item) in _pickerFiltered.Take(InlineSearchMaxRows))
        {
            // Exact match: picking a reducible and picking its result are separate entries
            var added = GatherList_Util.IsInList(itemId, resolve: false);
            var rowStart = ImGui.GetCursorScreenPos();

            var clicked = ImGui.Selectable($"##search{itemId}", false, ImGuiSelectableFlags.None, new Vector2(0, rowHeight));

            ImGui.SetCursorScreenPos(rowStart);
            if (GameIcons.TryGetScaledIcon(item.IconId, (int)MathF.Round(rowHeight), out var texture))
                ImGui.Image(texture.Handle, new Vector2(rowHeight));
            else
                ImGui.Dummy(new Vector2(rowHeight));

            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            if (added)
                ImGui.TextDisabled($"{item.Name} (added)");
            else
                ImGui.TextUnformatted(item.Name);

            DrawReductionHint(itemId);

            if (!clicked || added)
                continue;

            if (GatherList_Util.TryAdd(itemId, 1, resolve: false))
                C.SaveDebounced();

            _pickerSearch = string.Empty;
            return;
        }

        var hidden = _pickerFiltered.Count - InlineSearchMaxRows;
        if (hidden > 0)
            ImGui.TextDisabled($"+{hidden} more, keep typing to narrow it down");
    }

    #endregion

    #region More (...) Menu

    private const string MoreMenuPopupId = "GatherChill_PlaylistMoreMenu";
    private static bool _requestSavePopup;
    private static bool _requestClearPopup;

    private static void DrawMoreMenu()
    {
        using var popup = ImRaii.Popup(MoreMenuPopupId);
        if (!popup.Success)
            return;

        if (ImGui.Selectable("Import from clipboard"))
            TeamcraftImporter();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Adds items from your clipboard.\n" +
                             "Works with teamcraft, artisan, and workshoppa exports off the top of my head");

        if (ImGui.Selectable("Save list..."))
            _requestSavePopup = true;

        ImGui.Separator();

        var hasItems = C.GatherList.Count > 0;
        if (ImGui.Selectable("Set all to Gather", false, hasItems ? ImGuiSelectableFlags.None : ImGuiSelectableFlags.Disabled))
            SetMode(C.GatherList, GatherMode.Gather);
        if (ImGui.Selectable("Set all to Keep", false, hasItems ? ImGuiSelectableFlags.None : ImGuiSelectableFlags.Disabled))
            SetMode(C.GatherList, GatherMode.Keep);

        ImGui.Separator();

        var canClear = Gather_Helper.State == IceState.Idle && hasItems;
        using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.55f, 0.55f, 1f), canClear))
        {
            if (ImGui.Selectable("Clear all...", false, canClear ? ImGuiSelectableFlags.None : ImGuiSelectableFlags.Disabled))
                _requestClearPopup = true;
        }
    }

    // Popups can't be opened from inside the menu (different id stack), so the menu just asks and we open them here
    private static void HandleMenuRequests()
    {
        if (_requestSavePopup)
        {
            _requestSavePopup = false;
            _listName = string.Empty;
            _listDescription = string.Empty;
            ImGui.OpenPopup(SavePopupID);
        }

        if (_requestClearPopup)
        {
            _requestClearPopup = false;
            ImGui.OpenPopup(ClearAllPopupId);
        }
    }

    private static void SetMode(IEnumerable<Config.ItemInfo> items, GatherMode mode)
    {
        var changed = false;
        foreach (var item in items)
        {
            if (item.Mode == mode)
                continue;

            item.Mode = mode;
            changed = true;
        }

        if (changed)
            C.SaveDebounced();
    }

    #endregion

    #region Zone View

    private sealed class ZoneGroup
    {
        public uint TerritoryId;
        public string Name = string.Empty;
        public readonly List<Config.ItemInfo> Items = new();
        public readonly ImGuiEx.RealtimeDragDrop<Config.ItemInfo> DragDrop;
        public Table_GatherPlaylist.GatherPlaylistTable? Table;

        public ZoneGroup(uint territoryId)
        {
            TerritoryId = territoryId;
            DragDrop = new($"GatherItemOrder_Zone_{territoryId}", id => id.ItemId.ToString());
        }
    }

    // Cached per territory so each zone keeps its table + drag state between frames
    private static readonly Dictionary<uint, ZoneGroup> _zoneCache = new();
    private static readonly List<ZoneGroup> _zoneOrder = new();

    private static void RebuildZoneGroups()
    {
        foreach (var group in _zoneCache.Values)
            group.Items.Clear();
        _zoneOrder.Clear();

        ZoneGroup? noZone = null;
        foreach (var item in _normalItems)
        {
            var hasZone = Table_GatherPlaylist.TryGetItemZone(item.ItemId, out var territoryId, out var zoneName);
            var key = hasZone ? territoryId : 0u;

            if (!_zoneCache.TryGetValue(key, out var group))
            {
                group = new ZoneGroup(key);
                _zoneCache[key] = group;
            }

            if (group.Items.Count == 0)
            {
                group.Name = !hasZone ? "No route / unknown zone"
                           : zoneName.Length > 0 ? zoneName
                           : $"Territory {territoryId}";

                if (hasZone)
                    _zoneOrder.Add(group);
                else
                    noZone = group;
            }

            group.Items.Add(item);
        }

        // Same rule as Group by Zone: items without a zone live at the bottom
        if (noZone != null)
            _zoneOrder.Add(noZone);
    }

    private static void DrawZoneView()
    {
        RebuildZoneGroups();

        int moveFrom = -1, moveTo = -1;
        var style = ImGui.GetStyle();
        var buttonSize = ImGui.GetFrameHeight();
        var buttonsWidth = buttonSize * 3 + style.ItemSpacing.X * 2;

        for (var i = 0; i < _zoneOrder.Count; i++)
        {
            var group = _zoneOrder[i];
            using var id = ImRaii.PushId($"Zone_{group.TerritoryId}");

            var startX = ImGui.GetCursorPosX();
            var avail = ImGui.GetContentRegionAvail().X;

            var label = $"{group.Name}  ({group.Items.Count} item{(group.Items.Count == 1 ? "" : "s")})###ZoneHeader";
            var open = ImGui.CollapsingHeader(label, ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.AllowItemOverlap);

            // Header buttons, right aligned: move zone up / down, zone menu
            ImGui.SameLine(startX + avail - buttonsWidth);
            if (ImGuiEx.IconButton(FontAwesomeIcon.ChevronUp, "##ZoneUp", enabled: i > 0))
            {
                moveFrom = i;
                moveTo = i - 1;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Move this zone up");

            ImGui.SameLine();
            if (ImGuiEx.IconButton(FontAwesomeIcon.ChevronDown, "##ZoneDown", enabled: i < _zoneOrder.Count - 1))
            {
                moveFrom = i;
                moveTo = i + 1;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Move this zone down");

            ImGui.SameLine();
            if (ImGuiEx.IconButton(FontAwesomeIcon.EllipsisH, "##ZoneMenu"))
                ImGui.OpenPopup("ZoneMenu");

            using (var zoneMenu = ImRaii.Popup("ZoneMenu"))
            {
                if (zoneMenu.Success)
                {
                    ImGui.TextDisabled(group.Name);
                    ImGui.Separator();
                    if (ImGui.Selectable("Set zone to Gather"))
                        SetMode(group.Items, GatherMode.Gather);
                    if (ImGui.Selectable("Set zone to Keep"))
                        SetMode(group.Items, GatherMode.Keep);
                }
            }

            if (!open)
                continue;

            DrawItemTable(null, group.Items, ref group.Table, group.DragDrop, timed: false, idSuffix: $"_Zone_{group.TerritoryId}", showZone: false);
            ImGui.Spacing();
        }

        if (moveFrom >= 0 && moveTo >= 0)
        {
            var moved = _zoneOrder[moveFrom];
            _zoneOrder.RemoveAt(moveFrom);
            _zoneOrder.Insert(moveTo, moved);
        }

        // The zone sections are the order now (drag / remove / move all land in the group lists)
        _normalItems.Clear();
        foreach (var group in _zoneOrder)
            _normalItems.AddRange(group.Items);

        ImGui.Spacing();
        if (ImGui.CollapsingHeader($"Timed nodes (gathered when up)  ({_timedItems.Count})###TimedHeader", ImGuiTreeNodeFlags.DefaultOpen))
            DrawItemTable(null, _timedItems, ref _timedTable, _timedDragDrop, timed: true);
    }

    #endregion

    // Matches the route popup: normal routes win if both exist
    private static bool IsTimedItem(uint itemId)
    {
        if (!Gather_Util.Sheet_ItemInfo.TryGetValue(itemId, out var info))
            return false;

        return info.NormalRoutes.Count == 0 && info.TimedRoutes.Count > 0;
    }

    private static void RebuildPartitions()
    {
        _normalItems.Clear();
        _timedItems.Clear();

        foreach (var item in C.GatherList)
        {
            if (IsTimedItem(item.ItemId))
                _timedItems.Add(item);
            else
                _normalItems.Add(item);
        }
    }

    // Doing this so I can keep the normal items -> timed items in order
    // If I don't, then it's going to get messy with the list...
    private static void SyncOrder()
    {
        var merged = _normalItems.Concat(_timedItems).ToList();
        if (merged.SequenceEqual(C.GatherList))
            return;

        C.GatherList.Clear();
        C.GatherList.AddRange(merged);
        C.SaveDebounced();
    }

    // One-shot reorder: both lists get grouped on their own, then written back normal -> timed
    private static void GroupPlaylistByZone()
    {
        RebuildPartitions();
        var grouped = GroupByZone(_normalItems).Concat(GroupByZone(_timedItems)).ToList();
        if (grouped.SequenceEqual(C.GatherList))
            return;

        C.GatherList.Clear();
        C.GatherList.AddRange(grouped);
        C.Save();
    }

    // Stable: zones are ranked by where they first appear, so whatever is at the top stays first
    private static List<Config.ItemInfo> GroupByZone(List<Config.ItemInfo> items)
    {
        var zoneRank = new Dictionary<uint, int>();

        int Rank(Config.ItemInfo item)
        {
            if (!Table_GatherPlaylist.TryGetItemZone(item.ItemId, out var territoryId, out _))
                return int.MaxValue; // no route / unknown zone -> bottom

            if (!zoneRank.TryGetValue(territoryId, out var rank))
            {
                rank = zoneRank.Count;
                zoneRank[territoryId] = rank;
            }
            return rank;
        }

        // Ranks are handed out in list order before sorting (OrderBy is stable)
        var ranked = items.Select(x => (Item: x, Rank: Rank(x))).ToList();
        return ranked.OrderBy(x => x.Rank).Select(x => x.Item).ToList();
    }

    private static void DrawItemTable(string? header, List<Config.ItemInfo> items, ref Table_GatherPlaylist.GatherPlaylistTable? table, ImGuiEx.RealtimeDragDrop<Config.ItemInfo> dragDrop, bool timed, string? idSuffix = null, bool showZone = true)
    {
        if (header != null)
            ImGui.TextUnformatted(header);

        if (items.Count == 0)
        {
            ImGui.TextDisabled("Nothing here.");
            return;
        }

        table ??= new(items, dragDrop, RouteSelector_OpenPopup, timed, idSuffix, showZone);
        table.Refresh();

        dragDrop.Begin();
        table.Draw();

        if (table.ItemToRemove is { } itemToRemove)
        {
            // Remove from the sub-list too, otherwise SyncOrder would write it back this frame
            items.Remove(itemToRemove);
            C.GatherList.Remove(itemToRemove);
            C.SaveDebounced();
            table.ItemToRemove = null;
        }

        dragDrop.End();
    }

    #region Route Selector Popup

    private static uint _routeSelector_itemId = 0;
    private static bool _routeSelectorPopup;

    public static void RouteSelector_OpenPopup(uint itemId)
    {
        _routeSelector_itemId = itemId;
        _routeSelectorPopup = true;
    }
    private const int RoutesPerPage = 10;
    private static int _routePage;

    public static void RouteSelector_Popup()
    {
        string popupName = "Route Selector: Popup";

        if (_routeSelectorPopup)
        {
            _routePage = 0;
            ImGui.OpenPopup(popupName);
            _routeSelectorPopup = false;
        }

        using (var popup = ImRaii.Popup(popupName))
        {
            if (!popup.Success)
                return;

            if (!Gather_Util.Sheet_ItemInfo.TryGetValue(_routeSelector_itemId, out var itemInfo))
                return;

            ImGui_Ice.ImageButtonWithText(itemInfo.IconId, itemInfo.Name, itemInfo.Name);
            var list = itemInfo.NormalRoutes.Count != 0 ? itemInfo.NormalRoutes : itemInfo.TimedRoutes;
            list = list.OrderBy(x => Gather_Util.Sheet_RouteInfo[x].TerritoryId)
                       .ThenBy(x => Gather_Util.Sheet_RouteInfo[x].Job)
                       .ThenBy(x => x).ToList();

            int totalPages = Math.Max(1, (list.Count + RoutesPerPage - 1) / RoutesPerPage);
            _routePage = Math.Clamp(_routePage, 0, totalPages - 1);

            var pageRoutes = list.Skip(_routePage * RoutesPerPage).Take(RoutesPerPage).ToList();
            bool needsPaging = totalPages > 1;

            var flags = ImGuiTableFlags.Borders | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg;
            using (var table = ImRaii.Table("Selectable Table", 5, flags))
            {
                if (!table.Success)
                    return;

                ImGui.TableSetupColumn("Select");
                ImGui.TableSetupColumn("RouteId");
                ImGui.TableSetupColumn("Location");
                ImGui.TableSetupColumn("Type");
                ImGui.TableSetupColumn("Flag");
                ImGui.TableHeadersRow();

                var config = C.ItemRoutes[_routeSelector_itemId].EnabledRoutes;
                bool isNormal = itemInfo.NormalRoutes.Count != 0;
                bool timedMulti = itemInfo.TimedRoutes.Count > 1;

                foreach (var route in pageRoutes)
                {
                    using var push = ImRaii.PushId($"{route}");

                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);

                    if (isNormal)
                    {
                        if (ImGui.RadioButton($"##{route}", config.Contains(route)))
                        {
                            config.Clear();
                            config.Add(route);

                            C.Save();
                            ImGui.CloseCurrentPopup();
                        }
                    }
                    else if (timedMulti)
                    {
                        var isEnabled = config.Contains(route);
                        if (ImGui.Checkbox($"##{route}", ref isEnabled))
                        {
                            bool multiEnabled = config.Count > 1;

                            if (isEnabled)
                                config.Add(route);
                            else if (multiEnabled)
                                config.Remove(route);

                            C.Save();
                        }
                    }

                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.Text($"{route}");
                    var routeDetails = P.routeEditor.GetRoute(route);
                    if (routeDetails.AetheryteId == 0)
                    {
                        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(EColor.Red));
                        ImGui.SameLine();
                        ImGui_Ice.Icon(FontAwesomeIcon.ExclamationTriangle);
                        if (ImGui.IsItemHovered())
                        {
                            ImGui.BeginTooltip();
                            ImGui.Text("We are missing details for this (aetheryte probably) so this might not work");
                            ImGui.EndTooltip();
                        }
                    }

                    if (!Gather_Util.Sheet_RouteInfo.TryGetValue(route, out var routeInfo))
                        continue;

                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.Text($"{routeInfo.ZoneName}");

                    ImGui.TableNextColumn();
                    GameIcons.DrawInline(Gather_Util.Job_IconIds[routeInfo.Job].IconId, false);

                    ImGui.TableNextColumn();
                    if (ImGuiEx.IconButton(FontAwesomeIcon.Flag, "Location"))
                        routeInfo.Map.OpenMap($"Route {route}");
                }

                // Pad the last page so the popup height stays constant between pages
                if (needsPaging)
                {
                    float rowHeight = ImGui.GetFrameHeight() + ImGui.GetStyle().CellPadding.Y * 2;
                    for (int i = pageRoutes.Count; i < RoutesPerPage; i++)
                    {
                        ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);
                        ImGui.TableNextColumn();
                    }
                }
            }

            if (!needsPaging)
                return;

            using (ImRaii.Disabled(_routePage == 0))
            {
                if (ImGuiEx.IconButton(FontAwesomeIcon.ChevronLeft, "Prev Page"))
                    _routePage--;
            }

            ImGui.SameLine();
            ImGui.Text($"Page {_routePage + 1} / {totalPages}");
            ImGui.SameLine();

            using (ImRaii.Disabled(_routePage >= totalPages - 1))
            {
                if (ImGuiEx.IconButton(FontAwesomeIcon.ChevronRight, "Next Page"))
                    _routePage++;
            }
        }
    }

    #endregion

    #region Item Picker Popup

    private const string PickerPopupId = "GatherChill_ItemPickerPopup";
    private const int PickerPageSize = 15;

    /// <summary>false = sort by name, true = sort by itemId</summary>
    private static bool PickerSortById = false;

    /// <summary>
    /// Items found in any of these territories never show up in the picker.
    /// Add territory ids here (TerritoryType row ids).
    /// </summary>
    private static readonly HashSet<uint> TerritoryBlacklist = new()
    {
        512, 514, 515, 624, 625, 656, 901, 929, 939 // Diadem Territories
    };

    private static string _pickerSearch = "";
    private static string _pickerLastSearch = null;
    private static int _pickerLastSheetCount = -1;
    private static bool _pickerLastSortById = false;
    private static int _pickerPage = 0;
    private static bool _pickerOpenRequested;
    private static List<KeyValuePair<uint, Gather_Util.ItemEntry>> _pickerFiltered = new();

    private static int PickerMaxPage => Math.Max(0, (_pickerFiltered.Count - 1) / PickerPageSize);

    private static bool IsItemBlacklisted(Gather_Util.ItemEntry item)
    {
        if (TerritoryBlacklist.Count == 0)
            return false;

        if (item.Territories == null)
            return false;

        foreach (var territoryId in item.Territories())
        {
            if (TerritoryBlacklist.Contains(territoryId))
                return true;
        }

        return false;
    }

    private static void OpenItemPicker()
    {
        _pickerSearch = "";
        _pickerLastSearch = null; // forces a rebuild, which also resets the page
        _pickerOpenRequested = true;
    }

    private static void DrawItemPicker()
    {
        if (_pickerOpenRequested)
        {
            ImGui.OpenPopup(PickerPopupId);
            _pickerOpenRequested = false;
        }

        ImGui.SetNextWindowSizeConstraints(new Vector2(420, 0), new Vector2(600, 700));
        if (!ImGui.BeginPopup(PickerPopupId))
            return;

        RebuildPickerFilterIfNeeded();

        ImGui.SetNextItemWidth(-1);
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.InputTextWithHint("##itemSearch", "Search by name or id...", ref _pickerSearch, 64);

        ImGui.Separator();
        DrawPickerRows();
        ImGui.Separator();
        DrawPickerPageControls();

        ImGui.EndPopup();
    }

    private static void DrawPickerRows()
    {
        if (_pickerFiltered.Count == 0)
        {
            ImGui.TextDisabled("No items found.");
            return;
        }

        var rowHeight = ImGui.GetFrameHeight();
        var pageItems = _pickerFiltered.Skip(_pickerPage * PickerPageSize).Take(PickerPageSize);

        foreach (var (itemId, item) in pageItems)
        {
            // Exact match: picking a reducible and picking its result are separate entries now
            var added = GatherList_Util.IsInList(itemId, resolve: false);
            var rowStart = ImGui.GetCursorScreenPos();

            // Full-width selectable owns hover + click, icon and name are drawn on top
            var clicked = ImGui.Selectable($"##row{itemId}", false, ImGuiSelectableFlags.None, new Vector2(0, rowHeight));

            ImGui.SetCursorScreenPos(rowStart);
            if (GameIcons.TryGetScaledIcon(item.IconId, (int)MathF.Round(rowHeight), out var texture))
                ImGui.Image(texture.Handle, new Vector2(rowHeight));
            else
                ImGui.Dummy(new Vector2(rowHeight));

            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            if (added)
                ImGui.TextDisabled($"{item.Name} (added)");
            else
                ImGui.TextUnformatted(item.Name);

            DrawReductionHint(itemId);

            if (!clicked || added)
                continue;

            if (GatherList_Util.TryAdd(itemId, 1, resolve: false))
                C.SaveDebounced();
            ImGui.CloseCurrentPopup();
            return;
        }
    }

    private const uint ReductionHintIconId = 121;
    private const int ReductionHintMaxItems = 8;

    // Source item -> shows what it reduces into. Result item -> shows what it can be reduced from.
    private static void DrawReductionHint(uint itemId)
    {
        if (!Gather_Util.Sheet_ItemInfo.TryGetValue(itemId, out var info))
            return;

        var hasInto = info.ReducesIntoItemId != 0 && Gather_Util.Sheet_ItemInfo.ContainsKey(info.ReducesIntoItemId);
        var hasFrom = info.ReducedFromItemIds.Count != 0;
        if (!hasInto && !hasFrom)
            return;

        ImGui.SameLine();
        var size = ImGui.GetFrameHeight();
        if (GameIcons.TryGetScaledIcon(ReductionHintIconId, (int)MathF.Round(size), out var texture))
            ImGui.Image(texture.Handle, new Vector2(size));
        else
            ImGui.Dummy(new Vector2(size));

        if (!ImGui.IsItemHovered())
            return;

        using var tooltip = ImRaii.Tooltip();

        if (hasInto)
        {
            ImGui.Text("Can be reduced into:");
            DrawHintItem(info.ReducesIntoItemId);
        }

        if (!hasFrom)
            return;

        ImGui.Text("Obtainable by reducing:");
        foreach (var fromId in info.ReducedFromItemIds.Take(ReductionHintMaxItems))
            DrawHintItem(fromId);

        var hidden = info.ReducedFromItemIds.Count - ReductionHintMaxItems;
        if (hidden > 0)
            ImGui.TextDisabled($"+{hidden} more");
    }

    private static void DrawHintItem(uint itemId)
    {
        if (!Gather_Util.Sheet_ItemInfo.TryGetValue(itemId, out var info))
            return;

        // Exact match, same as the picker: the other source is its own entry
        var inList = GatherList_Util.IsInList(itemId, resolve: false);
        ImGui.BulletText(inList ? $"{info.Name} (added)" : info.Name);
    }

    private static void DrawPickerPageControls()
    {
        var maxPage = PickerMaxPage;

        // page <= 0 : at (or before) the first page -> can't go back
        ImGui.BeginDisabled(_pickerPage <= 0);
        if (ImGui.Button("<<")) _pickerPage = 0;
        ImGui.SameLine();
        if (ImGui.Button("<")) _pickerPage--;
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.Text($"Page {_pickerPage + 1} / {maxPage + 1}  ({_pickerFiltered.Count} items)");
        ImGui.SameLine();

        // page >= maxPage : at (or past) the last page -> can't go forward
        ImGui.BeginDisabled(_pickerPage >= maxPage);
        if (ImGui.Button(">")) _pickerPage++;
        ImGui.SameLine();
        if (ImGui.Button(">>")) _pickerPage = maxPage;
        ImGui.EndDisabled();
    }

    private static void RebuildPickerFilterIfNeeded()
    {
        var sheet = Gather_Util.Sheet_ItemInfo;
        if (_pickerSearch == _pickerLastSearch
            && sheet.Count == _pickerLastSheetCount
            && PickerSortById == _pickerLastSortById)
            return;

        _pickerLastSearch = _pickerSearch;
        _pickerLastSheetCount = sheet.Count;
        _pickerLastSortById = PickerSortById;
        _pickerPage = 0; // any change to the results starts back on page 1

        var query = _pickerSearch.Trim();
        var result = sheet.AsEnumerable()
            .Where(x => !IsItemBlacklisted(x.Value));

        if (query.Length > 0)
        {
            result = result.Where(x =>
                x.Value.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                x.Key.ToString().Contains(query));
        }

        _pickerFiltered = PickerSortById
            ? result.OrderBy(x => x.Key).ToList()
            : result.OrderBy(x => x.Value.Name).ToList();
    }

    #endregion

    #region Clear All Popup

    private const string ClearAllPopupId = "GatherChill_ClearAllPopup";

    private static void DrawClearAllPopup()
    {
        using var popup = ImRaii.Popup(ClearAllPopupId);
        if (!popup.Success)
            return;

        ImGui.Text($"Remove all {C.GatherList.Count} items from the playlist?");
        ImGui.TextDisabled("This can't be undone.");
        ImGui.Spacing();

        if (ImGui.Button("Yes, clear all"))
        {
            C.GatherList.Clear();
            C.Save();
            ImGui.CloseCurrentPopup();
            return;
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
            ImGui.CloseCurrentPopup();
    }

    #endregion

    #region Save Gather List

    private static string _listName = string.Empty;
    private static string _listDescription = string.Empty;
    private static readonly string SavePopupID = "Save new gather list popup";

    private static void SavePopup()
    {
        using (var popup = ImRaii.Popup(SavePopupID))
        {
            if (!popup.Success)
                return;

            ImGui.InputText("List Name", ref _listName);
            ImGui.InputTextMultiline("Description", ref _listDescription, 3000);
            using (ImRaii.Disabled(_listName == string.Empty))
            {
                if (ImGui.Button("Save new Gather List"))
                {
                    C.SaveNewGatherList(_listName, _listDescription);
                    ImGui.CloseCurrentPopup();
                }
            }
        }
    }

    #endregion
}