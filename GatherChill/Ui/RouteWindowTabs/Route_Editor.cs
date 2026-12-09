using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Interface.Utility.Raii;
using ECommons.ExcelServices;
using ECommons.GameHelpers;
using ECommons.Throttlers;
using GatherChill.Enums;
using GatherChill.GatheringInfo;
using GatherChill.Gui;
using GatherChill.Scheduler;
using GatherChill.Scheduler.Handlers;
using GatherChill.Utilities.GatheringHelpers;
using GatherChill.Utilities.Tools;
using GatherChill.Utilities.Traveling;
using GatherChill.Utilities.Utility;
using Lumina.Excel.Sheets;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace GatherChill.Ui.RouteWindowTabs
{
    internal class Route_Editor
    {
        public static uint SelectedRoute = 0;

        private static uint selectedNodeId = 0;
        private static int selectedLocationIndex = 0;
        private static Vector3 selectedNodePos = Vector3.Zero;

        public static string? LastSavedAt = null;
        private static List<uint> ValidShards = new();

        public static void UpdateRoute(uint selectedRoute)
        {
            if (selectedRoute != SelectedRoute && C.SaveOnRouteChange)
            {
                if (P.routeEditor.Routes.TryGetValue(SelectedRoute, out var routeInfo))
                    SaveRouteAndNodes(routeInfo);
            }
            SelectedRoute = selectedRoute;
        }

        public static void SavePreviousRoute()
        {
            if (P.routeEditor.Routes.TryGetValue(SelectedRoute, out var routeInfo))
                SaveRouteAndNodes(routeInfo);
        }

        private static void SaveRouteAndNodes(GatheringRoute routeInfo)
        {
            P.routeEditor.SaveRoute(routeInfo, C.SaveLocation);
            P.routeEditor.SaveTerritoryForRoute(routeInfo, C.NodeSaveLocation);
            LastSavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        }

        public static void Draw()
        {
            Custom_RouteEditor.DrawToolbar();
            ImGui.Separator();

            if (P.routeEditor.Routes.TryGetValue(SelectedRoute, out var routeInfo))
            {
                ImGui.Text(routeInfo.IsCustom ? $"Custom Route: {Custom_RouteEditor.Label(routeInfo)}" : $"Route: {SelectedRoute}");
                if (ImGui.Button("Save Route"))
                {
                    LastSavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                    // Custom routes can record new node positions while you add stops, so save the zone's node file too
                    if (routeInfo.IsCustom)
                        SaveRouteAndNodes(routeInfo);
                    else
                        P.routeEditor.SaveRoute(routeInfo, C.SaveLocation);
                }
                ImGui.SameLine();
                if (ImGui.Button("Stop Current"))
                {
                    SchedulerMain.DisablePlugin();
                }

                ImGui.AlignTextToFramePadding();
                ImGui.Text("Aetheryte:");
                ImGui.SameLine();

                var name = ExcelHelper.Sheet_Aetheryte.GetRow(routeInfo.AetheryteId).PlaceName.Value.Name.ToString();

                if (ImGui.Button($"[{routeInfo.AetheryteId}] {name}"))
                {
                    ValidShards.Clear();
                    var territory = routeInfo.TerritoryId;
                    if (territory == 399)
                        territory = 478;
                    else if (territory == 1073)
                        territory = 960;

                    foreach (var shard in TravelUtil.Aethernet.Where(x => x.Value.TerritoryId == territory))
                    {
                        ValidShards.Add(shard.Key);
                    }

                    ImGui.OpenPopup("Select Shard");
                }
                ImGui.SameLine();
                var flyingRequired = routeInfo.RequiresFlying;
                if (ImGui.Checkbox("Flying Req?", ref flyingRequired))
                {
                    routeInfo.RequiresFlying = flyingRequired;
                }

                using (var shardPopup = ImRaii.Popup("Select Shard"))
                {
                    if (shardPopup.Success)
                    {
                        if (ValidShards.Count > 0)
                        {
                            foreach (var shard in ValidShards)
                            {
                                bool isSelected = routeInfo.AetheryteId == shard;
                                var position = TravelUtil.Aethernet[shard].Position;
                                var territory = TravelUtil.Aethernet[shard].TerritoryId;

                                var aetheryteName = ExcelHelper.Sheet_Aetheryte.GetRow(shard).PlaceName.Value.Name.ToString();
                                if (Player.Territory.RowId == territory)
                                {
                                    aetheryteName += $" {Player.DistanceTo(position):N2}";
                                }

                                if (ImGui.Selectable($"[{shard}] {aetheryteName}##{shard}_ID", isSelected))
                                {
                                    routeInfo.AetheryteId = shard;
                                    ImGui.CloseCurrentPopup();
                                }
                            }
                        }
                        else
                        {
                            ImGui.Text("Hey! You don't have any shards here");
                            if (ImGui.Button("Close Popup"))
                            {
                                ImGui.CloseCurrentPopup();
                            }
                        }
                    }
                }

                if (ImGui.BeginTabBar("Route Editor: Route Selection"))
                {
                    if (routeInfo.IsCustom && ImGui.BeginTabItem("Custom Route"))
                    {
                        Custom_RouteEditor.Draw(routeInfo);
                        ImGui.EndTabItem();
                    }

                    if (ImGui.BeginTabItem("Details"))
                    {
                        RouteDetails(routeInfo);
                        ImGui.EndTabItem();
                    }

                    // Item Info is built from the game sheets, which custom routes aren't in (the Custom Route tab shows their items)
                    if (!routeInfo.IsCustom && ImGui.BeginTabItem("Item Info"))
                    {
                        ItemDetails(routeInfo);
                        ImGui.EndTabItem();
                    }

                    if (ImGui.BeginTabItem("Node Details"))
                    {
                        NodeDetails(routeInfo);
                        ImGui.EndTabItem();
                    }

                    ImGui.EndTabBar();
                }
            }
            else
            {
                ImGui.Text("Tehe not loaded");
                ImGui.TextDisabled("Pick a route from the Route Selector, or make one with \"New Custom Route\" above.");
            }
        }

        private static void RouteDetails(GatheringRoute routeInfo)
        {
            Dictionary<Job, string> JobInfo = new()
            {
                [Job.MIN] = "Miner",
                [Job.BTN] = "Botanist",
                [Job.FSH] = "Fisher",
            };

            if (ImGui.BeginTable($"Route Details: {routeInfo.RouteId}", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.SizingFixedFit))
            {
                #region ID

                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.Text($"ID");

                ImGui.TableNextColumn();
                ImGui.Text($"{routeInfo.RouteId}");

                #endregion

                #region Territory

                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.Text($"Territory");

                ImGui.TableNextColumn();
                ImGui.Text($"[{routeInfo.TerritoryId}] {routeInfo.ZoneName}");

                #endregion

                #region Expansion

                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.Text("Expansion");

                ImGui.TableNextColumn();
                string expansion = routeInfo.ExpansionId switch
                {
                    ExpansionIds.ARR => "ARR",
                    ExpansionIds.HW => "Heavensword",
                    ExpansionIds.StB => "Stormblood",
                    ExpansionIds.ShB => "Shadowbringers",
                    ExpansionIds.EW => "Endwalker",
                    ExpansionIds.DT => "Dawntrail",
                    _ => "New/???"
                };
                ImGui.Text(expansion);

                #endregion

                #region Gathering Job

                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.Text($"Job");

                ImGui.TableNextColumn();
                string selectedJob = JobInfo.ContainsKey(routeInfo.GatheringJobId) ? JobInfo[routeInfo.GatheringJobId] : $"{routeInfo.GatheringJobId}";

                if (ImGui.BeginCombo($"##JobName", selectedJob))
                {
                    foreach (var job in JobInfo)
                    {
                        var jobId = job.Key;
                        var jobName = job.Value;

                        var selected = routeInfo.GatheringJobId == jobId;
                        if (ImGui.Selectable($"{jobName}", selected))
                        {
                            routeInfo.GatheringJobId = jobId;
                        }
                    }

                    ImGui.EndCombo();
                }

                #endregion

                #region Lv

                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui_Ice.Table_VertCenterText($"Lv.");

                ImGui.TableNextColumn();
                var level = routeInfo.LevelRequirement;
                if (ImGui.InputInt("##RequiredLv", ref level))
                    routeInfo.LevelRequirement = level;

                #endregion

                #region Node Count

                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.Text($"Node[s]");

                ImGui.TableNextColumn();
                ImGui.Text($"{routeInfo.NodeIds.Count()}");
                ImGui.SameLine();
                ImGui.TextDisabled("?");
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    foreach (var nodeId in routeInfo.NodeIds)
                    {
                        ImGui.Text($"{nodeId}");
                    }
                    ImGui.EndTooltip();
                }


                #endregion

                #region Details

                string authors = routeInfo.Author;
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui_Ice.Table_VertCenterText("Author(s)");

                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(200);
                if (ImGui.InputText("##authors", ref authors))
                    routeInfo.Author = authors;

                #endregion

                #region

                if (Sheet_RouteInfo.TryGetValue(SelectedRoute, out var sheetInfo))
                {
                    var folklore = sheetInfo.Folklore;
                    if (folklore != null && folklore.ItemId != 0)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableSetColumnIndex(0);
                        ImGui_Ice.ImageButtonWithText(folklore.IconId, $"{folklore.Name}", $"{folklore.Name}_Button");

                        ImGui.TableNextColumn();
                        bool isUnlocked = Svc.UnlockState.IsItemUnlocked(folklore.SheetInfo);
                        var icon = isUnlocked ? FontAwesomeIcon.Check : FontAwesomeIcon.Times;
                        var color = isUnlocked ? EColor.Green : EColor.Red;

                        ImGui.AlignTextToFramePadding();
                        ImGuiEx.Icon(color, icon);
                    }
                }
                else
                {
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    ImGui.Text($"No Folklore: {SelectedRoute}");
                }

                #endregion

                ImGui.EndTable();
            }
        }

        private static void ItemDetails(GatheringRoute routeInfo)
        {
            if (ImGui.BeginTable("Item Details: Potentional Gather", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.SizingFixedFit))
            {
                ImGui.TableSetupColumn("Icon");
                ImGui.TableSetupColumn("Have");
                ImGui.TableSetupColumn("Name");

                ImGui.TableHeadersRow();

                if (Gather_Util.Sheet_RouteInfo.TryGetValue(SelectedRoute, out var sheetInfo))
                {
                    foreach (var item in sheetInfo.ItemIds)
                    {
                        if (Svc.Data.GetExcelSheet<Item>().TryGetRow(item, out var itemInfo))
                        {
                            ImGui.TableNextRow();
                            ImGui.TableSetColumnIndex(0);
                            if (Svc.Texture.TryGetFromGameIcon((int)itemInfo.Icon, out var icon))
                            {
                                if (ImGui.ImageButton(icon.GetWrapOrEmpty().Handle, new(24, 24)))
                                {
                                    Gather_Helper.State = IceState.Start;
                                    Gather_Helper.GatherRoute = new() { itemId = item, routeId = SelectedRoute };
                                }
                            }

                            ImGui.TableNextColumn();
                            ImGui_Ice.Table_VertCenterText($"{Utils.GetItemCount(item)}");

                            ImGui.TableNextColumn();
                            if (ImGui.Button($"{itemInfo.Name}"))
                            {
                                Gather_Helper.State = IceState.Start;
                                Gather_Helper.GatherRoute = new() { itemId = item, routeId = SelectedRoute };
                            }
                        }
                    }
                }
                else
                {
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    ImGui.Text($"This route: {SelectedRoute} doesn't exist in the sheets?");
                }

                ImGui.EndTable();
            }
        }

        private static bool _isGeneratingFan = false;
        private static string _fanGenStatus = string.Empty;
        private static uint _draggedNodeId = 0;
        private static bool AutoUpdateMissing = true;
        private static NodeLocation nodeToRemove = null;

        private static unsafe void NodeDetails(GatheringRoute routeInfo)
        {
            var nodes = P.routeEditor.GetNodes(routeInfo);

            if (ImGui.BeginTable("Node Details", 2, ImGuiTableFlags.Borders | ImGuiTableFlags.SizingFixedFit))
            {
                ImGui.TableSetupColumn("Selectors");
                ImGui.TableSetupColumn("Details", ImGuiTableColumnFlags.WidthStretch);

                #region Node Group Selector

                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                if (ImGui.BeginChild("Node Details", new Vector2(200, 250)))
                {
                    if (ImGui.Button("Add Missing Nodes"))
                    {
                        var gatheringNodes = Svc.Objects.Where(x => routeInfo.NodeIds.Contains(x.BaseId))
                                             .Where(x => x.ObjectKind == ObjectKind.GatheringPoint);

                        foreach (var node in gatheringNodes)
                            P.routeEditor.AddNodeLocationIfMissing(routeInfo, node.BaseId, node.Position);
                    }

                    ImGui.Checkbox("Auto Update Missing", ref AutoUpdateMissing);
                    if (AutoUpdateMissing && EzThrottler.Throttle("RouteEditor.AutoUpdateMissing", 500))
                    {
                        var gatheringNodes = Svc.Objects.Where(x => routeInfo.NodeIds.Contains(x.BaseId))
                            .Where(x => x.ObjectKind == ObjectKind.GatheringPoint);

                        foreach (var node in gatheringNodes)
                            P.routeEditor.AddNodeLocationIfMissing(routeInfo, node.BaseId, node.Position);
                    }

                    if (ImGui.Button("+Group"))
                        routeInfo.GroupCount++;

                    ImGui.SameLine();

                    using (var disabled = ImRaii.Disabled(routeInfo.GroupCount <= 1))
                    {
                        if (ImGui.Button("-Group"))
                        {
                            foreach (var node in nodes.Where(n => P.routeEditor.GetGroup(routeInfo, n) == routeInfo.GroupCount - 1))
                                P.routeEditor.SetGroup(routeInfo, node.NodeId, routeInfo.GroupCount - 2);
                            routeInfo.GroupCount--;
                        }
                    }

                    foreach (var nodeId in routeInfo.NodeIds)
                        ImGui.Text($"{nodeId}");
                }
                ImGui.EndChild();

                ImGui.TableNextColumn();
                if (ImGui.BeginTable("Node Info | Groups", 3, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
                {
                    ImGui.TableSetupColumn("Node Id");
                    ImGui.TableSetupColumn("Count");
                    ImGui.TableSetupColumn("Group");
                    ImGui.TableHeadersRow();

                    // Validate selectedNodeId — fall back to first if missing
                    if (selectedNodeId == 0 || nodes.All(x => x.NodeId != selectedNodeId))
                    {
                        var first = nodes.FirstOrDefault();
                        selectedNodeId = first?.NodeId ?? 0;
                        selectedLocationIndex = 0;
                    }

                    // Group the nodes by this route's groups first so we know the position within each group
                    var groupedNodes = Enumerable.Range(0, routeInfo.GroupCount).Select(gId => (gId, nodes: nodes.Where(n => P.routeEditor.GetGroup(routeInfo, n) == gId).ToList()));

                    foreach (var (groupId, locationsList) in groupedNodes)
                    {
                        var colors = C.Picto_GroupColors.TryGetValue(groupId, out var c) ? c : C.Picto_GroupColors[0];

                        // Group header row as drop target
                        ImGui.TableNextRow();
                        ImGui.TableSetColumnIndex(0);
                        ImGui.TextDisabled($"── Group {groupId} ──");

                        if (ImGui.BeginDragDropTarget())
                        {
                            try
                            {
                                var payload = ImGui.AcceptDragDropPayload("GATHERING_NODE");
                                if (payload.DataSize > 0 && _draggedNodeId != 0)
                                {
                                    var node = nodes.FirstOrDefault(n => n.NodeId == _draggedNodeId);
                                    if (node != null)
                                        P.routeEditor.SetGroup(routeInfo, node.NodeId, groupId);
                                    _draggedNodeId = 0;
                                }
                            }
                            catch { }
                            ImGui.EndDragDropTarget();
                        }

                        // Node rows
                        for (int i = 0; i < locationsList.Count; i++)
                        {
                            var nodeGroup = locationsList[i];
                            var pictoColor = i == 0 ? colors.Primary : colors.Secondary;

                            foreach (var location in nodeGroup.Locations)
                            {
                                PictoManager.DrawVfxCircle($"{location.Position}", location.Position, pictoColor);
                                PictoManager.DrawGatheringFan(location, selectedNodePos);
                                PictoManager.DrawSphere(location, selectedNodePos);
                            }

                            ImGui.PushID($"{nodeGroup.NodeId}");

                            ImGui.TableNextRow();
                            ImGui.TableSetColumnIndex(0);
                            if (selectedNodeId == nodeGroup.NodeId)
                                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(new Vector4(0.0f, 1.0f, 0.2f, 0.25f)));

                            // Button is both the select trigger and drag source
                            ImGui.Button($"{nodeGroup.NodeId}");

                            if (ImGui.IsItemClicked() && selectedNodeId != nodeGroup.NodeId)
                            {
                                selectedNodeId = nodeGroup.NodeId;
                                selectedLocationIndex = 0;
                            }

                            if (ImGui.BeginDragDropSource())
                            {
                                byte[] dummyData = new byte[1];
                                ImGui.SetDragDropPayload("GATHERING_NODE", dummyData, (ImGuiCond)0);
                                _draggedNodeId = nodeGroup.NodeId;
                                ImGui.Text($"Node {nodeGroup.NodeId} → Group ?");
                                ImGui.EndDragDropSource();
                            }

                            // Order is a route thing, so these swap entries in routeInfo.NodeIds
                            ImGui.SameLine();
                            if (ImGui.ArrowButton("##up", ImGuiDir.Up))
                            {
                                var idx = nodes.IndexOf(nodeGroup);
                                // Find the previous node in the same group
                                var prevIdx = idx - 1;
                                var group = P.routeEditor.GetGroup(routeInfo, nodeGroup);
                                while (prevIdx >= 0 && P.routeEditor.GetGroup(routeInfo, nodes[prevIdx]) != group)
                                    prevIdx--;

                                if (prevIdx >= 0)
                                    SwapNodeOrder(routeInfo, nodes[prevIdx].NodeId, nodeGroup.NodeId);
                            }
                            ImGui.SameLine();
                            if (ImGui.ArrowButton("##down", ImGuiDir.Down))
                            {
                                var idx = nodes.IndexOf(nodeGroup);
                                // Find the next node in the same group
                                var nextIdx = idx + 1;
                                var group = P.routeEditor.GetGroup(routeInfo, nodeGroup);
                                while (nextIdx < nodes.Count && P.routeEditor.GetGroup(routeInfo, nodes[nextIdx]) != group)
                                    nextIdx++;

                                if (nextIdx < nodes.Count)
                                    SwapNodeOrder(routeInfo, nodes[nextIdx].NodeId, nodeGroup.NodeId);
                            }

                            ImGui.TableNextColumn();
                            ImGui_Ice.Table_VertCenterText($"{nodeGroup.Locations.Count}");

                            ImGui.PopID();
                        }
                    }

                    ImGui.EndTable();
                }

                #endregion

                #region Location Editor

                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);

                if (ImGui.Button("Stop Navmesh"))
                {
                    P.navmesh.PathStop();
                }

                if (nodes.Count == 0)
                {
                    ImGui.TextDisabled("No nodes added yet.");
                    ImGui.EndTable();
                    return;
                }

                if (selectedNodeId == 0 || nodes.All(x => x.NodeId != selectedNodeId))
                {
                    selectedNodeId = nodes[0].NodeId;
                    selectedLocationIndex = 0;
                }

                var selectedNode = nodes.FirstOrDefault(x => x.NodeId == selectedNodeId);
                if (selectedNode != null)
                {
                    // Clamp index in case locations changed
                    if (selectedLocationIndex >= selectedNode.Locations.Count)
                        selectedLocationIndex = Math.Max(0, selectedNode.Locations.Count - 1);

                    ImGui.Text($"Node: {selectedNodeId}");

                    for (int i = 0; i < selectedNode.Locations.Count; i++)
                    {
                        var loc = selectedNode.Locations[i];
                        bool isSelected = selectedLocationIndex == i;

                        if (ImGui.Selectable($"{loc.Position.X:N2} {loc.Position.Y:N2} {loc.Position.Z:N2}##loc{i}", isSelected))
                        {
                            selectedLocationIndex = i;
                        }
                        if (ImGui.IsItemClicked(ImGuiMouseButton.Right) && ImGui.IsItemHovered())
                        {
                            nodeToRemove = selectedNode.Locations[i];
                            ImGui.OpenPopup("Remove Node Location");
                        }
                    }
                    if (ImGui.BeginPopup("Remove Node Location"))
                    {
                        if (ImGui.Button("Remove Node"))
                        {
                            selectedNode.BlacklistNode.Add(nodeToRemove);
                            selectedNode.Locations.Remove(nodeToRemove);

                            if (selectedLocationIndex >= selectedNode.Locations.Count)
                                selectedLocationIndex = Math.Max(0, selectedNode.Locations.Count - 1);

                            nodeToRemove = null;
                            ImGui.CloseCurrentPopup();
                        }

                        ImGui.EndPopup();
                    }
                }

                #endregion

                #region Node Editor Itself

                ImGui.TableNextColumn();
                if (selectedNode == null || selectedNode.Locations.Count == 0)
                {
                    ImGui.TextDisabled("No locations for this node.");
                    ImGui.EndTable();
                    return;
                }

                var editorNode = selectedNode.Locations[selectedLocationIndex];
                if (editorNode != null)
                {
                    selectedNodePos = editorNode.Position;
                    DrawLocationEditor(editorNode);
                }

                #endregion

                #region Picto Editor

                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);

                if (ImGui.CollapsingHeader("Gather Point Color Editor"))
                {
                    foreach (var group in C.Picto_GroupColors)
                    {
                        ImGui.Text($"Group {group.Key}");
                        var primary = group.Value.Primary;
                        var secondary = group.Value.Secondary;

                        ImGui.PushID($"Picto Group Colors {group.Key}");

                        if (ImGui.ColorEdit4("Primary Color", ref primary))
                        {
                            C.Picto_GroupColors[group.Key].Primary = primary;
                            C.SaveDebounced();
                        }

                        if (ImGui.ColorEdit4("Secondary Color", ref secondary))
                        {
                            C.Picto_GroupColors[group.Key].Secondary = secondary;
                            C.SaveDebounced();
                        }

                        ImGui.PopID();
                    }
                }

                ImGui.TableNextColumn();

                if (ImGui.CollapsingHeader("Picto Editor Pt. 2"))
                {
                    var color_GatherFan = C.Picto_GatherFanColor;
                    if (ImGui.ColorEdit4("Gathering Fan", ref color_GatherFan))
                    {
                        C.Picto_GatherFanColor = color_GatherFan;
                        C.SaveDebounced();
                    }

                    var color_FlightFan = C.Picto_FlightFanColor;
                    if (ImGui.ColorEdit4("Landing Fan", ref color_FlightFan))
                    {
                        C.Picto_FlightFanColor = color_FlightFan;
                        C.SaveDebounced();
                    }

                    var color_SelectedFan = C.Picto_SelectedFan;
                    if (ImGui.ColorEdit4("Selected Fan", ref color_SelectedFan))
                    {
                        C.Picto_SelectedFan = color_SelectedFan;
                        C.SaveDebounced();
                    }

                    var color_GeneralSphere = C.Picto_GeneralSphere;
                    if (ImGui.ColorEdit4("General Sphere", ref color_GeneralSphere))
                    {
                        C.Picto_GeneralSphere = color_GeneralSphere;
                        C.SaveDebounced();
                    }

                    var color_SelectedSphere = C.Picto_SelectedSphere;
                    if (ImGui.ColorEdit4("Selected Sphere", ref color_SelectedSphere))
                    {
                        C.Picto_SelectedSphere = color_SelectedSphere;
                        C.SaveDebounced();
                    }
                }

                #endregion

                ImGui.EndTable();
            }
        }
        /// <summary>
        /// Position/flying/fan editor for one node location. Shared by the Route Editor and the Node Editor.
        /// </summary>
        internal static void DrawLocationEditor(NodeLocation editorNode)
        {
            PictoManager.DrawArrowToward(editorNode.Position, 0.606f, 0.05f, 2.952f, 0.7f, 0.33f, ToUintABGR(C.Picto_SelectedFan), 3.5f);

            ImGui.Text($"Node Position: {editorNode.Position.X:N2}, {editorNode.Position.Y:N2}, {editorNode.Position.Z:N2}");
            bool fly = editorNode.RequiresFlying;
            if (ImGui.Checkbox("Flying Required", ref fly))
            {
                editorNode.RequiresFlying = fly;
            }

            #region Gathering Fan Info

            ImGui.Separator();
            ImGui.Text($"Gathering Location");
            var gatherInfo = editorNode.Gathering_FanInfo;

            var gather_FanStart = gatherInfo.Fan_StartAngle;
            var gather_FanEnd = gatherInfo.Fan_EndAngle;
            var gather_FanMin = gatherInfo.Fan_DistanceMin;
            var gather_FanMax = gatherInfo.Fan_DistanceMax;
            var gather_Height = gatherInfo.Fan_Height;

            ImGui.PushID("Fan: Gathering");

            ImGui.SetNextItemWidth(100);
            if (ImGui.DragFloat("Start", ref gather_FanStart, 1, 0, 360))
            {
                gatherInfo.Fan_StartAngle = gather_FanStart;
            }

            ImGui.SameLine();
            ImGui.SetNextItemWidth(100);
            if (ImGui.DragFloat("End", ref gather_FanEnd, 1, 0, 360))
            {
                gatherInfo.Fan_EndAngle = gather_FanEnd;
            }

            ImGui.SetNextItemWidth(100);
            if (ImGui.DragFloat("Min Distance", ref gather_FanMin, 0.2f, 0, 4))
            {
                gatherInfo.Fan_DistanceMin = gather_FanMin;
            }

            ImGui.SameLine();
            ImGui.SetNextItemWidth(100);
            if (ImGui.DragFloat("Max Distance", ref gather_FanMax, 0.2f, 0, 4))
            {
                gatherInfo.Fan_DistanceMax = gather_FanMax;
            }

            ImGui.SetNextItemWidth(100);
            if (ImGui.DragFloat("Height", ref gather_Height, 0.1f, 0, 5))
            {
                gatherInfo.Fan_Height = gather_Height;
            }

            using (var disabled = ImRaii.Disabled(_isGeneratingFan || !ImGui.IsKeyDown(ImGuiKey.LeftShift)))
            {
                if (ImGui.Button("Generate Fan from Navmesh"))
                {
                    _ = GenerateFanForNode(editorNode);
                }
            }

            ImGui.SameLine();
            if (ImGuiEx.IconButton(FontAwesomeIcon.Feather, "Pathfind Fly: Fly"))
            {
                var randomPos = NodeLocationExtensions.GetRandomGatherPosition(editorNode, Player.Position);
                IceLogging.Verbose($"Node Position: {randomPos:N2}", "Route Editor");

                P.navmesh.PathfindAndMoveTo(randomPos, true);
            }
            ImGui.SameLine();
            if (ImGuiEx.IconButton(FontAwesomeIcon.Running, "Pathfind Fly: Ground"))
            {
                var randomPos = NodeLocationExtensions.GetRandomGatherPosition(editorNode, Player.Position);
                IceLogging.Verbose($"Node Position: {randomPos:N2}", "Route Editor");

                P.navmesh.PathfindAndMoveTo(randomPos, false);
            }

            ImGui.SameLine();
            using (ImRaii.Disabled(!ImGui.IsKeyDown(ImGuiKey.LeftShift)))
            {
                if (ImGui.Button("Basic Fan"))
                {
                    gatherInfo.Fan_StartAngle = 0;
                    gatherInfo.Fan_EndAngle = 359;
                    gatherInfo.Fan_DistanceMin = 1;
                    gatherInfo.Fan_DistanceMax = 2;
                    gatherInfo.Fan_Height = 0;
                }
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip("Hold Shift to Allow");
            }

            ImGui.PopID();

            #endregion

            #region Flight Fan Info

            ImGui.Separator();
            var flightInfo = editorNode.Flight_FanInfo;

            var flight_FanStart = flightInfo.Fan_StartAngle;
            var flight_FanEnd = flightInfo.Fan_EndAngle;
            var flight_FanMin = flightInfo.Fan_DistanceMin;
            var flight_FanMax = flightInfo.Fan_DistanceMax;
            var flight_Height = flightInfo.Fan_Height;

            ImGui.PushID($"Fan: Flight");

            ImGui.SetNextItemWidth(100);
            if (ImGui.DragFloat("Start", ref flight_FanStart, 1, 0, 360))
            {
                flightInfo.Fan_StartAngle = flight_FanStart;
            }

            ImGui.SameLine();
            ImGui.SetNextItemWidth(100);
            if (ImGui.DragFloat("End", ref flight_FanEnd, 1, 0, 360))
            {
                flightInfo.Fan_EndAngle = flight_FanEnd;
            }

            ImGui.SetNextItemWidth(100);
            if (ImGui.DragFloat("Min Distance", ref flight_FanMin, 0.2f, 0, 4))
            {
                flightInfo.Fan_DistanceMin = flight_FanMin;
            }

            ImGui.SameLine();
            ImGui.SetNextItemWidth(100);
            if (ImGui.DragFloat("Max Distance", ref flight_FanMax, 0.2f, 0, 4))
            {
                flightInfo.Fan_DistanceMax = flight_FanMax;
            }

            ImGui.SetNextItemWidth(100);
            if (ImGui.DragFloat("Height", ref flight_Height, 0.1f, 0, 5))
            {
                flightInfo.Fan_Height = flight_Height;
            }

            using (var disabled = ImRaii.Disabled(_isGeneratingFan || !ImGui.IsKeyDown(ImGuiKey.LeftShift)))
            {
                if (ImGui.Button("Generate Fan from Navmesh"))
                {
                    _ = GenerateFlightFanForNode(editorNode);
                }
            }

            ImGui.SameLine();
            if (ImGuiEx.IconButton(FontAwesomeIcon.Feather, "Pathfind Ground: Fly"))
            {
                var randomPos = NodeLocationExtensions.GetRandomGatherPosition(editorNode, Player.Position);
                P.navmesh.PathfindAndMoveTo(randomPos, true);
            }
            ImGui.SameLine();
            if (ImGuiEx.IconButton(FontAwesomeIcon.Running, "Pathfind Ground: Ground"))
            {
                var randomPos = NodeLocationExtensions.GetRandomGatherPosition(editorNode, Player.Position);
                P.navmesh.PathfindAndMoveTo(randomPos, false);
            }

            ImGui.SameLine();
            if (ImGui.Button("Match to Gathering Fan"))
            {
                flightInfo.Fan_StartAngle = gather_FanStart;
                flightInfo.Fan_EndAngle = gather_FanEnd;
                flightInfo.Fan_DistanceMin = gather_FanMin;
                flightInfo.Fan_DistanceMax = gather_FanMax;
                flightInfo.Fan_Height = gather_Height;
            }

            ImGui.SameLine();
            if (ImGui.Button("Move to behind Gathering Fan"))
            {
                flightInfo.Fan_StartAngle = gather_FanStart;
                flightInfo.Fan_EndAngle = gather_FanEnd;
                flightInfo.Fan_DistanceMin = gather_FanMax + 0.2f;
                flightInfo.Fan_DistanceMax = 4;
                flightInfo.Fan_Height = gather_Height;
            }

            ImGui.PopID();


            #endregion
        }

        private static void SwapNodeOrder(GatheringRoute route, uint nodeA, uint nodeB)
        {
            var idxA = route.NodeIds.IndexOf(nodeA);
            var idxB = route.NodeIds.IndexOf(nodeB);
            if (idxA < 0 || idxB < 0)
                return;

            (route.NodeIds[idxA], route.NodeIds[idxB]) = (route.NodeIds[idxB], route.NodeIds[idxA]);
        }

        private static async Task GenerateFanForNode(NodeLocation route)
        {
            _isGeneratingFan = true;
            _fanGenStatus = string.Empty;

            try
            {
                Vector3 nodePos = route.Position;

                const float snapToleranceXZ = 0.5f;
                const float snapToleranceY = 5f;
                const float testDistanceMin = 1.0f;
                const float testDistanceMax = 2.4f;
                const float distanceStep = 0.5f;
                const int angleSamples = 360;

                var validDistances = new Dictionary<int, List<float>>();
                var validYHeights = new Dictionary<int, float>();

                await Task.Run(() =>
                {
                    for (int angleDeg = 0; angleDeg < angleSamples; angleDeg++)
                    {
                        bool allDistancesValid = true;
                        var distancesForAngle = new List<float>();
                        float highestY = float.MinValue;

                        for (float dist = testDistanceMin; dist <= testDistanceMax; dist += distanceStep)
                        {
                            float standardAngle = 180f - angleDeg;
                            float rad = standardAngle * (MathF.PI / 180f);
                            Vector3 candidate = new Vector3(
                                nodePos.X + dist * MathF.Sin(rad),
                                nodePos.Y,
                                nodePos.Z + dist * MathF.Cos(rad)
                            );

                            var nearest = P.navmesh.NearestPointReachable(candidate, snapToleranceXZ, snapToleranceY);
                            if (nearest.HasValue)
                            {
                                float xzDist = MathF.Sqrt(
                                    MathF.Pow(nearest.Value.X - candidate.X, 2) +
                                    MathF.Pow(nearest.Value.Z - candidate.Z, 2)
                                );
                                float yDist = MathF.Abs(nearest.Value.Y - candidate.Y);

                                if (xzDist <= snapToleranceXZ && yDist <= snapToleranceY)
                                {
                                    distancesForAngle.Add(dist);
                                    if (nearest.Value.Y > highestY)
                                        highestY = nearest.Value.Y;
                                }
                                else
                                {
                                    allDistancesValid = false;
                                    break;
                                }
                            }
                            else
                            {
                                allDistancesValid = false;
                                break;
                            }
                        }

                        if (allDistancesValid && distancesForAngle.Count > 0)
                        {
                            validDistances[angleDeg] = distancesForAngle;
                            validYHeights[angleDeg] = highestY;
                        }
                    }
                });

                if (validDistances.Count == 0)
                {
                    _fanGenStatus = "No reachable points found around this node.";
                    return;
                }

                bool[] valid = new bool[360];
                foreach (var kvp in validDistances)
                    valid[kvp.Key] = true;

                int bestStart = 0, bestLen = 0;
                int currentStart = 0, currentLen = 0;

                for (int i = 0; i < 720; i++)
                {
                    if (valid[i % 360])
                    {
                        if (currentLen == 0)
                            currentStart = i;
                        currentLen++;

                        if (currentLen > bestLen)
                        {
                            bestLen = currentLen;
                            bestStart = currentStart;
                        }
                    }
                    else
                    {
                        currentLen = 0;
                    }

                    if (currentLen >= 360)
                        break;
                }

                if (bestLen == 0)
                {
                    _fanGenStatus = "Could not find a contiguous arc of reachable angles.";
                    return;
                }

                int ffxivStart = bestStart % 360;
                int ffxivEnd = (bestStart + bestLen - 1) % 360;

                float allMin = float.MaxValue, allMax = float.MinValue;
                float arcMaxY = float.MinValue;

                foreach (var kvp in validDistances)
                {
                    int normalizedAngle = ((kvp.Key - ffxivStart) % 360 + 360) % 360;
                    if (normalizedAngle < bestLen)
                    {
                        foreach (var d in kvp.Value)
                        {
                            if (d < allMin) allMin = d;
                            if (d > allMax) allMax = d;
                        }
                    }
                }

                foreach (var kvp in validYHeights)
                {
                    int normalizedAngle = ((kvp.Key - ffxivStart) % 360 + 360) % 360;
                    if (normalizedAngle < bestLen && kvp.Value > arcMaxY)
                        arcMaxY = kvp.Value;
                }

                float fanHeight = 0f;
                if (arcMaxY != float.MinValue && arcMaxY > nodePos.Y)
                    fanHeight = MathF.Round((arcMaxY - nodePos.Y) + 0.2f, 2);

                // Everything after the await above runs on a thread-pool thread; the editor draws and saves
                // this fan on the game thread, so the result is written there.
                await Svc.Framework.RunOnFrameworkThread(() =>
                {
                    route.Gathering_FanInfo.Fan_StartAngle = ffxivStart;
                    route.Gathering_FanInfo.Fan_EndAngle = ffxivEnd;
                    route.Gathering_FanInfo.Fan_DistanceMin = MathF.Round(allMin, 1);
                    route.Gathering_FanInfo.Fan_DistanceMax = MathF.Round(allMax, 1);
                    route.Gathering_FanInfo.Fan_Height = fanHeight;
                });

                _fanGenStatus = $"Generated! Angles: {ffxivStart}→{ffxivEnd} (arc {bestLen}°), Distance: {allMin:F1}→{allMax:F1}, Height: {fanHeight:F2}";
                IceLogging.Info($"[FanGen] Node {route.Position}: FFXIV {ffxivStart}→{ffxivEnd}, dist {allMin:F1}→{allMax:F1}, height {fanHeight:F2}");
            }
            catch (Exception ex)
            {
                _fanGenStatus = $"Error: {ex.Message}";
                IceLogging.Error($"[FanGen] Failed: {ex.Message}");
            }
            finally
            {
                _isGeneratingFan = false;
            }
        }

        private static async Task GenerateFlightFanForNode(NodeLocation route)
        {
            _isGeneratingFan = true;
            _fanGenStatus = string.Empty;

            try
            {
                // Guard: gathering fan must exist first since we constrain to its arc
                int gatherStart = (int)route.Gathering_FanInfo.Fan_StartAngle;
                int gatherEnd = (int)route.Gathering_FanInfo.Fan_EndAngle;
                int gatherLen = ((gatherEnd - gatherStart) % 360 + 360) % 360 + 1;

                if (gatherLen == 0)
                {
                    _fanGenStatus = "Generate the gathering fan first.";
                    return;
                }

                Vector3 nodePos = route.Position;

                const float snapToleranceXZ = 0.5f;
                const float snapToleranceY = 5f;
                const float landDistanceMin = 2.5f;
                const float landDistanceMax = 4.0f;
                const float distanceStep = 0.5f;

                var validDistances = new Dictionary<int, List<float>>();
                var validYHeights = new Dictionary<int, float>();

                await Task.Run(() =>
                {
                    for (int i = 0; i < gatherLen; i++)
                    {
                        int angleDeg = (gatherStart + i) % 360;
                        bool allDistancesValid = true;
                        var distancesForAngle = new List<float>();
                        float highestY = float.MinValue;

                        for (float dist = landDistanceMin; dist <= landDistanceMax; dist += distanceStep)
                        {
                            float standardAngle = 180f - angleDeg;
                            float rad = standardAngle * (MathF.PI / 180f);
                            Vector3 candidate = new Vector3(
                                nodePos.X + dist * MathF.Sin(rad),
                                nodePos.Y,
                                nodePos.Z + dist * MathF.Cos(rad)
                            );

                            var nearest = P.navmesh.NearestPointReachable(candidate, snapToleranceXZ, snapToleranceY);
                            if (nearest.HasValue)
                            {
                                float xzDist = MathF.Sqrt(
                                    MathF.Pow(nearest.Value.X - candidate.X, 2) +
                                    MathF.Pow(nearest.Value.Z - candidate.Z, 2)
                                );
                                float yDist = MathF.Abs(nearest.Value.Y - candidate.Y);

                                if (xzDist <= snapToleranceXZ && yDist <= snapToleranceY)
                                {
                                    distancesForAngle.Add(dist);
                                    if (nearest.Value.Y > highestY)
                                        highestY = nearest.Value.Y;
                                }
                                else
                                {
                                    allDistancesValid = false;
                                    break;
                                }
                            }
                            else
                            {
                                allDistancesValid = false;
                                break;
                            }
                        }

                        if (allDistancesValid && distancesForAngle.Count > 0)
                        {
                            validDistances[angleDeg] = distancesForAngle;
                            validYHeights[angleDeg] = highestY;
                        }
                    }
                });

                if (validDistances.Count == 0)
                {
                    _fanGenStatus = "No reachable flight points found within gathering arc.";
                    return;
                }

                // Find largest contiguous sub-arc within the gathering arc bounds
                // Indexed locally (0..gatherLen-1) so no wraparound needed
                bool[] valid = new bool[gatherLen];
                foreach (var kvp in validDistances)
                {
                    int localIdx = ((kvp.Key - gatherStart) % 360 + 360) % 360;
                    if (localIdx < gatherLen)
                        valid[localIdx] = true;
                }

                int bestStart = 0, bestLen = 0;
                int currentStart = 0, currentLen = 0;

                for (int i = 0; i < gatherLen; i++)
                {
                    if (valid[i])
                    {
                        if (currentLen == 0) currentStart = i;
                        currentLen++;
                        if (currentLen > bestLen) { bestLen = currentLen; bestStart = currentStart; }
                    }
                    else
                    {
                        currentLen = 0;
                    }
                }

                if (bestLen == 0)
                {
                    _fanGenStatus = "Could not find a contiguous flight arc within gathering bounds.";
                    return;
                }

                int ffxivStart = (gatherStart + bestStart) % 360;
                int ffxivEnd = (gatherStart + bestStart + bestLen - 1) % 360;

                float allMin = float.MaxValue, allMax = float.MinValue;
                float arcMaxY = float.MinValue;

                foreach (var kvp in validDistances)
                {
                    int localIdx = ((kvp.Key - gatherStart) % 360 + 360) % 360;
                    if (localIdx >= bestStart && localIdx < bestStart + bestLen)
                    {
                        foreach (var d in kvp.Value)
                        {
                            if (d < allMin) allMin = d;
                            if (d > allMax) allMax = d;
                        }
                    }
                }

                foreach (var kvp in validYHeights)
                {
                    int localIdx = ((kvp.Key - gatherStart) % 360 + 360) % 360;
                    if (localIdx >= bestStart && localIdx < bestStart + bestLen && kvp.Value > arcMaxY)
                        arcMaxY = kvp.Value;
                }

                float fanHeight = 0f;
                if (arcMaxY != float.MinValue && arcMaxY > nodePos.Y)
                    fanHeight = MathF.Round((arcMaxY - nodePos.Y) + 0.2f, 2);

                // Everything after the await above runs on a thread-pool thread; the editor draws and saves
                // this fan on the game thread, so the result is written there.
                await Svc.Framework.RunOnFrameworkThread(() =>
                {
                    route.Flight_FanInfo.Fan_StartAngle = ffxivStart;
                    route.Flight_FanInfo.Fan_EndAngle = ffxivEnd;
                    route.Flight_FanInfo.Fan_DistanceMin = MathF.Round(allMin, 1);
                    route.Flight_FanInfo.Fan_DistanceMax = MathF.Round(allMax, 1);
                    route.Flight_FanInfo.Fan_Height = fanHeight;
                });

                _fanGenStatus = $"Flight fan generated! Angles: {ffxivStart}→{ffxivEnd} (arc {bestLen}°), Distance: {allMin:F1}→{allMax:F1}, Height: {fanHeight:F2}";
                IceLogging.Info($"[FanGen] Flight {route.Position}: FFXIV {ffxivStart}→{ffxivEnd}, dist {allMin:F1}→{allMax:F1}, height {fanHeight:F2}");
            }
            catch (Exception ex)
            {
                _fanGenStatus = $"Error: {ex.Message}";
                IceLogging.Error($"[FanGen] Flight failed: {ex.Message}");
            }
            finally
            {
                _isGeneratingFan = false;
            }
        }
    }
}