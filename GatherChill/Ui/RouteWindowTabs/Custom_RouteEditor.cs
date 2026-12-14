using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Interface.Utility.Raii;
using ECommons.ExcelServices;
using ECommons.GameHelpers;
using GatherChill.Enums;
using GatherChill.GatheringInfo;
using GatherChill.Utilities.GatheringHelpers;
using Lumina.Excel.Sheets;
using System.Collections.Generic;

namespace GatherChill.Ui.RouteWindowTabs
{
    /// <summary>
    /// Custom routes (ids 99000+): routes you build by hand out of any nodes in a zone, in any order.<br></br>
    /// Made for the Diadem, where one route chains different nodes (and items) and the last few stops carry the big buffs.
    /// </summary>
    internal static class Custom_RouteEditor
    {
        private const int NearbyCount = 12;
        private const long NearbyRefreshMs = 500;
        private const float IconSize = 24f;

        private static readonly Vector4 MissingColor = new(1f, 0.4f, 0.4f, 1f);

        private static bool onlyRouteJob = true;

        #region Node -> game route / item lookups

        // nodeId -> game gathering points (routes) that use it
        private static Dictionary<uint, List<uint>>? _nodeToRoutes;

        private static Dictionary<uint, List<uint>> NodeToRoutes => _nodeToRoutes ??= BuildNodeToRoutes();

        private static Dictionary<uint, List<uint>> BuildNodeToRoutes()
        {
            var map = new Dictionary<uint, List<uint>>();
            foreach (var (routeId, info) in Sheet_RouteInfo)
            {
                if (info.NodeIds == null)
                    continue;

                foreach (var nodeId in info.NodeIds)
                {
                    if (!map.TryGetValue(nodeId, out var list))
                        map[nodeId] = list = new();
                    list.Add(routeId);
                }
            }
            return map;
        }

        /// <summary>Items a node can give, from the game's gathering point data</summary>
        public static List<uint> GetNodeItems(uint nodeId)
        {
            var items = new List<uint>();
            if (!NodeToRoutes.TryGetValue(nodeId, out var routes))
                return items;

            foreach (var routeId in routes)
            {
                if (!Sheet_RouteInfo.TryGetValue(routeId, out var info) || info.ItemIds == null)
                    continue;

                foreach (var item in info.ItemIds)
                    if (!items.Contains(item))
                        items.Add(item);
            }
            return items;
        }

        /// <summary>Gathering job of the node's game route, if the sheets know it</summary>
        private static Job? GetNodeJob(uint nodeId)
        {
            if (!NodeToRoutes.TryGetValue(nodeId, out var routes))
                return null;

            foreach (var routeId in routes)
                if (Sheet_RouteInfo.TryGetValue(routeId, out var info))
                    return info.Job;

            return null;
        }

        /// <summary>Every item the route can give, in gathering order (first stop first)</summary>
        public static List<uint> GetOrderedItems(GatheringRoute route)
        {
            var items = new List<uint>();
            foreach (var nodeId in route.NodeIds)
                foreach (var item in GetNodeItems(nodeId))
                    if (!items.Contains(item))
                        items.Add(item);
            return items;
        }

        internal static string NodeSourceLabel(uint nodeId)
        {
            if (!NodeToRoutes.TryGetValue(nodeId, out var routes) || routes.Count == 0)
                return "Not in the game's gathering point data";

            return string.Join("\n", routes.Select(id =>
                Sheet_RouteInfo.TryGetValue(id, out var info)
                    ? $"Game route {id}: {info.Job} Lv.{info.Level} {info.PlaceName}"
                    : $"Game route {id}"));
        }

        internal static bool HasPosition(GatheringRoute route, uint nodeId)
            => P.routeEditor.GetNode(route.TerritoryId, nodeId)?.Locations.Count > 0;

        #endregion

        #region Create

        public static string Label(GatheringRoute route)
            => string.IsNullOrWhiteSpace(route.Name) ? $"[{route.RouteId}]" : $"[{route.RouteId}] {route.Name}";

        /// <summary>
        /// Makes and saves an empty custom route in the given zone, for your current gathering job (Miner if you're on something else).
        /// </summary>
        public static GatheringRoute CreateInZone(uint territoryId)
        {
            NodeRecorder.Zones.TryGetValue(territoryId, out var zone);

            var zoneName = zone?.ZoneName;
            if (string.IsNullOrWhiteSpace(zoneName))
                zoneName = $"Territory {territoryId}";

            var job = Player.Available && Player.Job is Job.MIN or Job.BTN or Job.FSH ? Player.Job : Job.MIN;

            var route = P.routeEditor.CreateCustomRoute(territoryId, zoneName, zone?.ExpansionId ?? ExpansionIds.Unk, job, null);
            P.routeEditor.SaveRoute(route, C.SaveLocation);
            return route;
        }

