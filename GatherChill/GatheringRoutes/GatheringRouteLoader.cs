using ECommons.ExcelServices;
using ECommons.Logging;
using GatherChill.Enums;
using GatherChill.Utilities.GatheringHelpers;
using GatherChill.Utilities.Tools;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace GatherChill.GatheringInfo
{
    public class GatheringRouteLoader
    {
        public Dictionary<uint, GatheringRoute> Routes { get; private set; } = new();
        public Dictionary<uint, TerritoryNodes> Territories { get; private set; } = new();

        // Territories modified at runtime (scanner adding locations) that still need saving
        private readonly HashSet<uint> _dirtyTerritories = new();

        private const float SamePositionTolerance = 0.1f;

        /// <summary>
        /// Custom routes live in their own folder under the route save location
        /// </summary>
        public const string CustomFolderName = "Custom Routes";

        // Where each custom route was loaded from/saved to, so a rename can remove the old file
        private readonly Dictionary<uint, string> _customRouteFiles = new();

        /// <summary>
        /// Goes up whenever routes are added or removed (custom create/delete/load), so cached route lists know to rebuild
        /// </summary>
        public int RoutesVersion { get; private set; }

        /// <summary>
        /// True when startup skipped your local route/node folders ("fresh install" test).<br></br>
        /// Nothing is written to disk while this is set, so a clean session can't overwrite your real files.
        /// </summary>
        public bool LocalFilesDisabled { get; set; }

        // Hashes of the built-in (embedded) data, taken before any local files load,
        // so we can tell which local files add to or differ from what a dev build ships.
        private readonly Dictionary<uint, int> _embeddedRouteHashes = new();
        private readonly Dictionary<uint, int> _embeddedTerritoryHashes = new();
        private readonly Dictionary<uint, int> _embeddedLocationCounts = new();

        /// <summary>
        /// Local data that is NOT inside the dll: anything listed here is missing for someone running your build.<br></br>
        /// Filled once at startup (empty when local files are off).
        /// </summary>
        public List<string> LocalOnlyReport { get; private set; } = new();

        private static readonly JsonSerializerOptions _readOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            Converters = { new Vector3Converter() }
        };

        private static readonly JsonSerializerOptions _writeOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new Vector3Converter() }
        };

        private static readonly Dictionary<ExpansionIds, string> ExpansionNames = new()
        {
            { ExpansionIds.ARR, "2.x - A Realm Reborn" },
            { ExpansionIds.HW, "3.x - Heavensward" },
            { ExpansionIds.StB, "4.x - Stormblood" },
            { ExpansionIds.ShB, "5.x - Shadowbringers" },
            { ExpansionIds.EW, "6.x - Endwalker" },
            { ExpansionIds.DT, "7.x - Dawntrail" }
        };

        // Loading Routes

        public void LoadAllRoutes()
        {
            Routes.Clear();

            var assembly = Assembly.GetExecutingAssembly();
            var resources = assembly.GetManifestResourceNames()
                .Where(n => n.Contains(".Routes.") && n.EndsWith(".json")); // ".Routes." so the GatheringRoutes.Nodes files don't match too

            foreach (var resourceName in resources)
            {
                try
                {
                    using var stream = assembly.GetManifestResourceStream(resourceName);
                    if (stream == null) continue;

                    using var reader = new StreamReader(stream);
                    var route = JsonSerializer.Deserialize<GatheringRoute>(reader.ReadToEnd(), _readOptions);

                    if (route == null || !ValidateRoute(route, resourceName)) continue;

                    if (Routes.ContainsKey(route.RouteId))
                    {
                        IceLogging.Warning($"Duplicate routeId {route.RouteId} in {resourceName}, skipping");
                        continue;
                    }

                    Routes[route.RouteId] = route;
                }
                catch (Exception ex)
                {
                    IceLogging.Error($"Failed to load {resourceName}: {ex.Message}");
                }
            }

            IceLogging.Info($"Loaded {Routes.Count} gathering routes");
        }

        public void LoadRoutesFromDirectory(string directory)
        {
            if (!Directory.Exists(directory))
            {
                IceLogging.Verbose($"External route directory not found, skipping: {directory}");
                return;
            }

            var files = Directory.GetFiles(directory, "*.json", SearchOption.AllDirectories);
            int loaded = 0, overridden = 0;
            var customDir = GetCustomRouteDirectory(directory) + Path.DirectorySeparatorChar;

            foreach (var filePath in files)
            {
                // Custom routes are loaded by LoadCustomRoutes (even when external routes are off)
                if (filePath.StartsWith(customDir, StringComparison.OrdinalIgnoreCase))
                    continue;

                try
                {
                    var json = File.ReadAllText(filePath);
                    var route = JsonSerializer.Deserialize<GatheringRoute>(json, _readOptions);

                    if (route == null || !ValidateRoute(route, filePath)) continue;

                    bool isOverride = Routes.ContainsKey(route.RouteId);
                    Routes[route.RouteId] = route;

                    if (isOverride) overridden++;
                    else loaded++;

                    IceLogging.Verbose($"Loaded external route {route.RouteId} from {filePath}{(isOverride ? " (override)" : "")}");
                }
                catch (Exception ex)
                {
                    IceLogging.Error($"Failed to load external route {filePath}: {ex.Message}");
                }
            }

            IceLogging.Info($"Loaded {loaded} external routes, {overridden} overrides from {directory}");
        }

        // Custom Routes

        public static string GetCustomRouteDirectory(string saveDirectory) => Path.Combine(saveDirectory, CustomFolderName);

        /// <summary>
        /// Loads every custom route from {saveDirectory}/Custom Routes.<br></br>
        /// Anything with an id below 99000 is skipped, so a custom file can never replace a game route.
        /// </summary>
        public void LoadCustomRoutes(string saveDirectory)
        {
            if (string.IsNullOrWhiteSpace(saveDirectory))
                return;

            var dir = GetCustomRouteDirectory(saveDirectory);
            if (!Directory.Exists(dir))
            {
                IceLogging.Verbose($"No custom route folder yet: {dir}");
                return;
            }

            int loaded = 0;
            foreach (var filePath in Directory.GetFiles(dir, "*.json", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var route = JsonSerializer.Deserialize<GatheringRoute>(File.ReadAllText(filePath), _readOptions);
                    if (route == null)
                        continue;

                    if (!route.IsCustom)
                    {
                        IceLogging.Warning($"{filePath}: custom route id {route.RouteId} is below {GatheringRoute.CustomRouteIdStart}, skipping");
                        continue;
                    }

                    if (_customRouteFiles.ContainsKey(route.RouteId))
                    {
                        IceLogging.Warning($"{filePath}: duplicate custom route id {route.RouteId}, skipping");
                        continue;
                    }

                    route.NodeIds ??= new();
                    Routes[route.RouteId] = route;
                    _customRouteFiles[route.RouteId] = filePath;
                    loaded++;
                }
                catch (Exception ex)
                {
                    IceLogging.Error($"Failed to load custom route {filePath}: {ex.Message}");
                }
            }

            RoutesVersion++;
            IceLogging.Info($"Loaded {loaded} custom routes from {dir}");
        }

        /// <summary>
        /// Next unused id from 99000 up
        /// </summary>
        public uint NextCustomRouteId()
        {
            var id = GatheringRoute.CustomRouteIdStart;
            while (Routes.ContainsKey(id))
                id++;
            return id;
        }

        /// <summary>
        /// Makes a new, empty custom route (in memory only, call SaveRoute to write it)
        /// </summary>
        public GatheringRoute CreateCustomRoute(uint territoryId, string zoneName, ExpansionIds expansionId, Job job, string? author)
        {
            var id = NextCustomRouteId();
            var route = new GatheringRoute
            {
                RouteId = id,
                Name = $"Custom Route {id}",
                TerritoryId = territoryId,
                ZoneName = zoneName ?? "Unknown",
                PlaceName = zoneName ?? "Unknown",
                ExpansionId = expansionId,
                GatheringJobId = job,
                NodeIds = new(),
                NodeGroups = new(),
                // Chains run in stop order, so one group is enough to start with
                GroupCount = 1,
                Author = author,
            };

            Routes[id] = route;
            RoutesVersion++;
            return route;
        }

        public List<GatheringRoute> GetCustomRoutes() => Routes.Values.Where(r => r.IsCustom).OrderBy(r => r.RouteId).ToList();

        /// <summary>
        /// Removes a custom route and its file. Game routes are never touched.
        /// </summary>
        public bool DeleteCustomRoute(uint routeId)
        {
            if (routeId < GatheringRoute.CustomRouteIdStart || !Routes.Remove(routeId))
                return false;

            if (_customRouteFiles.Remove(routeId, out var path))
            {
                try
                {
                    if (File.Exists(path))
                        File.Delete(path);
                }
                catch (Exception ex)
                {
                    IceLogging.Error($"Couldn't delete custom route file {path}: {ex.Message}");
                }
            }

            RoutesVersion++;
            IceLogging.Info($"Deleted custom route {routeId}");
            return true;
        }

        /// <summary>
        /// {saveDirectory}/Custom Routes/{id} - {name}.json. Renaming the route removes the file under the old name.
        /// </summary>
        private void SaveCustomRoute(GatheringRoute route, string outputDirectory)
        {
            var dir = GetCustomRouteDirectory(outputDirectory);
            Directory.CreateDirectory(dir);
            SnapshotGroups(route);

            var name = string.IsNullOrWhiteSpace(route.Name) ? "Custom Route" : SanitizeName(route.Name);
            var filePath = Path.Combine(dir, $"{route.RouteId} - {name}.json");

            route.LastUpdated = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            File.WriteAllText(filePath, JsonSerializer.Serialize(route, _writeOptions));

            if (_customRouteFiles.TryGetValue(route.RouteId, out var oldPath)
                && !string.Equals(oldPath, filePath, StringComparison.OrdinalIgnoreCase)
                && File.Exists(oldPath))
            {
                try { File.Delete(oldPath); }
                catch (Exception ex) { IceLogging.Error($"Couldn't remove old custom route file {oldPath}: {ex.Message}"); }
            }

            _customRouteFiles[route.RouteId] = filePath;
            Routes[route.RouteId] = route;
            IceLogging.Verbose($"Saved custom route {route.RouteId} -> {filePath}");
        }

        // Loading Nodes (one file per territory)

        public void LoadAllNodes()
        {
            Territories.Clear();

            var assembly = Assembly.GetExecutingAssembly();
            var resources = assembly.GetManifestResourceNames()
                .Where(n => n.Contains(".Nodes.") && n.EndsWith(".json"));

            foreach (var resourceName in resources)
            {
                try
                {
                    using var stream = assembly.GetManifestResourceStream(resourceName);
                    if (stream == null) continue;

                    using var reader = new StreamReader(stream);
                    var territory = JsonSerializer.Deserialize<TerritoryNodes>(reader.ReadToEnd(), _readOptions);

                    if (territory == null || !ValidateTerritory(territory, resourceName)) continue;

                    if (Territories.ContainsKey(territory.TerritoryId))
                    {
                        IceLogging.Warning($"Duplicate territory {territory.TerritoryId} in {resourceName}, skipping");
                        continue;
                    }

                    Territories[territory.TerritoryId] = territory;
                }
                catch (Exception ex)
                {
                    IceLogging.Error($"Failed to load {resourceName}: {ex.Message}");
                }
            }

            IceLogging.Info($"Loaded node data for {Territories.Count} territories");
        }

        /// <summary>
        /// External territory files replace the embedded one for that territory (whole file, not per node).
        /// </summary>
        public void LoadNodesFromDirectory(string directory)
        {
            if (!Directory.Exists(directory))
            {
                IceLogging.Verbose($"External node directory not found, skipping: {directory}");
                return;
            }

            var files = Directory.GetFiles(directory, "*.json", SearchOption.AllDirectories);
            int loaded = 0, overridden = 0;

            foreach (var filePath in files)
            {
                try
                {
                    var json = File.ReadAllText(filePath);
                    var territory = JsonSerializer.Deserialize<TerritoryNodes>(json, _readOptions);

                    if (territory == null || !ValidateTerritory(territory, filePath)) continue;

                    bool isOverride = Territories.ContainsKey(territory.TerritoryId);
                    Territories[territory.TerritoryId] = territory;

                    if (isOverride) overridden++;
                    else loaded++;

                    IceLogging.Verbose($"Loaded external territory {territory.TerritoryId} from {filePath}{(isOverride ? " (override)" : "")}");
                }
                catch (Exception ex)
                {
                    IceLogging.Error($"Failed to load external node file {filePath}: {ex.Message}");
                }
            }

            IceLogging.Info($"Loaded {loaded} external territories, {overridden} overrides from {directory}");
        }

        /// <summary>
        /// Loads node files you saved from the editor (Expansion/{TerritoryId} - {Zone}.json) back over the embedded ones.<br></br>
        /// Only looks directly inside the expansion folders, so route files (saved one level deeper) are never read as node files,
        /// and a file with no nodes never replaces the embedded data.
        /// </summary>
        public void LoadSavedNodes(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                IceLogging.Verbose($"Node save directory not found, skipping: {directory}");
                return;
            }

            int loaded = 0, overridden = 0;

            foreach (var expansionFolder in ExpansionNames.Values)
            {
                var dir = Path.Combine(directory, expansionFolder);
                if (!Directory.Exists(dir))
                    continue;

                foreach (var filePath in Directory.GetFiles(dir, "*.json", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        var territory = JsonSerializer.Deserialize<TerritoryNodes>(File.ReadAllText(filePath), _readOptions);
                        if (territory == null || territory.Nodes.Count == 0 || !ValidateTerritory(territory, filePath))
                            continue;

                        if (Territories.ContainsKey(territory.TerritoryId)) overridden++;
                        else loaded++;

                        Territories[territory.TerritoryId] = territory;
                    }
                    catch (Exception ex)
                    {
                        IceLogging.Error($"Failed to load saved node file {filePath}: {ex.Message}");
                    }
                }
            }

            IceLogging.Info($"Loaded {loaded} saved territories, {overridden} overrides from {directory}");
        }

        // Saving Routes

        public void SaveRoute(GatheringRoute route, string outputDirectory)
        {
            if (WriteBlocked($"route {route.RouteId}"))
            {
                Routes[route.RouteId] = route; // keep the edit in memory for this session
                return;
            }

            if (route.IsCustom)
            {
                SaveCustomRoute(route, outputDirectory);
                return;
            }

            SnapshotGroups(route);

            if (!ExpansionNames.TryGetValue(route.ExpansionId, out var expansionFolder))
            {
                IceLogging.Error($"Route {route.RouteId} has unknown expansionId {route.ExpansionId}");
                return;
            }

            // Expansion/ZoneName/PlaceName (if different from zone)
            var dir = Path.Combine(outputDirectory, expansionFolder, SanitizeName(route.ZoneName));
            if (!string.IsNullOrWhiteSpace(route.PlaceName) && route.PlaceName != route.ZoneName)
                dir = Path.Combine(dir, SanitizeName(route.PlaceName));

            Directory.CreateDirectory(dir);

            var filePath = Path.Combine(dir, $"{route.RouteId}.json");
            File.WriteAllText(filePath, JsonSerializer.Serialize(route, _writeOptions));

            Routes[route.RouteId] = route;
            IceLogging.Verbose($"Saved route {route.RouteId} -> {Path.GetRelativePath(outputDirectory, filePath)}");
        }

        public void SaveAllRoutes(string outputDirectory)
        {
            foreach (var route in Routes.Values)
                SaveRoute(route, outputDirectory);
        }

        // Saving Nodes

        /// <summary>
        /// Expansion/node_{TerritoryId}.json<br></br>
        /// Returns true if the file was written.
        /// </summary>
        public bool SaveTerritory(TerritoryNodes territory, string outputDirectory)
        {
            if (WriteBlocked($"territory {territory.TerritoryId}"))
                return false;

            if (!ExpansionNames.TryGetValue(territory.ExpansionId, out var expansionFolder))
            {
                PluginLog.Error($"Territory {territory.TerritoryId} has unknown expansionId {territory.ExpansionId}, NOT saved");
                return false;
            }

            var dir = Path.Combine(outputDirectory, expansionFolder);
            Directory.CreateDirectory(dir);

            var filePath = Path.Combine(dir, $"{territory.TerritoryId} - {SanitizeName(territory.ZoneName ?? "Unknown")}.json");
            File.WriteAllText(filePath, JsonSerializer.Serialize(territory, _writeOptions));

            Territories[territory.TerritoryId] = territory;
            _dirtyTerritories.Remove(territory.TerritoryId);
            PluginLog.Information($"Saved territory {territory.TerritoryId} ({territory.Nodes.Count} nodes) -> {filePath}");
            return true;
        }

        /// <summary>
        /// Saves the territory file the route's nodes live in.<br></br>
        /// Editing a fan/group/location mutates the shared territory, so it needs saving alongside the route.
        /// </summary>
        public void SaveTerritoryForRoute(GatheringRoute route, string nodesDirectory)
        {
            if (!Territories.TryGetValue(route.TerritoryId, out var territory))
                return;

            SaveTerritory(territory, nodesDirectory);
        }

        public void SaveAllTerritories(string outputDirectory)
        {
            foreach (var territory in Territories.Values.ToList())
                SaveTerritory(territory, outputDirectory);
        }

        /// <summary>
        /// Saves only territories that changed at runtime (e.g. the scanner added a location)
        /// </summary>
        public void SaveDirtyTerritories(string outputDirectory)
        {
            foreach (var id in _dirtyTerritories.ToList())
            {
                if (!Territories.TryGetValue(id, out var territory)) continue;
                SaveTerritory(territory, outputDirectory);
            }
        }

        private static string SanitizeName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            return string.Join("_", name.Split(invalid, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.');
        }

        // Local files vs what's built into the dll

        private bool _warnedWriteBlocked;

        private bool WriteBlocked(string what)
        {
            if (!LocalFilesDisabled)
                return false;

            if (!_warnedWriteBlocked)
            {
                IceLogging.Warning($"Not saving {what}: local files are off this session (fresh install test). Turn \"Load my local route/node files on startup\" back on and reload to save again.");
                _warnedWriteBlocked = true;
            }
            else
            {
                IceLogging.Verbose($"Not saving {what}: local files are off this session");
            }
            return true;
        }

        // Compare without lastUpdated, so re-saving an unchanged route doesn't count as a change
        private static int RouteHash(GatheringRoute route)
        {
            var node = JsonSerializer.SerializeToNode(route, _writeOptions) as System.Text.Json.Nodes.JsonObject;
            node?.Remove("lastUpdated");
            return StringComparer.Ordinal.GetHashCode(node?.ToJsonString() ?? string.Empty);
        }

        private static int TerritoryHash(TerritoryNodes territory)
            => StringComparer.Ordinal.GetHashCode(JsonSerializer.Serialize(territory, _writeOptions));

        private static int LocationCount(TerritoryNodes territory) => territory.Nodes.Sum(n => n.Locations.Count);

        /// <summary>
        /// Call right after LoadAllRoutes / LoadAllNodes, before any local folder is read.
        /// </summary>
        public void MarkEmbeddedBaseline()
        {
            _embeddedRouteHashes.Clear();
            _embeddedTerritoryHashes.Clear();
            _embeddedLocationCounts.Clear();

            foreach (var (id, route) in Routes)
                _embeddedRouteHashes[id] = RouteHash(route);

            foreach (var (id, territory) in Territories)
            {
                _embeddedTerritoryHashes[id] = TerritoryHash(territory);
                _embeddedLocationCounts[id] = LocationCount(territory);
            }
        }

        /// <summary>
        /// After the local folders have loaded: lists every route/zone where your files add to or differ from the built-in data.<br></br>
        /// Those are exactly what someone else running your build won't have until the files are in GatheringRoutes/ and you rebuild.
        /// </summary>
        public void BuildLocalOnlyReport()
        {
            var report = new List<string>();

            foreach (var (id, route) in Routes.OrderBy(r => r.Key))
            {
                var label = route.IsCustom ? $"Custom route {id} ({route.Name})" : $"Route {id} ({route.ZoneName})";
                if (!_embeddedRouteHashes.TryGetValue(id, out var embeddedHash))
                    report.Add($"{label}: only in your local files");
                else if (embeddedHash != RouteHash(route))
                    report.Add($"{label}: your local file differs from the built-in one");
            }

            foreach (var (id, territory) in Territories.OrderBy(t => t.Key))
            {
                var label = $"Nodes {id} ({territory.ZoneName})";
                if (!_embeddedTerritoryHashes.TryGetValue(id, out var embeddedHash))
                    report.Add($"{label}: only in your local files ({LocationCount(territory)} locations)");
                else if (embeddedHash != TerritoryHash(territory))
                    report.Add($"{label}: your local file differs ({LocationCount(territory)} locations local vs {_embeddedLocationCounts[id]} built-in)");
            }

            LocalOnlyReport = report;

            if (report.Count == 0)
            {
                IceLogging.Info("Local route/node files match the built-in data: a dev build ships everything you see.");
                return;
            }

            IceLogging.Warning($"{report.Count} route/node file(s) are only on this PC or differ from the built-in data (a dev build won't have these). Full list: Settings > Route Editor Options.");
            foreach (var line in report.Take(50))
                IceLogging.Info($"  {line}");
            if (report.Count > 50)
                IceLogging.Info($"  ...and {report.Count - 50} more");
        }

        /// <summary>
        /// Finds GatherPointInfo entries that have no corresponding loaded route and aren't ignored.
        /// Pulls from the list of ignored routes -> outputs it back to me
        /// </summary>
        public List<uint> FindMissingRoutes(Dictionary<uint, GatherPointEntry> sheetInfo)
        {
            return sheetInfo.Keys
                .Where(id => !Gather_Util.Ignore_Routes.Contains(id) && !Routes.ContainsKey(id))
                .ToList();
        }

        /// <summary>
        /// Creates stub route files for any GatherPointInfo entries not covered by an existing route.<br></br>
        /// Esentially a quick way to make sure that I can just add the missing files that are existing in that location<br></br>
        /// While also not COMPLETELY overriding all of the info every time I need to make sure a route exist
        /// Also made to ignore the not load list so certain items/routes can be completely ignored/saving space
        /// </summary>
        public void CreateStubsForMissingRoutes(string outputDirectory, bool dryRun = false)
        {
            var sheetInfo = Gather_Util.Sheet_RouteInfo;
            var missing = FindMissingRoutes(sheetInfo);

            if (missing.Count == 0)
            {
                IceLogging.Info("No missing routes found.");
                return;
            }

            IceLogging.Info($"Found {missing.Count} missing route(s){(dryRun ? " (dry run)" : "")}:");

            foreach (var id in missing)
            {
                var info = sheetInfo[id];
                IceLogging.Info($"  [{id}] {info.ZoneName} / {info.PlaceName} — nodes: {string.Join(", ", info.NodeIds)}");

                if (dryRun)
                    continue;

                var stub = new GatheringRoute
                {
                    GatheringJobId = info.Job,
                    RouteId = id,
                    ExpansionId = info.ExpId,
                    TerritoryId = info.TerritoryId,
                    ZoneName = info.ZoneName ?? "Unknown",
                    PlaceName = info.PlaceName ?? "",
                    NodeIds = info.NodeIds.ToList()
                };

                SaveRoute(stub, outputDirectory);
            }

            if (!dryRun)
                IceLogging.Info($"Created {missing.Count} stub route file(s) in {outputDirectory}");
        }

        // ── Queries 

        public GatheringRoute? GetRoute(uint routeId) => Routes.TryGetValue(routeId, out var route) ? route : null;

        public List<GatheringRoute> GetRoutesForTerritory(uint territoryId) => Routes.Values.Where(r => r.TerritoryId == territoryId).ToList();

        public List<GatheringRoute> GetRoutesForJob(Job jobId) => Routes.Values.Where(r => r.GatheringJobId == jobId).ToList();

        public List<GatheringRoute> GetRoutesForExpansion(ExpansionIds expansionId) => Routes.Values.Where(r => r.ExpansionId == expansionId).ToList();

        // Node Helpers 

        public GatheringNode? GetNode(uint territoryId, uint nodeId)
        {
            if (!Territories.TryGetValue(territoryId, out var territory))
                return null;

            return territory.Index.TryGetValue(nodeId, out var node) ? node : null;
        }

        /// <summary>
        /// Replaces route.NodeInfo. Returns the route's nodes, in route order.<br></br>
        /// Ids with no data yet (stubs) are skipped.
        /// </summary>
        public List<GatheringNode> GetNodes(GatheringRoute route)
        {
            var result = new List<GatheringNode>(route.NodeIds.Count);

            foreach (var id in route.NodeIds)
            {
                var node = GetNode(route.TerritoryId, id);
                if (node == null)
                    continue;

                result.Add(node);
            }

            return result;
        }

        // Node groups (per route)

        /// <summary>
        /// The node's group in this route. Falls back to the node file's old shared GroupId when the route has no entry yet.
        /// </summary>
        public int GetGroup(GatheringRoute route, GatheringNode node)
            => route.NodeGroups != null && route.NodeGroups.TryGetValue(node.NodeId, out var group) ? group : node.GroupId;

        public int GetGroup(GatheringRoute route, uint nodeId)
        {
            if (route.NodeGroups != null && route.NodeGroups.TryGetValue(nodeId, out var group))
                return group;
            return GetNode(route.TerritoryId, nodeId)?.GroupId ?? 0;
        }

        /// <summary>
        /// Sets the node's group for this route only. Other routes using the same node are untouched.
        /// </summary>
        public void SetGroup(GatheringRoute route, uint nodeId, int group)
        {
            route.NodeGroups ??= new();
            route.NodeGroups[nodeId] = group;
        }

        /// <summary>
        /// Copies the current (possibly fallback) group of every node into the route, so the route file carries its own groups from now on.<br></br>
        /// Also drops entries for nodes no longer in the route.
        /// </summary>
        private void SnapshotGroups(GatheringRoute route)
        {
            route.NodeGroups ??= new();
            foreach (var nodeId in route.NodeIds)
            {
                if (!route.NodeGroups.ContainsKey(nodeId))
                    route.NodeGroups[nodeId] = GetGroup(route, nodeId);
            }

            foreach (var stale in route.NodeGroups.Keys.Where(id => !route.NodeIds.Contains(id)).ToList())
                route.NodeGroups.Remove(stale);
        }

        public bool ContainsSpecificNode(GatheringRoute route, uint nodeId, Vector3 position)
        {
            var node = GetNode(route.TerritoryId, nodeId);
            if (node == null)
                return false;

            return node.Locations.Any(l => l.Position == position);
        }

        public bool BlacklistContainsNode(GatheringRoute route, uint nodeId, Vector3 position)
        {
            var node = GetNode(route.TerritoryId, nodeId);
            if (node == null)
                return false;

            return node.BlacklistNode.Any(l => l.Position == position);
        }

        /// <summary>
        /// Returns true if a location was added. Call SaveDirtyTerritories afterwards to persist it.
        /// </summary>
        public bool AddNodeLocationIfMissing(GatheringRoute route, uint nodeId, Vector3 position)
        {
            if (!route.NodeIds.Contains(nodeId)) return false;
            if (ContainsSpecificNode(route, nodeId, position)) return false;
            if (BlacklistContainsNode(route, nodeId, position)) return false;

            if (!Territories.TryGetValue(route.TerritoryId, out var territory))
            {
                territory = new TerritoryNodes
                {
                    TerritoryId = route.TerritoryId,
                    ZoneName = route.ZoneName,
                    ExpansionId = route.ExpansionId
                };
                Territories[route.TerritoryId] = territory;
            }

            var node = territory.GetOrAdd(nodeId, out _);
            node.Locations.Add(new NodeLocation { Position = position });
            _dirtyTerritories.Add(route.TerritoryId);
            return true;
        }

        // Zone level node editing (Node Editor / background recorder)

        public bool IsDirty(uint territoryId) => _dirtyTerritories.Contains(territoryId);

        public int DirtyCount => _dirtyTerritories.Count;

        public void MarkDirty(uint territoryId) => _dirtyTerritories.Add(territoryId);

        private static bool SamePosition(Vector3 a, Vector3 b) => Vector3.Distance(a, b) <= SamePositionTolerance;

        public bool IsBlacklisted(GatheringNode node, Vector3 position) => node.BlacklistNode.Any(l => SamePosition(l.Position, position));

        public bool HasLocation(GatheringNode node, Vector3 position) => node.Locations.Any(l => SamePosition(l.Position, position));

        /// <summary>
        /// Gets the territory's node file, making an empty one if the zone has none yet.
        /// </summary>
        public TerritoryNodes GetOrCreateTerritory(uint territoryId, string zoneName, ExpansionIds expansionId)
        {
            if (!Territories.TryGetValue(territoryId, out var territory))
            {
                territory = new TerritoryNodes
                {
                    TerritoryId = territoryId,
                    ZoneName = zoneName ?? "Unknown",
                    ExpansionId = expansionId
                };
                Territories[territoryId] = territory;
            }
            return territory;
        }

        /// <summary>
        /// Route-free version of AddNodeLocationIfMissing. Returns true if a new location was recorded.<br></br>
        /// Game thread only (the editor draws from the same lists).
        /// </summary>
        public bool AddTerritoryLocationIfMissing(uint territoryId, string zoneName, ExpansionIds expansionId, uint nodeId, Vector3 position)
        {
            if (Territories.TryGetValue(territoryId, out var existing) && existing.Index.TryGetValue(nodeId, out var existingNode))
            {
                if (HasLocation(existingNode, position) || IsBlacklisted(existingNode, position))
                    return false;
            }

            var territory = GetOrCreateTerritory(territoryId, zoneName, expansionId);
            var node = territory.GetOrAdd(nodeId, out _);
            node.Locations.Add(new NodeLocation { Position = position });
            _dirtyTerritories.Add(territoryId);
            return true;
        }

        public void BlacklistLocation(uint territoryId, GatheringNode node, NodeLocation location)
        {
            node.Locations.Remove(location);
            if (!IsBlacklisted(node, location.Position))
                node.BlacklistNode.Add(location);
            _dirtyTerritories.Add(territoryId);
        }

        public void RestoreLocation(uint territoryId, GatheringNode node, NodeLocation location)
        {
            node.BlacklistNode.Remove(location);
            if (!HasLocation(node, location.Position))
                node.Locations.Add(location);
            _dirtyTerritories.Add(territoryId);
        }

        public void DeleteLocation(uint territoryId, GatheringNode node, NodeLocation location)
        {
            node.Locations.Remove(location);
            _dirtyTerritories.Add(territoryId);
        }

        // Internals

        private bool ValidateRoute(GatheringRoute route, string source)
        {
            if (route.NodeIds is null or { Count: 0 }) { IceLogging.Warning($"{source}: no nodes"); return false; }

            return true;
        }

        /// <summary>
        /// Bad nodes get dropped (with a warning) instead of rejecting the whole territory
        /// </summary>
        private bool ValidateTerritory(TerritoryNodes territory, string source)
        {
            if (territory.TerritoryId == 0) { IceLogging.Warning($"{source}: no territoryId"); return false; }

            var removed = territory.Nodes.RemoveAll(n => n.Locations is null or { Count: 0 });
            if (removed > 0)
                IceLogging.Warning($"{source}: dropped {removed} node(s) with no locations");

            var duplicates = territory.Nodes.GroupBy(n => n.NodeId).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            if (duplicates.Count > 0)
                IceLogging.Warning($"{source}: duplicate nodeIds {string.Join(", ", duplicates)}, first entry wins");

            return true;
        }
    }
}