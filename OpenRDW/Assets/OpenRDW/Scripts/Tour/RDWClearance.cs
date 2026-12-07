using System.Collections.Generic;
using UnityEngine;

internal static class RDWClearance
{
    internal static float MeasureStep(Vector2 from, Vector2 to, IReadOnlyList<Vector2> boundary,
        IReadOnlyList<IReadOnlyList<Vector2>> obstacles)
    {
        float clearance = MeasurePolygon(from, to, boundary, true);
        foreach (var obstacle in obstacles)
            clearance = Mathf.Min(clearance, MeasurePolygon(from, to, obstacle, false));
        return clearance;
    }

    private static float MeasurePolygon(Vector2 from, Vector2 to, IReadOnlyList<Vector2> polygon, bool walkInside)
    {
        if (polygon.Count < 3)
            return float.NegativeInfinity;

        float fromDistanceSquared = float.PositiveInfinity;
        float toDistanceSquared = float.PositiveInfinity;
        float distanceToStepSquared = float.PositiveInfinity;
        bool fromIsInside = false;
        bool toIsInside = false;
        bool crossesBoundary = false;
        for (int index = 0; index < polygon.Count; index++)
        {
            Vector2 start = polygon[index];
            Vector2 end = polygon[(index + 1) % polygon.Count];
            fromDistanceSquared = Mathf.Min(fromDistanceSquared, PointToSegmentSquared(from, start, end));
            toDistanceSquared = Mathf.Min(toDistanceSquared, PointToSegmentSquared(to, start, end));
            if (CrossesRightwardRay(from, start, end))
                fromIsInside = !fromIsInside;
            if (CrossesRightwardRay(to, start, end))
                toIsInside = !toIsInside;

            if (from != to)
            {
                crossesBoundary |= SegmentsCross(from, to, start, end);
                distanceToStepSquared = Mathf.Min(distanceToStepSquared, PointToSegmentSquared(start, from, to));
            }
        }

        if (fromIsInside != walkInside || toIsInside != walkInside)
        {
            float fromViolation = fromIsInside == walkInside ? 0f : fromDistanceSquared;
            float toViolation = toIsInside == walkInside ? 0f : toDistanceSquared;
            return -Mathf.Sqrt(Mathf.Max(fromViolation, toViolation));
        }
        if (crossesBoundary)
            return 0f;
        return Mathf.Sqrt(Mathf.Min(Mathf.Min(fromDistanceSquared, toDistanceSquared), distanceToStepSquared));
    }

    private static bool CrossesRightwardRay(Vector2 point, Vector2 start, Vector2 end)
    {
        return (start.y > point.y) != (end.y > point.y) &&
            point.x < start.x + (end.x - start.x) * (point.y - start.y) / (end.y - start.y);
    }

    private static float PointToSegmentSquared(Vector2 point, Vector2 start, Vector2 end)
    {
        Vector2 edge = end - start;
        float lengthSquared = edge.sqrMagnitude;
        float amount = lengthSquared > 0f ? Mathf.Clamp01(Vector2.Dot(point - start, edge) / lengthSquared) : 0f;
        return (point - (start + amount * edge)).sqrMagnitude;
    }

    private static bool SegmentsCross(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        Vector2 first = b - a;
        Vector2 second = d - c;
        float cSide = Utilities.Cross(first, c - a);
        float dSide = Utilities.Cross(first, d - a);
        float aSide = Utilities.Cross(second, a - c);
        float bSide = Utilities.Cross(second, b - c);
        return (cSide > 0f && dSide < 0f || cSide < 0f && dSide > 0f) &&
            (aSide > 0f && bSide < 0f || aSide < 0f && bSide > 0f);
    }
}