        #endregion

        #region Header / Add stops

        internal static void DrawHeader(GatheringRoute route)
        {
            var name = route.Name ?? string.Empty;
            ImGui.AlignTextToFramePadding();
            ImGui.Text("Name");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(250);
            if (ImGui.InputText("##CustomRouteName", ref name))
                route.Name = name;

            ImGui.SameLine();
            ImGui.Text($"Zone: [{route.TerritoryId}] {route.ZoneName}");

            // Only offered while the route is empty, so you can't strand stops in the wrong zone
            if (route.NodeIds.Count == 0 && Player.Available && Player.Territory.RowId != route.TerritoryId)
            {
                ImGui.SameLine();
                if (ImGui.Button("Use current zone"))
                {
                    var territoryId = Player.Territory.RowId;
                    NodeRecorder.Zones.TryGetValue(territoryId, out var zone);
                    route.TerritoryId = territoryId;
                    route.ZoneName = zone?.ZoneName ?? $"Territory {territoryId}";
                    route.PlaceName = route.ZoneName;
                    route.ExpansionId = zone?.ExpansionId ?? ExpansionIds.Unk;
                }
            }

            ImGui.SameLine();
            var ctrl = ImGui.GetIO().KeyCtrl;
            using (ImRaii.Disabled(!ctrl))
            {
                if (ImGui.Button("Delete Route"))
                {
                    P.routeEditor.DeleteCustomRoute(route.RouteId);
                    // Set directly: UpdateRoute would save (and so re-create) the route we just deleted
                    Route_Editor.SelectedRoute = 0;
                }
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Hold Ctrl and click to delete this route and its file.");
        }

        internal static void DrawAddStops(GatheringRoute route)
        {
            ImGui.Text("Add stops");

            var inZone = Player.Available && Player.Territory.RowId == route.TerritoryId;
            if (!inZone)
            {
                ImGui.TextWrapped($"Go to {route.ZoneName} to add stops from your target or from nodes near you.");
                return;
            }

            ImGui.Checkbox($"Only {route.GatheringJobId} nodes", ref onlyRouteJob);
            ImGui.Separator();

            // Current target
            var target = Svc.Targets.Target;
            if (target != null && target.ObjectKind == ObjectKind.GatheringPoint)
            {
                var nodeId = target.BaseId;
                ImGui.Text("Target:");
                ImGui.SameLine();
                DrawAddButton(route, nodeId, target.Position, "target");
                ImGui.SameLine();
                DrawNodeId(route, nodeId);
                ImGui.SameLine();
                DrawItemIcons(GetNodeItems(nodeId));
            }
            else
            {
                ImGui.TextDisabled("Target a gathering node to add it.");
            }

            ImGui.Separator();
            ImGui.Text("Nearest to you");

            using var table = ImRaii.Table("CustomRoute: Nearby", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.SizingFixedFit);
            if (!table.Success)
                return;

            ImGui.TableSetupColumn("");
            ImGui.TableSetupColumn("Node");
            ImGui.TableSetupColumn("Dist");
            ImGui.TableSetupColumn("Items", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableHeadersRow();

            foreach (var nearby in GetNearbyNodes(route))
            {
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                DrawAddButton(route, nearby.NodeId, nearby.Live ? nearby.Position : null, "near");

                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                DrawNodeId(route, nearby.NodeId);

                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.Text($"{nearby.Distance:N0}y");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(nearby.Live ? "Loaded right now" : "From a recorded position");

                ImGui.TableNextColumn();
                DrawItemIcons(GetNodeItems(nearby.NodeId));
            }
        }

        private static void DrawAddButton(GatheringRoute route, uint nodeId, Vector3? livePosition, string idSuffix)
        {
            var already = route.NodeIds.Contains(nodeId);
            using (ImRaii.Disabled(already))
            {
                if (ImGuiEx.IconButton(FontAwesomeIcon.Plus, $"add_{idSuffix}_{nodeId}"))
                    AddStop(route, nodeId, livePosition);
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(already ? "Already in this route" : "Add to this route (goes in the last group)");
        }

        private static void DrawNodeId(GatheringRoute route, uint nodeId)
        {
            ImGui.Text($"{nodeId}");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(NodeSourceLabel(nodeId));
        }

        public static void AddStop(GatheringRoute route, uint nodeId, Vector3? livePosition)
        {
            if (route.NodeIds.Contains(nodeId))
                return;

            route.NodeIds.Add(nodeId);
            // New stops go in the route's last group (not whatever group a game route put the node in); drag them from there
            P.routeEditor.SetGroup(route, nodeId, Math.Max(0, route.GroupCount - 1));

            // Record where it is, so the route has a position to travel to (saved with the zone's node file)
            if (livePosition is { } pos)
                P.routeEditor.AddTerritoryLocationIfMissing(route.TerritoryId, route.ZoneName, route.ExpansionId, nodeId, pos);
        }

        private readonly record struct NearbyNode(uint NodeId, float Distance, bool Live, Vector3 Position);

        private static List<NearbyNode> _nearbyCache = new();
        private static long _nearbyCacheTime;
        private static (uint RouteId, bool OnlyJob, int Stops) _nearbyKey;

        private static List<NearbyNode> GetNearbyNodes(GatheringRoute route)
        {
            var now = Environment.TickCount64;
            var key = (route.RouteId, onlyRouteJob, route.NodeIds.Count);
            if (key == _nearbyKey && now - _nearbyCacheTime < NearbyRefreshMs)
                return _nearbyCache;

            _nearbyKey = key;
            _nearbyCacheTime = now;

            var playerPos = Player.Position;
            var best = new Dictionary<uint, NearbyNode>();

            bool JobOk(uint nodeId)
            {
                if (!onlyRouteJob)
                    return true;
                var job = GetNodeJob(nodeId);
                return job == null || job == route.GatheringJobId;
            }

            // Loaded right now
            foreach (var obj in Svc.Objects)
            {
                if (obj.ObjectKind != ObjectKind.GatheringPoint || !JobOk(obj.BaseId))
                    continue;

                var dist = Vector3.Distance(playerPos, obj.Position);
                if (!best.TryGetValue(obj.BaseId, out var current) || dist < current.Distance)
                    best[obj.BaseId] = new NearbyNode(obj.BaseId, dist, true, obj.Position);
            }

            // Recorded positions, for nodes out of load range
            if (P.routeEditor.Territories.TryGetValue(route.TerritoryId, out var territory))
            {
                foreach (var node in territory.Nodes)
                {
                    if (!JobOk(node.NodeId))
                        continue;

                    foreach (var location in node.Locations)
                    {
                        var dist = Vector3.Distance(playerPos, location.Position);
                        if (!best.TryGetValue(node.NodeId, out var current) || (!current.Live && dist < current.Distance))
                            best[node.NodeId] = new NearbyNode(node.NodeId, dist, false, location.Position);
                    }
                }
            }

            _nearbyCache = best.Values.OrderBy(x => x.Distance).Take(NearbyCount).ToList();
            return _nearbyCache;
        }

        #endregion

        #region Item icons

        internal static void DrawItemIcons(List<uint> itemIds)
        {
            if (itemIds.Count == 0)
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextDisabled("No item data");
                return;
            }

            // Wrap onto a new row (lined up under the first icon) instead of running past the panel's edge
            var spacing = ImGui.GetStyle().ItemSpacing.X;
            var startX = ImGui.GetCursorScreenPos().X;
            var rightEdge = startX + ImGui.GetContentRegionAvail().X;

            for (var i = 0; i < itemIds.Count; i++)
            {
                if (i > 0)
                {
                    if (ImGui.GetItemRectMax().X + spacing + IconSize <= rightEdge)
                        ImGui.SameLine();
                    else
                        ImGui.SetCursorScreenPos(new Vector2(startX, ImGui.GetCursorScreenPos().Y));
                }

                if (!TryGetItem(itemIds[i], out var name, out var iconId))
                {
                    ImGui.TextDisabled($"{itemIds[i]}");
                    continue;
                }

                var icon = Svc.Texture.GetFromGameIcon(iconId).GetWrapOrEmpty();
                ImGui.Image(icon.Handle, new Vector2(IconSize));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(name);
            }
        }

        private static bool TryGetItem(uint itemId, out string name, out uint iconId)
        {
            if (Sheet_ItemInfo.TryGetValue(itemId, out var info))
            {
                name = info.Name;
                iconId = info.IconId;
                return true;
            }

            if (Svc.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var row))
            {
                name = row.Name.ToString();
                iconId = row.Icon;
                return true;
            }

            name = string.Empty;
            iconId = 0;
            return false;
        }

        #endregion
    }
}
