using ECommons.ExcelServices;
using GatherChill.Enums;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace GatherChill.GatheringInfo
{
    public class GatheringRoute
    {
        /// <summary>
        /// Custom (hand made) routes start here, well above any game gathering point id, so the two can never collide
        /// </summary>
        public const uint CustomRouteIdStart = 99000;

        /// <summary>
        /// Route/KeyId 
        /// </summary>
        public uint RouteId { get; set; }
        /// <summary>
        /// Display name for custom routes (e.g. "MIN: Lightning chain"). Game routes leave this empty, and it isn't written for them.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Name { get; set; }
        /// <summary>
        /// True for routes made with "New Custom Route" (RouteId 99000+). These have no game sheet data behind them.
        /// </summary>
        [JsonIgnore]
        public bool IsCustom => RouteId >= CustomRouteIdStart;
        /// <summary>
        /// TerritoryID associated with the route
        /// </summary>
        public uint TerritoryId { get; set; }
        /// <summary>
        /// Zone/Territory Name. Stored in english but, just so i know what this gathering route belongs to
        /// </summary>
        public string ZoneName { get; set; }
        /// <summary>
        /// Location of the gathering zone/internal name
        /// </summary>
        public string PlaceName { get; set; }
        /// <summary>
        /// Expansion the route belongs to<br></br>
        /// This is to make sure that it just gets sorted into the right folder<br></br>
        /// 0 = ARR, 1 = HW, 2 = Stb, 3 = ShB, 4 = EW, 5 = DT
        /// </summary>
        public ExpansionIds ExpansionId { get; set; } = ExpansionIds.Unk;
        /// <summary>
        /// JobIds tied to that gathering point
        /// 16 = MIN, 17 = BTN, 18 = FSH
        /// </summary>
        public Job GatheringJobId { get; set; }
        /// <summary>
        /// Lv. Requirement to interact/see the node
        /// </summary>
        public int LevelRequirement { get; set; }
        /// <summary>
        /// Ordered list of the nodeIds this route visits.<br></br>
        /// The actual node data lives in the territory file (see TerritoryNodes)
        /// </summary>
        public List<uint> NodeIds { get; set; } = new();
        public bool RequiresFlying { get; set; } = false;
        public int GroupCount { get; set; } = 3;
        /// <summary>
        /// Which group each node is in, for this route only (nodeId -> group).<br></br>
        /// Nodes missing here fall back to the node file's GroupId (the old shared value), so older routes behave the same.<br></br>
        /// Use GatheringRouteLoader.GetGroup / SetGroup rather than reading this directly.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<uint, int>? NodeGroups { get; set; }
        public string Author { get; set; }
        public string LastUpdated { get; set; }
        public bool TimedNode { get; set; } = false;
        public uint AetheryteId { get; set; } = 0;
    }

    /// <summary>
    /// One file per territory. Shared by every route in that zone.
    /// </summary>
    public class TerritoryNodes
    {
        public uint TerritoryId { get; set; }
        /// <summary>
        /// Just so the file is readable by humans
        /// </summary>
        public string ZoneName { get; set; } = string.Empty;
        /// <summary>
        /// Only used to pick the folder when saving
        /// </summary>
        public ExpansionIds ExpansionId { get; set; } = ExpansionIds.Unk;
        public List<GatheringNode> Nodes { get; set; } = new();

        private Dictionary<uint, GatheringNode>? _index;

        [JsonIgnore]
        public Dictionary<uint, GatheringNode> Index => _index ??= BuildIndex();

        private Dictionary<uint, GatheringNode> BuildIndex()
        {
            var index = new Dictionary<uint, GatheringNode>();
            foreach (var node in Nodes)
                index.TryAdd(node.NodeId, node); // first one wins if a file has duplicates
            return index;
        }

        public GatheringNode GetOrAdd(uint nodeId, out bool created)
        {
            if (Index.TryGetValue(nodeId, out var existing))
            {
                created = false;
                return existing;
            }

            var node = new GatheringNode { NodeId = nodeId };
            Nodes.Add(node);
            Index[nodeId] = node;
            created = true;
            return node;
        }
    }

    public class GatheringNode
    {
        /// <summary>
        /// Legacy: groups now live on each route (GatheringRoute.NodeGroups). Only read as the fallback for routes saved before that.
        /// </summary>
        public int GroupId { get; set; } = 0;
        public uint NodeId { get; set; }
        public List<NodeLocation> Locations { get; set; } = new();
        // There are some nodes that just... exist in the object scanner but don't ACTUALLY exist.
        // So using this to add as a blacklist -> Ignore re-adding
        public List<NodeLocation> BlacklistNode { get; set; } = new();
    }

    public class NodeLocation
    {
        public Vector3 Position { get; set; }
        public bool RequiresFlying { get; set; } = false;
        public FanInfo Flight_FanInfo { get; set; } = new();
        public FanInfo Gathering_FanInfo { get; set; } = new();
        // Bool to choose whether we're doing fan position finder
        public bool UseSpecificWalkingSpots { get; set; } = false;
        public List<Vector3> WalkablePositions { get; set; } = new();
    }

    public class FanInfo
    {
        public float Fan_StartAngle { get; set; } = 0.0f;
        public float Fan_EndAngle { get; set; } = 0.0f;
        public float Fan_DistanceMin { get; set; } = 1.0f;
        public float Fan_DistanceMax { get; set; } = 3.0f;
        public float Fan_Height { get; set; } = 0.0f;
    }
}