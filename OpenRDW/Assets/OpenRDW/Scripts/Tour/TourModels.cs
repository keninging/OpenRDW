using System;
using System.Collections.Generic;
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
    public string theme;
    public string[] selectedOptionalPoiIds;
    public string[] visitOrder;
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
