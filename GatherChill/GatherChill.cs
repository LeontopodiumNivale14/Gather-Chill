using ChillCore;
using ChillCore.Gui;
using ECommons.Automation.NeoTaskManager;
using ECommons.Configuration;
using ECommons.GameHelpers;
using GatherChill.ConfigFiles;
using GatherChill.GatheringInfo;
using GatherChill.GrandCompany;
using GatherChill.IPC;
using GatherChill.Scheduler;
using GatherChill.Scheduler.Handlers;
using GatherChill.Scheduler.Tasks;
using GatherChill.Ui.Windows;
using GatherChill.Utilities.GatheringHelpers;
using GatherChill.Utilities.Replay;
using GatherChill.Utilities.Tools;
using GatherChill.Utilities.Traveling;
using GatherChill.Utilities.Utility;
using ECommons.Logging;
using Pictomancy;
using System.Diagnostics;
using System.Threading.Tasks;

namespace GatherChill;

public sealed class GatherChill : IDalamudPlugin
{
    public string Name => "GatherChill";
    internal static GatherChill P = null!;
    public static Config C => P.config;
    private Config config;

    // Window's that I use, base window to the settings... need these to actually show shit 
    internal WindowSystem windowSystem;
    internal MainWindow mainWindow;
    internal SettingsWindow settingWindow;
    internal DebugWindow debugWindow;
    internal RouteEditor_Window routeWindow;
    internal GatheringOverlay gatherOverlay;
    internal GatheringSidePanel gatherPanel;
    internal CalculatorWindow calculatorWindow;
    internal ReplayViewerWindow replayWindow;

    // Taskmanager from Ecommons
    internal TaskManager taskManager;
    internal TaskManager navTask;

    // Internal IPC's that I use for... well plugins. 
    internal LifestreamIPC lifestream;
    internal NavmeshIPC navmesh;
    internal MappingTheRealmIPC mappingTheRealm;
    internal PandoraIPC pandora;
    internal StylistIPC stylist;

    // IPC that other plugins call into (RelicTracker, ...)
    internal GatherChillProvider ipcProvider;

    // putting this here to initialize all the routes, instead of having to go a roundbout way of accessing it...
    internal GatheringRouteLoader routeEditor;

    public GatherChill(IDalamudPluginInterface pi)
    {
        P = this;
        ECommonsMain.Init(pi, P, ECommons.Module.DalamudReflector, ECommons.Module.ObjectFunctions);
        ChillCoreMain.Init(pi);
        new ECommons.Schedulers.TickScheduler(Load);
        PctService.Initialize(pi);
    }

    /// <summary>
    /// False until the route files and sheet data have finished loading in the background.<br></br>
    /// Nothing that reads that data (Tick, windows, commands, IPC) runs before this is true.
    /// </summary>
    internal static bool IsReady { get; private set; }
    private bool disposed;

    public void Load()
    {
        EzConfig.Migrate<Config>();
        config = EzConfig.Init<Config>();
        IceUi.Init(C, C.SaveDebounced);
        // Serialize on the calling (game) thread, write the file on a background thread
        EzConfig.UseDefaultAsyncSave = true;
        if (C.User_AutoProfile.Migrate())
            EzConfig.Save();
        C.MigrateCordials();

        //IPC's that are used
        taskManager = new(TaskConfig);
        navTask = new(TaskConfig);
        lifestream = new();
        navmesh = new();
        mappingTheRealm = new();
        pandora = new();
        stylist = new();

        Svc.Framework.Update += Tick;
        Svc.PluginInterface.UiBuilder.Draw += OnDraw;
        Svc.ClientState.Logout += OnLogout;

        // The heavy part of startup (embedded JSON + Lumina sheets) runs off the game thread,
        // so loading the plugin no longer freezes a frame.
        var loadLocalFiles = C.LoadLocalFilesOnStartup;
        var loadExternalRoutes = C.LoadExternalRoutes;
        var saveLocation = C.SaveLocation;
        var loadSavedNodes = C.LoadSavedNodes;
        var nodeSaveLocation = C.NodeSaveLocation;
        _ = Task.Run(() =>
        {
            var timer = Stopwatch.StartNew();

            var loader = new GatheringRouteLoader();
            loader.LoadAllRoutes();
            loader.LoadAllNodes();
            loader.MarkEmbeddedBaseline();

            if (loadLocalFiles)
            {
                if (loadExternalRoutes)
                    loader.LoadRoutesFromDirectory(saveLocation);
                // Custom routes (99000+) load even with external routes off
                loader.LoadCustomRoutes(saveLocation);
                if (loadSavedNodes)
                    loader.LoadSavedNodes(nodeSaveLocation);
                loader.BuildLocalOnlyReport();
            }
            else
            {
                // "Fresh install" test mode: only what's inside the dll, and no writing back to your folders
                loader.LocalFilesDisabled = true;
                IceLogging.Warning("Local route/node files are OFF (Settings > Route Editor Options). Only data built into the plugin was loaded, and route/node saving is disabled this session.");
            }

            ExcelHelper.Init();
            BuildSheetInfo();

            IceLogging.Info($"Background data load took {timer.ElapsedMilliseconds}ms");
            return loader;
        }).ContinueWith(t =>
        {
            if (t.IsFaulted)
            {
                PluginLog.Error($"GatherChill failed to load its data:\n{t.Exception}");
                return;
            }

            // Back on the game thread for config writes, windows and IPC registration
            Svc.Framework.RunOnFrameworkThread(() =>
            {
                if (disposed)
                    return;

                routeEditor = t.Result;
                ApplySheetInfoToConfig();
                FinishLoad();
            });
        });
    }

