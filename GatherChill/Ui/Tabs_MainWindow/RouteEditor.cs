using Dalamud.Interface.Utility.Raii;
using GatherChill.Gui;
using GatherChill.Ui.RouteWindowTabs;

namespace GatherChill.Ui.Tabs_MainWindow
{
    internal class RouteEditor
    {
        public enum tabSelector
        {
            Editor,
            Other,
        }

        public static tabSelector PreviousTab = tabSelector.Other;
        public static tabSelector CurrentTab = tabSelector.Other;

        public static void Draw()
        {
            using var colors = ImGui_Ice.PushChildBG();

            using (var child = ImRaii.Child("Route Editor Tab", default, true))
            {
                if (!child.Success)
                    return;

                // Leaving the editor tab saves the open route (same as leaving the old Route Editor tab)
                if (PreviousTab == tabSelector.Editor && CurrentTab != tabSelector.Editor)
                    Route_Editor.SavePreviousRoute();

                PreviousTab = CurrentTab;
                CurrentTab = tabSelector.Other;

                if (ImGui.BeginTabBar("Route Editor: Tab Bar"))
                {
                    if (ImGui.BeginTabItem("Editor"))
                    {
                        CurrentTab = tabSelector.Editor;
                        Node_Editor.Draw();
                        ImGui.EndTabItem();
                    }

                    if (ImGui.BeginTabItem("Save Location"))
                    {
                        Route_UpdateAll.Draw();
                        ImGui.EndTabItem();
                    }

                    ImGui.EndTabBar();
                }
            }
        }
    }
}
