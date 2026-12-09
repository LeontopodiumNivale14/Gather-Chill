using System;
using System.Collections.Generic;
using System.Text;

namespace GatherChill.ConfigFiles;

public partial class Config
{
    public string SaveLocation { get; set; } = Svc.PluginInterface.GetPluginConfigDirectory();
    public string NodeSaveLocation { get; set; } = Svc.PluginInterface.GetPluginConfigDirectory();
    public bool LoadExternalRoutes { get; set; } = true;
    public bool SaveOnRouteChange { get; set; } = true;

    // Node Editor
    /// <summary>Record gathering node positions anywhere you go, not just with the Node Editor open</summary>
    public bool RecordNodesInBackground { get; set; } = false;
    /// <summary>Record while the Node Editor tab is open (even if background recording is off)</summary>
    public bool RecordNodesWhileEditorOpen { get; set; } = true;
    /// <summary>Write changed zones to NodeSaveLocation on zone change and about once a minute</summary>
    public bool AutoSaveRecordedNodes { get; set; } = true;
    /// <summary>Load node files from NodeSaveLocation on startup (over the embedded ones)</summary>
    public bool LoadSavedNodes { get; set; } = true;

    /// <summary>
    /// Master switch for startup: when off, nothing is read from SaveLocation / NodeSaveLocation (external routes,
    /// custom routes, saved node files). The plugin only sees what's built into the dll, same as a fresh install.<br></br>
    /// While off, the route/node savers won't write either, so a "clean" session can't overwrite your real files.
    /// </summary>
    public bool LoadLocalFilesOnStartup { get; set; } = false;
}
