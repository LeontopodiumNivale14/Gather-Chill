using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using ECommons.ExcelServices;
using GatherChill.Enums;
using GatherChill.Utilities.Tools;
using GatherChill.Utilities.Utility;
using Lumina.Excel.Sheets;
using System.Collections.Frozen;
using System.Collections.Generic;
using static GatherChill.ConfigFiles.Config;
using static GatherChill.Ui.RouteWindowTabs.RouteInfo;

namespace GatherChill.Utilities.GatheringHelpers;

public static partial class Gather_Util
{
    public class GatherPointEntry
    {
        public Job Job { get; set; }
        public uint NodeType { get; set; }
        public uint Level { get; set; }
        public uint TerritoryId { get; set; }
        public string ZoneName { get; set; }
        public string PlaceName { get; set; }
        public ExpansionIds ExpId { get; set; }
        public string ExpansionName { get; set; }
        public SortedSet<uint> NodeIds { get; set; }
        public List<uint> ItemIds { get; set; }
        public int Radius { get; set; }
        public List<EorzeaTimeWindow> TimedInfo { get; set; } = new();
        public MapInfo Map { get; set; } = new();
        public FolkloreEntry Folklore { get; set; } = new();
        public GatherNodeKind Kind { get; set; } = GatherNodeKind.Regular;
        public uint RequiredItem { get; set; } = 0;
    }
    public readonly struct EorzeaTimeWindow
    {
        public int Start { get; init; }  // raw HHMM, e.g. 800 = 8:00 ET
        public int End { get; init; }    // raw HHMM

        private int StartMinutes => Start / 100 * 60 + Start % 100;
        private int EndMinutes => End / 100 * 60 + End % 100;

        // Length of the window in Eorzea minutes
        public int DurationEt
            => (EndMinutes - StartMinutes + Utils.EorzeaMinutesPerDay) % Utils.EorzeaMinutesPerDay;

        public TimeSpan DurationReal => Utils.EorzeaMinutesToReal(DurationEt);

        public string StartFormatted => $"{Start / 100:D2}:{Start % 100:D2}";
        public string EndFormatted => $"{End / 100:D2}:{End % 100:D2}";

        public override string ToString() => $"{StartFormatted} – {EndFormatted} ET";

        public bool IsUp()
            => TimeUntilEnd() > TimeSpan.Zero;

        /// <summary>
        /// Real time left in this window, or TimeSpan.Zero if it isn't currently up.
        /// </summary>
        public TimeSpan TimeUntilEnd()
        {
            var now = Utils.CurrentEorzeaMinutes();
            var elapsed = (now - StartMinutes + Utils.EorzeaMinutesPerDay) % Utils.EorzeaMinutesPerDay;

            if (elapsed >= DurationEt)
                return TimeSpan.Zero;

            return Utils.EorzeaMinutesToReal(DurationEt - elapsed);
        }

        /// <summary>
        /// Real time until this window next opens, or TimeSpan.Zero if it's up right now.
        /// </summary>
        public TimeSpan TimeUntilStart()
        {
            var now = Utils.CurrentEorzeaMinutes();
            var wait = (StartMinutes - now + Utils.EorzeaMinutesPerDay) % Utils.EorzeaMinutesPerDay;

            // Currently inside the window: it's not "waiting" for anything.
            if (IsUp())
                return TimeSpan.Zero;

            return Utils.EorzeaMinutesToReal(wait);
        }
    }
    public readonly struct MapInfo
    {
        public float X { get; init; } // Raw X
        public float Y { get; init; } // Raw Y
        public int Radius { get; init; } // Radius
        public uint TerritoryId { get; init; } // Territory

        public void OpenMap(string? tooltip = "Node Location")
        {
            Utils.SetGatheringRing(TerritoryId, X, Y, Radius, tooltip);
        }
    }
    public class IconEntry
    {
        public string Name { get; set; } = "";
        public uint IconId { get; set; } = 0;
        public uint SecondardaryId { get; set; } = 0;
        public IDalamudTextureWrap? Icon => Svc.Texture.GetFromGameIcon(IconId).GetWrapOrEmpty();
    }
    public class ItemEntry
    {
        /// <summary>
        /// All the routeIds that are associated with this itemId
        /// </summary>
        public List<uint> RouteInfo { get; set; } = new();
        public List<uint> NodeTypes { get; set; } = new();
        public ISharedImmediateTexture Icon { get; set; } = null;
        public uint IconId { get; set; }
        public string Name { get; set; } = "";
        public int Level { get; set; } = 1;
        public int Star { get; set; } = 0;
        public bool IsCollectable { get; set; } = false;
        /// <summary>
        /// Treasure map (Item FilterGroup 18). These share the 18h map allowance, see Utils.CanGatherMap.
        /// </summary>
        public bool IsMap { get; set; } = false;
        public bool IsHidden { get; set; } = false;
        public ushort GatheringRow { get; set; } = 0;
        public uint RequiredQuest { get; set; } = 0;

        public uint ItemRequired { get; set; } = 0;

        // Timed Information Vs Normal Info
        public List<UptimeHelper.UptimeEntry> TimedSlots { get; set; } = new();
        public ExpansionIds Expansion { get; set; } = ExpansionIds.Unk;

        // These get hit every frame by the UI, so they're worked out once and cached.
        // The sheet build calls ResetRouteCache() when it's done, in case anything peeked early.
        // Treat them as read-only, they're shared.
        private List<uint>? _normalRoutes;
        private List<uint>? _timedRoutes;
        public List<uint> NormalRoutes => _normalRoutes ??= GetRoutes(false);
        public List<uint> TimedRoutes => _timedRoutes ??= GetRoutes(true);

        internal void ResetRouteCache()
        {
            _normalRoutes = null;
            _timedRoutes = null;
        }

