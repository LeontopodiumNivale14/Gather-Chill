using Dalamud.Interface.Utility.Raii;
using ECommons.GameHelpers;
using GatherChill.GatheringInfo;
using GatherChill.Scheduler.Handlers;
using GatherChill.Utilities.GatheringHelpers;
using System.Collections.Generic;

namespace GatherChill.Ui.RouteWindowTabs
{
    /// <summary>
    /// Zone level gathering node editor: pick a territory, see every node the sheets put there,
    /// record positions as you pass them, blacklist/restore positions and edit fans.
    /// </summary>
    internal static class Node_Editor
    {
        public static uint SelectedTerritory = 0;
        private static uint selectedNodeId = 0;
        private static int selectedLocationIndex = 0;
        private static bool showWholeZone = false;
        private static string zoneFilter = string.Empty;
        private static NodeLocation? pendingLocation = null;
        public static string? LastSavedAt = null;

        // Catches fan edits (including the async "Generate Fan") so the zone gets flagged for saving
        private static NodeLocation? fingerprintLocation = null;
        private static string fingerprint = string.Empty;

        private static readonly Vector4 BlacklistColor = new(0.5f, 0.5f, 0.5f, 1f);
        private static readonly Vector4 MissingColor = new(1f, 0.4f, 0.4f, 1f);
        private static readonly Vector4 GoodColor = new(0.5f, 1f, 0.5f, 1f);

        public static void Draw()
        {
            NodeRecorder.MarkEditorOpen();

            var zones = NodeRecorder.Zones;
            var currentTerritory = Player.Available ? Player.Territory.RowId : 0;

            if (SelectedTerritory == 0 && zones.ContainsKey(currentTerritory))
                SelectedTerritory = currentTerritory;

            DrawRecordingOptions(currentTerritory, zones);
            ImGui.Separator();
            DrawZonePicker(zones, currentTerritory);

            if (!zones.TryGetValue(SelectedTerritory, out var zone))
            {
                ImGui.TextDisabled("Pick a zone with gathering points.");
                return;
            }

            ImGui.Separator();
            using var id = ImRaii.PushId("Node Editor");
            DrawZoneBody(zone, currentTerritory);
        }

        private static void DrawRecordingOptions(uint currentTerritory, Dictionary<uint, NodeRecorder.ZoneInfo> zones)
        {
            var background = C.RecordNodesInBackground;
            if (ImGui.Checkbox("Record nodes in the background", ref background))
            {
                C.RecordNodesInBackground = background;
                C.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Adds new gathering node positions wherever you go, even with this window closed.");

            ImGui.SameLine();
            var whileOpen = C.RecordNodesWhileEditorOpen;
            if (ImGui.Checkbox("Record while this tab is open", ref whileOpen))
            {
                C.RecordNodesWhileEditorOpen = whileOpen;
                C.Save();
            }

            ImGui.SameLine();
            var autoSave = C.AutoSaveRecordedNodes;
            if (ImGui.Checkbox("Auto-save", ref autoSave))
            {
                C.AutoSaveRecordedNodes = autoSave;
                C.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"Writes changed zones to your node save folder when you leave the zone and about once a minute.\n{C.NodeSaveLocation}");

            if (NodeRecorder.IsRecording)
            {
                var where = zones.TryGetValue(currentTerritory, out var here) ? here.ZoneName : "this zone has no gathering points";
                ImGui.TextColored(GoodColor, $"Recording ({where})");
            }
            else
            {
                ImGui.TextDisabled("Not recording");
            }

            ImGui.SameLine();
            ImGui.TextDisabled($"| New this session: {NodeRecorder.RecordedThisSession}");
            if (NodeRecorder.LastRecorded != null)
            {
                ImGui.SameLine();
                ImGui.TextDisabled($"| Last: {NodeRecorder.LastRecorded}");
            }
            if (NodeRecorder.LastAutoSave != null)
            {
                ImGui.SameLine();
                ImGui.TextDisabled($"| Saved: {NodeRecorder.LastAutoSave}");
            }
        }

        private static string ZoneLabel(NodeRecorder.ZoneInfo zone) => $"[{zone.TerritoryId}] {zone.ZoneName} ({zone.ExpansionId})";

        private static void DrawZonePicker(Dictionary<uint, NodeRecorder.ZoneInfo> zones, uint currentTerritory)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.Text("Zone:");
            ImGui.SameLine();

            var preview = zones.TryGetValue(SelectedTerritory, out var selected) ? ZoneLabel(selected) : "Select a zone";
            ImGui.SetNextItemWidth(300);
            using (var combo = ImRaii.Combo("##NodeEditorZone", preview, ImGuiComboFlags.HeightLarge))
            {
                if (combo.Success)
                {
                    ImGui.SetNextItemWidth(-1);
                    ImGui.InputTextWithHint("##ZoneFilter", "Search...", ref zoneFilter, 64);

                    foreach (var zone in zones.Values.OrderBy(z => z.ExpansionId).ThenBy(z => z.ZoneName))
                    {
                        var label = ZoneLabel(zone);
                        if (zoneFilter.Length > 0 && !label.Contains(zoneFilter, StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (P.routeEditor.IsDirty(zone.TerritoryId))
                            label += " *";

                        if (ImGui.Selectable($"{label}##{zone.TerritoryId}", zone.TerritoryId == SelectedTerritory))
                            SelectZone(zone.TerritoryId);
                    }
                }
            }

            ImGui.SameLine();
            using (ImRaii.Disabled(!zones.ContainsKey(currentTerritory) || currentTerritory == SelectedTerritory))
            {
                if (ImGui.Button("Current Zone"))
                    SelectZone(currentTerritory);
            }

            ImGui.SameLine();
            var dirty = P.routeEditor.IsDirty(SelectedTerritory);
            using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.8f, 0.3f, 1f), dirty))
            {
                if (ImGui.Button(dirty ? "Save Zone*" : "Save Zone"))
                {
                    if (NodeRecorder.SaveZone(SelectedTerritory))
                        LastSavedAt = DateTime.Now.ToString("HH:mm:ss");
                }
            }

