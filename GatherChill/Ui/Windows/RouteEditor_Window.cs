using Dalamud.Interface.Utility.Raii;
using GatherChill.Ui.RouteWindowTabs;

namespace GatherChill.Ui.Windows
{
    internal class RouteEditor_Window : Window
    {
        public RouteEditor_Window() : base($"Gather & Chill Route Editor ###Gather&ChillRouteEditorWindow")
        {
            Flags = ImGuiWindowFlags.None;
            SizeConstraints = new()
            {
                MinimumSize = new(900, 500)
            };

            P.windowSystem.AddWindow( this );
        }

        public void Dispose()
        {
            P.windowSystem.RemoveWindow( this );
        }

        public enum tabSelector
        {
            Editor,
            Other,
        }

        public tabSelector PreviousTab = tabSelector.Other;
        public tabSelector CurrentTab = tabSelector.Other;

        // Ice theme for the window itself (background, title bar). Has to wrap Begin(), so it's pushed in PreDraw and popped in PostDraw.
        private IDisposable? _windowChrome;

        public override void PreDraw()
        {
            _windowChrome = Theme_Colors.PushIceWindowChrome();
        }

        public override void PostDraw()
        {
            _windowChrome?.Dispose();
            _windowChrome = null;
        }

        public override void Draw()
        {
            // Same colours the main window uses for its contents
            using var theme = Theme_Colors.PushIceTheme();

            // Tab bar isn't part of the normal theme, so need to do these ones here
            using var tabColors = ImRaii.PushColor(ImGuiCol.Tab, Theme_Colors.HeaderBg, C.UseIceTheme)
                .Push(ImGuiCol.TabHovered, Theme_Colors.ButtonHovered, C.UseIceTheme)
                .Push(ImGuiCol.TabActive, Theme_Colors.ButtonBg, C.UseIceTheme);

            // Leaving the editor tab saves the open route (same as leaving the old Route Editor tab)
            if (PreviousTab == tabSelector.Editor && CurrentTab != tabSelector.Editor)
                Route_Editor.SavePreviousRoute();

            PreviousTab = CurrentTab;
            CurrentTab = tabSelector.Other;

            if (P.routeEditor.LocalFilesDisabled)
            {
                using (ImRaii.PushColor(ImGuiCol.Text, new Vector4(1f, 0.5f, 0.5f, 1f)))
                    ImGui.TextWrapped("Fresh install mode: only built-in routes/nodes are loaded and nothing will be saved. Turn \"Load my local route/node files on startup\" back on in Settings and reload to edit.");
            }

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
