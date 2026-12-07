using System;
using System.Collections.Generic;
using UnityEngine;

public sealed class RDWRouteEvaluation
{
    public bool Feasible => Failure == null;
    public string Failure { get; internal set; }
    public int ResetCount => ResetSteps.Count;
    public float MinimumClearance { get; internal set; }
    public float SimulatedSeconds { get; internal set; }
    public int CompletedSteps { get; internal set; }
    public Vector2 FinalPhysicalPosition { get; internal set; }
    public Vector2 FinalPhysicalDirection { get; internal set; }
    public IReadOnlyList<int> SegmentResetCounts { get; internal set; }
    public IReadOnlyList<int> ResetSteps { get; internal set; }
    public IReadOnlyList<int> ArrivalSteps { get; internal set; }
}

public static class RDWRouteEvaluator
{
    private const float MaximumSimulatedSeconds = 180f;

    public static RDWRouteEvaluation Evaluate(RDWSnapshot snapshot,
        IReadOnlyList<IReadOnlyList<Vector2>> segments, float speedMultiplier)
    {
        if (snapshot == null)
            throw new ArgumentNullException(nameof(snapshot));
        if (snapshot.InReset)
            throw new ArgumentException("Capture the prediction state outside a Reset.", nameof(snapshot));
        if (segments == null || segments.Count == 0)
            throw new ArgumentException("A prediction requires at least one segment.", nameof(segments));
        foreach (var segment in segments)
        {
            if (segment == null || segment.Count == 0)
                throw new ArgumentException("Every segment requires a destination waypoint.", nameof(segments));
        }
        if (speedMultiplier <= 0f || float.IsNaN(speedMultiplier) || float.IsInfinity(speedMultiplier))
            throw new ArgumentOutOfRangeException(nameof(speedMultiplier));

        RDWSimulationState state = snapshot.State;
        var resetSteps = new List<int>();
        var arrivalSteps = new List<int>(segments.Count);
        var segmentResetCounts = new int[segments.Count];
        var result = new RDWRouteEvaluation
        {
            ResetSteps = resetSteps.AsReadOnly(),
            ArrivalSteps = arrivalSteps.AsReadOnly(),
            SegmentResetCounts = Array.AsReadOnly(segmentResetCounts),
            MinimumClearance = GetSignedClearance(snapshot),
            FinalPhysicalPosition = snapshot.PhysicalPosition,
            FinalPhysicalDirection = snapshot.PhysicalDirection
        };

        if (!IsSafe(result.MinimumClearance))
        {
            result.Failure = "Simulation starts outside the physical walkable area.";
            return result;
        }

        int segmentIndex = 0;
        int waypointIndex = 0;
        int maximumSteps = Mathf.RoundToInt(MaximumSimulatedSeconds / snapshot.Step);
        float translationSpeed = snapshot.TranslationSpeed * speedMultiplier;
        Vector2 lastPhysicalPosition = result.FinalPhysicalPosition;
        for (int stepIndex = 1; stepIndex <= maximumSteps; stepIndex++)
        {
            if (state.SamePositionTime > RedirectionManager.MaxSamePosTime)
            {
                result.Failure = "Simulation exceeded the AutoPilot stationary timeout.";
                return result;
            }

            var segment = segments[segmentIndex];
            Vector2 target = segment[waypointIndex];
            bool startedInReset = state.InReset;
            Move(ref state, snapshot, target, translationSpeed);
            bool resetTriggered = Redirect(ref state, snapshot);

            if (resetTriggered)
            {
                resetSteps.Add(stepIndex);
                segmentResetCounts[segmentIndex]++;
            }

            result.CompletedSteps = stepIndex;
            result.SimulatedSeconds = stepIndex * snapshot.Step;
            Vector2 physicalPosition = Utilities.FlattenedPos2D(state.GetPhysicalPosition(state.HeadPosition));
            result.FinalPhysicalPosition = physicalPosition;
            result.FinalPhysicalDirection = Utilities.FlattenedDir2D(state.GetPhysicalDirection(state.HeadDirection));

            // Include the physical motion between samples, including transient boundary contact.
            float movementClearance = RDWClearance.MeasureStep(lastPhysicalPosition, state.CachedPhysicalPosition,
                snapshot.Boundary, snapshot.Obstacles);
            float injectionClearance = RDWClearance.MeasureStep(state.CachedPhysicalPosition, physicalPosition,
                snapshot.Boundary, snapshot.Obstacles);
            float stepClearance = Mathf.Min(movementClearance, injectionClearance);
            result.MinimumClearance = Mathf.Min(result.MinimumClearance, stepClearance);
            if (!IsSafe(stepClearance))
            {
                result.Failure = "Simulation contacted the tracking boundary or a physical obstacle.";
                return result;
            }
            lastPhysicalPosition = physicalPosition;

            if (startedInReset || resetTriggered || state.InReset ||
                Vector2.Distance(Utilities.FlattenedPos2D(state.HeadPosition), target) >= snapshot.ArrivalThreshold)
                continue;

            waypointIndex++;
            if (waypointIndex < segment.Count)
                continue;

            arrivalSteps.Add(stepIndex);
            segmentIndex++;
            if (segmentIndex == segments.Count)
                return result;
            waypointIndex = 0;
        }

        result.Failure = "Simulation exceeded the 180 second prediction horizon.";
        return result;
    }