            var dirtyCount = P.routeEditor.DirtyCount;
            if (dirtyCount > 0)
            {
                ImGui.SameLine();
                if (ImGui.Button($"Save All Changed ({dirtyCount})"))
                {
                    NodeRecorder.SaveAllDirty();
                    LastSavedAt = DateTime.Now.ToString("HH:mm:ss");
                }
            }

            if (LastSavedAt != null)
            {
                ImGui.SameLine();
                ImGui.TextColored(GoodColor, $"Saved {LastSavedAt}");
            }
        }

        private static void SelectZone(uint territoryId)
        {
            if (SelectedTerritory == territoryId)
                return;

            SelectedTerritory = territoryId;
            selectedNodeId = 0;
            selectedLocationIndex = 0;
        }

        private static IEnumerable<uint> RouteNodeIds(uint routeId)
        {
            if (Sheet_RouteInfo.TryGetValue(routeId, out var info) && info.NodeIds != null)
                return info.NodeIds;
            if (P.routeEditor.Routes.TryGetValue(routeId, out var route))
                return route.NodeIds;
            return Array.Empty<uint>();
        }

        private static string RouteLabel(uint routeId)
        {
            if (Sheet_RouteInfo.TryGetValue(routeId, out var info))
                return $"{info.Job} Lv.{info.Level} {info.PlaceName} [{routeId}]";
            if (P.routeEditor.Routes.TryGetValue(routeId, out var route))
                return $"{route.GatheringJobId} Lv.{route.LevelRequirement} {route.PlaceName} [{routeId}]";
            return $"[{routeId}]";
        }

        private static (int job, uint level) RouteSortKey(uint routeId)
        {
            if (Sheet_RouteInfo.TryGetValue(routeId, out var info))
                return ((int)info.Job, info.Level);
            return (int.MaxValue, 0);
        }

