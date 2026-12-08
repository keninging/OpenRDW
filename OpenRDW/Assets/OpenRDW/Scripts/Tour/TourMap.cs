using System;
using System.Collections.Generic;
using UnityEngine;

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
    }

    [Serializable]
    public sealed class Connection
    {
        public string from;
        public string to;
        public Transform[] corners;
        public bool bidirectional;
    }

    [SerializeField] private Transform entrance;
    [SerializeField] private string firstPoiId = "AI_01";
    [SerializeField] private Poi[] exhibits;
    [SerializeField] private Connection[] connections;

    public const string EntranceId = "START";
    public string FirstPoiId => firstPoiId;
    public Vector2 EntrancePosition => Utilities.FlattenedPos2D(entrance.position);
    internal Vector2 EntranceForward => Utilities.FlattenedDir2D(entrance.forward);

    private readonly Dictionary<string, Poi> pois = new Dictionary<string, Poi>(StringComparer.Ordinal);
    private readonly Dictionary<(string, string), IReadOnlyList<Vector2>> routes =
        new Dictionary<(string, string), IReadOnlyList<Vector2>>();

    public bool TryLoad(out string error)
    {
        pois.Clear();
        routes.Clear();
        if (entrance == null || exhibits == null || exhibits.Length == 0 || connections == null)
        {
            error = "Tour map requires an entrance, POIs and connections.";
            return false;
        }

        foreach (var poi in exhibits)
        {
            if (poi == null || string.IsNullOrWhiteSpace(poi.id) || poi.id == EntranceId ||
                poi.anchor == null || pois.ContainsKey(poi.id))
            {
                error = "Every exhibit requires a unique POI ID and an anchor.";
                return false;
            }

            pois.Add(poi.id, poi);
        }

        if (string.IsNullOrEmpty(firstPoiId) || !pois.TryGetValue(firstPoiId, out var first) || !first.required)
        {
            error = "The first POI must be a required exhibit.";
            return false;
        }

        foreach (var connection in connections)
        {
            if (connection == null || string.IsNullOrEmpty(connection.from) || string.IsNullOrEmpty(connection.to) ||
                connection.from == connection.to || (connection.from != EntranceId && !pois.ContainsKey(connection.from)) ||
                !pois.ContainsKey(connection.to) || (connection.from == EntranceId && connection.bidirectional))
            {
                error = "A tour connection has invalid endpoints.";
                return false;
            }

            var corners = new List<Vector2>();
            if (connection.corners != null)
            {
                foreach (var corner in connection.corners)
                {
                    if (corner == null)
                    {
                        error = "A tour connection has a missing corner.";
                        return false;
                    }

                    corners.Add(Utilities.FlattenedPos2D(corner.position));
                }
            }

            if (!TryAddRoute(connection.from, connection.to, corners))
            {
                error = "A tour connection is duplicated or has coincident waypoints.";
                return false;
            }

            corners.Reverse();
            if (connection.bidirectional && !TryAddRoute(connection.to, connection.from, corners))
            {
                error = "A reverse tour connection is duplicated or has coincident waypoints.";
                return false;
            }
        }

        if (!routes.ContainsKey((EntranceId, firstPoiId)))
        {
            error = "The entrance has no route to the first POI.";
            return false;
        }

        error = null;
        return true;
    }

    public bool TryGetPoi(string id, out Poi poi)
    {
        poi = null;
        return !string.IsNullOrEmpty(id) && pois.TryGetValue(id, out poi);
    }

    public bool TryGetRoute(string from, string to, out IReadOnlyList<Vector2> waypoints)
    {
        return routes.TryGetValue((from, to), out waypoints);
    }

    public float GetRouteLength(string from, IReadOnlyList<Vector2> waypoints)
    {
        var last = from == EntranceId ? EntrancePosition : Utilities.FlattenedPos2D(pois[from].anchor.position);
        float length = 0;
        foreach (var point in waypoints)
        {
            length += Vector2.Distance(last, point);
            last = point;
        }

        return length;
    }

    public TourPlanRequest CreateRequest(string intent, int budgetSeconds, float speed)
    {
        var descriptors = new List<TourPoiDescriptor>(exhibits.Length);
        var required = new List<string>();
        foreach (var poi in exhibits)
        {
            var neighbors = new List<string>();
            foreach (var other in exhibits)
            {
                if (routes.ContainsKey((poi.id, other.id)))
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

        var routeDescriptors = new List<TourRouteDescriptor>(routes.Count);
        foreach (var route in routes)
        {
            routeDescriptors.Add(new TourRouteDescriptor
            {
                from = route.Key.Item1,
                to = route.Key.Item2,
                estimatedSeconds = GetRouteLength(route.Key.Item1, route.Value) / speed
            });
        }

        return new TourPlanRequest
        {
            intent = intent,
            timeBudgetSeconds = budgetSeconds,
            firstPoiId = firstPoiId,
            requiredPoiIds = required.ToArray(),
            pois = descriptors.ToArray(),
            routes = routeDescriptors.ToArray()
        };
    }

    private bool TryAddRoute(string from, string to, List<Vector2> corners)
    {
        var key = (from, to);
        if (routes.ContainsKey(key))
            return false;

        var waypoints = new List<Vector2>(corners) { Utilities.FlattenedPos2D(pois[to].anchor.position) };
        var last = from == EntranceId ? EntrancePosition : Utilities.FlattenedPos2D(pois[from].anchor.position);
        foreach (var point in waypoints)
        {
            if ((point - last).sqrMagnitude <= 0.01f)
                return false;
            last = point;
        }

        routes.Add(key, waypoints.AsReadOnly());
        return true;
    }
}
