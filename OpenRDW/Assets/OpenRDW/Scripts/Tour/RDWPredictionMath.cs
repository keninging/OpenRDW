using System.Collections.Generic;
using UnityEngine;

// Numerical rules shared by the live controllers and the isolated tour simulation.
internal static class RDWPredictionMath
{
    internal static float WalkerRotation(float angle, Vector3 toTarget, float step, float rotationSpeed)
    {
        return toTarget.magnitude > 0.0001f
            ? Mathf.Sign(angle) * Mathf.Min(step * rotationSpeed, Mathf.Abs(angle))
            : 0f;
    }

    internal static float WalkerTranslation(float angle, Vector3 toTarget, float step, float translationSpeed)
    {
        return Mathf.Abs(angle) < 1f ? Mathf.Min(step * translationSpeed, toTarget.magnitude) : 0f;
    }

    internal static float ResetWalkerRotation(ref float remaining, float step, float rotationSpeed)
    {
        float rotation = step * rotationSpeed;
        if (rotation >= remaining)
        {
            rotation = remaining;
            remaining = 0f;
        }
        else
        {
            remaining -= rotation;
        }
        return rotation;
    }

    internal static bool TryGetResetInjection(float injected, float remainingPhysical, float deltaDirection,
        out float rotation, out bool complete)
    {
        rotation = 0f;
        complete = false;
        if (Mathf.Abs(injected) >= 180f)
            return false;

        float remainingInjection = deltaDirection > 0f ? 180f - injected : -180f - injected;
        complete = Mathf.Abs(remainingInjection) <= Mathf.Abs(deltaDirection) || remainingPhysical == 0f;
        rotation = complete ? remainingInjection : deltaDirection;
        return true;
    }

    internal static bool ApproachesPoint(Vector2 position, Vector2 direction, Vector2 point, float buffer)
    {
        Vector2 offset = point - position;
        return offset.magnitude <= buffer && Vector2.Angle(offset, direction) < 89f;
    }

    internal static bool ApproachesPolygon(Vector2 position, Vector2 direction,
        IReadOnlyList<Vector2> polygon, float buffer)
    {
        for (int index = 0; index < polygon.Count; index++)
        {
            Vector2 start = polygon[index];
            Vector2 end = polygon[(index + 1) % polygon.Count];
            Vector2 edge = end - start;
            Vector2 toPosition = position - start;
            if (ApproachesPoint(position, direction, start, buffer))
                return true;

            float facing = Utilities.Cross(edge, direction);
            float side = Utilities.Cross(edge, toPosition);
            if (Mathf.Abs(side) / edge.magnitude <= buffer && Vector2.Dot(edge, toPosition) >= 0f &&
                Vector2.Dot(-edge, position - end) >= 0f && Mathf.Abs(facing) > 1e-3f &&
                Mathf.Sign(facing) != Mathf.Sign(side))
                return true;
        }
        return false;
    }

    private static Vector2 ClosestPoint(Vector2 point, Vector2 start, Vector2 end)
    {
        Vector2 edge = end - start;
        if (Vector2.Dot(edge, point - start) > 0f && Vector2.Dot(-edge, point - end) > 0f)
            return start + edge.normalized * Vector2.Dot(edge, point - start) / edge.magnitude;
        return (point - start).magnitude <= (point - end).magnitude ? start : end;
    }

    internal static void AddRepulsion(Vector2 position, Vector2 point, ref float force, ref Vector2 gradient)
    {
        Vector2 offset = position - point;
        force += 1f / offset.magnitude;
        float squaredDistance = Mathf.Pow(offset.x, 2f) + Mathf.Pow(offset.y, 2f);
        gradient += Mathf.Pow(squaredDistance, -1.5f) * offset;
    }

    internal static void AddBoundaryRepulsion(Vector2 position, IReadOnlyList<Vector2> polygon,
        ref float force, ref Vector2 gradient)
    {
        for (int index = 0; index < polygon.Count; index++)
        {
            Vector2 closest = ClosestPoint(position, polygon[index], polygon[(index + 1) % polygon.Count]);
            AddRepulsion(position, closest, ref force, ref gradient);
        }
    }

    internal static void AddObstacleRepulsion(Vector2 position, IReadOnlyList<Vector2> polygon,
        ref float force, ref Vector2 gradient)
    {
        Vector2 closest = Vector2.zero;
        float minimumDistance = float.MaxValue;
        for (int index = 0; index < polygon.Count; index++)
        {
            Vector2 point = ClosestPoint(position, polygon[index], polygon[(index + 1) % polygon.Count]);
            float distance = (position - point).magnitude;
            if (distance < minimumDistance)
            {
                closest = point;
                minimumDistance = distance;
            }
        }
        AddRepulsion(position, closest, ref force, ref gradient);
    }

    internal static void GetThomasInjections(Vector2 gradient, Vector3 physicalDirection, Vector3 displacement,
        float deltaDirection, float step, float minimumTranslationGain, float minimumRotationGain,
        float maximumRotationGain, float curvatureRadius, out Vector3 translation, out float rotation,
        out bool usesRotationGain)
    {
        translation = Vector2.Dot(gradient, Utilities.FlattenedDir2D(physicalDirection)) < 0f
            ? -minimumTranslationGain * displacement
            : Vector3.zero;
        int steeringDirection = -(int)Mathf.Sign(Utilities.GetSignedAngle(physicalDirection, Utilities.UnFlatten(gradient)));
        float curvature = steeringDirection * Mathf.Min(Mathf.Rad2Deg * (displacement.magnitude / curvatureRadius), 15f * step);
        float rotationGain = deltaDirection * steeringDirection < 0f ? minimumRotationGain : maximumRotationGain;
        float proposedRotation = steeringDirection * Mathf.Min(Mathf.Abs(deltaDirection * rotationGain), 30f * step);
        usesRotationGain = Mathf.Abs(proposedRotation) > Mathf.Abs(curvature);
        rotation = usesRotationGain ? proposedRotation : curvature;
    }
}
