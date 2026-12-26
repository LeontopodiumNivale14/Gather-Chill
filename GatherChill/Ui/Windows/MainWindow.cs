using ChillCore.Gui.Windows;
using Dalamud.Interface.Utility.Raii;
using GatherChill.Enums;
using GatherChill.GrandCompany;
using GatherChill.Ui.Settings_Info;
using GatherChill.Ui.Tabs_MainWindow;
using GatherChill.Ui.Tabs_MainWindow.GatheringMode;

namespace GatherChill.Ui.Windows
{
    // The sidebar, theme, and animations all come from ChillCore. This is just the tabs + the icon on top of the sidebar
    internal class MainWindow : IceTabWindow<WindowSelection>
    {
        private const string WindowId = "###Gather&ChillMainWindow";
        private static readonly string VersionString = P.GetType().Assembly.GetName().Version?.ToString() ?? "";

        public static string MainWindowName = "Gather";

        protected override WindowSelection SelectedTab { get => C.SelectedTab; set => C.SelectedTab = value; }

        public MainWindow() : base($"{MainWindowName} & Chill {VersionString} {WindowId}")
        {
            SizeConstraints = new()
            {
                MinimumSize = new Vector2(500, 500),
                MaximumSize = new Vector2(2000, 2000)
            };
            AddTitleBarLink(FontAwesomeIcon.Heart, "♥ Ko-fi (Buy me an ice coffee)", "https://ko-fi.com/ice643269");

            P.windowSystem.AddWindow(this);

            AllowPinning = false;

            Tabs[WindowSelection.ItemViewer] = new()
            {
                Icon = FontAwesomeIcon.Leaf,
                Label = "Item Viewer",
                Draw = () => Item_Menu.Draw(),
            };
            Tabs[WindowSelection.GatherList] = new()
            {
                Icon = FontAwesomeIcon.PlayCircle,
                Label = "Gather Mode",
                Draw = () => GatheringMode_Ui.Draw(),
            };
            Tabs[WindowSelection.Scripts] = new()
            {
                Icon = FontAwesomeIcon.TicketAlt,
                Label = "Gather Scripts",
                Draw = () => CollectablesTab_RD.Draw(),
            };
            Tabs[WindowSelection.Diadem] = new()
            {
                Icon = FontAwesomeIcon.MountainSun,
                Label = "Diadem",
                Draw = () =>
                {
                    using (var child = ImRaii.Child($"Diadem Window"))
                    {
                        if (!child.Success)
                            return;

                        ImGui.Text("Not implimented yet");
                        ImGui.Text("But if I put this here, it'll constnatly remind me to do it");
                    }
                },
            };
            Tabs[WindowSelection.GrandCompany] = new()
            {
                Icon = FontAwesomeIcon.Flag,
                Label = "Grand Company",
                Draw = () => GC_Window.Draw(),
            };
            Tabs[WindowSelection.SavedList] = new()
            {
                Icon = FontAwesomeIcon.Save,
                Label = "Saved List",
                Draw = () => SavedList.Draw(),
            };
            Tabs[WindowSelection.Gatherbuffs] = new()
            {
                Icon = FontAwesomeIcon.UserCog,
                Label = "Gather Buffs",
                Draw = () => GatherBuffs_Tab.Draw(),
            };
            Tabs[WindowSelection.Reducables] = new()
            {
                Icon = FontAwesomeIcon.FlaskVial,
                Label = "Reducables",
                Draw = () => ReducableViewer.Draw(),
            };
            Tabs[WindowSelection.GatherLog] = new()
            {
                Icon = FontAwesomeIcon.Book,
                Label = "Gather Logs",
                Draw = () => GatherLog.Draw(),
            };
            Tabs[WindowSelection.RouteEditor] = new()
            {
                Icon = FontAwesomeIcon.Route,
                Label = "Route Editor",
                Draw = () => RouteEditor.Draw(),
            };
            Tabs[WindowSelection.Integrations] = new()
            {
                Icon = FontAwesomeIcon.Wrench,
                Label = "Plugin Requirements",
                Draw = () => Integrations.Draw(),
            };
            Tabs[WindowSelection.Logs] = new()
            {
                Icon = FontAwesomeIcon.Clipboard,
                Label = "Logs",
                Draw = () => LogsWindow.Draw(),
            };

            SetFooterTab(WindowSelection.Settings, new()
            {
                Icon = FontAwesomeIcon.Cog,
                Label = "Settings",
                Draw = () => SettingsUi.Draw(),
            });
        }

        public void Dispose()
        {
            P.windowSystem.RemoveWindow(this);
        }

        public static void SetName(int id)
        {
            MainWindowName = GetNameForId(id);
            IceLogging.Verbose($"Set ID to: {id}", "Main Window", true);
        }

        private static string GetNameForId(int id)
        {
            if (id == 69)
                return "Vera";

            if (1 < id && id < 100)
                return "Forager";

            return "Gather";
        }

        public override void OnOpen()
        {
            SetName(Random.Shared.Next(1, 1000));
            WindowName = $"{MainWindowName} & Chill {VersionString} {WindowId}";
        }

        protected override void DrawSidebarHeader(bool compact)
        {
            DrawPluginIcon("GatherChill.Resources.Icon.png", 0.75f, compact);
            SidebarSeparator();
        }
    }
}