        // Reducable Info
        public List<uint> ReducedFromItemIds { get; set; } = new();
        public uint ReducesIntoItemId { get; set; } = 0;
        public bool IsReducable => IsReduceSource;
        public bool IsReduceResult => ReducedFromItemIds.Count > 0;
        public bool IsReduceSource => ReducesIntoItemId != 0;
        public List<uint> Territories()
        {
            List<uint> territories = new();
            foreach (var route in RouteInfo)
            {
                // TryGetValue so a stale route id can't throw in the middle of drawing
                if (Sheet_RouteInfo.TryGetValue(route, out var routeInfo))
                    territories.AddIfNotExist(routeInfo.TerritoryId);
            }
            return territories;
        }

        private List<uint> GetRoutes(bool timed)
        {
            var result = new List<uint>();
            foreach (var routeId in RouteInfo.OrderBy(x => x))
            {
                if (!Sheet_RouteInfo.TryGetValue(routeId, out var info))
                    continue;

                var isTimed = info.Kind is not GatherNodeKind.Regular;
                if (isTimed != timed)
                    continue;

                result.Add(routeId);
            }
            return result;
        }
    }
    public class FolkloreEntry
    {
        public Item SheetInfo { get; set; }
        public uint ItemId { get; set; } = 0;
        public ISharedImmediateTexture Icon { get; set; } = null;
        public uint IconId { get; set; } = 0;
        public string Name { get; set; } = "";
        public Item FolkloreSheet => ExcelHelper.Sheet_Item.GetRow(ItemId);
    }

    public static Dictionary<Job, IconEntry> Job_IconIds = new()
    {
        // Crafters (Mainly for GC Stuff)
        [Job.CRP] = new() { SecondardaryId = 62008, Name = "CRP"},
        [Job.BSM] = new() { SecondardaryId = 62009, Name = "BSM" },
        [Job.ARM] = new() { SecondardaryId = 62010, Name = "ARM" },
        [Job.GSM] = new() { SecondardaryId = 62011, Name = "GSM" },
        [Job.LTW] = new() { SecondardaryId = 62012, Name = "LTW" },
        [Job.WVR] = new() { SecondardaryId = 62013, Name = "WVR" },
        [Job.ALC] = new() { SecondardaryId = 62014, Name = "ALC" },
        [Job.CUL] = new() { SecondardaryId = 62015, Name = "CUL" },

        // Gathering
        [Job.MIN] = new() { IconId = 62510, SecondardaryId = 62016, Name = "MIN" },
        [Job.BTN] = new() { IconId = 62511, SecondardaryId = 62017, Name = "BTN" },
        [Job.FSH] = new() { IconId = 62512, SecondardaryId = 62018, Name = "FSH" },
    };

    public static Dictionary<uint, IconEntry> Icons_AssignmentType = new();

    public static Dictionary<Job, ISharedImmediateTexture> Sheet_JobInfo = new();
    public static Dictionary<ExpansionIds, IconEntry> Sheet_Expansion = new();
    public static Dictionary<uint, GatherPointEntry> Sheet_RouteInfo = new();
    public static Dictionary<uint, ItemEntry> Sheet_ItemInfo = new();

    #region Map Info

    public readonly record struct MapEntry(uint MapId, string Name, uint[] RouteIds);

    // Maps that share routes across multiple routes... makes sense to just store them as this vs writing it out x20 times
    private static readonly uint[] ToadskinNodes = [198, 294, 197, 147, 199, 149, 189, 284, 210, 209, 150, 151];
    private static readonly uint[] WyvernskinNodes = [391, 356, 354, 358, 352, 359, 361, 360, 300, 351, 353, 355];
    private static readonly uint[] GaganaskinNodes = [514, 513, 517, 516, 519, 529, 493, 491, 495];
    private static readonly uint[] GliderskinNodes = [621, 620, 625, 623, 596, 648, 598, 600, 602];
    private static readonly uint[] SaigaskinNodes = [847, 848, 825, 826];
    private static readonly uint[] LoboskinNodes = [981, 983, 983, 985, 989, 990, 991, 1001, 1002, 1003];

    public static readonly MapEntry[] Maps =
    [
        new(6688,  "Leather",       [20, 49, 137, 140, 141, 180]),
        new(6689,  "Goatskin",      [46, 142, 143, 185, 186]),
        new(6690,  "Toadskin",      ToadskinNodes),
        new(6691,  "Boarskin",      ToadskinNodes),
        new(6692,  "Peisteskin",    ToadskinNodes),
        new(12241, "Archaeoskin",   [295, 287, 297, 286, 298, 296, 288, 285]),
        new(12242, "Wyvernskin",    WyvernskinNodes),
        new(12243, "Dragonskin",    WyvernskinNodes),
        new(17835, "Gaganaskin",    GaganaskinNodes),
        new(17836, "Gazelleskin",   GaganaskinNodes),
        new(26744, "Gliderskin",    GliderskinNodes),
        new(26745, "Zonureskin",    GliderskinNodes),
        new(36611, "Saigaskin",     SaigaskinNodes),
        new(36612, "Kumbhiraskin",  SaigaskinNodes),
        new(39591, "Ophiotauroskin", [846, 844, 824, 823]),
        new(43556, "Loboskin",      LoboskinNodes),
        new(43557, "Br'aaxskin",    LoboskinNodes),
        new(46185, "Gargantua",     [1004, 1019]),
    ];

    public static readonly FrozenDictionary<uint, MapEntry> MapsById = Maps.ToFrozenDictionary(m => m.MapId);

    public static bool TryGetRoute(uint mapId, out uint[] routeIds)
    {
        if (!MapsById.TryGetValue(mapId, out var entry))
        {
            routeIds = [];
            return false;
        }

        routeIds = entry.RouteIds;
        return true;
    }

    #endregion

    /// <summary>
    /// Builds everything and applies it to the config. Runs on the calling thread.
    /// </summary>
    public static void UpdateSheetInfo()
    {
        BuildSheetInfo();
        ApplySheetInfoToConfig();
    }

    /// <summary>
    /// Config side of the sheet build. Touches C, so it must run on the game thread.
    /// </summary>
    public static void ApplySheetInfoToConfig()
    {
        Update_NodeConfig();
    }

