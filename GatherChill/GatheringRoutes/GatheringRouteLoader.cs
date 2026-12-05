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
                .Where(n => n.Contains("Routes") && n.EndsWith(".json"));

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

            foreach (var filePath in files)
            {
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

        // Saving Routes

        public void SaveRoute(GatheringRoute route, string outputDirectory)
        {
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

        /// <summary>
        /// Finds GatherPointInfo entries that have no corresponding loaded route and aren't ignored.
        /// Pulls from the list of ignored routes -> outputs it back to me
        /// </summary>
        public List<uint> FindMissingRoutes(Dictionary<uint, GatherPointInfo> sheetInfo)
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

        // Migration (one-off)

        /// <summary>
        /// Moves every route's NodeInfo into per-territory files, then re-saves the routes without NodeInfo.<br></br>
        /// A route only loses its NodeInfo if its territory file was actually written.<br></br>
        /// Use a nodesDirectory that is NOT the routes directory.
        /// </summary>
        public void MigrateNodesOutOfRoutes(string nodesDirectory, string routesDirectory, bool dryRun = true)
        {
            if (Path.GetFullPath(nodesDirectory) == Path.GetFullPath(routesDirectory))
            {
                PluginLog.Error("nodesDirectory and routesDirectory must be different folders");
                return;
            }

            var conflicts = 0;
            var savedTerritories = new HashSet<uint>();

            foreach (var group in Routes.Values.GroupBy(r => r.TerritoryId))
            {
                var first = group.First();

                if (!Territories.TryGetValue(group.Key, out var territory))
                {
                    territory = new TerritoryNodes
                    {
                        TerritoryId = group.Key,
                        ZoneName = first.ZoneName,
                        ExpansionId = first.ExpansionId
                    };
                }

                foreach (var route in group)
                {
                    if (route.NodeInfo is null)
                        continue;

                    foreach (var source in route.NodeInfo)
                    {
                        conflicts += MergeNode(territory, source, route.RouteId);

                        if (route.NodeIds.Contains(source.NodeId))
                            continue;

                        PluginLog.Warning($"Route {route.RouteId}: node {source.NodeId} had data but wasn't in NodeIds, adding it");
                        route.NodeIds.Add(source.NodeId);
                    }
                }

                if (territory.Nodes.Count == 0)
                {
                    PluginLog.Verbose($"Territory {group.Key} ({first.ZoneName}): no node data in any route, skipping");
                    continue;
                }

                PluginLog.Information($"Territory {group.Key} ({first.ZoneName}): {territory.Nodes.Count} nodes from {group.Count()} route(s)");

                if (dryRun)
                    continue;

                if (SaveTerritory(territory, nodesDirectory))
                    savedTerritories.Add(group.Key);
            }

            PluginLog.Information($"Migration {(dryRun ? "dry run " : "")}finished: {conflicts} conflict(s), {savedTerritories.Count} territory file(s) written");

            if (dryRun)
                return;

            foreach (var route in Routes.Values.ToList())
            {
                var hasNodeData = route.NodeInfo is { Count: > 0 };
                if (hasNodeData && !savedTerritories.Contains(route.TerritoryId))
                {
                    PluginLog.Warning($"Route {route.RouteId}: territory {route.TerritoryId} wasn't saved, keeping its NodeInfo");
                    continue;
                }

                route.NodeInfo = null;
                SaveRoute(route, routesDirectory);
            }
        }

        /// <summary>
        /// Merges one route's node into the territory. Returns the number of conflicts found.
        /// </summary>
        private int MergeNode(TerritoryNodes territory, GatheringNode source, uint routeId)
        {
            var conflicts = 0;
            var target = territory.GetOrAdd(source.NodeId, out var created);

            if (created)
                target.GroupId = source.GroupId;
            else if (target.GroupId != source.GroupId)
            {
                IceLogging.Warning($"[Conflict] Node {source.NodeId} in territory {territory.TerritoryId}: GroupId {target.GroupId} vs {source.GroupId} (route {routeId}). Kept {target.GroupId}. Groups may need to be per-route.");
                conflicts++;
            }

            conflicts += MergeLocations(target.Locations, source.Locations, source.NodeId, routeId);
            conflicts += MergeLocations(target.BlacklistNode, source.BlacklistNode, source.NodeId, routeId);
            return conflicts;
        }

        private int MergeLocations(List<NodeLocation> target, List<NodeLocation> source, uint nodeId, uint routeId)
        {
            var conflicts = 0;

            foreach (var loc in source)
            {
                // Distance is SMALLER than tolerance => same spot
                var match = target.FirstOrDefault(t => Vector3.Distance(t.Position, loc.Position) < SamePositionTolerance);
                if (match == null)
                {
                    target.Add(loc);
                    continue;
                }

                var sameData = JsonSerializer.Serialize(match, _writeOptions) == JsonSerializer.Serialize(loc, _writeOptions);
                if (sameData)
                    continue;

                IceLogging.Warning($"[Conflict] Node {nodeId} at {loc.Position}: location data differs (route {routeId}). Kept the first one.");
                conflicts++;
            }

            return conflicts;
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