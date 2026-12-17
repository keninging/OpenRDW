using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

public enum TourRouteSource
{
    GeometryRoadNetwork = 0,
    NavMesh = 1
}

public sealed class TourMap : MonoBehaviour
{
    [Serializable]
    public sealed class Poi
    {
        public string id;
        public string displayName;
        public string description;
        public string[] tags;
        public Transform anchor;
        public bool required;
        public bool deferred;
    }

    [Serializable]
    public sealed class RoadNode
    {
        public string id;
        public Transform anchor;
    }

    [Serializable]
    public sealed class Connection
    {
        public string from;
        public string to;
        public Transform[] corners;
        public bool bidirectional;
    }

    private sealed class Edge
    {
        public string From;
        public string To;
        public Vector2[] Points;
        public double Length;
    }

    private sealed class Route
    {
        public IReadOnlyList<Vector2> Points;
        public double Length;
    }

    [SerializeField] private Transform entrance;
    [SerializeField] private string firstPoiId = "AI_01";
    [SerializeField] private Poi[] exhibits;
    [SerializeField] private RoadNode[] roadNodes;
    [SerializeField] private Connection[] connections;
    [Header("Route Source")]
    [Tooltip("Geometry keeps the authored road network. NavMesh uses the active baked NavMesh.")]
    [SerializeField] private TourRouteSource routeSource = TourRouteSource.GeometryRoadNetwork;
    [Header("NavMesh Path Settings")]
    [Tooltip("Must match the Agent Type ID used by the scene's NavMeshSurface.")]
    [SerializeField] private int navMeshAgentTypeId = 0;
    [Tooltip("Areas allowed for route queries.")]
    [SerializeField] private int navMeshAreaMask = NavMesh.AllAreas;
    [Tooltip("Maximum distance from an entrance or POI anchor to the NavMesh.")]
    [SerializeField, Min(0.05f)] private float navMeshSampleDistance = 0.5f;

    public const string EntranceId = "START";
    public string FirstPoiId => firstPoiId ?? string.Empty;
    public TourRouteSource RouteSource => routeSource;
    public Vector2 EntrancePosition => Utilities.FlattenedPos2D(entrance.position);
    internal Vector2 EntranceForward => Utilities.FlattenedDir2D(entrance.forward);

    private readonly Dictionary<string, Poi> pois = new Dictionary<string, Poi>(StringComparer.Ordinal);
    private readonly Dictionary<(string, string), Route> routes = new Dictionary<(string, string), Route>();

    public bool TryLoad(out string error)
    {
        pois.Clear();
        routes.Clear();
        if (entrance == null || exhibits == null)
        {
            error = "Tour map requires an entrance and POIs.";
            return false;
        }

        if (routeSource == TourRouteSource.NavMesh)
            return TryLoadNavMesh(out error);

        if (routeSource != TourRouteSource.GeometryRoadNetwork)
        {
            error = "Tour map has an unsupported route source.";
            return false;
        }

        if (connections == null)
        {
            error = "Geometry route planning requires connections.";
            return false;
        }

        var positions = new SortedDictionary<string, Vector2>(StringComparer.Ordinal);
        var registeredIds = new HashSet<string>(StringComparer.Ordinal);
        var activeExhibits = new List<Poi>();
        if (!Register(EntranceId, entrance))
        {
            error = "Invalid tour node: START.";
            return false;
        }

        foreach (var poi in exhibits)
        {
            if (poi == null || !Register(poi.id, poi.anchor))
            {
                error = $"Invalid or duplicate exhibit '{poi?.id}'. Check its ID and anchor.";
                return false;
            }

            if (poi.deferred)
                positions.Remove(poi.id);
            else
                activeExhibits.Add(poi);
        }

        foreach (var node in roadNodes ?? Array.Empty<RoadNode>())
        {
            if (node == null || !Register(node.id, node.anchor))
            {
                error = $"Invalid or duplicate road node '{node?.id}'. Check its ID and anchor.";
                return false;
            }
        }

        if (activeExhibits.Count == 0)
        {
            error = "Tour map has no enabled exhibits.";
            return false;
        }

        if (FirstPoiId.Length > 0 && !activeExhibits.Exists(poi => poi.id == FirstPoiId && poi.required))
        {
            error = $"The fixed first POI '{FirstPoiId}' must be an enabled required exhibit.";
            return false;
        }

        var graph = new Dictionary<string, List<Edge>>(StringComparer.Ordinal);
        foreach (var id in positions.Keys)
            graph.Add(id, new List<Edge>());

        foreach (var connection in connections)
        {
            if (!TryAddConnection(connection, positions, graph, out error))
                return false;
        }

        var entry = FindShortestPaths(EntranceId, positions.Keys, graph);
        foreach (var id in positions.Keys)
        {
            if (id != EntranceId && !entry.ContainsKey(id))
            {
                error = $"No route from {EntranceId} to tour node '{id}'.";
                return false;
            }
        }

        CacheRoutes(EntranceId, entry, activeExhibits);
        foreach (var poi in activeExhibits)
        {
            pois.Add(poi.id, poi);
            CacheRoutes(poi.id, FindShortestPaths(poi.id, positions.Keys, graph), activeExhibits);
        }

        error = null;
        return true;

        bool Register(string id, Transform anchor)
        {
            if (string.IsNullOrWhiteSpace(id) || !TryReadPoint(anchor, out var point) || !registeredIds.Add(id))
                return false;

            positions.Add(id, point);
            return true;
        }
    }

