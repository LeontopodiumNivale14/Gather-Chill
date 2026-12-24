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

        internal static void SaveRouteAndNodes(GatheringRoute routeInfo)
        {
            P.routeEditor.SaveRoute(routeInfo, C.SaveLocation);
            P.routeEditor.SaveTerritoryForRoute(routeInfo, C.NodeSaveLocation);
            LastSavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        }

        /// <summary>
        /// Aetheryte button + shard picker popup for a route.
        /// </summary>
        internal static void DrawAetheryteButton(GatheringRoute routeInfo)
        {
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
        }

        internal static void RouteDetails(GatheringRoute routeInfo)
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

        internal static void ItemDetails(GatheringRoute routeInfo)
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

        /// <summary>
        /// Picto colour editors (group colours, fans, spheres). Shown in Settings > Route Editor Options.
        /// </summary>
        internal static void DrawPictoColorEditors()
        {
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

            if (ImGui.CollapsingHeader("Fan & Sphere Colors"))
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

            Fan_Compare.DrawOptions();
            // Otherwise a failed generate looks like the button did nothing
            if (_fanGenStatus.Length > 0)
                ImGui.TextWrapped(_fanGenStatus);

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
                if (ImGui.Button("Generate Fan"))
                {
                    _ = GenerateFanForNode(editorNode);
                }
            }

            ImGui.SameLine();
            if (ImGuiEx.IconButton(FontAwesomeIcon.Feather, "Pathfind Fly: Fly"))
            {
                var randomPos = NodeLocationExtensions.GetRandomGatherPosition(editorNode, Player.Position);
                IceLogging.Verbose($"Node Position: {randomPos:N2}", "Route Editor");

                TravelUtil.MoveOnce(randomPos, true);
            }
            ImGui.SameLine();
            if (ImGuiEx.IconButton(FontAwesomeIcon.Running, "Pathfind Fly: Ground"))
            {
                var randomPos = NodeLocationExtensions.GetRandomGatherPosition(editorNode, Player.Position);
                IceLogging.Verbose($"Node Position: {randomPos:N2}", "Route Editor");

                TravelUtil.MoveOnce(randomPos, false);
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
                if (ImGui.Button("Generate Fan"))
                {
                    _ = GenerateFlightFanForNode(editorNode);
                }
            }

            ImGui.SameLine();
            if (ImGuiEx.IconButton(FontAwesomeIcon.Feather, "Pathfind Ground: Fly"))
            {
                var randomPos = NodeLocationExtensions.GetRandomGatherPosition(editorNode, Player.Position);
                TravelUtil.MoveOnce(randomPos, true);
            }
            ImGui.SameLine();
            if (ImGuiEx.IconButton(FontAwesomeIcon.Running, "Pathfind Ground: Ground"))
            {
                var randomPos = NodeLocationExtensions.GetRandomGatherPosition(editorNode, Player.Position);
                TravelUtil.MoveOnce(randomPos, false);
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

        internal static void SwapNodeOrder(GatheringRoute route, uint nodeA, uint nodeB)
        {
            var idxA = route.NodeIds.IndexOf(nodeA);
            var idxB = route.NodeIds.IndexOf(nodeB);
            if (idxA < 0 || idxB < 0)
                return;

            (route.NodeIds[idxA], route.NodeIds[idxB]) = (route.NodeIds[idxB], route.NodeIds[idxA]);
        }

        private static Task GenerateFanForNode(NodeLocation route) =>
            GenerateFan("Gathering", route, route.Gathering_FanInfo, () => FanSource.GenerateGatheringAsync(route));

        private static Task GenerateFlightFanForNode(NodeLocation route) =>
            GenerateFan("Flight", route, route.Flight_FanInfo, () => FanSource.GenerateLandingAsync(route));

        private static async Task GenerateFan(string name, NodeLocation route, FanInfo target, Func<Task<FanResult?>> find)
        {
            _isGeneratingFan = true;
            _fanGenStatus = string.Empty;

            try
            {
                var result = await find();
                if (result == null)
                {
                    _fanGenStatus = $"{name}: no usable ground found around this node.";
                    if (C.FanGen_StayLevel)
                        _fanGenStatus += " Unticking \"Keep fans at node height or below\" may help.";
                    return;
                }

                // Everything after the await above runs on a thread-pool thread; the editor draws and saves
                // this fan on the game thread, so the result is written there.
                var fan = result.Fan;
                await Svc.Framework.RunOnFrameworkThread(() =>
                {
                    target.Fan_StartAngle = fan.Fan_StartAngle;
                    target.Fan_EndAngle = fan.Fan_EndAngle;
                    target.Fan_DistanceMin = fan.Fan_DistanceMin;
                    target.Fan_DistanceMax = fan.Fan_DistanceMax;
                    target.Fan_Height = fan.Fan_Height;
                });

                var summary = $"{fan.Fan_StartAngle}→{fan.Fan_EndAngle} (arc {result.Arc}°), dist {fan.Fan_DistanceMin:F1}→{fan.Fan_DistanceMax:F1}, height {fan.Fan_Height:F2}";
                if (!result.Reachable)
                    summary += ". No path found to it, check it before using it";
                _fanGenStatus = $"{name} fan generated! {summary}";
                IceLogging.Info($"[FanGen] {name} {route.Position}: FFXIV {summary}");
            }
            catch (Exception ex)
            {
                _fanGenStatus = $"Error: {ex.Message}";
                IceLogging.Error($"[FanGen] {name} failed: {ex.Message}");
            }
            finally
            {
                _isGeneratingFan = false;
            }
        }
    }
}
