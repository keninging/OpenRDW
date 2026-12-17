using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

public interface ITourPlanner
{
    System.Collections.IEnumerator Request(TourPlanRequest request, Action<TourPlan, string> onComplete,
        CancellationToken cancellationToken);
}

public sealed class FixedTourPlanner : ITourPlanner
{
    private readonly TourMap map;
    private readonly float speed;

    public FixedTourPlanner(TourMap map, float speed)
    {
        this.map = map;
        this.speed = speed;
    }

    public System.Collections.IEnumerator Request(TourPlanRequest request, Action<TourPlan, string> onComplete,
        CancellationToken cancellationToken)
    {
        if (!cancellationToken.IsCancellationRequested)
        {
            TourPlan plan = TourPlanning.CreateDeterministicFallback(map, request, speed);
            onComplete(plan, plan == null ? "No local tour fits the configured routes and time budget." : null);
        }
        yield break;
    }
}

public sealed class NetworkTourPlanner : ITourPlanner
{
    private readonly string endpoint;
    private readonly int timeoutSeconds;
    public int RequestBytes { get; private set; }

    public NetworkTourPlanner(string endpoint, int timeoutSeconds = HttpTourPlanner.DefaultTimeoutSeconds)
    {
        this.endpoint = endpoint;
        this.timeoutSeconds = timeoutSeconds;
    }

    public System.Collections.IEnumerator Request(TourPlanRequest request, Action<TourPlan, string> onComplete,
        CancellationToken cancellationToken)
    {
        return HttpTourPlanner.Request(endpoint, request, onComplete, cancellationToken, timeoutSeconds,
            bytes => RequestBytes = bytes);
    }
}

internal static class TourPlanning
{
    private static readonly float[] SpeedMultipliers = { 0.9f, 1f, 1.1f };

    public static bool TryValidate(TourMap map, TourPlanRequest request, TourPlan plan, float speed, out string error)
    {
        error = "The planner must return a theme, optional exhibits and a nonempty visit order.";
        if (plan == null || string.IsNullOrWhiteSpace(plan.theme) || plan.selectedOptionalPoiIds == null ||
            plan.visitOrder == null || plan.visitOrder.Length == 0)
            return false;

        if (request.timeLimitEnabled && !string.IsNullOrEmpty(request.firstPoiId) && plan.visitOrder[0] != request.firstPoiId)
        {
            error = $"The tour must start at the fixed first exhibit '{request.firstPoiId}'.";
            return false;
        }

        var expected = new HashSet<string>(request.requiredPoiIds, StringComparer.Ordinal);
        if (expected.Count != request.requiredPoiIds.Length ||
            Array.Exists(request.requiredPoiIds, id => !map.TryGetPoi(id, out _) ||
                !Array.Exists(request.pois, poi => poi.id == id)) ||
            (!string.IsNullOrEmpty(request.firstPoiId) && !expected.Contains(request.firstPoiId)))
        {
            error = "Invalid required or fixed first exhibit.";
            return false;
        }
        foreach (var id in plan.selectedOptionalPoiIds)
        {
            if (!map.TryGetPoi(id, out _) || !Array.Exists(request.pois, poi => poi.id == id) || !expected.Add(id))
            {
                error = "The plan has an invalid or duplicate optional POI.";
                return false;
            }
        }

        var from = TourMap.EntranceId;
        float length = 0;
        foreach (var id in plan.visitOrder)
        {
            if (!expected.Remove(id))
            {
                error = $"The visit order has an unexpected or repeated exhibit '{id}'.";
                return false;
            }
            if (!request.timeLimitEnabled) continue;
            if (!map.TryGetRoute(from, id, out var points))
            {
                error = $"No route from '{from}' to exhibit '{id}'.";
                return false;
            }

            length += map.GetRouteLength(from, points);
            from = id;
        }

        if (expected.Count > 0)
        {
            error = "The visit order omits one or more selected exhibits.";
            return false;
        }

        if (request.timeLimitEnabled && (!(speed > 0) || float.IsInfinity(speed) || length / speed > request.timeBudgetSeconds))
        {
            error = "The estimated walking time exceeds the requested budget.";
            return false;
        }

        error = null;
        return true;
    }

