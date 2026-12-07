using System;
using System.Collections.Generic;
using UnityEngine;

public sealed class RDWSnapshot
{
    internal readonly RDWSimulationState State;
    internal readonly Vector2[] Boundary;
    internal readonly Vector2[][] Obstacles;
    internal readonly float Step;
    internal readonly float TranslationSpeed;
    internal readonly float RotationSpeed;
    internal readonly float MinimumTranslationGain;
    internal readonly float MinimumRotationGain;
    internal readonly float MaximumRotationGain;
    internal readonly float CurvatureRadius;
    internal readonly float ResetBuffer;
    internal readonly float ArrivalThreshold;

    public Vector2 PhysicalPosition => Utilities.FlattenedPos2D(State.GetPhysicalPosition(State.HeadPosition));
    public Vector2 PhysicalDirection => Utilities.FlattenedDir2D(State.GetPhysicalDirection(State.HeadDirection));
    public Vector2 VirtualPosition => Utilities.FlattenedPos2D(State.HeadPosition);
    public Vector2 VirtualDirection => Utilities.FlattenedDir2D(State.HeadDirection);
    public bool InReset => State.InReset;

    internal RDWSnapshot(RedirectionManager manager)
    {
        var configuration = manager.globalConfiguration;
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
        Boundary = configuration.trackingSpacePoints.ToArray();
        List<List<Vector2>> sourceObstacles = configuration.obstaclePolygons;
        Obstacles = new Vector2[sourceObstacles.Count][];
        for (int index = 0; index < Obstacles.Length; index++)
            Obstacles[index] = sourceObstacles[index].ToArray();

        Step = 1f / configuration.targetFPS;
        TranslationSpeed = configuration.translationSpeed;
        RotationSpeed = configuration.rotationSpeed;
        MinimumTranslationGain = configuration.MIN_TRANS_GAIN;
        MinimumRotationGain = configuration.MIN_ROT_GAIN;
        MaximumRotationGain = configuration.MAX_ROT_GAIN;
        CurvatureRadius = configuration.CURVATURE_RADIUS;
        ResetBuffer = configuration.RESET_TRIGGER_BUFFER;
        ArrivalThreshold = configuration.distanceToWaypointThreshold;
    }
}

public static class RDWStateMonitor
{
    public static RDWSnapshot Capture(RedirectionManager manager)
    {
        if (manager == null)
            throw new ArgumentNullException(nameof(manager));

        GlobalConfiguration configuration = manager.globalConfiguration;
        if (manager.headTransform == null || manager.trackingSpace == null || configuration == null ||
            configuration.movementController != GlobalConfiguration.MovementController.AutoPilot ||
            !configuration.useSimulationTime || configuration.targetFPS <= 0f || configuration.redirectedAvatars?.Count != 1 ||
            configuration.trackingSpacePoints == null || configuration.trackingSpacePoints.Count < 3 ||
            configuration.obstaclePolygons == null || !(manager.redirector is ThomasAPF_Redirector) ||
            !(manager.resetter is TwoOneTurnResetter))
            throw new InvalidOperationException("The tour predictor requires an initialized single-avatar fixed-step AutoPilot with ThomasAPF and TwoOneTurn.");

        return new RDWSnapshot(manager);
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
