using Dalamud.Interface.Utility.Raii;
using GatherChill.Gui;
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
        private int _windowColorsPushed = 0;

        public override void PreDraw()
        {
            _windowColorsPushed = 0;
            if (!C.UseIceTheme)
                return;

            ImGui.PushStyleColor(ImGuiCol.WindowBg, Theme_Colors.DarkSlate);
            ImGui.PushStyleColor(ImGuiCol.TitleBg, Theme_Colors.DeepIceBlue);
            ImGui.PushStyleColor(ImGuiCol.TitleBgActive, Theme_Colors.DarkIceBlue);
            ImGui.PushStyleColor(ImGuiCol.TitleBgCollapsed, Theme_Colors.DeepIceBlue);
            ImGui.PushStyleColor(ImGuiCol.Border, Theme_Colors.PopupBorder);
            _windowColorsPushed = 5;
        }

        public override void PostDraw()
        {
            if (_windowColorsPushed > 0)
                ImGui.PopStyleColor(_windowColorsPushed);
            _windowColorsPushed = 0;
        }

        public override void Draw()
        {
            // Same colours the main window uses for its contents
            using var colors = ImGui_Ice.PushChildBG();
            if (C.UseIceTheme)
            {
                colors.Push(ImGuiCol.HeaderHovered, Theme_Colors.HeaderHovered);
                colors.Push(ImGuiCol.HeaderActive, Theme_Colors.HeaderActive);
                colors.Push(ImGuiCol.Button, Theme_Colors.ButtonBg);
                colors.Push(ImGuiCol.ButtonHovered, Theme_Colors.ButtonHovered);
                colors.Push(ImGuiCol.ButtonActive, Theme_Colors.ButtonActive);
                colors.Push(ImGuiCol.FrameBg, Theme_Colors.FrameBg);
                colors.Push(ImGuiCol.FrameBgHovered, Theme_Colors.FrameBgHovered);
                colors.Push(ImGuiCol.FrameBgActive, Theme_Colors.FrameBgActive);
                colors.Push(ImGuiCol.CheckMark, Theme_Colors.IceBlue);
                colors.Push(ImGuiCol.Text, Theme_Colors.FrostWhite);
                colors.Push(ImGuiCol.PopupBg, Theme_Colors.PopupBg);
                colors.Push(ImGuiCol.Header, Theme_Colors.HeaderBg);
                colors.Push(ImGuiCol.Tab, Theme_Colors.HeaderBg);
                colors.Push(ImGuiCol.TabHovered, Theme_Colors.ButtonHovered);
                colors.Push(ImGuiCol.TabActive, Theme_Colors.ButtonBg);
            }

            using var style = C.UseIceTheme ? ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, 4.0f) : default;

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
