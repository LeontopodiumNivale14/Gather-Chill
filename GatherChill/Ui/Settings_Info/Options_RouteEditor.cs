using ChillCore.Gui.Settings;
using Dalamud.Interface.Utility.Raii;
using GatherChill.Ui.RouteWindowTabs;
using GatherChill.Utilities.Tools;

namespace GatherChill.Ui.Settings_Info;

public static partial class SettingsUi
{
    private static readonly string RouteOption = "Route Editor Options";

    private static SettingEntry Route_SaveLoc = new()
    {
        Label = "Route Save Location",
        Category = RouteOption,
        Keywords = new[] { "Route Editor", "Route", "Editor", "Save Location", "Save", "Location" },
        Draw = () =>
        {
            var v = C.SaveLocation;
            ImGui.Text($"Route Save Location: {v}");
            if (ImGui.Button("Browse for Export Folder"))
            {
                fileDialogManager.OpenFolderDialog("Select Export Folder", (success, path) =>
                {
                    if (success && !string.IsNullOrEmpty(path))
                    {
                        C.SaveLocation = path;
                        C.Save();
                        IceLogging.Info($"Export path set to: {path}");
                    }
                });
            }
        }
    };

    private static SettingEntry Startup_LocalFiles = new()
    {
        Label = "Startup: Local Route/Node Files",
        Category = RouteOption,
        Keywords = new[] { "Startup", "Boot", "Load", "Local", "Files", "Clean", "Fresh", "Install", "Test", "Dev", "Build", "External", "Routes", "Nodes" },
        Draw = () =>
        {
            var loadLocal = C.LoadLocalFilesOnStartup;
            if (ImGui.Checkbox("Load my local route/node files on startup", ref loadLocal))
            {
                C.LoadLocalFilesOnStartup = loadLocal;
                C.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Off = start like a fresh install: only the routes/nodes built into the plugin are used,\n" +
                                 "nothing is read from your Route/Node Save Locations, and saving routes/nodes is disabled\n" +
                                 "so your real files can't be overwritten. Takes effect the next time the plugin loads.");

            using (ImRaii.Disabled(!C.LoadLocalFilesOnStartup))
            {
                ImGui.Indent();
                var loadExternal = C.LoadExternalRoutes;
                if (ImGui.Checkbox("Load routes from the Route Save Location (overrides built-in)", ref loadExternal))
                {
                    C.LoadExternalRoutes = loadExternal;
                    C.Save();
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Custom routes (99000+) and saved node files have their own switches and still load when this is off.");
                ImGui.Unindent();
            }

            if (!IsReady || P.routeEditor == null)
                return;

            var sessionLocalOff = P.routeEditor.LocalFilesDisabled;
            if (sessionLocalOff)
                ImGuiEx.Text(new Vector4(1f, 0.5f, 0.5f, 1f), "This session: fresh install mode. Built-in data only, route/node saving is off.");
            if (sessionLocalOff == C.LoadLocalFilesOnStartup)
                ImGuiEx.Text(new Vector4(1f, 0.85f, 0.3f, 1f), "Reload the plugin to apply this change.");

            if (sessionLocalOff)
                return;

            var report = P.routeEditor.LocalOnlyReport;
            if (report.Count == 0)
            {
                ImGuiEx.Text(new Vector4(0.5f, 1f, 0.5f, 1f), "Your local files match the built-in data: a dev build ships everything you see.");
                return;
            }

            ImGuiEx.Text(new Vector4(1f, 0.85f, 0.3f, 1f), $"{report.Count} route/node file(s) aren't in the build (someone running your dev build won't have them).");
            ImGui.SameLine();
            if (ImGui.SmallButton("Copy list"))
                ImGui.SetClipboardText(string.Join("\n", report));

            if (ImGui.TreeNode("Show list###LocalOnlyReport"))
            {
                var height = Math.Min(report.Count, 12) * ImGui.GetTextLineHeightWithSpacing() + 8;
                using (ImRaii.Child("LocalOnlyReportChild", new Vector2(0, height), true))
                {
                    foreach (var line in report)
                        ImGui.TextUnformatted(line);
                }
                ImGui.TreePop();
            }
        }
    };

    private static SettingEntry Route_UpdateAll = new()
    {
        Label = "Route: Update All Routes",
        Category = RouteOption,
        Keywords = new[] { "Update", "Save", "Route" },
        Draw = () =>
        {
            if (ImGui.Button("Update All"))
            {
                foreach (var route in P.routeEditor.Routes)
                {
                    if (Sheet_RouteInfo.TryGetValue(route.Key, out var sheetInfo))
                    {
                        var routeInfo = route.Value;
                        routeInfo.ExpansionId = sheetInfo.ExpId;
                        routeInfo.TerritoryId = sheetInfo.TerritoryId;
                        routeInfo.ZoneName = sheetInfo.ZoneName;
                        routeInfo.PlaceName = sheetInfo.PlaceName;
                        routeInfo.NodeIds = sheetInfo.NodeIds.ToList();
                    }
                }

                Route_Editor.LastSavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                P.routeEditor.SaveAllRoutes(C.SaveLocation);
            }
        }
    };

    private static SettingEntry Node_SaveLoc = new()
    {
        Label = "Node Save Location",
        Category = RouteOption,
        Keywords = new[] { "Node", "Nodes", "Editor", "Save Location", "Save", "Location", "Load" },
        Draw = () =>
        {
            ImGui.Text($"Node Save Location: {C.NodeSaveLocation}");
            if (ImGui.Button("Browse for Node Folder"))
            {
                fileDialogManager.OpenFolderDialog("Select Node Folder", (success, path) =>
                {
                    if (success && !string.IsNullOrEmpty(path))
                    {
                        C.NodeSaveLocation = path;
                        C.Save();
                        IceLogging.Info($"Node save path set to: {path}");
                    }
                });
            }

            var loadSaved = C.LoadSavedNodes;
            if (ImGui.Checkbox("Load saved node files on startup", ref loadSaved))
            {
                C.LoadSavedNodes = loadSaved;
                C.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Node files in this folder (Expansion/{TerritoryId} - Zone.json) replace the built-in ones for that zone.");
        }
    };

    private static SettingEntry Node_Recording = new()
    {
        Label = "Node Recording",
        Category = RouteOption,
        Keywords = new[] { "Node", "Nodes", "Record", "Recording", "Background", "Passive", "Auto" },
        Draw = () =>
        {
            var background = C.RecordNodesInBackground;
            if (ImGui.Checkbox("Record gathering nodes in the background", ref background))
            {
                C.RecordNodesInBackground = background;
                C.Save();
            }

            var autoSave = C.AutoSaveRecordedNodes;
            if (ImGui.Checkbox("Auto-save recorded nodes", ref autoSave))
            {
                C.AutoSaveRecordedNodes = autoSave;
                C.Save();
            }
        }
    };

    private static SettingEntry LoadExternal = new()
    {
        Label = "Load External Routes",
        Category = RouteOption,
        Keywords = new[] { "Load", "External", "Routes" },
        Draw = () =>
        {
            if (ImGui.Button("Load External Routes"))
            {
                var location = C.SaveLocation;
                P.routeEditor.LoadRoutesFromDirectory(location);
            }

            ImGui.Checkbox("Test Export", ref _TestExport);
            if (ImGui.Button("Export Missing Routes"))
            {
                P.routeEditor.CreateStubsForMissingRoutes(C.SaveLocation, _TestExport);
            }
        }
    };

    private static SettingEntry Route_PictoColors = new()
    {
        Label = "Route Editor: Picto Colors",
        Category = RouteOption,
        Keywords = new[] { "Picto", "Color", "Colour", "Group", "Fan", "Sphere", "Route Editor", "Node Editor" },
        Draw = () => Route_Editor.DrawPictoColorEditors()
    };
}
