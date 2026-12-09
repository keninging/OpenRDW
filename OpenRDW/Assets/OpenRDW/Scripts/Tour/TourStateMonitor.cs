using System;
using UnityEngine;

/// <summary>
/// Captures the common live tour state shared by AutoPilot, Keyboard and HMD.
/// The input controller only changes how the current pose is produced. Tour
/// planning consumes the same coordinate frames and lifecycle fields.
/// </summary>
internal sealed class TourRuntimeSnapshot
{
    public TourGuidanceState Pose { get; }
    public RDWMotionModel MotionModel { get; }
    public TourSegment Segment { get; }
    public int WaypointIndex { get; }
    public int Step { get; }
    public float ElapsedSeconds { get; }
    public int StateVersion { get; }

    public TourRuntimeSnapshot(TourGuidanceState pose, RDWMotionModel motionModel, TourSegment segment,
        int waypointIndex, int step, float elapsedSeconds, int stateVersion)
    {
        Pose = pose;
        MotionModel = motionModel;
        Segment = segment;
        WaypointIndex = waypointIndex;
        Step = step;
        ElapsedSeconds = elapsedSeconds;
        StateVersion = stateVersion;
    }
}

internal static class TourStateMonitor
{
    internal static RDWMotionModel MotionModel(GlobalConfiguration.MovementController controller)
    {
        switch (controller)
        {
            case GlobalConfiguration.MovementController.AutoPilot: return RDWMotionModel.AutoPilotShadow;
            case GlobalConfiguration.MovementController.Keyboard: return RDWMotionModel.KeyboardWaypoint;
            case GlobalConfiguration.MovementController.HMD: return RDWMotionModel.HmdWaypoint;
            default: throw new ArgumentOutOfRangeException(nameof(controller));
        }
    }

    internal static TourRuntimeSnapshot Capture(GlobalConfiguration configuration, MovementManager movement,
        int step, float elapsedSeconds, int stateVersion) =>
        new TourRuntimeSnapshot(Capture(configuration, movement.redirectionManager),
            MotionModel(configuration.movementController), movement.TourSegment, movement.waypointIterator,
            step, elapsedSeconds, stateVersion);

    internal static bool IsPoseCurrent(TourGuidanceState captured, TourGuidanceState live)
    {
        const float positionTolerance = 0.15f;
        const float headingTolerance = 15f;
        var from = new Vector2(captured.physicalPositionMeters.x, captured.physicalPositionMeters.z);
        var to = new Vector2(live.physicalPositionMeters.x, live.physicalPositionMeters.z);
        return Vector2.Distance(from, to) <= positionTolerance &&
            Mathf.Abs(Mathf.DeltaAngle(captured.physicalHeadingDegrees, live.physicalHeadingDegrees)) <= headingTolerance;
    }

    internal static TourGuidanceState Capture(GlobalConfiguration configuration, RedirectionManager redirection)
    {
        if (configuration == null)
            throw new ArgumentNullException(nameof(configuration));
        if (redirection == null || redirection.headTransform == null || redirection.trackingSpace == null)
            throw new InvalidOperationException("Tour state capture requires an initialized avatar and tracking space.");

        Transform head = redirection.headTransform;
        Vector2 virtualPosition = KeyboardTourStateMonitor.ToPlanarPosition(head.position);
        Vector2 physicalPosition = KeyboardTourStateMonitor.ToTrackingSpacePosition(redirection.trackingSpace,
            head.position);
        if (!IsFinite(virtualPosition) || !IsFinite(physicalPosition))
            throw new InvalidOperationException("Tour state capture requires finite world and physical positions.");

        Vector2 virtualDirection = PlanarHeading(head.forward, head.right);
        Vector2 physicalDirection = PlanarHeading(
            Utilities.GetRelativeDirection(head.forward, redirection.trackingSpace),
            Utilities.GetRelativeDirection(head.right, redirection.trackingSpace));

        float speed = 0f;
        bool moving = false;
        if (!redirection.inReset)
        {
            if (configuration.movementController == GlobalConfiguration.MovementController.Keyboard &&
                redirection.keyboardController != null)
            {
                speed = redirection.keyboardController.TourSpeedMetersPerSecond;
                moving = redirection.keyboardController.TourMoving;
            }
            else
            {
                float deltaTime = redirection.GetDeltaTime();
                speed = KeyboardTourStateMonitor.CalculateSpeed(
                    Vector2.zero, Utilities.FlattenedPos2D(redirection.deltaPos), deltaTime);
                moving = speed > 0.05f || Mathf.Abs(redirection.deltaDir) > 0.01f;
            }
        }

        float? clearance = KeyboardTourStateMonitor.TryMeasureCurrentClearance(physicalPosition,
            configuration.trackingSpacePoints, configuration.obstaclePolygons, out float measuredClearance)
            ? measuredClearance
            : (float?)null;

        return new TourGuidanceState
        {
            virtualPositionMeters = new TourGuidancePosition { x = virtualPosition.x, z = virtualPosition.y },
            virtualHeadingDegrees = KeyboardTourStateMonitor.HeadingDegrees(virtualDirection),
            physicalPositionMeters = new TourGuidancePosition { x = physicalPosition.x, z = physicalPosition.y },
            physicalHeadingDegrees = KeyboardTourStateMonitor.HeadingDegrees(physicalDirection),
            speedMetersPerSecond = IsFinite(speed) ? speed : 0f,
            moving = moving,
            inReset = redirection.inReset,
            resetJustEnded = redirection.ifJustEndReset && redirection.ResetEventVersion > 0,
            resetEventVersion = redirection.ResetEventVersion,
            clearanceMeters = clearance
        };
    }

    private static Vector2 PlanarHeading(Vector3 forward, Vector3 right)
    {
        Vector2 projectedForward = KeyboardTourStateMonitor.ToPlanarPosition(forward);
        Vector2 projectedRight = KeyboardTourStateMonitor.ToPlanarPosition(right);
        if (!IsFinite(projectedForward) || !IsFinite(projectedRight))
            throw new InvalidOperationException("Tour state capture requires finite heading directions.");
        if (projectedForward.sqrMagnitude < 1e-6f)
            projectedForward = new Vector2(-projectedRight.y, projectedRight.x);
        if (projectedForward.sqrMagnitude < 1e-6f)
            throw new InvalidOperationException("Tour state capture could not determine a planar heading.");
        return projectedForward.normalized;
    }

    private static bool IsFinite(Vector2 value) => IsFinite(value.x) && IsFinite(value.y);
    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
