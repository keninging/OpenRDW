using System;
using System.Collections.Generic;

public static class TourReplanning
{
    internal const int MaximumThemeLength = 200;
    internal const int MaximumPoiIdLength = 128;
    internal const int MaximumPoiCount = 64;

    public static bool TryValidate(TourMap map, TourReplanRequest request, TourPlan plan, float speed,
        out string error)
    {
        error = "The replan request requires a valid POI, task, remaining time and walking speed.";
        if (map == null || request?.task?.requiredPoiIds == null || request.task.pois == null ||
            !map.TryGetPoi(request.currentPoiId, out _) || !IsFinite(request.remainingTimeSeconds) ||
            request.remainingTimeSeconds < 0 || !IsFinite(speed) || speed <= 0)
            return false;

        error = "The replan request has invalid visited or required POIs.";
        if (!TryGetKnownIds(map, request.visitedPoiIds, out var visited) ||
            !visited.Contains(request.currentPoiId) ||
            !TryGetKnownIds(map, request.task.requiredPoiIds, out var required) ||
            !TryGetKnownIds(map, request.remainingRequiredPoiIds, out var remainingRequired))
            return false;
        required.ExceptWith(visited);
        if (!required.SetEquals(remainingRequired))
            return false;

        error = "A requested POI is unknown, duplicated or already visited.";
        if (!TryGetKnownIds(map, request.userRequestedPoiIds, out var requested) || requested.Overlaps(visited))
            return false;

        error = "The replan must contain a theme, unique optional exhibits and a unique remaining order.";
        if (plan == null || string.IsNullOrWhiteSpace(plan.theme) || plan.theme.Length > MaximumThemeLength ||
            !TryGetKnownIds(map, plan.selectedOptionalPoiIds, out var optional) ||
            !TryGetKnownIds(map, plan.visitOrder, out var order))
            return false;

        error = "The replan selects an optional exhibit that is required or already visited.";
        if (required.Overlaps(optional) || visited.Overlaps(optional) ||
            !optional.IsSubsetOf(Array.ConvertAll(request.task.pois, poi => poi.id)))
            return false;

        error = "The replan must cover exactly the unvisited required and selected optional exhibits.";
        required.UnionWith(optional);
        if (!required.SetEquals(order) || !requested.IsSubsetOf(order) || order.Overlaps(visited))
            return false;

        if (!request.task.timeLimitEnabled)
        {
            error = "A goal tour update cannot remove an unvisited target.";
            if (!order.IsSupersetOf(request.currentVisitOrder)) return false;
            error = null;
            return true;
        }

        error = "The replan contains a disconnected POI transition.";
        string from = request.currentPoiId;
        double minimumWalkingSeconds = 0;
        foreach (string next in plan.visitOrder)
        {
            if (!map.TryGetRoute(from, next, out var waypoints))
                return false;
            minimumWalkingSeconds += map.GetRouteLength(from, waypoints) / speed;
            from = next;
        }

        error = "The estimated walking time exceeds the remaining budget.";
        if (double.IsNaN(minimumWalkingSeconds) || minimumWalkingSeconds > request.remainingTimeSeconds)
            return false;

        error = null;
        return true;
    }

    private static bool TryGetKnownIds(TourMap map, string[] ids, out HashSet<string> unique)
    {
        unique = new HashSet<string>(StringComparer.Ordinal);
        if (ids == null || ids.Length > MaximumPoiCount)
            return false;

        foreach (string id in ids)
        {
            if (string.IsNullOrWhiteSpace(id) || id.Length > MaximumPoiIdLength ||
                !map.TryGetPoi(id, out _) || !unique.Add(id))
                return false;
        }
        return true;
    }

    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
