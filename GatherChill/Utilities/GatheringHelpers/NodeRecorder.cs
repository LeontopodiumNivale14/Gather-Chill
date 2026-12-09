using Dalamud.Game.ClientState.Objects.Enums;
using ECommons.GameHelpers;
using ECommons.Throttlers;
using GatherChill.Enums;
using GatherChill.Utilities.Tools;
using System.Collections.Generic;

namespace GatherChill.Utilities.GatheringHelpers;

/// <summary>
/// Records gathering node positions as you pass them.<br></br>
/// Runs from the framework Tick (game thread), since it reads the object table and edits the same lists the editors draw.
/// </summary>
internal static class NodeRecorder
{
    public class ZoneInfo
    {
        public uint TerritoryId;
        public string ZoneName = string.Empty;
        public ExpansionIds ExpansionId = ExpansionIds.Unk;
        /// <summary>Every node id the sheets/routes put in this zone</summary>
        public HashSet<uint> NodeIds = new();
        /// <summary>Gathering point (route) ids in this zone, for grouping in the editor</summary>
        public List<uint> RouteIds = new();
    }

    private static Dictionary<uint, ZoneInfo>? _zones;

    /// <summary>
    /// Zones that have gathering points, keyed by territory id. Built once from Sheet_RouteInfo + loaded routes.
    /// </summary>
    public static Dictionary<uint, ZoneInfo> Zones => _zones ??= BuildZones();

    public static void ResetZoneCache() => _zones = null;

    private static Dictionary<uint, ZoneInfo> BuildZones()
    {
        var zones = new Dictionary<uint, ZoneInfo>();

        ZoneInfo Get(uint territoryId, string? zoneName, ExpansionIds expansionId)
        {
            if (!zones.TryGetValue(territoryId, out var zone))
            {
                zone = new ZoneInfo { TerritoryId = territoryId, ZoneName = zoneName ?? $"Territory {territoryId}", ExpansionId = expansionId };
                zones[territoryId] = zone;
            }
            if (zone.ExpansionId == ExpansionIds.Unk && expansionId != ExpansionIds.Unk)
                zone.ExpansionId = expansionId;
            return zone;
        }

        foreach (var (routeId, info) in Sheet_RouteInfo)
        {
            if (info.TerritoryId == 0)
                continue;

            var zone = Get(info.TerritoryId, info.ZoneName, info.ExpId);
            if (info.NodeIds != null)
                zone.NodeIds.UnionWith(info.NodeIds);
            zone.RouteIds.Add(routeId);
        }

        // Routes can carry node ids the sheet doesn't (hand edited files)
        foreach (var route in P.routeEditor.Routes.Values)
        {
            if (route.TerritoryId == 0)
                continue;

            var zone = Get(route.TerritoryId, route.ZoneName, route.ExpansionId);
            zone.NodeIds.UnionWith(route.NodeIds);
            // Custom routes reuse the zone's game nodes, so they'd only show up as duplicate groups in the Node Editor
            if (route.IsCustom)
                continue;
            if (!zone.RouteIds.Contains(route.RouteId))
                zone.RouteIds.Add(route.RouteId);
        }

        return zones;
    }

    /// <summary>Set by the Node Editor tab each frame it's drawn</summary>
    private static long _editorLastDrawn = 0;
    public static void MarkEditorOpen() => _editorLastDrawn = Environment.TickCount64;
    private static bool EditorOpen => Environment.TickCount64 - _editorLastDrawn < 1000;

    public static bool IsRecording => C.RecordNodesInBackground || (C.RecordNodesWhileEditorOpen && EditorOpen);

    /// <summary>Positions recorded this session, for the editor's status line</summary>
    public static int RecordedThisSession { get; private set; } = 0;
    public static string? LastRecorded { get; private set; } = null;
    public static string? LastAutoSave { get; private set; } = null;

    private static uint _lastTerritory = 0;

    public static void Tick()
    {
        var territoryId = Player.Territory.RowId;

        // Zone change: write out whatever the last zone picked up
        if (territoryId != _lastTerritory)
        {
            if (_lastTerritory != 0 && C.AutoSaveRecordedNodes && P.routeEditor.IsDirty(_lastTerritory))
                SaveZone(_lastTerritory);
            _lastTerritory = territoryId;
        }

        if (IsRecording && EzThrottler.Throttle("NodeRecorder.Scan", 500))
            _ = Scan(territoryId);

        if (C.AutoSaveRecordedNodes && P.routeEditor.DirtyCount > 0 && EzThrottler.Throttle("NodeRecorder.AutoSave", 60_000))
            SaveAllDirty();
    }

    /// <summary>One scan of the object table, whatever the recording toggles say. Returns how many positions were new.</summary>
    public static int Scan(uint territoryId)
    {
        int added = 0;
        if (!Zones.TryGetValue(territoryId, out var zone))
            return added;

        foreach (var obj in Svc.Objects)
        {
            if (obj.ObjectKind != ObjectKind.GatheringPoint)
                continue;

            var nodeId = obj.BaseId;
            if (!zone.NodeIds.Contains(nodeId))
                continue;

            if (P.routeEditor.AddTerritoryLocationIfMissing(territoryId, zone.ZoneName, zone.ExpansionId, nodeId, obj.Position))
            {
                added++;
                RecordedThisSession++;
                LastRecorded = $"{nodeId} @ {obj.Position.X:N1}, {obj.Position.Y:N1}, {obj.Position.Z:N1} ({DateTime.Now:HH:mm:ss})";
                IceLogging.Verbose($"Recorded node {nodeId} at {obj.Position:N2} in {zone.ZoneName}", "Node Recorder");
            }
        }
        return added;
    }

    public static bool SaveZone(uint territoryId)
    {
        if (!P.routeEditor.Territories.TryGetValue(territoryId, out var territory))
            return false;

        if (P.routeEditor.SaveTerritory(territory, C.NodeSaveLocation))
        {
            LastAutoSave = DateTime.Now.ToString("HH:mm:ss");
            return true;
        }
        return false;
    }

    public static void SaveAllDirty()
    {
        P.routeEditor.SaveDirtyTerritories(C.NodeSaveLocation);
        LastAutoSave = DateTime.Now.ToString("HH:mm:ss");
    }
}
