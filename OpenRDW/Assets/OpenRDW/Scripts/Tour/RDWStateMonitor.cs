using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Identifies the motion assumption used by the route predictor. The value is
/// part of a prediction result so that estimates from an automatic walker and
/// estimates from a real-input waypoint follower cannot be mixed silently.
/// </summary>
public enum RDWMotionModel
{
    AutoPilotShadow,
    KeyboardWaypoint,
    HmdWaypoint
}

public static class RDWMotionModelIds
{
    public const string AutoPilotShadow = "autopilot.shadow.v1";
    public const string KeyboardWaypoint = "keyboard.waypoint.v1";
    public const string HmdWaypoint = "hmd.waypoint.v1";

    public static string ToId(RDWMotionModel model)
    {
        switch (model)
        {
            case RDWMotionModel.AutoPilotShadow:
                return AutoPilotShadow;
            case RDWMotionModel.KeyboardWaypoint:
                return KeyboardWaypoint;
            case RDWMotionModel.HmdWaypoint:
                return HmdWaypoint;
            default:
                throw new ArgumentOutOfRangeException(nameof(model), model, "Unknown RDW motion model.");
        }
    }
}

public sealed class RDWSnapshot
{
    internal readonly RDWSimulationState State;
    internal readonly IReadOnlyList<Vector2> Boundary;
    internal readonly IReadOnlyList<IReadOnlyList<Vector2>> Obstacles;
    internal readonly float Step;
    internal readonly float TranslationSpeed;
    internal readonly float RotationSpeed;
    internal readonly float MinimumTranslationGain;
    internal readonly float MinimumRotationGain;
    internal readonly float MaximumRotationGain;
    internal readonly float CurvatureRadius;
    internal readonly float ResetBuffer;
    internal readonly float ArrivalThreshold;

    public RDWMotionModel MotionModel { get; }
    public string MotionModelId => RDWMotionModelIds.ToId(MotionModel);

    public Vector2 PhysicalPosition => Utilities.FlattenedPos2D(State.GetPhysicalPosition(State.HeadPosition));
    public Vector2 PhysicalDirection => Utilities.FlattenedDir2D(State.GetPhysicalDirection(State.HeadDirection));
    public Vector2 VirtualPosition => Utilities.FlattenedPos2D(State.HeadPosition);
    public Vector2 VirtualDirection => Utilities.FlattenedDir2D(State.HeadDirection);
    public bool InReset => State.InReset;

    internal RDWSnapshot(RedirectionManager manager) : this(manager, RDWMotionModel.AutoPilotShadow)
    {
    }

    internal RDWSnapshot(RedirectionManager manager, RDWMotionModel motionModel,
        float? translationSpeed = null, float? rotationSpeed = null, float? arrivalThreshold = null)
    {
        var configuration = manager.globalConfiguration;
        MotionModel = motionModel;
        State = new RDWSimulationState
        {
            HeadPosition = Utilities.FlattenedPos3D(manager.headTransform.position),
            HeadRotation = manager.headTransform.rotation,
            CachedHeadPosition = manager.currPos,
            CachedHeadDirection = manager.currDir,
            CachedPhysicalPosition = Utilities.FlattenedPos2D(manager.currPosReal),
            CachedPhysicalDirection = Utilities.FlattenedPos2D(manager.currDirReal),
            PreviousHeadPosition = manager.prevPos,
            PreviousHeadDirection = manager.prevDir,
            TrackingPosition = manager.trackingSpace.position,
            TrackingRotation = manager.trackingSpace.rotation,
            AvatarRotation = manager.transform.rotation,
            InReset = manager.inReset,
            JustEndedReset = manager.ifJustEndReset,
            SamePositionTime = manager.SamePositionTime
        };
        Boundary = Array.AsReadOnly(configuration.trackingSpacePoints.ToArray());
        List<List<Vector2>> sourceObstacles = configuration.obstaclePolygons;
        var obstacles = new IReadOnlyList<Vector2>[sourceObstacles.Count];
        for (int index = 0; index < obstacles.Length; index++)
            obstacles[index] = Array.AsReadOnly(sourceObstacles[index].ToArray());
        Obstacles = Array.AsReadOnly(obstacles);

        Step = 1f / configuration.targetFPS;
        TranslationSpeed = translationSpeed ?? configuration.translationSpeed;
        RotationSpeed = rotationSpeed ?? configuration.rotationSpeed;
        MinimumTranslationGain = configuration.MIN_TRANS_GAIN;
        MinimumRotationGain = configuration.MIN_ROT_GAIN;
        MaximumRotationGain = configuration.MAX_ROT_GAIN;
        CurvatureRadius = configuration.CURVATURE_RADIUS;
        ResetBuffer = configuration.RESET_TRIGGER_BUFFER;
        ArrivalThreshold = arrivalThreshold ?? configuration.distanceToWaypointThreshold;
    }
}

