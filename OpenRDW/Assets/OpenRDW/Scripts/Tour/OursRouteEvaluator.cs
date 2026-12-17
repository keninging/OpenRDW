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
    public RDWRouteEvaluation[] LegacyProbes;
}

internal sealed class OursRouteEvaluation
{
    public readonly List<OursRouteOption> Options = new List<OursRouteOption>();
    public OursCandidateSearch Search;
    public string Failure;
    public int RejectedByPrediction;
    public int RejectedByBudget;
    public bool DeadlineReached;
    public bool StepLimitReached;
    public bool ResourceExhausted => DeadlineReached || StepLimitReached || Search?.truncated == true;

    public OursRouteOption SelectLocal() => Options.OrderBy(option => option.Candidate.Cost)
        .ThenByDescending(option => option.Candidate.Prediction?.MinimumClearance ??
            option.LegacyProbes?.Min(probe => probe.MinimumClearance) ?? 0f).FirstOrDefault();
}

internal static class OursRouteEvaluator
{
    public static List<RDWRouteOptimizer.Route> Build(TourMap map, string from, List<string> remaining,
        string first, int candidateLimit, out OursCandidateSearch search, bool fixedSuffix = false)
    {
        int limit = Mathf.Clamp(candidateLimit, 1, 120);
        var routes = new List<RDWRouteOptimizer.Route>();
        var stats = new OursCandidateSearch { limit = limit };
        search = stats;
        if (fixedSuffix)
        {
            var route = Freeze(remaining.ToArray());
            if (route != null) { routes.Add(route); stats.generated = 1; }
            return routes;
        }
        var starts = remaining.Where(id => (string.IsNullOrEmpty(first) || id == first) &&
            map.TryGetRoute(from, id, out _)).ToArray();
        if (starts.Length == 0) return routes;

        // Seed each possible next stop with its semantic suffix, then explore short legs first.
        var neighbors = remaining.ToDictionary(id => id, id => remaining
            .Where(target => map.TryGetRoute(id, target, out _))
            .OrderBy(target => map.CachedRouteLength(id, target)).ToArray());
        int nodesPerStart = 8192 / starts.Length;
        var branches = starts.Select(id => OrdersStartingAt(id).GetEnumerator()).ToList();
        try
        {
            while (branches.Count > 0)
            {
                for (int i = 0; i < branches.Count;)
                {
                    var branch = branches[i];
                    if (!branch.MoveNext())
                    {
                        branch.Dispose();
                        branches.RemoveAt(i);
                        continue;
                    }
                    if (routes.Count == limit)
                    {
                        stats.truncated = true;
                        return routes;
                    }
                    routes.Add(branch.Current);
                    stats.generated++;
                    i++;
                }
            }
        }
        finally { foreach (var branch in branches) branch.Dispose(); }
        return routes;

        IEnumerable<RDWRouteOptimizer.Route> OrdersStartingAt(string next)
        {
            var order = new string[remaining.Count];
            var used = new HashSet<string> { next };
            var preferred = new[] { next }.Concat(remaining.Where(id => id != next)).ToArray();
            var seed = Freeze(preferred);
            if (seed != null) yield return seed;
            int nodes = 0;
            order[0] = next;
            foreach (var candidate in Explore(1)) yield return candidate;

            IEnumerable<RDWRouteOptimizer.Route> Explore(int depth)
            {
                if (++nodes > nodesPerStart) { stats.truncated = true; yield break; }
                if (depth == order.Length)
                {
                    if (!order.SequenceEqual(preferred)) yield return Freeze(order);
                    yield break;
                }
                foreach (string id in neighbors[order[depth - 1]])
                {
                    if (!used.Add(id)) continue;
                    order[depth] = id;
                    foreach (var candidate in Explore(depth + 1)) yield return candidate;
                    used.Remove(id);
                    if (nodes > nodesPerStart) yield break;
                }
            }
        }

        RDWRouteOptimizer.Route Freeze(string[] order)
        {
            var segments = new IReadOnlyList<Vector2>[order.Length];
            string origin = from;
            float length = 0;
            for (int i = 0; i < order.Length; i++)
            {
                if (!map.TryGetRoute(origin, order[i], out var points)) return null;
                segments[i] = Array.AsReadOnly(points.ToArray());
                length += map.GetRouteLength(origin, points);
                origin = order[i];
            }
            return new RDWRouteOptimizer.Route((string[])order.Clone(), segments, length);
        }
    }

    public static OursRouteEvaluation Evaluate(RDWSnapshot snapshot, List<RDWRouteOptimizer.Route> routes,
        OursCandidateSearch search, RDWPredictionSettings settings, int samples, float remainingSeconds,
        double weight, double quantile, long deadline, CancellationToken token,
        bool timeLimitEnabled = true, TourExperimentMode mode = TourExperimentMode.DualModel)
    {
        var result = new OursRouteEvaluation { Search = search };
        foreach (var route in routes)
        {
            if (token.IsCancellationRequested || Stopwatch.GetTimestamp() >= deadline)
                break;
            if (mode == TourExperimentMode.Fixed)
            {
                result.Options.Add(new OursRouteOption
                {
                    Candidate = new RDWRouteOptimizer.Candidate { Route = route, Cost = route.Length }
                });
                continue;
            }
            if (mode == TourExperimentMode.LegacyAdaptive)
            {
                var probes = RDWRouteEvaluator.BaselineSpeedMultipliers.Select(speed =>
                    RDWRouteEvaluator.Evaluate(snapshot, route.Segments, speed, timeLimitEnabled, token, deadline)).ToArray();
                result.StepLimitReached |= probes.Any(probe => probe.ResourceExhausted);
                if (probes.Any(probe => !probe.Feasible)) { result.RejectedByPrediction++; continue; }
                result.Options.Add(new OursRouteOption
                {
                    Candidate = new RDWRouteOptimizer.Candidate { Route = route, Cost = probes.Average(p => p.ResetCount) },
                    LegacyProbes = probes
                });
                continue;
            }
            var full = RDWRouteEvaluator.Predict(snapshot, route.Segments, settings, samples, token, deadline, timeLimitEnabled);
            if (token.IsCancellationRequested || Stopwatch.GetTimestamp() >= deadline) break;
            result.StepLimitReached |= full.ResourceExhausted;
            if (!full.Feasible) { result.RejectedByPrediction++; continue; }
            if (timeLimitEnabled && full.MaximumSimulatedSeconds > remainingSeconds) { result.RejectedByBudget++; continue; }
            var next = mode != TourExperimentMode.DualModel || route.Segments.Length == 1 ? full :
                RDWRouteEvaluator.Predict(snapshot, new[] { route.Segments[0] }, settings, samples, token, deadline, timeLimitEnabled);
            if (token.IsCancellationRequested || Stopwatch.GetTimestamp() >= deadline) break;
            result.StepLimitReached |= next.ResourceExhausted;
            if (!next.Feasible) { result.RejectedByPrediction++; continue; }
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
        result.DeadlineReached = Stopwatch.GetTimestamp() >= deadline;
        if (token.IsCancellationRequested)
        {
            result.Options.Clear();
            result.Failure = "Ours route evaluation was cancelled.";
        }
        else if (result.Options.Count == 0)
            result.Failure = result.ResourceExhausted ? "Insufficient resources to validate a complete route." :
                timeLimitEnabled ? "No remaining route passes the configured scenario and budget checks." :
                "No complete route passed the physical scenario checks.";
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
