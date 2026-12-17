using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;

[Serializable]
public sealed class TourPoiDescriptor
{
    public string id;
    public string name;
    public string description;
    public string[] tags;
    public string[] connectedPoiIds;
}

[Serializable]
public sealed class TourPlanRequest
{
    public string intent;
    public bool timeLimitEnabled = true;
    public int timeBudgetSeconds;
    public string[] requiredPoiIds;
    public string firstPoiId;
    public TourPoiDescriptor[] pois;
    public TourRouteDescriptor[] routes;
}

[Serializable]
public sealed class TourRouteDescriptor
{
    public string from;
    public string to;
    public float estimatedSeconds;
}

[Serializable]
public sealed class TourPlan
{
    [JsonIgnore] internal string ModelSource { get; set; }
    public string theme;
    public string[] selectedOptionalPoiIds;
    public string[] visitOrder;
}

[Serializable]
public sealed class TourReplanRequest
{
    public TourPlanRequest task;
    public string currentPoiId;
    public string[] visitedPoiIds = Array.Empty<string>();
    public string[] remainingRequiredPoiIds = Array.Empty<string>();
    public string currentTheme;
    public string[] currentVisitOrder = Array.Empty<string>();
    public float remainingTimeSeconds;
    public TourCandidateRisk[] candidateRisks = Array.Empty<TourCandidateRisk>();
    public string userIntent;
    public string[] userRequestedPoiIds = Array.Empty<string>();
    public string reason;
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public TourModelContext context;
}

[Serializable]
public sealed class TourModelContext
{
    public string sessionId;
    public int decisionId;
    public int stateVersion;
}

[Serializable]
public sealed class TourCandidateRisk
{
    public string nextPoiId;
    public string[] order;
    public float expectedResetCount;
    public float resetProbability;
    public float cvar;
    public float minimumClearance;
    public float predictedSeconds;
    public bool feasible;
}

public sealed class TourSegment
{
    public int Id { get; }
    public string TargetPoiId { get; }
    public IReadOnlyList<Vector2> Waypoints { get; }

    public TourSegment(int id, string targetPoiId, IReadOnlyList<Vector2> waypoints)
    {
        Id = id;
        TargetPoiId = targetPoiId;
        Waypoints = Array.AsReadOnly(new List<Vector2>(waypoints).ToArray());
    }
}
