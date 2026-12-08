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
}
