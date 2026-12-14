using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

internal sealed class TourNavMeshPathProvider
{
    private const float DuplicatePointDistance = 0.01f;

    private readonly NavMeshQueryFilter filter;
    private readonly float sampleDistance;

    public TourNavMeshPathProvider(int agentTypeId, int areaMask, float sampleDistance)
    {
        filter = new NavMeshQueryFilter
        {
            agentTypeID = agentTypeId,
            areaMask = areaMask
        };
        this.sampleDistance = sampleDistance;
    }

    public bool TryGetPath(Transform start, Transform target, out IReadOnlyList<Vector2> waypoints,
        out string error)
    {
        waypoints = null;
        if (!TrySample(start, out var sampledStart, out error) ||
            !TrySample(target, out var sampledTarget, out error))
            return false;

        var path = new NavMeshPath();
        if (!NavMesh.CalculatePath(sampledStart, sampledTarget, filter, path) ||
            path.status != NavMeshPathStatus.PathComplete)
        {
            error = $"The path to '{target.name}' is incomplete.";
            return false;
        }

        var corners = path.corners;
        if (corners == null || corners.Length == 0)
        {
            error = $"The path to '{target.name}' has no corners.";
            return false;
        }

        var points = new List<Vector2>(corners.Length);
        if (Vector3.Distance(start.position, sampledStart) > DuplicatePointDistance)
            points.Add(Utilities.FlattenedPos2D(sampledStart));

        for (int i = 1; i < corners.Length; i++)
        {
            Vector3 corner = corners[i];
            if (!IsFinite(corner.x) || !IsFinite(corner.y) || !IsFinite(corner.z))
            {
                error = $"The path to '{target.name}' contains an invalid corner.";
                return false;
            }

            Vector2 point = Utilities.FlattenedPos2D(corner);
            if (points.Count == 0 || Vector2.Distance(points[points.Count - 1], point) > DuplicatePointDistance)
                points.Add(point);
        }

        if (points.Count == 0)
            points.Add(Utilities.FlattenedPos2D(sampledTarget));

        waypoints = points.AsReadOnly();
        error = null;
        return true;
    }

    private bool TrySample(Transform anchor, out Vector3 position, out string error)
    {
        position = default;
        if (anchor == null)
        {
            error = "A route anchor is missing.";
            return false;
        }

        if (!NavMesh.SamplePosition(anchor.position, out var hit, sampleDistance, filter))
        {
            error = $"No NavMesh point was found near anchor '{anchor.name}'. Verify that a matching surface is baked and the anchor lies within the sample distance.";
            return false;
        }

        if (!IsFinite(hit.position.x) || !IsFinite(hit.position.y) || !IsFinite(hit.position.z))
        {
            error = $"Anchor '{anchor.name}' resolved to an invalid NavMesh position.";
            return false;
        }

        position = hit.position;
        error = null;
        return true;
    }

    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