public static class RDWStateMonitor
{
    public static RDWSnapshot Capture(RedirectionManager manager)
    {
        if (manager == null)
            throw new ArgumentNullException(nameof(manager));

        GlobalConfiguration configuration = manager.globalConfiguration;
        if (!HasCommonState(manager, configuration) ||
            configuration.movementController != GlobalConfiguration.MovementController.AutoPilot ||
            !configuration.useSimulationTime || !(manager.redirector is ThomasAPF_Redirector) ||
            !(manager.resetter is TwoOneTurnResetter))
            throw new InvalidOperationException("The tour predictor requires an initialized single-avatar fixed-step AutoPilot with ThomasAPF and TwoOneTurn.");

        ValidateMotionParameters(configuration);
        return new RDWSnapshot(manager, RDWMotionModel.AutoPilotShadow);
    }

    /// <summary>
    /// Captures a value-only shadow state for any supported input mode. The
    /// existing <see cref="Capture"/> method remains strict and is reserved
    /// for the AutoPilot experiment predictor. This entry point is used by
    /// shared route evaluation, where the input mode supplies the motion
    /// assumption and the evaluator remains independent of live input.
    /// </summary>
    public static RDWSnapshot CaptureForTour(RedirectionManager manager, RDWMotionModel motionModel,
        float? translationSpeed = null, float? rotationSpeed = null, float? arrivalThreshold = null)
    {
        if (manager == null)
            throw new ArgumentNullException(nameof(manager));

        GlobalConfiguration configuration = manager.globalConfiguration;
        if (!HasCommonState(manager, configuration))
            throw new InvalidOperationException("The tour predictor requires an initialized single-avatar tracking state.");

        if (motionModel == RDWMotionModel.AutoPilotShadow)
        {
            return Capture(manager);
        }
        else if (motionModel == RDWMotionModel.KeyboardWaypoint &&
                 configuration.movementController != GlobalConfiguration.MovementController.Keyboard)
        {
            throw new InvalidOperationException("The Keyboard waypoint model requires Keyboard movement mode.");
        }
        else if (motionModel == RDWMotionModel.HmdWaypoint &&
                 configuration.movementController != GlobalConfiguration.MovementController.HMD)
        {
            throw new InvalidOperationException("The HMD waypoint model requires HMD movement mode.");
        }

        ValidateMotionParameters(configuration);
        if (!Enum.IsDefined(typeof(RDWMotionModel), motionModel) ||
            !(manager.redirector is ThomasAPF_Redirector) || !(manager.resetter is TwoOneTurnResetter) ||
            !IsPositive(translationSpeed ?? configuration.translationSpeed) ||
            !IsPositive(rotationSpeed ?? configuration.rotationSpeed) ||
            !IsPositive(arrivalThreshold ?? configuration.distanceToWaypointThreshold))
            throw new InvalidOperationException("Waypoint scenarios require ThomasAPF, TwoOneTurn and positive motion parameters.");
        return new RDWSnapshot(manager, motionModel, translationSpeed, rotationSpeed, arrivalThreshold);
    }

