using System;
using Newtonsoft.Json;

public static class TourGuidanceSchema
{
    public const string Version = "keyboard-guidance.v1";
    public const string DualModelVersion = "tour-guidance.v2";
    public const string OursVersion = "tour-guidance.v3";
    public static bool IsJoint(string version) => version == DualModelVersion || version == OursVersion;
}

[Serializable]
public sealed class TourGuidancePosition
{
    public float x;
    public float z;
}

[Serializable]
public sealed class TourGuidanceTransition
{
    public string from;
    public string to;
}

[Serializable]
public sealed class TourGuidanceCoordinateFrames
{
    [JsonProperty("virtual")] public string virtualFrame = "unity_world_xz";
    [JsonProperty("physical")] public string physicalFrame = "tracking_space_xz";
}

[Serializable]
public sealed class TourGuidanceTask
{
    public string currentPoiId;
    public string intent;
    public string theme;
    public string[] requiredPoiIds = Array.Empty<string>();
    public string[] visitedPoiIds = Array.Empty<string>();
    public string[] remainingPoiIds = Array.Empty<string>();
    public TourGuidanceTransition[] allowedTransitions = Array.Empty<TourGuidanceTransition>();
    public bool timeLimitEnabled = true;
    public int timeBudgetSeconds;
    public float remainingTimeSeconds;
}

[Serializable]
public sealed class TourGuidanceState
{
    public TourGuidanceCoordinateFrames coordinateFrames = new TourGuidanceCoordinateFrames();
    public TourGuidancePosition virtualPositionMeters;
    public float virtualHeadingDegrees;
    public TourGuidancePosition physicalPositionMeters;
    public float physicalHeadingDegrees;
    public float speedMetersPerSecond;
    public bool moving;
    public bool inReset;
    public bool resetJustEnded;
    public int resetEventVersion;
    public float? clearanceMeters;
}

[Serializable]
public sealed class TourGuidanceCandidate
{
    public string id;
    public string nextPoiId;
    public string name;
    public string description;
    public float routeLengthMeters;
    public float estimatedTravelSeconds;
    public float turnAngleDegrees;
    public bool reachable;
    public bool required;
    public string[] visitOrder = Array.Empty<string>();
    [JsonIgnore] public TourRouteRisk prediction;
    [JsonIgnore] public OursPhysicalEvaluation evaluation;
}

[Serializable]
public sealed class TourRouteRisk
{
    public string motionModel;
    public double expectedResets;
    public double resetProbability;
    public double cvar;
    public float minimumClearanceMeters;
    public float estimatedSeconds;
}

[Serializable]
public sealed class TourGuidanceRequest
{
    public string schemaVersion = TourGuidanceSchema.Version;
    public string sessionId;
    public int decisionId;
    public int stateVersion;
    public string reason;
    public TourGuidanceTask task;
    public TourGuidanceState state;
    public TourGuidanceCandidate[] candidates = Array.Empty<TourGuidanceCandidate>();
    [JsonIgnore] internal TourRuntimeSnapshot runtime;
    [JsonIgnore] public OursSemanticContext context;
}

[Serializable]
public sealed class TourGuidanceResponse
{
    public string schemaVersion;
    public string sessionId;
    public int decisionId;
    public int stateVersion;
    public string selectedCandidateId;
    public string modelSource;
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public string nextPoiId;
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public string semanticGuidance;
}

[Serializable]
internal sealed class TourGuidanceCandidateLog
{
    public string id;
    public string nextPoiId;
    public float routeLengthMeters;
    public float estimatedTravelSeconds;
    public float turnAngleDegrees;
    public bool required;
    public string[] visitOrder;
    public TourRouteRisk prediction;
}