    public static float GetSignedClearance(RDWSnapshot snapshot)
    {
        Vector2 position = snapshot.PhysicalPosition;
        return RDWClearance.MeasureStep(position, position, snapshot.Boundary, snapshot.Obstacles);
    }

    public static float GetSignedClearance(Vector2 physicalPosition, IReadOnlyList<Vector2> boundary,
        IReadOnlyList<IReadOnlyList<Vector2>> obstacles)
    {
        return RDWClearance.MeasureStep(physicalPosition, physicalPosition, boundary, obstacles);
    }

    private static bool IsSafe(float clearance)
    {
        return clearance > 0f && !float.IsInfinity(clearance);
    }

    private static bool ApproachesObstacle(RDWSnapshot snapshot, Vector2 position, Vector2 direction)
    {
        if (RDWPredictionMath.ApproachesPolygon(position, direction, snapshot.Boundary, snapshot.ResetBuffer))
            return true;
        foreach (var obstacle in snapshot.Obstacles)
        {
            if (RDWPredictionMath.ApproachesPolygon(position, direction, obstacle, snapshot.ResetBuffer))
                return true;
        }
        return false;
    }

    private static void Move(ref RDWSimulationState state, RDWSnapshot snapshot, Vector2 target, float speed)
    {
        if (state.InReset)
        {
            state.RotateHead(RDWPredictionMath.ResetWalkerRotation(ref state.ResetTurnRemaining,
                snapshot.Step, snapshot.RotationSpeed));
            return;
        }
        if (ApproachesObstacle(snapshot, state.CachedPhysicalPosition, state.CachedPhysicalDirection))
            return;

        Vector3 toTarget = Utilities.UnFlatten(target) - state.CachedHeadPosition;
        float angle = Utilities.GetSignedAngle(Utilities.FlattenedDir3D(state.CachedHeadDirection), toTarget);
        state.RotateHead(RDWPredictionMath.WalkerRotation(angle, toTarget, snapshot.Step, snapshot.RotationSpeed));
        float distance = RDWPredictionMath.WalkerTranslation(angle, toTarget, snapshot.Step, speed);
        state.HeadPosition += distance * Utilities.FlattenedDir3D(state.CachedHeadDirection);
    }

    private static bool Redirect(ref RDWSimulationState state, RDWSnapshot snapshot)
    {
        state.CachedHeadPosition = state.HeadPosition;
        state.CachedHeadDirection = state.HeadDirection;
        state.CachedPhysicalPosition = Utilities.FlattenedPos2D(state.GetPhysicalPosition(state.HeadPosition));
        Vector3 physicalDirection = state.GetPhysicalDirection(state.CachedHeadDirection);
        state.CachedPhysicalDirection = Utilities.FlattenedPos2D(physicalDirection);
        Vector3 displacement = state.CachedHeadPosition - state.PreviousHeadPosition;
        float deltaDirection = Utilities.GetSignedAngle(state.PreviousHeadDirection, state.CachedHeadDirection);
        state.SamePositionTime = !state.InReset && state.CachedHeadPosition.Equals(state.PreviousHeadPosition)
            ? state.SamePositionTime + snapshot.Step
            : 0f;

        bool triggered = !state.InReset && !state.JustEndedReset &&
            ApproachesObstacle(snapshot, state.CachedPhysicalPosition, state.CachedPhysicalDirection);
        if (triggered)
        {
            state.InReset = true;
            state.ResetTurnRemaining = 180f;
            state.ResetTurnInjected = 0f;
        }

        if (state.InReset)
        {
            if (RDWPredictionMath.TryGetResetInjection(state.ResetTurnInjected, state.ResetTurnRemaining,
                deltaDirection, out float rotation, out bool complete))
            {
                state.RotateAvatar(rotation);
                state.ResetTurnInjected += rotation;
                if (complete)
                {
                    state.InReset = false;
                    state.JustEndedReset = true;
                }
            }
        }
        else
        {
            float force = 0f;
            Vector2 gradient = Vector2.zero;
            RDWPredictionMath.AddBoundaryRepulsion(state.CachedPhysicalPosition, snapshot.Boundary, ref force, ref gradient);
            foreach (var obstacle in snapshot.Obstacles)
                RDWPredictionMath.AddObstacleRepulsion(state.CachedPhysicalPosition, obstacle, ref force, ref gradient);

            RDWPredictionMath.GetThomasInjections(gradient.normalized, physicalDirection, displacement,
                deltaDirection, snapshot.Step, snapshot.MinimumTranslationGain, snapshot.MinimumRotationGain,
                snapshot.MaximumRotationGain, snapshot.CurvatureRadius, out Vector3 translation,
                out float rotation, out _);
            state.HeadPosition += translation;
            state.TrackingPosition += translation;
            state.RotateAvatar(rotation);
            state.JustEndedReset = false;
        }

        state.PreviousHeadPosition = state.HeadPosition;
        state.PreviousHeadDirection = state.HeadDirection;
        return triggered;
    }
}