    private static bool HasCommonState(RedirectionManager manager, GlobalConfiguration configuration)
    {
        return manager != null && manager.headTransform != null && manager.trackingSpace != null &&
            configuration != null && IsPositive(configuration.targetFPS) &&
            configuration.redirectedAvatars?.Count == 1 &&
            configuration.trackingSpacePoints != null && configuration.trackingSpacePoints.Count >= 3 &&
            configuration.obstaclePolygons != null;
    }

    private static void ValidateMotionParameters(GlobalConfiguration configuration)
    {
        if (!IsPositive(configuration.translationSpeed) || !IsPositive(configuration.rotationSpeed) ||
            !IsPositive(configuration.CURVATURE_RADIUS) || !IsPositive(configuration.distanceToWaypointThreshold) ||
            !IsFinite(configuration.MIN_TRANS_GAIN) || !IsFinite(configuration.MIN_ROT_GAIN) ||
            !IsFinite(configuration.MAX_ROT_GAIN) || !IsFinite(configuration.RESET_TRIGGER_BUFFER) ||
            configuration.RESET_TRIGGER_BUFFER < 0f || !IsFinitePolygon(configuration.trackingSpacePoints))
            throw new InvalidOperationException("The tour predictor requires valid motion parameters and physical geometry.");
        foreach (var polygon in configuration.obstaclePolygons)
        {
            if (!IsFinitePolygon(polygon))
                throw new InvalidOperationException("The tour predictor requires valid physical obstacle polygons.");
        }
    }

    private static bool IsPositive(float value) => value > 0f && IsFinite(value);

    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    private static bool IsFinitePolygon(IReadOnlyList<Vector2> polygon)
    {
        if (polygon == null || polygon.Count < 3)
            return false;
        foreach (Vector2 point in polygon)
        {
            if (!IsFinite(point.x) || !IsFinite(point.y))
                return false;
        }
        return true;
    }
}

internal struct RDWSimulationState
{
    internal Vector3 HeadPosition;
    internal Quaternion HeadRotation;
    internal Vector3 CachedHeadPosition;
    internal Vector3 CachedHeadDirection;
    internal Vector2 CachedPhysicalPosition;
    internal Vector2 CachedPhysicalDirection;
    internal Vector3 PreviousHeadPosition;
    internal Vector3 PreviousHeadDirection;
    internal Vector3 TrackingPosition;
    internal Quaternion TrackingRotation;
    internal Quaternion AvatarRotation;
    internal bool InReset;
    internal bool JustEndedReset;
    internal float SamePositionTime;
    internal float ResetTurnRemaining;
    internal float ResetTurnInjected;

    internal Vector3 HeadDirection => Utilities.FlattenedDir3D(HeadRotation * Vector3.forward);

    internal Vector3 GetPhysicalPosition(Vector3 virtualPosition)
    {
        return Quaternion.Inverse(TrackingRotation) * (virtualPosition - TrackingPosition);
    }

    internal Vector3 GetPhysicalDirection(Vector3 virtualDirection)
    {
        return Utilities.FlattenedDir3D(Quaternion.Inverse(AvatarRotation) * virtualDirection);
    }

    internal void RotateHead(float rotation)
    {
        if (rotation != 0f)
            HeadRotation = (Quaternion.AngleAxis(rotation, Vector3.up) * HeadRotation).normalized;
    }

    internal void RotateAvatar(float rotation)
    {
        if (rotation == 0f)
            return;

        Quaternion turn = Quaternion.AngleAxis(rotation, Vector3.up);
        TrackingPosition = HeadPosition + turn * (TrackingPosition - HeadPosition);
        TrackingRotation = (turn * TrackingRotation).normalized;
        AvatarRotation = (turn * AvatarRotation).normalized;
        RotateHead(rotation);
    }
}