    public bool TryGetPoi(string id, out Poi poi)
    {
        poi = null;
        return !string.IsNullOrEmpty(id) && pois.TryGetValue(id, out poi);
    }

    public bool TryGetRoute(string from, string to, out IReadOnlyList<Vector2> waypoints)
    {
        routes.TryGetValue((from, to), out var route);
        waypoints = route?.Points;
        return waypoints != null;
    }

    internal double CachedRouteLength(string from, string to) => routes[(from, to)].Length;

    public float GetRouteLength(string from, IReadOnlyList<Vector2> waypoints)
    {
        var last = from == EntranceId ? EntrancePosition : Utilities.FlattenedPos2D(pois[from].anchor.position);
        double length = 0;
        foreach (var point in waypoints)
        {
            length += Vector2.Distance(last, point);
            last = point;
        }

        return (float)length;
    }

    public TourPlanRequest CreateRequest(string intent, int budgetSeconds, float speed,
        ISet<string> includedIds = null)
    {
        var descriptors = new List<TourPoiDescriptor>(pois.Count);
        var required = new List<string>();
        var routeDescriptors = new List<TourRouteDescriptor>(routes.Count);
        foreach (var poi in exhibits)
        {
            if (!pois.ContainsKey(poi.id) || (includedIds != null && !includedIds.Contains(poi.id)))
                continue;

            AddRoute(EntranceId, poi.id);
            var neighbors = new List<string>();
            foreach (var other in exhibits)
            {
                if ((includedIds == null || includedIds.Contains(other.id)) && AddRoute(poi.id, other.id))
                    neighbors.Add(other.id);
            }

            descriptors.Add(new TourPoiDescriptor
            {
                id = poi.id,
                name = poi.displayName,
                description = poi.description,
                tags = poi.tags ?? Array.Empty<string>(),
                connectedPoiIds = neighbors.ToArray()
            });

            if (poi.required)
                required.Add(poi.id);
        }

        return new TourPlanRequest
        {
            intent = intent,
            timeBudgetSeconds = budgetSeconds,
            firstPoiId = FirstPoiId,
            requiredPoiIds = required.ToArray(),
            pois = descriptors.ToArray(),
            routes = routeDescriptors.ToArray()
        };

        bool AddRoute(string from, string to)
        {
            if (!routes.TryGetValue((from, to), out var route))
                return false;

            routeDescriptors.Add(new TourRouteDescriptor
            {
                from = from, to = to, estimatedSeconds = (float)(route.Length / speed)
            });
            return true;
        }
    }