    public static TourPlan CreateDeterministicFallback(TourMap map, TourPlanRequest request, float speed)
    {
        if (map == null || request?.requiredPoiIds == null ||
            speed <= 0f || float.IsNaN(speed) || float.IsInfinity(speed))
            return null;

        if (!request.timeLimitEnabled)
        {
            // A local plan keeps all explicit goals and any exhibits named in the request.
            var optional = new List<string>();
            foreach (var poi in request.pois)
                if (!Array.Exists(request.requiredPoiIds, id => id == poi.id) &&
                    (request.intent.Contains(poi.id) || (!string.IsNullOrEmpty(poi.name) && request.intent.Contains(poi.name))))
                    optional.Add(poi.id);
            if (request.requiredPoiIds.Length == 0 && optional.Count == 0 && request.pois.Length > 0)
                optional.Add(request.pois[0].id);
            var goals = new List<string>(request.requiredPoiIds);
            goals.AddRange(optional);
            return new TourPlan { theme = "Local goal tour", selectedOptionalPoiIds = optional.ToArray(),
                visitOrder = goals.ToArray() };
        }

        if (request.requiredPoiIds.Length == 0)
        {
            foreach (var route in request.routes)
            {
                if (route.from == TourMap.EntranceId && route.estimatedSeconds <= request.timeBudgetSeconds)
                {
                    return new TourPlan
                    {
                        theme = "Local deterministic tour",
                        selectedOptionalPoiIds = new[] { route.to },
                        visitOrder = new[] { route.to }
                    };
                }
            }
            return null;
        }

        string[] selectedOrder = null;
        var remaining = new List<string>(request.requiredPoiIds);
        VisitOrders(map, TourMap.EntranceId, remaining, request.firstPoiId, 8192, (order, segments) =>
        {
            float distance = 0f;
            string from = TourMap.EntranceId;
            foreach (string id in order)
            {
                if (!map.TryGetRoute(from, id, out var waypoints))
                    return true;
                distance += map.GetRouteLength(from, waypoints);
                from = id;
            }

            if (float.IsNaN(distance) || float.IsInfinity(distance) || distance / speed > request.timeBudgetSeconds)
                return true;

            selectedOrder = order;
            return false;
        });

        return selectedOrder == null ? null : new TourPlan
        {
            theme = "Local deterministic tour",
            selectedOptionalPoiIds = Array.Empty<string>(),
            visitOrder = selectedOrder
        };
    }

    public static void EvaluateOrders(TourMap map, string from, List<string> remaining, RDWSnapshot snapshot,
        Action<string[], RDWRouteEvaluation[], double> report)
    {
        VisitOrders(map, from, remaining, null, int.MaxValue, (order, segments) =>
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var evaluations = new RDWRouteEvaluation[SpeedMultipliers.Length];
            for (int i = 0; i < evaluations.Length; i++)
                evaluations[i] = RDWRouteEvaluator.Evaluate(snapshot, segments, SpeedMultipliers[i]);

            report(order, evaluations, timer.Elapsed.TotalMilliseconds);
            return true;
        });
    }

    public static bool VisitOrders(TourMap map, string from, List<string> remaining, string firstPoi,
        int maxNodes, Func<string[], IReadOnlyList<Vector2>[], bool> visit)
    {
        var order = new string[remaining.Count];
        var segments = new IReadOnlyList<Vector2>[remaining.Count];
        var used = new HashSet<string>(StringComparer.Ordinal);
        int nodes = 0;

        bool Visit(string origin, int index)
        {
            if (++nodes > maxNodes)
                return false;
            if (index == order.Length)
                return visit((string[])order.Clone(), (IReadOnlyList<Vector2>[])segments.Clone());

            foreach (var id in remaining)
            {
                if ((index == 0 && !string.IsNullOrEmpty(firstPoi) && id != firstPoi) ||
                    used.Contains(id) || !map.TryGetRoute(origin, id, out var points))
                    continue;

                used.Add(id);
                order[index] = id;
                segments[index] = points;
                if (!Visit(id, index + 1))
                    return false;
                used.Remove(id);
            }

            return true;
        }

        return Visit(from, 0);
    }
}
