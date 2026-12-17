using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using UnityEngine;

public enum TourExperimentMode
{
    Fixed = 0,
    LegacyAdaptive = 1,
    ExpectedResets = 2,
    RiskSensitive = 3,
    Full = 4,
    DualModel = 5
}

[Serializable]
internal sealed class TourRiskSettings
{
    [Min(0)] public float riskWeight = 0.5f;
    [Range(0, 0.99f)] public float tailQuantile = 0.8f;
    [Range(1, 120)] public int decisionTimeLimitSeconds = 8;
    [Range(1, 120)] public int candidateLimit = 24;
}

public static class RDWRouteOptimizer
{
    internal sealed class Route
    {
        public readonly string[] Order;
        public readonly IReadOnlyList<Vector2>[] Segments;
        public readonly float Length;

        public Route(string[] order, IReadOnlyList<Vector2>[] segments, float length = 0f)
        {
            Order = order;
            Segments = segments;
            Length = length;
        }
    }

    internal sealed class Candidate
    {
        public Route Route;
        public RDWRoutePrediction Prediction;
        public double Cvar;
        public double Cost;
        public string Failure;
        public bool Feasible => Failure == null;
    }

    internal sealed class Decision
    {
        public readonly List<Candidate> Candidates = new List<Candidate>();
        public Candidate Best;
        public string Failure;
        public double ElapsedMilliseconds;
    }

    internal static bool TryBuildRoutes(TourMap map, string from, List<string> remaining, string firstPoi,
        int candidateLimit, out List<Route> routes)
    {
        var candidates = new List<Route>();
        int limit = Mathf.Clamp(candidateLimit, 1, 120);
        routes = candidates;
        if (remaining.Count == 0 || remaining.Count > limit)
            return false;

        return TourPlanning.VisitOrders(map, from, remaining, firstPoi, (limit + 1) * (remaining.Count + 1),
            (order, segments) =>
            {
                if (candidates.Count == limit)
                    return false;
                candidates.Add(new Route(order, segments));
                return true;
            });
    }

    internal static Decision Evaluate(RDWSnapshot snapshot, IReadOnlyList<Route> routes, RDWPredictionSettings prediction,
        int sampleCount, float remainingSeconds, double riskWeight, double quantile, long deadline,
        CancellationToken token)
    {
        var decision = new Decision();
        var timer = Stopwatch.StartNew();
        foreach (var route in routes)
        {
            if (token.IsCancellationRequested || Stopwatch.GetTimestamp() >= deadline)
                break;

            var result = RDWRouteEvaluator.Predict(snapshot, route.Segments, prediction, sampleCount, token, deadline);
            var candidate = new Candidate { Route = route, Prediction = result, Failure = result.Failure };
            decision.Candidates.Add(candidate);
            if (!result.Feasible)
            {
                candidate.Failure = candidate.Failure ?? "The trajectory did not pass the scenario safety checks.";
                continue;
            }

            candidate.Cvar = CalculateCvar(result.Statistics.ResetCounts, quantile);
            candidate.Cost = result.Statistics.ExpectedResetCount + riskWeight * candidate.Cvar;
            if (result.MaximumSimulatedSeconds > remainingSeconds)
            {
                candidate.Failure = "The predicted tour exceeds the remaining time budget.";
                continue;
            }

            if (decision.Best == null || candidate.Cost < decision.Best.Cost ||
                (candidate.Cost == decision.Best.Cost &&
                 result.MinimumClearance > decision.Best.Prediction.MinimumClearance))
                decision.Best = candidate;
        }

        if (token.IsCancellationRequested || Stopwatch.GetTimestamp() >= deadline)
        {
            decision.Best = null;
            decision.Failure = "The route decision exceeded its prediction deadline or was cancelled.";
        }
        else if (decision.Best == null)
        {
            decision.Failure = "No full remaining route passed the safety and time constraints.";
        }

        decision.ElapsedMilliseconds = timer.Elapsed.TotalMilliseconds;
        return decision;
    }

    public static double CalculateCvar(IReadOnlyList<int> resetCounts, double quantile)
    {
        if (resetCounts == null || resetCounts.Count == 0)
            throw new ArgumentException("CVaR requires completed reset samples.", nameof(resetCounts));
        if (double.IsNaN(quantile) || quantile < 0 || quantile >= 1)
            throw new ArgumentOutOfRangeException(nameof(quantile));

        double tailMass = (1d - quantile) * resetCounts.Count;
        double remaining = tailMass;
        double sum = 0;
        foreach (int count in resetCounts.OrderByDescending(count => count))
        {
            double included = Math.Min(remaining, 1d);
            sum += count * included;
            remaining -= included;
            if (remaining <= 0)
                break;
        }
        return sum / tailMass;
    }
}