    private static bool TryAddConnection(Connection connection, SortedDictionary<string, Vector2> positions,
        Dictionary<string, List<Edge>> graph, out string error)
    {
        string from = connection?.from;
        string to = connection?.to;
        string label = $"Tour connection '{from}' → '{to}'";
        if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to) || from == to ||
            !positions.TryGetValue(from, out var origin) || !positions.TryGetValue(to, out var target))
        {
            error = label + " has invalid endpoints.";
            return false;
        }

        if (graph[from].Exists(edge => edge.To == to) ||
            (connection.bidirectional && graph[to].Exists(edge => edge.To == from)))
        {
            error = label + " duplicates a directed connection.";
            return false;
        }

        var points = new List<Vector2> { origin };
        foreach (var corner in connection.corners ?? Array.Empty<Transform>())
        {
            if (!TryReadPoint(corner, out var point))
            {
                error = label + " has an invalid corner.";
                return false;
            }
            points.Add(point);
        }
        points.Add(target);

        double length = 0;
        for (int i = 1; i < points.Count; i++)
        {
            float distance = Vector2.Distance(points[i - 1], points[i]);
            if (distance <= 0.0001f || !IsFinite(distance))
            {
                error = label + " has a zero-length or invalid waypoint step.";
                return false;
            }
            length += distance;
        }

        graph[from].Add(MakeEdge(from, to));
        if (connection.bidirectional)
        {
            points.Reverse();
            graph[to].Add(MakeEdge(to, from));
        }

        error = null;
        return true;

        Edge MakeEdge(string start, string end) => new Edge
        {
            From = start, To = end, Points = points.GetRange(1, points.Count - 1).ToArray(), Length = length
        };
    }

    private static Dictionary<string, Edge> FindShortestPaths(string from, IEnumerable<string> sortedIds,
        Dictionary<string, List<Edge>> graph)
    {
        var distances = new Dictionary<string, double>(StringComparer.Ordinal) { [from] = 0 };
        var previous = new Dictionary<string, Edge>(StringComparer.Ordinal);
        var settled = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < graph.Count; i++)
        {
            string closest = null;
            double best = double.PositiveInfinity;
            // Ordinal node order breaks ties independently of inspector connection order.
            foreach (var id in sortedIds)
            {
                if (!settled.Contains(id) && distances.TryGetValue(id, out var distance) && distance < best)
                {
                    closest = id;
                    best = distance;
                }
            }

            if (closest == null)
                break;

            settled.Add(closest);
            foreach (var edge in graph[closest])
            {
                double total = best + edge.Length;
                if (!distances.TryGetValue(edge.To, out var known) || total < known)
                {
                    distances[edge.To] = total;
                    previous[edge.To] = edge;
                }
            }
        }
        return previous;
    }

    private void CacheRoutes(string from, Dictionary<string, Edge> previous, List<Poi> targets)
    {
        foreach (var poi in targets)
        {
            if (!previous.TryGetValue(poi.id, out var edge))
                continue;

            var legs = new Stack<Edge>();
            double length = 0;
            do
            {
                legs.Push(edge);
                length += edge.Length;
            } while (previous.TryGetValue(edge.From, out edge));

            var points = new List<Vector2>();
            foreach (var leg in legs)
                points.AddRange(leg.Points);
            routes.Add((from, poi.id), new Route { Points = points.AsReadOnly(), Length = length });
        }
    }

    private bool TryLoadNavMesh(out string error)
    {
        var activeExhibits = new List<Poi>();
        var registeredIds = new HashSet<string>(StringComparer.Ordinal) { EntranceId };
        foreach (var poi in exhibits)
        {
            if (poi == null || string.IsNullOrWhiteSpace(poi.id) || poi.id == EntranceId || poi.anchor == null ||
                !registeredIds.Add(poi.id) || !TryReadPoint(poi.anchor, out _))
            {
                error = $"Invalid or duplicate exhibit '{poi?.id}'. Check its ID and anchor.";
                return false;
            }

            if (!poi.deferred)
                activeExhibits.Add(poi);
        }

        if (!TryReadPoint(entrance, out _))
        {
            error = "Invalid tour node: START.";
            return false;
        }

        if (activeExhibits.Count == 0)
        {
            error = "Tour map has no enabled exhibits.";
            return false;
        }

        if (FirstPoiId.Length > 0 && !activeExhibits.Exists(poi => poi.id == FirstPoiId && poi.required))
        {
            error = $"The fixed first POI '{FirstPoiId}' must be an enabled required exhibit.";
            return false;
        }

        if (navMeshAreaMask == 0 || !IsFinite(navMeshSampleDistance) || navMeshSampleDistance <= 0f)
        {
            error = "NavMesh requires a nonzero area mask and a positive finite sample distance.";
            return false;
        }

        var buildSettings = NavMesh.GetSettingsByID(navMeshAgentTypeId);
        if (buildSettings.agentTypeID != navMeshAgentTypeId)
        {
            error = $"NavMesh agent type ID {navMeshAgentTypeId} is not configured in Navigation settings.";
            return false;
        }

        var provider = new TourNavMeshPathProvider(navMeshAgentTypeId, navMeshAreaMask, navMeshSampleDistance);
        var loadedRoutes = new Dictionary<(string, string), Route>();
        var origins = new List<(string Id, Transform Anchor)> { (EntranceId, entrance) };
        origins.AddRange(activeExhibits.ConvertAll(poi => (poi.id, poi.anchor)));

        foreach (var origin in origins)
        {
            foreach (var target in activeExhibits)
            {
                if (origin.Id == target.id)
                    continue;

                if (!provider.TryGetPath(origin.Anchor, target.anchor, out var points, out var pathError))
                {
                    if (origin.Id == EntranceId)
                    {
                        error = $"No complete NavMesh route from {EntranceId} to '{target.id}'. {pathError}";
                        return false;
                    }

                    continue;
                }

                float length = CalculateLength(Utilities.FlattenedPos2D(origin.Anchor.position), points);
                loadedRoutes.Add((origin.Id, target.id), new Route
                {
                    Points = points,
                    Length = length
                });
            }
        }

        foreach (var poi in activeExhibits)
            pois.Add(poi.id, poi);
        foreach (var route in loadedRoutes)
            routes.Add(route.Key, route.Value);

        error = null;
        return true;
    }

    private static float CalculateLength(Vector2 start, IReadOnlyList<Vector2> waypoints)
    {
        double length = 0d;
        foreach (var waypoint in waypoints)
        {
            length += Vector2.Distance(start, waypoint);
            start = waypoint;
        }

        return (float)length;
    }

    private static bool TryReadPoint(Transform anchor, out Vector2 point)
    {
        point = anchor == null ? default : Utilities.FlattenedPos2D(anchor.position);
        return anchor != null && IsFinite(point.x) && IsFinite(point.y);
    }

    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