        private static void DrawZoneBody(NodeRecorder.ZoneInfo zone, uint currentTerritory)
        {
            P.routeEditor.Territories.TryGetValue(zone.TerritoryId, out var territory);
            var inZone = zone.TerritoryId == currentTerritory;

            GatheringNode? GetNode(uint nodeId) => territory != null && territory.Index.TryGetValue(nodeId, out var n) ? n : null;

            var known = zone.NodeIds.Count;
            var withData = zone.NodeIds.Count(id => GetNode(id)?.Locations.Count > 0);
            ImGui.Text($"Nodes with positions: {withData}/{known}");
            ImGui.SameLine();
            ImGui.Checkbox("Show whole zone", ref showWholeZone);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Draw every recorded position in the zone, not just the selected node's.");

            if (inZone)
            {
                ImGui.SameLine();
                if (ImGui.Button("Scan Now"))
                    NodeRecorder.Scan(zone.TerritoryId);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Add any nodes you can see right now, even if recording is off.");
            }

            if (!ImGui.BeginTable("Node Editor Layout", 2, ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.Resizable))
                return;

            ImGui.TableSetupColumn("Nodes", ImGuiTableColumnFlags.WidthFixed, 280);
            ImGui.TableSetupColumn("Editor", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableNextRow();

            // Left: gathering points -> node ids
            ImGui.TableSetColumnIndex(0);
            using (var child = ImRaii.Child("Node Editor: Node List", new Vector2(0, 0)))
            {
                if (child.Success)
                {
                    var listed = new HashSet<uint>();

                    foreach (var routeId in zone.RouteIds.OrderBy(RouteSortKey).ThenBy(r => r))
                    {
                        var ids = RouteNodeIds(routeId).ToList();
                        listed.UnionWith(ids);

                        var missing = ids.Count(id => (GetNode(id)?.Locations.Count ?? 0) == 0);
                        var label = RouteLabel(routeId);
                        if (missing > 0)
                            label += $" ({missing} empty)";

                        var flags = ids.Contains(selectedNodeId) ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;
                        using var tree = ImRaii.TreeNode($"{label}##route{routeId}", flags);
                        if (!tree.Success)
                            continue;

                        foreach (var nodeId in ids)
                            DrawNodeRow(nodeId, GetNode(nodeId), $"route{routeId}");
                    }

                    // Anything in the file the sheets don't know about (old ids, hand added)
                    var extra = territory?.Nodes.Where(n => !listed.Contains(n.NodeId)).ToList();
                    if (extra != null && extra.Count > 0)
                    {
                        using var tree = ImRaii.TreeNode($"Other nodes in file ({extra.Count})##extra");
                        if (tree.Success)
                        {
                            foreach (var node in extra)
                                DrawNodeRow(node.NodeId, node, "extra");
                        }
                    }
                }
            }

            // Right: selected node's locations + editor
            ImGui.TableSetColumnIndex(1);
            using (var child = ImRaii.Child("Node Editor: Location Editor", new Vector2(0, 0)))
            {
                if (child.Success)
                    DrawSelectedNode(zone, GetNode(selectedNodeId), inZone);
            }

            ImGui.EndTable();

            if (inZone && territory != null)
                DrawPictos(territory);
        }

        private static void DrawNodeRow(uint nodeId, GatheringNode? node, string scope)
        {
            var count = node?.Locations.Count ?? 0;
            var blacklisted = node?.BlacklistNode.Count ?? 0;

            var text = $"{nodeId}  ({count})";
            if (blacklisted > 0)
                text += $"  [{blacklisted} bl]";

            using (ImRaii.PushColor(ImGuiCol.Text, MissingColor, count == 0))
            {
                if (ImGui.Selectable($"{text}##{scope}_{nodeId}", selectedNodeId == nodeId))
                {
                    selectedNodeId = nodeId;
                    selectedLocationIndex = 0;
                }
            }
        }

        private static void DrawSelectedNode(NodeRecorder.ZoneInfo zone, GatheringNode? node, bool inZone)
        {
            if (selectedNodeId == 0)
            {
                ImGui.TextDisabled("Select a node on the left.");
                return;
            }

            ImGui.Text($"Node {selectedNodeId}");

            if (node == null || (node.Locations.Count == 0 && node.BlacklistNode.Count == 0))
            {
                ImGui.TextDisabled(inZone
                    ? "No positions yet. Walk or fly near it with recording on (or press Scan Now)."
                    : "No positions yet. Go to this zone with recording on to pick them up.");
                return;
            }

            // Locations
            if (selectedLocationIndex >= node.Locations.Count)
                selectedLocationIndex = Math.Max(0, node.Locations.Count - 1);

            ImGui.TextDisabled("Positions (right-click to blacklist or delete)");
            using (var list = ImRaii.Child("Node Editor: Locations", new Vector2(0, Math.Min(160, 26 + node.Locations.Count * ImGui.GetTextLineHeightWithSpacing())), true))
            {
                if (list.Success)
                {
                    for (int i = 0; i < node.Locations.Count; i++)
                    {
                        var loc = node.Locations[i];
                        var label = $"{loc.Position.X:N2} {loc.Position.Y:N2} {loc.Position.Z:N2}";
                        if (inZone)
                            label += $"   ({Player.DistanceTo(loc.Position):N1}y)";

                        if (ImGui.Selectable($"{label}##loc{i}", selectedLocationIndex == i))
                            selectedLocationIndex = i;

                        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                        {
                            pendingLocation = loc;
                            ImGui.OpenPopup("Node Editor: Location Menu");
                        }
                    }

                    using (var popup = ImRaii.Popup("Node Editor: Location Menu"))
                    {
                        if (popup.Success && pendingLocation != null)
                        {
                            if (ImGui.Selectable("Blacklist (never re-add this spot)"))
                            {
                                P.routeEditor.BlacklistLocation(zone.TerritoryId, node, pendingLocation);
                                pendingLocation = null;
                            }
                            if (ImGui.Selectable("Delete (can be recorded again)"))
                            {
                                P.routeEditor.DeleteLocation(zone.TerritoryId, node, pendingLocation);
                                pendingLocation = null;
                            }
                        }
                    }
                }
            }

            // Blacklist
            if (node.BlacklistNode.Count > 0 && ImGui.CollapsingHeader($"Blacklisted ({node.BlacklistNode.Count})"))
            {
                NodeLocation? restore = null;
                foreach (var bl in node.BlacklistNode)
                {
                    using var blId = ImRaii.PushId($"bl{bl.Position}");
                    if (ImGui.SmallButton("Restore"))
                        restore = bl;
                    ImGui.SameLine();
                    ImGui.TextDisabled($"{bl.Position.X:N2} {bl.Position.Y:N2} {bl.Position.Z:N2}");
                }
                if (restore != null)
                    P.routeEditor.RestoreLocation(zone.TerritoryId, node, restore);
            }

            if (node.Locations.Count == 0)
            {
                ImGui.TextDisabled("Every position for this node is blacklisted.");
                return;
            }

            // Fan / flying editor, shared with the route editor
            ImGui.Separator();
            var editorNode = node.Locations[selectedLocationIndex];
            Route_Editor.DrawLocationEditor(editorNode);
            TrackEdits(zone.TerritoryId, editorNode);
        }

        private static string Fingerprint(NodeLocation l)
        {
            static string F(FanInfo f) => $"{f.Fan_StartAngle},{f.Fan_EndAngle},{f.Fan_DistanceMin},{f.Fan_DistanceMax},{f.Fan_Height}";
            return $"{l.RequiresFlying}|{F(l.Gathering_FanInfo)}|{F(l.Flight_FanInfo)}|{l.UseSpecificWalkingSpots}|{l.WalkablePositions.Count}";
        }

        private static void TrackEdits(uint territoryId, NodeLocation location)
        {
            var current = Fingerprint(location);
            if (ReferenceEquals(location, fingerprintLocation) && current != fingerprint)
                P.routeEditor.MarkDirty(territoryId);

            fingerprintLocation = location;
            fingerprint = current;
        }

        private static void DrawPictos(TerritoryNodes territory)
        {
            var colors = C.Picto_GroupColors.TryGetValue(0, out var c) ? c : null;
            var primary = colors?.Primary ?? new Vector4(1f, 0f, 0f, 1f);
            var secondary = colors?.Secondary ?? new Vector4(0.8f, 0f, 0f, 1f);

            territory.Index.TryGetValue(selectedNodeId, out var selected);
            var selectedPos = selected != null && selectedLocationIndex < selected.Locations.Count
                ? selected.Locations[selectedLocationIndex].Position
                : Vector3.Zero;

            if (showWholeZone)
            {
                foreach (var node in territory.Nodes)
                {
                    if (node == selected)
                        continue;
                    foreach (var loc in node.Locations)
                        PictoManager.DrawVfxCircle($"NodeEditor {loc.Position}", loc.Position, secondary);
                }
            }

            if (selected == null)
                return;

            foreach (var loc in selected.Locations)
            {
                PictoManager.DrawVfxCircle($"NodeEditor {loc.Position}", loc.Position, primary);
                PictoManager.DrawGatheringFan(loc, selectedPos);
                PictoManager.DrawSphere(loc, selectedPos);
            }

            foreach (var bl in selected.BlacklistNode)
                PictoManager.DrawVfxCircle($"NodeEditor BL {bl.Position}", bl.Position, BlacklistColor);
        }
    }
}
