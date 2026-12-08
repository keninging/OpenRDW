using System;
using System.Collections.Generic;
using UnityEngine;

internal static class KeyboardTourStateMonitor
{
    internal static TourGuidanceState Capture(GlobalConfiguration configuration, RedirectionManager redirection)
    {
        if (configuration == null)
            throw new ArgumentNullException(nameof(configuration));
        if (redirection == null || redirection.headTransform == null || redirection.trackingSpace == null)
            throw new InvalidOperationException("Keyboard Guidance requires an initialized avatar and tracking space.");
        if (configuration.movementController != GlobalConfiguration.MovementController.Keyboard)
            throw new InvalidOperationException("Keyboard Guidance state capture is available only in Keyboard mode.");

        Transform head = redirection.headTransform;
        Vector2 virtualPosition = ToPlanarPosition(head.position);
        Vector2 physicalPosition = ToTrackingSpacePosition(redirection.trackingSpace, head.position);
        if (!IsFinite(virtualPosition) || !IsFinite(physicalPosition))
            throw new InvalidOperationException("Keyboard Guidance requires finite world and physical positions.");

        Vector2 virtualDirection = GetPlanarHeading(head.forward, head.right);
        Vector2 physicalDirection = GetPlanarHeading(
            Utilities.GetRelativeDirection(head.forward, redirection.trackingSpace),
            Utilities.GetRelativeDirection(head.right, redirection.trackingSpace));
        // The keyboard controller records the actual physical input step and its own elapsed time
        // before OpenRDW caches the post-redirection position as the previous position.
        float speed = redirection.inReset ? 0f : redirection.keyboardController?.TourSpeedMetersPerSecond ?? 0f;
        bool moving = !redirection.inReset && redirection.keyboardController?.TourMoving == true;
        float? clearance = TryMeasureCurrentClearance(physicalPosition,
            configuration.trackingSpacePoints, configuration.obstaclePolygons, out float measuredClearance)
            ? measuredClearance
            : (float?)null;

        return new TourGuidanceState
        {
            virtualPositionMeters = ToPosition(virtualPosition),
            virtualHeadingDegrees = HeadingDegrees(virtualDirection),
            physicalPositionMeters = ToPosition(physicalPosition),
            physicalHeadingDegrees = HeadingDegrees(physicalDirection),
            speedMetersPerSecond = IsFinite(speed) ? speed : 0f,
            moving = moving,
            inReset = redirection.inReset,
            resetJustEnded = redirection.ifJustEndReset && redirection.ResetEventVersion > 0,
            resetEventVersion = redirection.ResetEventVersion,
            clearanceMeters = clearance
        };
    }

    internal static bool TryMeasureCurrentClearance(Vector2 position, IReadOnlyList<Vector2> boundary,
        IReadOnlyList<List<Vector2>> obstacles, out float clearance) =>
        TryMeasureStepClearance(position, position, boundary, obstacles, out clearance);

    internal static bool TryMeasureStepClearance(Vector2 from, Vector2 to, IReadOnlyList<Vector2> boundary,
        IReadOnlyList<IReadOnlyList<Vector2>> obstacles, out float clearance)
    {
        clearance = 0f;
        if (!IsFinite(from) || !IsFinite(to) || boundary == null || boundary.Count < 3 || obstacles == null)
            return false;

        foreach (Vector2 point in boundary)
        {
            if (!IsFinite(point.x) || !IsFinite(point.y))
                return false;
        }
        foreach (IReadOnlyList<Vector2> obstacle in obstacles)
        {
            if (obstacle == null || obstacle.Count < 3)
                return false;
            foreach (Vector2 point in obstacle)
            {
                if (!IsFinite(point.x) || !IsFinite(point.y))
                    return false;
            }
        }

        clearance = RDWClearance.MeasureStep(from, to, boundary, obstacles);
        return IsFinite(clearance);
    }

    internal static float CalculateSpeed(Vector2 from, Vector2 to, float deltaTime)
    {
        if (!(deltaTime > 0f) || !IsFinite(deltaTime) || !IsFinite(from) || !IsFinite(to))
            return 0f;

        float speed = Vector2.Distance(from, to) / deltaTime;
        return IsFinite(speed) ? speed : 0f;
    }

    private static Vector2 GetPlanarHeading(Vector3 forward, Vector3 right)
    {
        Vector2 projectedForward = ToPlanarPosition(forward);
        Vector2 projectedRight = ToPlanarPosition(right);
        if (!IsFinite(projectedForward) || !IsFinite(projectedRight))
            throw new InvalidOperationException("Keyboard Guidance requires finite heading directions.");

        // When the keyboard camera points vertically, its horizontal right axis still defines yaw.
        if (projectedForward.sqrMagnitude < 1e-6f)
            projectedForward = new Vector2(-projectedRight.y, projectedRight.x);
        if (projectedForward.sqrMagnitude < 1e-6f)
            throw new InvalidOperationException("Keyboard Guidance could not determine a planar heading.");

        return projectedForward.normalized;
    }

    internal static float HeadingDegrees(Vector2 direction)
    {
        if (direction.sqrMagnitude <= 0f || !IsFinite(direction.x) || !IsFinite(direction.y))
            return 0f;
        direction.Normalize();
        return Mathf.Atan2(direction.x, direction.y) * Mathf.Rad2Deg;
    }

    internal static Vector2 ToPlanarPosition(Vector3 position) => new Vector2(position.x, position.z);

    internal static Vector2 ToTrackingSpacePosition(Transform trackingSpace, Vector3 worldPosition)
    {
        return Utilities.FlattenedPos2D(Utilities.GetRelativePosition(Utilities.FlattenedPos3D(worldPosition), trackingSpace));
    }

    internal static Vector2 ToTrackingSpaceDirection(Transform trackingSpace, Vector3 worldDirection)
    {
        return Utilities.FlattenedDir2D(Utilities.GetRelativeDirection(worldDirection, trackingSpace));
    }

    private static TourGuidancePosition ToPosition(Vector2 position) =>
        new TourGuidancePosition { x = position.x, z = position.y };

    private static bool IsFinite(Vector2 value) => IsFinite(value.x) && IsFinite(value.y);

    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
