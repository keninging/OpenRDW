using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using UnityEngine;

internal sealed class OursRouteOption
{
    public RDWRouteOptimizer.Candidate Candidate;
    public RDWRoutePrediction NextSegment;
}

internal sealed class OursRouteEvaluation
{
    public readonly List<OursRouteOption> Options = new List<OursRouteOption>();
    public OursCandidateSearch Search;
    public string Failure;
}

internal static class OursRouteEvaluator
{
    public static List<RDWRouteOptimizer.Route> Build(TourMap map, string from, List<string> remaining,
        string first, int candidateLimit, out OursCandidateSearch search)
    {
        int limit = Mathf.Clamp(candidateLimit, 1, 120);
        var routes = new List<RDWRouteOptimizer.Route>();
        bool complete = TourPlanning.VisitOrders(map, from, remaining, first, 8192, (order, segments) =>
        {
            if (routes.Count == limit) return false;
            routes.Add(new RDWRouteOptimizer.Route((string[])order.Clone(),
                segments.Select(points => (IReadOnlyList<Vector2>)Array.AsReadOnly(points.ToArray())).ToArray()));
            return true;
        });
        search = new OursCandidateSearch { limit = limit, generated = routes.Count, truncated = !complete };
        return routes;
    }

    public static OursRouteEvaluation Evaluate(RDWSnapshot snapshot, List<RDWRouteOptimizer.Route> routes,
        OursCandidateSearch search, RDWPredictionSettings settings, int samples, float remainingSeconds,
        double weight, double quantile, long deadline, CancellationToken token)
    {
        var result = new OursRouteEvaluation { Search = search };
        foreach (var route in routes)
        {
            if (token.IsCancellationRequested || Stopwatch.GetTimestamp() >= deadline)
            {
                result.Failure = "Ours route evaluation exceeded its deadline or was cancelled.";
                result.Options.Clear();
                return result;
            }
            var full = RDWRouteEvaluator.Predict(snapshot, route.Segments, settings, samples, token, deadline);
            if (!full.Feasible || full.MaximumSimulatedSeconds > remainingSeconds) continue;
            var next = route.Segments.Length == 1 ? full : RDWRouteEvaluator.Predict(snapshot,
                new[] { route.Segments[0] }, settings, samples, token, deadline);
            if (!next.Feasible) continue;
            double cvar = RDWRouteOptimizer.CalculateCvar(full.Statistics.ResetCounts, quantile);
            result.Options.Add(new OursRouteOption
            {
                Candidate = new RDWRouteOptimizer.Candidate
                {
                    Route = route, Prediction = full, Cvar = cvar,
                    Cost = full.Statistics.ExpectedResetCount + weight * cvar
                },
                NextSegment = next
            });
        }
        if (token.IsCancellationRequested || Stopwatch.GetTimestamp() >= deadline)
        {
            result.Options.Clear();
            result.Failure = "Ours route evaluation exceeded its deadline or was cancelled.";
        }
        else if (result.Options.Count == 0)
            result.Failure = "No remaining route passes the configured scenario and budget checks.";
        return result;
    }
}

internal sealed class TourPhysicalMotionSampler
{
    private bool initialized;
    private Vector2 previous;
    private double previousTime;
    private int resetVersion;
    public float Speed { get; private set; }

    public void Observe(TourGuidanceState pose, double time, bool discontinuity)
    {
        var position = new Vector2(pose.physicalPositionMeters.x, pose.physicalPositionMeters.z);
        double dt = time - previousTime;
        Speed = !initialized || discontinuity || pose.inReset || pose.resetEventVersion != resetVersion ||
            dt <= 0 || dt > 0.5 || Vector2.Distance(previous, position) > 0.5f
            ? 0f : Vector2.Distance(previous, position) / (float)dt;
        previous = position;
        previousTime = time;
        resetVersion = pose.resetEventVersion;
        initialized = true;
    }
}
