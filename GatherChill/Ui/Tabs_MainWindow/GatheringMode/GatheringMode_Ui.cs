using Dalamud.Interface.Utility.Raii;
using GatherChill.Enums;
using GatherChill.Gui;

namespace GatherChill.Ui.Tabs_MainWindow.GatheringMode;

internal partial class GatheringMode_Ui
{
    public static void Draw()
    {
        using (var child = ImRaii.Child("Gather Mode: Child Container", default))
        {
            if (!child.Success)
                return;

            using var colors = ImGui_Ice.PushChildBG();

            var rightColumnAvail = ImGui.GetContentRegionAvail();
            float availWidth = rightColumnAvail.X;

            ModeSelectionWindow(availWidth);

            // Read after the selection window so a click takes effect this frame
            switch (C.SelectedMode)
            {
                case GatherModeSelected.Playlist:
                    Playlist_Window(availWidth);
                    break;
                case GatherModeSelected.AutoBuff:
                    AssistMode_Window(availWidth);
                    break;
            }
        }
    }

    private static float _modeSelectionHeight = 100f;

    private static string GetModeLabel(GatherModeSelected mode) => mode switch
    {
        GatherModeSelected.Playlist => "Playlist",
        GatherModeSelected.AutoBuff => "Gather Assist",
        _ => mode.ToString(),
    };

    private static void ModeSelectionWindow(float width)
    {
        using (var modeChild = ImRaii.Child("Gather Mode: Selection", new(width, _modeSelectionHeight), true))
        {
            if (!modeChild.Success)
                return;

            var mode = C.SelectedMode;
            if (ImGui_Ice.SegmentedControl("##gatherMode", ref mode, GetModeLabel))
            {
                C.SelectedMode = mode;
                C.Save();
            }

            _modeSelectionHeight = ImGui.GetCursorPosY() + ImGui.GetStyle().WindowPadding.Y;
        }
    }
}