    /// <summary>
    /// Lumina-only part of the sheet build. Safe to run off the game thread, as long as nothing reads
    /// these dictionaries until it's done (the plugin waits on IsReady).
    /// </summary>
    public static void BuildSheetInfo()
    {
        CollectableDatabase.Build();
        if (DebugSheetBuild)
            DebugFindNodes();
        CreateInitialDictionaries();
        Update_GatheringDetails();

        // Built once and shared, instead of every item re-scanning the whole sheet / every route
        var gatheringItems = BuildGatheringItemLookup();
        var itemRoutes = BuildItemRouteIndex();

        UpdateTimes();
        UpdateItemDictionary(gatheringItems);
        UpdateItemLevel(gatheringItems);
        UpdateJobIcons();
        UpdateExpansionIcon();
        UpdateGatheringTypes();
        UpdateFolklore();
        UpdateRequiredItem();
        UpdateNodeKinds();
        UpdateItemTimeSlots(itemRoutes);
        UpdateItemExpansions(itemRoutes);
        IncludeReducables();

        // Routes + kinds are final now, make sure nothing cached a half-built list
        foreach (var item in Sheet_ItemInfo.Values)
            item.ResetRouteCache();

        if (DebugSheetBuild)
            DebugRouteResult();
    }

    /// <summary>
    /// ItemId -> the first GatheringItem row for it (same row FirstOrDefault used to find).
    /// One pass over the sheet instead of one pass per item.
    /// </summary>
    private static Dictionary<uint, GatheringItem> BuildGatheringItemLookup()
    {
        var lookup = new Dictionary<uint, GatheringItem>();
        foreach (var row in ExcelHelper.Sheet_GatheringItem)
            lookup.TryAdd(row.Item.RowId, row);

        return lookup;
    }

    /// <summary>
    /// ItemId -> every route whose ItemIds has it, in Sheet_RouteInfo order. <br></br>
    /// Same answer as scanning Sheet_RouteInfo for each item, just done once.
    /// </summary>
    private static Dictionary<uint, List<uint>> BuildItemRouteIndex()
    {
        var index = new Dictionary<uint, List<uint>>();
        foreach (var (routeId, info) in Sheet_RouteInfo)
        {
            foreach (var itemId in info.ItemIds)
            {
                if (!index.TryGetValue(itemId, out var routes))
                {
                    routes = new List<uint>();
                    index[itemId] = routes;
                }

                // An item can be listed twice on the same route (base + hidden), only count the route once
                if (routes.Count == 0 || routes[^1] != routeId)
                    routes.Add(routeId);
            }
        }
        return index;
    }

    /// <summary>
    /// Force a rebuild of sheet info, when absolutely necessary. 
    /// </summary>
    public static void RebuildSheetInfo()
    {
        Sheet_RouteInfo.Clear();
        Sheet_ItemInfo.Clear();
        Icons_AssignmentType.Clear();

        UpdateSheetInfo();
    }

    // TO WHOEVER MIGHT BE READING THIS (including future you)
    // You might be wondering "man why did they separate all these into functions instead of just throwing it in one big one"
    // And to answer, it's easier for me to atleast sort out wtf went wrong where, and can atleast look at said function instead of just... 
    // Jumble fucking them all together and me losing track

    // Flip this on when hunting a route/node. Off = none of the debug scans/logging below run on load
    // (DebugFindNodes re-reads two whole sheets, so it's not free).
    public static bool DebugSheetBuild = false;

    // Set to whatever you're hunting. Both are only used for debug output.
    private static readonly HashSet<uint> DebugNodeIds = [32314, 32317];
    private static readonly HashSet<uint> DebugRouteIds = [541, 542, 543];

    private static void LogSkip(uint routeId, string reason)
    {
        // Only log the routes we care about, the full log is too noisy
        if (!DebugSheetBuild || !DebugRouteIds.Contains(routeId))
            return;

        IceLogging.Verbose($"RouteID: {routeId} | Skipped: {reason}", "Route Build");
    }

    /// <summary>
    /// Looks up specific GatherPoint rows directly (bypassing the PlaceName > 0 filter)
    /// and dumps everything we'd need to know to route them.
    /// </summary>
    private static void DebugFindNodes()
    {
        var sheet = ExcelHelper.Sheet_GatherPoint;
        var itemPointDict = ExcelHelper.Sheet_GatherItemPoint.Flatten()
            .GroupBy(gip => gip.GatheringPoint.RowId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.RowId).ToList());

