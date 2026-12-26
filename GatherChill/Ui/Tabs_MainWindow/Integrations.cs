using ChillCore.Gui.Panels;
using Dalamud.Interface.Utility.Raii;
using GatherChill.Utilities.Integrations;
using System;
using System.Collections.Generic;
using System.Text;

namespace GatherChill.Ui.Tabs_MainWindow
{
    internal class Integrations
    {
        public static void Draw()
        {
            using var childColors = Theme_Colors.PushChildBg();
            using (var child = ImRaii.Child("Plugin Info Dependency", default, true))
            {
                if (!child.Success)
                    return;

                IntegrationsPanel.Draw(PluginRequirements.All);
            }
        }
    }
}
