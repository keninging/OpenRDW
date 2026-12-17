using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using UnityEngine;

public sealed class RDWRouteEvaluation
{
    public bool Feasible => Failure == null;
    public string Failure { get; internal set; }
    public bool ResourceExhausted { get; internal set; }
    public int ResetCount => ResetSteps.Count;
    public float MinimumClearance { get; internal set; }
    public RDWMotionModel MotionModel { get; internal set; }
    public string MotionModelId => RDWMotionModelIds.ToId(MotionModel);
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
    private const int MaximumSimulationSteps = 100_000;
    public static IReadOnlyList<float> BaselineSpeedMultipliers { get; } = Array.AsReadOnly(new[] { 0.9f, 1f, 1.1f });

    public static RDWRouteEvaluation Evaluate(RDWSnapshot snapshot,
        IReadOnlyList<IReadOnlyList<Vector2>> segments, float speedMultiplier, bool timeLimitEnabled = true,
        CancellationToken cancellationToken = default, long deadlineTimestamp = long.MaxValue)
    {
        ValidateRoute(snapshot, segments);
        if (speedMultiplier <= 0f || float.IsNaN(speedMultiplier) || float.IsInfinity(speedMultiplier))
            throw new ArgumentOutOfRangeException(nameof(speedMultiplier));
        return EvaluateScenario(snapshot, segments, speedMultiplier, cancellationToken, deadlineTimestamp, timeLimitEnabled);
    }

    /// <summary>
    /// Simulates the three legacy speed probes and an independently sampled speed for each scenario.
    /// Call on copied route data when running off the main thread. The deadline uses Stopwatch timestamps.
    /// </summary>
    public static RDWRoutePrediction Predict(RDWSnapshot snapshot, IReadOnlyList<IReadOnlyList<Vector2>> segments,
        RDWPredictionSettings settings, int? sampleCount = null, CancellationToken cancellationToken = default,
        long deadlineTimestamp = long.MaxValue, bool timeLimitEnabled = true)
    {
        var stopwatch = Stopwatch.StartNew();
        ValidateRoute(snapshot, segments);
        if (settings == null)
            throw new ArgumentNullException(nameof(settings));
        settings.ValidateSpeedRange();
        int requested = sampleCount ?? settings.SampleCount;
        if (requested < 1 || requested > RDWPredictionSettings.MaximumSampleCount)
            throw new ArgumentOutOfRangeException(nameof(sampleCount));

        var baseline = new List<RDWRouteEvaluation>(BaselineSpeedMultipliers.Count);
        var samples = new List<RDWRouteEvaluation>(requested);
        var speeds = new List<float>(requested);
        string failure = null;
        foreach (float speed in BaselineSpeedMultipliers)
        {
            if (ReachedWorkLimit(cancellationToken, deadlineTimestamp))
                break;
            var evaluation = EvaluateScenario(snapshot, segments, speed, cancellationToken, deadlineTimestamp, timeLimitEnabled);
            baseline.Add(evaluation);
            if (!evaluation.Feasible && failure == null)
                failure = "Baseline probe " + baseline.Count + ": " + evaluation.Failure;
        }

        // Resetting the generator per candidate gives each candidate the same ordered speed draws.
        var random = new System.Random(settings.RandomSeed);
        float lower = settings.MinimumSpeedMultiplier;
        float width = settings.MaximumSpeedMultiplier - lower;
        for (int index = 0; index < requested && !ReachedWorkLimit(cancellationToken, deadlineTimestamp); index++)
        {
            float speed = lower + width * (float)random.NextDouble();
            var evaluation = EvaluateScenario(snapshot, segments, speed, cancellationToken, deadlineTimestamp, timeLimitEnabled);
            speeds.Add(speed);
            samples.Add(evaluation);
            if (!evaluation.Feasible && failure == null)
                failure = "Sample " + samples.Count + ": " + evaluation.Failure;
        }

        if (ReachedWorkLimit(cancellationToken, deadlineTimestamp))
            failure = GetWorkLimitFailure(cancellationToken);
        return new RDWRoutePrediction(snapshot.MotionModel, requested, speeds.ToArray(), samples.ToArray(),
            baseline.ToArray(), failure, stopwatch.Elapsed.TotalMilliseconds);
    }

    private static void ValidateRoute(RDWSnapshot snapshot, IReadOnlyList<IReadOnlyList<Vector2>> segments)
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
            foreach (Vector2 waypoint in segment)
            {
                if (!IsFinite(waypoint.x) || !IsFinite(waypoint.y))
                    throw new ArgumentException("Prediction waypoints must have finite coordinates.", nameof(segments));
            }
        }
    }

    private static RDWRouteEvaluation EvaluateScenario(RDWSnapshot snapshot,
        IReadOnlyList<IReadOnlyList<Vector2>> segments, float speedMultiplier,
        CancellationToken cancellationToken, long deadlineTimestamp, bool timeLimitEnabled)
    {
        RDWSimulationState state = snapshot.State;
        var resetSteps = new List<int>();
        var arrivalSteps = new List<int>(segments.Count);
        var segmentResetCounts = new int[segments.Count];
        var result = new RDWRouteEvaluation
        {
            MotionModel = snapshot.MotionModel,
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
        int maximumSteps = timeLimitEnabled
            ? Mathf.RoundToInt(Mathf.Min(MaximumSimulationSteps, MaximumSimulatedSeconds / snapshot.Step))
            : MaximumSimulationSteps;
        float translationSpeed = snapshot.TranslationSpeed * speedMultiplier;
        Vector2 lastPhysicalPosition = result.FinalPhysicalPosition;
        for (int stepIndex = 1; stepIndex <= maximumSteps; stepIndex++)
        {
            if ((stepIndex & 31) == 1 && ReachedWorkLimit(cancellationToken, deadlineTimestamp))
            {
                result.Failure = GetWorkLimitFailure(cancellationToken);
                result.ResourceExhausted = !cancellationToken.IsCancellationRequested;
                return result;
            }
            if (state.SamePositionTime > RedirectionManager.MaxSamePosTime)
            {
                result.Failure = "Simulation exceeded the waypoint follower stationary timeout.";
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

        result.ResourceExhausted = maximumSteps == MaximumSimulationSteps;
        result.Failure = result.ResourceExhausted ? "Prediction resource exhausted: simulation step limit."
            : "Simulation exceeded the 180 second prediction horizon.";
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
        return clearance > 0f && IsFinite(clearance);
    }

    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    private static bool ReachedWorkLimit(CancellationToken cancellationToken, long deadlineTimestamp) =>
        cancellationToken.IsCancellationRequested ||
        deadlineTimestamp != long.MaxValue && Stopwatch.GetTimestamp() >= deadlineTimestamp;

    private static string GetWorkLimitFailure(CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested ? "Prediction was canceled." : "Prediction exceeded the wall-clock budget.";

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