        foreach (var nodeId in DebugNodeIds)
        {
            if (!sheet.TryGetRow(nodeId, out var node))
            {
                IceLogging.Verbose($"[NodeDebug] Node {nodeId}: row NOT FOUND in GatheringPoint sheet");
                continue;
            }

            var baseRow = node.GatheringPointBase.Value;
            var territory = node.TerritoryType.Value;
            var zone = territory.RowId != 0 ? territory.PlaceName.Value.Name.ToString() : "(none)";
            var hiddenCount = itemPointDict.TryGetValue(nodeId, out var hidden) ? hidden.Count : 0;

            IceLogging.Verbose(
                $"[NodeDebug] Node {nodeId} | Base: {baseRow.RowId} | BaseLevel: {baseRow.GatheringLevel} | " +
                $"BaseType: {baseRow.GatheringType.RowId} | PlaceName: {node.PlaceName.RowId} | " +
                $"Territory: {territory.RowId} ({zone}) | MapValid: {territory.Map.IsValid} | " +
                $"HiddenItemRows: {hiddenCount}");

            // Every node that shares this base, regardless of PlaceName
            var siblings = sheet
                .Where(x => x.GatheringPointBase.RowId == baseRow.RowId)
                .ToList();

            IceLogging.Verbose($"[NodeDebug]   Base {baseRow.RowId} has {siblings.Count} node(s) total, " +
                               $"{siblings.Count(x => x.PlaceName.RowId > 0)} with PlaceName > 0");

            foreach (var sibling in siblings)
            {
                var sibTerritory = sibling.TerritoryType.Value;
                IceLogging.Verbose(
                    $"[NodeDebug]   - Node {sibling.RowId} | PlaceName: {sibling.PlaceName.RowId} | " +
                    $"Territory: {sibTerritory.RowId} | MapValid: {sibTerritory.Map.IsValid}");
            }
        }
    }
    private static void DebugRouteResult()
    {
        foreach (var routeId in DebugRouteIds)
        {
            if (!Sheet_RouteInfo.TryGetValue(routeId, out var info))
            {
                IceLogging.Verbose($"[RouteDebug] Route {routeId}: NOT in Sheet_RouteInfo");
                continue;
            }

            IceLogging.Verbose(
                $"[RouteDebug] Route {routeId} | Job: {info.Job} | Level: {info.Level} | " +
                $"Territory: {info.TerritoryId} | Zone: {info.ZoneName} | Place: {info.PlaceName} | " +
                $"Exp: {info.ExpId} ({info.ExpansionName}) | Nodes: {info.NodeIds.Count} | " +
                $"Items: {string.Join(", ", info.ItemIds)} | Kind: {info.Kind} | Map: ({info.Map.X}, {info.Map.Y}) r{info.Map.Radius}");

            foreach (var itemId in info.ItemIds)
            {
                var inItemInfo = Sheet_ItemInfo.TryGetValue(itemId, out var item);
                IceLogging.Verbose(
                    $"[RouteDebug]   Item {itemId} | In Sheet_ItemInfo: {inItemInfo} | " +
                    $"Routes: {(inItemInfo ? string.Join(", ", item!.RouteInfo) : "-")}");
            }
        }
    }

    /// <summary>
    /// Routes whose GatherPoint rows only point at the placeholder territory (RowId 1),
    /// so the real zone has to be supplied by hand. RouteId (GatheringPointBase) -> TerritoryType RowId.
    /// </summary>
    private static readonly Dictionary<uint, uint> RouteTerritoryOverrides = new()
    {
        [316] = 1073,
        [317] = 1073,
        [319] = 1073,
        [322] = 1073,
        [336] = 1073,
        [393] = 1073,
        [394] = 1073,
        [396] = 1073,
        [398] = 1073,
        [399] = 1073,
        [541] = 622,
        [542] = 622,
        [543] = 622,
        [544] = 622,
        [545] = 622,
        [546] = 622,
        [547] = 622,
        [548] = 622,
        [549] = 622,
        [550] = 622,
        [685] = 817,
        [686] = 817,
        [687] = 817,
        [688] = 817,
        [689] = 817,
        [690] = 817,
        [691] = 817,
        [692] = 817,
        [693] = 817,
        [694] = 817,
        [905] = 960,
        [906] = 960,
        [907] = 960,
        [908] = 960,
        [909] = 960,
        [910] = 960,
        [911] = 398,
        [912] = 960,
        [913] = 960,
        [914] = 398,
        [1194] = 1189,
        [1195] = 1189,
        [1196] = 1189,
        [1197] = 1189,
        [1198] = 1189,
        [1199] = 1189,
        [1200] = 1189,
        [1201] = 1189,
        [1202] = 1189,
        [1203] = 1189,
        [1204] = 1189,
        [1205] = 1189,
    };

    // Ixal quest bonus items have no node slot: once the main quest item is done, each visit to its nodes drops one.
    // ItemId -> RouteId of the quest's main item.
    private static readonly Dictionary<uint, uint> QuestBonusItems = new()
    {
        [2001389] = 243,
        [2001392] = 181,
        [2001413] = 244,
        [2001416] = 206,
        [2001425] = 170,
        [2001427] = 208,
    };

    // Flipped versions of the two tables above, so each route can just look itself up
    // instead of looping every map / bonus item. RouteId -> ItemIds, in the same order as the tables.
    private static readonly FrozenDictionary<uint, uint[]> MapIdsByRoute = Maps
        .SelectMany(m => m.RouteIds.Distinct().Select(routeId => (routeId, m.MapId)))
        .GroupBy(x => x.routeId)
        .ToFrozenDictionary(g => g.Key, g => g.Select(x => x.MapId).ToArray());

    private static readonly FrozenDictionary<uint, uint[]> QuestBonusItemsByRoute = QuestBonusItems
        .GroupBy(x => x.Value)
        .ToFrozenDictionary(g => g.Key, g => g.Select(x => x.Key).ToArray());

    private static readonly HashSet<uint> BlacklistTerritories = [901, 929];

    private static string GetExpansionName(ExpansionIds expansion) => expansion switch
    {
        ExpansionIds.ARR => "ARealmReborn",
        ExpansionIds.HW => "Heavensward",
        ExpansionIds.StB => "Stormblood",
        ExpansionIds.ShB => "Shadowbringers",
        ExpansionIds.EW => "Endwalker",
        ExpansionIds.DT => "Dawntrail",
        _ => "???",
    };

    private static bool TryResolveTerritory(uint routeId, List<uint> nodes, out uint territoryId, out string zoneName, out string placeName, out ExpansionIds expansion)
    {
        territoryId = 0;
        zoneName = "???";
        placeName = "???";
        expansion = 0;

        // 1. First node with real territory data
        foreach (var nodeId in nodes)
        {
            if (!ExcelHelper.Sheet_GatherPoint.TryGetRow(nodeId, out var node))
                continue;

            var territoryType = node.TerritoryType.Value;
            if (territoryType.RowId <= 1 || !territoryType.Map.IsValid)
                continue;

            var name = territoryType.PlaceName.Value.Name.ToString();
            if (name == string.Empty)
                continue;

            territoryId = territoryType.RowId;
            zoneName = name;
            expansion = (ExpansionIds)territoryType.ExVersion.Value.RowId;

            if (node.PlaceName.IsValid && node.PlaceName.RowId != 0)
                placeName = node.PlaceName.Value.Name.ToString();

            return true;
        }

        if (!RouteTerritoryOverrides.TryGetValue(routeId, out var overrideId))
            return false;

        var sheet = ExcelHelper.Sheet_TerritoryType;
        if (sheet == null || !sheet.TryGetRow(overrideId, out var overrideType))
            return false;

        var overrideName = overrideType.PlaceName.Value.Name.ToString();
        if (overrideName == string.Empty)
            return false;

        territoryId = overrideType.RowId;
        zoneName = overrideName;
        expansion = (ExpansionIds)overrideType.ExVersion.Value.RowId;
        return true;
    }

    /// <summary>
    /// This is a headache and a half. And I think lost about 4 hours of time trying to figure out how to actually get this to work<br></br>
    /// Creates a dictionary that contains all the route + item info that a route would need. <br></br>
    /// This is created like this because there are hidden items that aren't normally attached to the routes, <br></br>
    /// and is a pain to loop back to the routes it's done to make sure all is caught
    /// </summary>
    private static void CreateInitialDictionaries()
    {
        var sheet_gatherPoint = ExcelHelper.Sheet_GatherPoint;

        // Pre-built dictionaries here, used to find the normal items + the hidden items
        var gatheringItemPointDict = ExcelHelper.Sheet_GatherItemPoint.Flatten()
            .GroupBy(gip => gip.GatheringPoint.RowId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.RowId).ToList());

        // No PlaceName filter: some nodes (beast tribe etc.) have PlaceName == 0
        var gatheringPointDict = sheet_gatherPoint
            .GroupBy(gp => gp.GatheringPointBase.RowId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.RowId).ToList());

        // Used to make sure we don't loop through an already-processed base
        var processedBases = new HashSet<uint>();

        foreach (var gatherPoint in sheet_gatherPoint)
        {
            var gatherPointBase = gatherPoint.GatheringPointBase.Value;
            uint routeId = gatherPointBase.RowId;

            // Skip if already processed this base
            if (!processedBases.Add(routeId))
                continue;

            if (gatherPointBase.GatheringLevel == 0)
            {
                LogSkip(routeId, "GatheringLevel == 0");
                continue;
            }

            Job job = 0;
            uint level = gatherPointBase.GatheringLevel;
            List<uint> itemIds = new();
            // Mirrors itemIds, just so "is it already in there" isn't a list scan every time
            HashSet<uint> seenItems = new();
            int radius = 0;

            // Map gathering type
            uint routeType = gatherPointBase.GatheringType.Value.RowId;
            if (routeType is 0 or 1)
                job = Job.MIN;
            else if (routeType is 2 or 3)
                job = Job.BTN;
            else if (routeType is 4 or 5)
                job = Job.FSH;

            if (job is Job.FSH)
            {
                LogSkip(routeId, $"Fishing node (GatheringType {routeType})");
                continue;
            }

            if (Ignore_Routes.Contains(routeId))
            {
                LogSkip(routeId, "In Ignore_Routes");
                continue;
            }

            // Adding the base items
            for (int i = 0; i <= 7; i++)
            {
                var gatheringItemId = gatherPointBase.Item[i].RowId;
                // Base slots don't get de-duped (that's what the debug dupe check below is for)
                if (ExcelHelper.Sheet_GatheringItem.TryGetRow(gatheringItemId, out var gatherItem))
                {
                    var itemId = gatherItem.Item.RowId;
                    if (itemId != 0)
                    {
                        itemIds.Add(itemId);
                        seenItems.Add(itemId);
                    }
                }
                else if (ExcelHelper.Sheet_SpearfishingItem.TryGetRow(gatheringItemId, out var spearfishItem))
                {
                    var itemId = spearfishItem.Item.RowId;
                    if (itemId != 0)
                    {
                        itemIds.Add(itemId);
                        seenItems.Add(itemId);
                    }
                }
            }

            // Map checking (seeing if the route can contain a map)
            if (MapIdsByRoute.TryGetValue(routeId, out var mapIds))
            {
                foreach (var mapId in mapIds)
                {
                    if (seenItems.Add(mapId))
                        itemIds.Add(mapId);
                }
            }

            // THE PAIN POINT. Adding the hidden items.
            gatheringPointDict.TryGetValue(routeId, out var nodeList);
            var nodes = nodeList ?? new List<uint>();

            foreach (var gatherPointId in nodes)
            {
                if (!gatheringItemPointDict.TryGetValue(gatherPointId, out var hiddenItemIds))
                    continue;

                foreach (var gatheringItemId in hiddenItemIds)
                {
                    if (!ExcelHelper.Sheet_GatheringItem.TryGetRow(gatheringItemId, out var gatherItem))
                        continue;

                    var itemId = gatherItem.Item.RowId;
                    if (itemId != 0 && seenItems.Add(itemId))
                        itemIds.Add(itemId);
                }
            }

            if (QuestBonusItemsByRoute.TryGetValue(routeId, out var bonusIds))
            {
                foreach (var bonusId in bonusIds)
                {
                    if (seenItems.Add(bonusId))
                        itemIds.Add(bonusId);
                }
            }

            if (itemIds.Count == 0)
            {
                LogSkip(routeId, "No items found");
                continue;
            }

            // Debug: find duplicate item IDs in this route (only the base slots can double up)
            if (DebugSheetBuild && seenItems.Count != itemIds.Count)
            {
                var dupes = itemIds.GroupBy(x => x).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
                IceLogging.Verbose($"RouteID: {routeId} | Duplicate items: {string.Join(", ", dupes)}");
            }

            if (!TryResolveTerritory(routeId, nodes, out var territoryId, out var zoneName, out var placeName, out var expansion))
            {
                LogSkip(routeId, $"No usable territory info across {nodes.Count} node(s) and no override");
                continue;
            }

            string expansionName = GetExpansionName(expansion);

            MapInfo mapInfo = new();
            if (ExcelHelper.Sheet_ExportedGatherPoints.TryGetRow(routeId, out var exportSheet))
            {
                mapInfo = new MapInfo
                {
                    X = exportSheet.X,
                    Y = exportSheet.Y,
                    Radius = exportSheet.Radius,
                    TerritoryId = territoryId,
                };
            }

            // THESE ONLY APPLY TO DIADEM
            // Becuase there were 2 earlier versions of the zone that aren't accessable anymore
            // And... they still exist? For some reason
            if (BlacklistTerritories.Contains(mapInfo.TerritoryId))
                continue;

            if (Sheet_RouteInfo.ContainsKey(routeId))
            {
                LogSkip(routeId, "Already in Sheet_RouteInfo");
                continue;
            }

            Sheet_RouteInfo.Add(routeId, new GatherPointEntry()
            {
                Job = job,
                NodeType = routeType,
                Level = level,
                TerritoryId = territoryId,
                ZoneName = zoneName,
                PlaceName = placeName,
                NodeIds = new SortedSet<uint>(nodes),
                ItemIds = itemIds,
                Radius = radius,
                ExpId = expansion,
                ExpansionName = expansionName,
                Map = mapInfo,
            });
        }
    }
    private static void UpdateTimes()
    {
        foreach (var route in Sheet_RouteInfo)
        {
            var windows = new List<EorzeaTimeWindow>();

            foreach (var nodeId in route.Value.NodeIds)
                windows.AddRange(GetTimeWindows(nodeId));

            route.Value.TimedInfo = MergeWindows(windows);
        }
    }
    private static List<EorzeaTimeWindow> GetTimeWindows(uint nodeId)
    {
        var timeInfo = new List<EorzeaTimeWindow>();

        if (!ExcelHelper.Sheet_GatherPointTransient.TryGetRow(nodeId, out var timedInfo))
            return timeInfo;

        var start = timedInfo.EphemeralStartTime;
        var end = timedInfo.EphemeralEndTime;

        // Ephemeral nodes: single window. 65535 is the "not set" sentinel.
        var hasEphemeral = start != 65535 && end != 65535 && start != end && start <= 2400 && end <= 2400;
        if (hasEphemeral)
        {
            timeInfo.Add(new() { Start = start, End = end });
            return timeInfo;
        }

        // Rare pop nodes: up to 3 windows
        if (timedInfo.GatheringRarePopTimeTable.RowId == 0)
            return timeInfo;

        var rareTime = timedInfo.GatheringRarePopTimeTable.Value;
        foreach (var (duration, startTime) in rareTime.Duration.Zip(rareTime.StartTime))
        {
            if (duration == 0)
                continue;

            // 160 is a data quirk that GatherBuddy treats as a 2 hour window.
            var actualDuration = duration == 160 ? 200 : duration;

            timeInfo.Add(new()
            {
                Start = startTime,
                End = (startTime + actualDuration) % 2400,
            });
        }

        return timeInfo;
    }
    private static List<EorzeaTimeWindow> MergeWindows(List<EorzeaTimeWindow> windows)
    {
        if (windows.Count <= 1)
            return windows;

        // One flag per Eorzea hour. Wraparound windows (e.g. 22 -> 02) fill naturally.
        var up = new bool[24];
        foreach (var window in windows)
        {
            for (var hour = window.Start / 100; hour != window.End / 100; hour = (hour + 1) % 24)
                up[hour] = true;
        }

        // Nothing up, or every hour up: nothing meaningful to merge.
        if (up.All(x => !x) || up.All(x => x))
            return windows;

        var merged = new List<EorzeaTimeWindow>();

        // Start on a down hour so a wrapping window isn't split in two.
        var first = Array.IndexOf(up, false);
        for (var i = 1; i <= 24; i++)
        {
            var hour = (first + i) % 24;
            if (!up[hour])
                continue;

            var start = hour;
            while (up[hour])
                hour = (hour + 1) % 24;

            merged.Add(new() { Start = start * 100, End = hour * 100 });
            i += (hour - start + 24) % 24;
        }

        return merged;
    }

    private static void UpdateItemDictionary(Dictionary<uint, GatheringItem> gatheringItems)
    {
        // Item Dictionary Info Population
        foreach (var route in Sheet_RouteInfo)
        {
            var key = route.Key;
            if (Ignore_Routes.Contains(key))
            {
                IceLogging.Verbose($"Skipping Route: {key}", "Item Dictionary Update");
                continue;
            }
            else
            {
                // IceLogging.Verbose($"Checking Items for route: {key}", "Item Dictionary Update");
            }

            var routeInfo = route.Value;
            foreach (var item in routeInfo.ItemIds)
            {
                if (Sheet_ItemInfo.TryGetValue(item, out var itemInfo))
                {
                    if (!itemInfo.RouteInfo.Contains(key))
                        itemInfo.RouteInfo.Add(key);

                    if (!itemInfo.NodeTypes.Contains(routeInfo.NodeType))
                        itemInfo.NodeTypes.Add(routeInfo.NodeType);

                    continue;
                }

                uint iconId;
                string name;
                bool collectable = false;
                bool isMap = false;
                if (ExcelHelper.Sheet_Item.TryGetRow(item, out var itemSheet))
                {
                    iconId = itemSheet.Icon;
                    name = itemSheet.Name.ToString();
                    collectable = itemSheet.IsCollectable;
                    isMap = itemSheet.FilterGroup == 18;
                }
                else if (ExcelHelper.Sheet_EventItem.TryGetRow(item, out var eventItem))
                {
                    iconId = eventItem.Icon;
                    name = eventItem.Name.ToString();
                }
                else
                    continue;

                var icon = Svc.Texture.GetFromGameIcon((int)iconId);

                // Not found = default row, same as the old FirstOrDefault
                gatheringItems.TryGetValue(item, out var gatheringSheet);

                // Maps are added to the route by item id (see Maps), not through the hidden-item rows,
                // so they never get flagged by the sheet. They're always hidden.
                bool isHidden = gatheringSheet.IsHidden || MapsById.ContainsKey(item);
                var gatheringRow = gatheringSheet.RowId;
                var requiredQuest = gatheringSheet.Unknown0; // RequiredQuest tab in the exdschems, offset is 0x00;
                var requiredItem = route.Value.RequiredItem;

                Sheet_ItemInfo[item] = new()
                {
                    Icon = icon,
                    Name = name,
                    IconId = iconId,
                    RouteInfo = new() { key },
                    NodeTypes = new() { routeInfo.NodeType },
                    IsHidden = isHidden,
                    IsCollectable = collectable,
                    IsMap = isMap || MapsById.ContainsKey(item),
                    GatheringRow = (ushort)gatheringRow,
                    RequiredQuest = requiredQuest,
                    ItemRequired = requiredItem,
                    // Level = itemLevel,
                    // Star = stars,
                };
            }
        }
    }
    private static void UpdateItemLevel(Dictionary<uint, GatheringItem> gatheringItems)
    {
        // Updating all the item info to have the stars / levels assigned to them
        foreach (var item in Sheet_ItemInfo)
        {
            if (gatheringItems.TryGetValue(item.Key, out var gatherItem) && gatherItem.RowId != 0)
            {
                var levelSheet = gatherItem.GatheringItemLevel.Value;
                var itemLevel = (int)levelSheet.GatheringItemLevel;
                var stars = (int)levelSheet.Stars;

                item.Value.Level = itemLevel;
                item.Value.Star = stars;
            }
        }
    }
    private static void UpdateJobIcons()
    {
        // Updating Icon Dictionary here for quick usage
        foreach (var jobIcon in Job_IconIds)
        {
            if (Svc.Texture.TryGetFromGameIcon(jobIcon.Value.IconId, out var texture))
                Sheet_JobInfo.TryAdd(jobIcon.Key, texture);
        }
    }
    private static void UpdateExpansionIcon()
    {
        foreach (var expac in ExcelHelper.Sheet_Expansion)
        {
            var id = expac.RowId switch
            {
                0 => ExpansionIds.ARR,
                1 => ExpansionIds.HW,
                2 => ExpansionIds.StB,
                3 => ExpansionIds.ShB,
                4 => ExpansionIds.EW,
                5 => ExpansionIds.DT,
                _ => ExpansionIds.Unk,
            };
            var name = expac.Name.ToString();
            var iconId = expac.Icon;

            Sheet_Expansion[id] = new()
            {
                Name = name,
                IconId = iconId
            };
        }
    }
    private static void UpdateGatheringTypes()
    {
        var sheet = ExcelHelper.Sheet_GatheringType;
        foreach (var row in sheet)
        {
            Icons_AssignmentType.Add(row.RowId, new()
            {
                IconId = (uint)row.IconMain,
                Name = row.Name.ToString()
            });
        }
    }
    private static void UpdateFolklore()
    {
        foreach (var route in Sheet_RouteInfo)
        {
            foreach (var nodeId in route.Value.NodeIds)
            {
                if (ExcelHelper.Sheet_GatherPoint.TryGetRow(nodeId, out var gatherpoint))
                {
                    if (gatherpoint.GatheringSubCategory.IsValid)
                    {
                        var gathersubCategory = gatherpoint.GatheringSubCategory;
                        if (gathersubCategory.Value.RowId != 0)
                        {
                            // IceLogging.Verbose($"RouteId: {route.Key} is valid for folklore");

                            var item = ExcelHelper.Sheet_Item.GetRow(gathersubCategory.Value.Item.RowId);
                            if (item.RowId != 0)
                            {
                                FolkloreEntry itemInfo = new()
                                {
                                    SheetInfo = item,
                                    ItemId = item.RowId,
                                    Name = item.Name.ToString(),
                                    Icon = Svc.Texture.GetFromGameIcon((int)item.Icon),
                                    IconId = item.Icon
                                };
                                route.Value.Folklore = itemInfo;
                                break;
                            }
                        }
                    }
                }
            }
        }
    }

    private static void UpdateRequiredItem()
    {
        foreach (var route in Sheet_RouteInfo)
        {
            uint requiredItem = 0;

            foreach (var nodeId in route.Value.NodeIds)
            {
                if (ExcelHelper.Sheet_GatherPoint.TryGetRow(nodeId, out var gatherPoint))
                {
                    if (gatherPoint.GatheringPointBonus[0].Value.Condition.RowId == 20)
                    {
                        requiredItem = gatherPoint.GatheringPointBonus[0].Value.ConditionValue;
                        IceLogging.Verbose($"Route: {route.Key} has a required Item! {requiredItem}");

                        route.Value.RequiredItem = requiredItem;
                    }
                }
            }

            foreach (var item in route.Value.ItemIds)
            {
                if (Sheet_ItemInfo.TryGetValue(item, out var itemInfo))
                {
                    if (itemInfo.RouteInfo.Count == 1 && requiredItem != 0)
                    {
                        itemInfo.ItemRequired = requiredItem;
                    }
                }
            }
        }
    }

    // Items that have permanent uptime for routes
    // These are ones that I don't *-want-* to be included in a timed list, but still have valid ids
    // AKA. Just crystals/shards [but still allowing clusers]
    private static readonly HashSet<uint> TimedSlotIgnoreList = [2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13];

    private static void UpdateItemTimeSlots(Dictionary<uint, List<uint>> itemRoutes)
    {
        foreach (var item in Sheet_ItemInfo)
        {
            if (TimedSlotIgnoreList.Contains(item.Key))
                continue;

            if (!itemRoutes.TryGetValue(item.Key, out var validRoutes))
                continue;

            item.Value.TimedSlots = UptimeHelper.GetWindows(validRoutes);
        }
    }
    private enum TimeSource
    {
        None,
        Ephemeral,
        RarePop,
    }
    private static TimeSource GetTimeSource(uint nodeId)
    {
        if (!ExcelHelper.Sheet_GatherPointTransient.TryGetRow(nodeId, out var timedInfo))
            return TimeSource.None;

        var start = timedInfo.EphemeralStartTime;
        var end = timedInfo.EphemeralEndTime;

        // Must match the check in GetTimeWindows()
        var hasEphemeral = start != 65535 && end != 65535 && start != end && start <= 2400 && end <= 2400;
        if (hasEphemeral)
            return TimeSource.Ephemeral;

        if (timedInfo.GatheringRarePopTimeTable.RowId != 0)
            return TimeSource.RarePop;

        return TimeSource.None;
    }
    private static void UpdateNodeKinds()
    {
        foreach (var route in Sheet_RouteInfo)
        {
            var source = TimeSource.None;

            foreach (var nodeId in route.Value.NodeIds)
            {
                source = GetTimeSource(nodeId);
                if (source != TimeSource.None)
                    break;
            }

            if (source == TimeSource.None)
            {
                route.Value.Kind = GatherNodeKind.Regular;
                continue;
            }

            if (source == TimeSource.Ephemeral)
            {
                route.Value.Kind = GatherNodeKind.Ephemeral;
                continue;
            }

            route.Value.Kind = route.Value.Folklore.ItemId != 0
                ? GatherNodeKind.Legendary
                : GatherNodeKind.Unspoiled;
        }
    }
    private static void IncludeReducables()
    {
        bool TryCreateItemInfo(uint itemId, out ItemEntry itemInfo)
        {
            itemInfo = null;
            if (!ExcelHelper.Sheet_Item.TryGetRow(itemId, out var itemSheet))
                return false;

            itemInfo = new ItemEntry
            {
                Icon = Svc.Texture.GetFromGameIcon((int)itemSheet.Icon),
                IconId = itemSheet.Icon,
                Name = itemSheet.Name.ToString(),
            };
            return true;
        }

        foreach (var reduce in ReducableItems)
        {
            if (reduce.ResultItems.Count == 0)
                continue;

            var primaryResultId = reduce.ResultItems[0].ItemId;

            // Only sources that actually made it into the dictionary
            // (i.e. they have a non-ignored route)
            var sources = new List<ItemEntry>();
            foreach (var sourceId in reduce.AllItemIds())
            {
                if (!Sheet_ItemInfo.TryGetValue(sourceId, out var sourceInfo))
                    continue;

                sourceInfo.ReducesIntoItemId = primaryResultId;
                sources.Add(sourceInfo);
            }

            // Nothing gatherable feeds this result, so don't add an orphan entry
            if (sources.Count == 0)
                continue;

            // include side results crystal and clusters when the user has opted in. 
            var resultIds = reduce.ResultItems
                .Select(x => x.ItemId)
                .Where(id => id == primaryResultId || (C.Reduce_IncludeCrystals && Utils.IsCrystal(id)))
                .Distinct();

            foreach (var resultId in resultIds)
                LinkReduceResult(reduce, resultId, sources, resultId == primaryResultId);
        }
        return;

        void LinkReduceResult(ReduceInfo reduce, uint resultId, List<ItemEntry> sources, bool isPrimaryResult)
        {
            if (!Sheet_ItemInfo.TryGetValue(resultId, out var resultInfo))
            {
                if (!TryCreateItemInfo(resultId, out resultInfo))
                    return;

                Sheet_ItemInfo[resultId] = resultInfo;
            }

            if (resultInfo.Expansion == ExpansionIds.Unk)
                resultInfo.Expansion = reduce.Expansion;

            // cluster and crystal side results may be gathered on their own so don't flag here.
            if (isPrimaryResult)
            {
                var firstSource = sources[0];
                if (resultInfo.Level <= 1)
                    resultInfo.Level = firstSource.Level;

                if (resultInfo.Star == 0)
                    resultInfo.Star = firstSource.Star;

                if (resultInfo.ItemRequired == 0)
                    resultInfo.ItemRequired = firstSource.ItemRequired;
            }

            foreach (var sourceId in reduce.AllItemIds())
            {
                if (!resultInfo.ReducedFromItemIds.Contains(sourceId))
                    resultInfo.ReducedFromItemIds.Add(sourceId);
            }

            foreach (var source in sources)
            {
                foreach (var routeId in source.RouteInfo)
                {
                    // only when can be reduced
                    if (!isPrimaryResult && (!Sheet_RouteInfo.TryGetValue(routeId, out var srcRoute) || srcRoute.Kind == GatherNodeKind.Regular))
                        continue;

                    if (!resultInfo.RouteInfo.Contains(routeId))
                        resultInfo.RouteInfo.Add(routeId);
                }

                foreach (var nodeType in source.NodeTypes)
                {
                    if (!resultInfo.NodeTypes.Contains(nodeType))
                        resultInfo.NodeTypes.Add(nodeType);
                }

                // Merges by window, so shared windows combine their route IDs
                foreach (var slot in source.TimedSlots)
                    UptimeHelper.Add(resultInfo.TimedSlots, slot);
            }
        }
    }
    private static void UpdateItemExpansions(Dictionary<uint, List<uint>> itemRoutes)
    {
        // Updating this to assign each item an expansion when it first appeared
        foreach (var item in Sheet_ItemInfo)
        {
            // First route in Sheet_RouteInfo order that has the item
            if (!itemRoutes.TryGetValue(item.Key, out var routes))
                continue;

            item.Value.Expansion = Sheet_RouteInfo[routes[0]].ExpId;
        }
    }

    // Config stuff
    private static void Update_NodeConfig()
    {
        foreach (var item in Sheet_ItemInfo)
        {
            if (!C.ItemRoutes.TryGetValue(item.Key, out var config))
            {
                config = new RouteSelection();
                C.ItemRoutes.Add(item.Key, config);
            }

            var normalRoutes = item.Value.NormalRoutes;
            var timedRoutes = item.Value.TimedRoutes;

            // removed routes where they are no longer valid
            config.EnabledRoutes.RemoveWhere(r => !normalRoutes.Contains(r) && !timedRoutes.Contains(r));

            if (normalRoutes.Count != 0)
            {
                // Single-select: only seed if nothing is set yet.
                if (config.EnabledRoutes.Count == 0)
                    config.EnabledRoutes.Add(normalRoutes[0]);
            }
            else if (timedRoutes.Count != 0)
            {
                // Multi-select: default every timed route to enabled.
                foreach (var timedRoute in timedRoutes)
                    config.EnabledRoutes.Add(timedRoute);
            }
        }
        C.SaveDebounced();
    }
}