    private void FinishLoad()
    {
        // all the windows
        windowSystem = new();
        mainWindow = new();
        settingWindow = new();
        debugWindow = new();
        routeWindow = new();
        gatherOverlay = new();
        gatherPanel = new();
        calculatorWindow = new();
        replayWindow = new();

        Svc.PluginInterface.UiBuilder.Draw += windowSystem.Draw;
        Svc.PluginInterface.UiBuilder.OpenMainUi += OpenMainUi;
        Svc.PluginInterface.UiBuilder.OpenConfigUi += OpenConfigUi;
        EzCmd.Add("/gatherchill", OnCommand, """
            Open plugin interface
            /gatherchill start - Starts running list
            /gatherchill stop - Stops plugin
            /gatherchill overlay - opens the overlay
            /forager - other option
            /chill - other OTHER option
            """);
        EzCmd.Add("/forager", OnCommand);
        EzCmd.Add("/chill", OnCommand);

        // After the sheets load, so CanGather / AddToGatherList know every gatherable
        ipcProvider = new();

        // Passive assist mode: the gathering-window listeners live for the whole session (they ignore clicks while not assisting)
        Task_ManualGather.Register();

        IsReady = true;
    }

    private void OnLogout(int type, int code) => Utils.ResetMapTimer();

    private void OpenMainUi() => mainWindow.IsOpen = true;
    private void OpenConfigUi() => mainWindow.OpenTab(Enums.WindowSelection.Settings);

    private void Tick(object _)
    {
        if (!IsReady)
            return;

        if (Player.Available)
        {
            SchedulerMain.Tick();
            Task_ManualGather.PassiveTick();
            NodeRecorder.Tick();
            // Asks the server for the map cooldown once per login (no-op after the first call)
            Utils.EnsureMapTimer();
        }
        Pandora_Handler.Tick();
        TextAdvancedManager.Tick();
        YesAlreadyManager.Tick();
        Gather_Helper.RemoveTimedRoutes();
        GatherJobs.Tick();
        ReplayRecorder.Tick();
    }

    public void OnDraw()
    {
        if (IsReady && Player.Available)
        {
            PictoManager.DrawPicto();
        }
    }

    public void Dispose()
    {
        disposed = true;
        Safe(() => Svc.Framework.Update -= Tick);
        Safe(() => Svc.PluginInterface.UiBuilder.Draw -= OnDraw);
        Safe(() => Svc.ClientState.Logout -= OnLogout);
        if (windowSystem != null)
        {
            Safe(() => Svc.PluginInterface.UiBuilder.Draw -= windowSystem.Draw);
            Safe(() => Svc.PluginInterface.UiBuilder.OpenMainUi -= OpenMainUi);
            Safe(() => Svc.PluginInterface.UiBuilder.OpenConfigUi -= OpenConfigUi);
        }
        Safe(TravelUtil.StopRoute);
        Safe(Task_ManualGather.Unregister);
        Safe(() => ReplayRecorder.EndSession("Plugin unloaded", sync: true));
        // Don't lose positions the node recorder picked up since the last auto-save
        Safe(() =>
        {
            if (IsReady && C.AutoSaveRecordedNodes && routeEditor.DirtyCount > 0)
                routeEditor.SaveDirtyTerritories(C.NodeSaveLocation);
        });
        Safe(ChillCoreMain.Dispose);
        ECommonsMain.Dispose();
        Safe(TextAdvancedManager.UnlockTA);
        Safe(YesAlreadyManager.Unlock);
        PctService.Dispose();
    }

    private void OnCommand(string command, string args)
    {
        var subcommands = args.Split(' ');

        if (subcommands.Length == 0 || args == "")
        {
            mainWindow.IsOpen = !mainWindow.IsOpen;
            return;
        }

        var firstArg = subcommands[0];

        if (firstArg.ToLower() == "d" || firstArg.ToLower() == "debug")
        {
            debugWindow.IsOpen = true;
            return;
        }
        else if (firstArg.ToLower() == "s" || firstArg.ToLower() == "settings")
        {
            mainWindow.OpenTab(Enums.WindowSelection.Settings);
            return;
        }
        else if (firstArg.ToLower() == "r" || firstArg.ToLower() == "routes")
        {
            routeWindow.IsOpen = true;
            return;
        }
        else if (firstArg.ToLower() == "start")
        {
            Gather_Helper.State = Enums.IceState.Start;
            return;
        }
        else if (firstArg.ToLower() == "stop")
        {
            SchedulerMain.DisablePlugin();
            return;
        }
        else if (firstArg.ToLower() == "overlay")
        {
            gatherOverlay.IsOpen = true;
            return;
        }
        else if (firstArg.ToLower() == "replay" || firstArg.ToLower() == "replays")
        {
            replayWindow.IsOpen = true;
            return;
        }
    }
}