using System;
using UnityEditor;
using UnityEngine;

public static class MuseumTourRiskChecks
{
    [MenuItem("Tools/OpenRDW/Check Museum Tour Risk")]
    public static void Run()
    {
        var counts = new[] { 1, 0, 9, 2 };
        RequireNear(RDWRouteOptimizer.CalculateCvar(counts, 0), 3);
        RequireNear(RDWRouteOptimizer.CalculateCvar(counts, 0.5), 5.5);
        RequireNear(RDWRouteOptimizer.CalculateCvar(counts, 0.625), 10d / 1.5d);
        RequireNear(RDWRouteOptimizer.CalculateCvar(counts, 0.95), 9);
        RequireNear(RDWRouteOptimizer.CalculateCvar(new[] { 0, 0, 0 }, 0.8), 0);
        RequireNear(RDWRouteOptimizer.CalculateCvar(new[] { 2 }, 0.8), 2);
        Debug.Log("Museum tour risk checks passed.");
    }

    private static void RequireNear(double actual, double expected)
    {
        if (double.IsNaN(actual) || Math.Abs(actual - expected) > 1e-9)
            throw new InvalidOperationException($"CVaR mismatch. Expected {expected}, measured {actual}.");
    }
}
