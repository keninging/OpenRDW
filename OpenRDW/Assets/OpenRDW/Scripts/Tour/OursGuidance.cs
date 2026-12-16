using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

[Serializable]
public sealed class OursGuidanceHistory
{
    public int decisionId;
    public int segmentId;
    public string nextPoiId;
    public string semanticGuidance;
}

[Serializable]
public sealed class OursPredictionSettings
{
    public string motionModel;
    public float nominalSpeedMetersPerSecond;
    public float nominalTurnDegreesPerSecond;
    public int sampleCount;
    public int randomSeed;
    public float minimumSpeedMultiplier;
    public float maximumSpeedMultiplier;
    public double tailQuantile;
    public string interpretation = "configured_waypoint_scenarios_not_calibrated_human_probability";
}

[Serializable]
public sealed class OursFeedback
{
    public int observations;
    public double? resetCountMae;
}

[Serializable]
public sealed class OursCandidateSearch
{
    public int limit;
    public int generated;
    public bool truncated;
}

[Serializable]
public sealed class OursPhysicalEvaluation
{
    public TourRouteRisk nextSegment;
    public TourRouteRisk remainingTour;
    public int[] legacyResetCounts;
    public float remainingRouteLengthMeters;
}

[Serializable]
public sealed class OursSemanticContext
{
    public int planVersion;
    public string originalIntent;
    public TourPlan plan;
    public TourPoiDescriptor[] pois;
    public OursGuidanceHistory[] guidanceHistory;
    public OursPredictionSettings predictionSettings;
    public OursFeedback feedback;
    public OursCandidateSearch candidateSearch;
}

// Own serialized copies, not references into the mutable session or Unity scene.
internal sealed class OursDecisionContext
{
    private readonly string requestJson;
    private readonly string contextJson;
    private readonly string[] riskJson;
    private readonly string[] evaluationJson;
    private readonly TourRuntimeSnapshot runtime;
    private readonly Dictionary<string, Vector2[]> nextSegments;
    public int PlanVersion { get; }
    public string WireJson { get; }

    public OursDecisionContext(TourGuidanceRequest request, IDictionary<string, Vector2[]> segments)
    {
        PlanVersion = request.context.planVersion;
        WireJson = HttpTourPlanner.SerializeGuidance(request);
        requestJson = JsonConvert.SerializeObject(request);
        contextJson = JsonConvert.SerializeObject(request.context);
        riskJson = request.candidates.Select(item => JsonConvert.SerializeObject(item.prediction)).ToArray();
        evaluationJson = request.candidates.Select(item => JsonConvert.SerializeObject(item.evaluation)).ToArray();
        var source = request.runtime;
        runtime = new TourRuntimeSnapshot(Clone(source.Pose), source.MotionModel, source.Segment,
            source.WaypointIndex, source.Step, source.ElapsedSeconds, source.StateVersion);
        nextSegments = segments.ToDictionary(pair => pair.Key, pair => (Vector2[])pair.Value.Clone());
    }

    public TourGuidanceRequest CreateRequest()
    {
        var copy = JsonConvert.DeserializeObject<TourGuidanceRequest>(requestJson);
        copy.context = JsonConvert.DeserializeObject<OursSemanticContext>(contextJson);
        copy.runtime = new TourRuntimeSnapshot(Clone(runtime.Pose), runtime.MotionModel, runtime.Segment,
            runtime.WaypointIndex, runtime.Step, runtime.ElapsedSeconds, runtime.StateVersion);
        for (int i = 0; i < copy.candidates.Length; i++)
        {
            copy.candidates[i].prediction = JsonConvert.DeserializeObject<TourRouteRisk>(riskJson[i]);
            copy.candidates[i].evaluation = JsonConvert.DeserializeObject<OursPhysicalEvaluation>(evaluationJson[i]);
        }
        return copy;
    }

    public Vector2[] NextSegment(string candidateId) => (Vector2[])nextSegments[candidateId].Clone();
    private static TourGuidanceState Clone(TourGuidanceState pose) =>
        JsonConvert.DeserializeObject<TourGuidanceState>(JsonConvert.SerializeObject(pose));
}

internal static class OursGuidance
{
    public static bool IsValidText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        int points = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsControl(c) && c != '\n' && c != '\t') return false;
            if (char.IsHighSurrogate(c))
            {
                if (++i >= text.Length || !char.IsLowSurrogate(text[i])) return false;
            }
            else if (char.IsLowSurrogate(c)) return false;
            if (++points > 1000) return false;
        }
        return true;
    }

    public static string FallbackText(string intent, string name)
    {
        bool chinese = (intent ?? "").Any(c => c >= '\u3400' && c <= '\u9fff');
        return chinese ? "接下来前往“" + name + "”展区。" : "Next, visit " + name + ".";
    }

    public static TourRouteRisk Risk(RDWRoutePrediction prediction, double quantile) => new TourRouteRisk
    {
        motionModel = prediction.MotionModelId,
        expectedResets = prediction.Statistics.ExpectedResetCount,
        resetProbability = prediction.Statistics.ResetProbability,
        cvar = RDWRouteOptimizer.CalculateCvar(prediction.Statistics.ResetCounts, quantile),
        minimumClearanceMeters = prediction.MinimumClearance,
        estimatedSeconds = prediction.MaximumSimulatedSeconds
    };
}
