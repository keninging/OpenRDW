using UnityEngine;

internal sealed class TourExecutionTelemetry
{
    private struct MotionTotals
    {
        public float MinimumClearance;
        public int Steps;
        public int Violations;
        public float WalkingSeconds;
        public float PhysicalDistance;
        public float PhysicalTurnDegrees;
        public float PathDeviation;
        public int PathDeviationSteps;

        public void ObserveClearance(float clearance)
        {
            MinimumClearance = Mathf.Min(MinimumClearance, clearance);
            Steps++;
            if (clearance <= 0f)
                Violations++;
        }

        public void ObserveMotion(float seconds, float distance, float turnDegrees, float? pathDeviation)
        {
            WalkingSeconds += seconds;
            PhysicalDistance += distance;
            PhysicalTurnDegrees += turnDegrees;
            if (pathDeviation.HasValue)
            {
                PathDeviation += pathDeviation.Value;
                PathDeviationSteps++;
            }
        }

        public void Write(TourSessionLog.Entry entry)
        {
            entry.actualMinimumClearance = MinimumClearance;
            entry.observedMotionSteps = Steps;
            entry.safetyViolationSteps = Violations;
            entry.safetyViolationRate = Steps > 0 ? (float)Violations / Steps : 0f;
            entry.meanPhysicalSpeedMetersPerSecond = WalkingSeconds > 0f ? PhysicalDistance / WalkingSeconds : 0f;
            entry.meanPhysicalTurnDegreesPerSecond = WalkingSeconds > 0f ? PhysicalTurnDegrees / WalkingSeconds : 0f;
            entry.meanPathDeviationMeters = PathDeviationSteps > 0 ? PathDeviation / PathDeviationSteps : 0f;
        }
    }

    private readonly GlobalConfiguration configuration;
    private readonly MovementManager avatar;
    private readonly RedirectionManager redirection;
    private readonly (float TranslationMeters, float RotationDegrees, float CurvatureDegrees) trialGains;
    private (float TranslationMeters, float RotationDegrees, float CurvatureDegrees) segmentGains;
    private MotionTotals trial;
    private MotionTotals segment;
    private Vector2 previousPhysicalPosition;
    private Vector2 previousPhysicalDirection;
    private Vector2 previousVirtualPosition;
    private Vector2 segmentOrigin;
    private float virtualDistance;
    private float lastResetDistance;
    private float lastResetTime;
    private float resetIntervalSeconds;
    private float resetIntervalMeters;
    private int resetIntervalCount;
    private bool sawReset;

    public TourExecutionTelemetry(GlobalConfiguration configuration, MovementManager avatar)
    {
        this.configuration = configuration;
        this.avatar = avatar;
        redirection = avatar.redirectionManager;
        previousVirtualPosition = Utilities.FlattenedPos2D(redirection.headTransform.position);
        previousPhysicalPosition = GetPhysicalPosition();
        previousPhysicalDirection = Utilities.FlattenedDir2D(redirection.GetDirReal(redirection.headTransform.forward));
        trial.MinimumClearance = MeasureClearance(previousPhysicalPosition, previousPhysicalPosition);
        trialGains = configuration.statisticsLogger.GetGainInjectionTotals(avatar.avatarId);
    }

    public void BeginSegment()
    {
        segment = new MotionTotals { MinimumClearance = MeasureClearance(previousPhysicalPosition, previousPhysicalPosition) };
        segmentOrigin = previousVirtualPosition;
        segmentGains = configuration.statisticsLogger.GetGainInjectionTotals(avatar.avatarId);
    }

    public void ObserveStep(bool resetThisStep)
    {
        Vector2 movementPosition = Utilities.FlattenedPos2D(redirection.currPosReal);
        Vector2 physicalPosition = GetPhysicalPosition();
        Vector2 physicalDirection = Utilities.FlattenedDir2D(redirection.GetDirReal(redirection.headTransform.forward));
        Vector2 virtualPosition = Utilities.FlattenedPos2D(redirection.headTransform.position);
        float clearance = Mathf.Min(MeasureClearance(previousPhysicalPosition, movementPosition),
            MeasureClearance(movementPosition, physicalPosition));
        trial.ObserveClearance(clearance);
        segment.ObserveClearance(clearance);
        if (!resetThisStep)
        {
            float seconds = configuration.GetDeltaTime();
            float distance = Vector2.Distance(previousPhysicalPosition, physicalPosition);
            float turnDegrees = Vector2.Angle(previousPhysicalDirection, physicalDirection);
            float? pathDeviation = GetPathDeviation(virtualPosition);
            trial.ObserveMotion(seconds, distance, turnDegrees, pathDeviation);
            segment.ObserveMotion(seconds, distance, turnDegrees, pathDeviation);
        }

        virtualDistance += Vector2.Distance(previousVirtualPosition, virtualPosition);
        previousPhysicalPosition = physicalPosition;
        previousPhysicalDirection = physicalDirection;
        previousVirtualPosition = virtualPosition;
    }

    public void ObserveResetStart()
    {
        // ResetStarted fires after raw movement and before the step observation or Reset injection.
        float time = configuration.GetTime();
        float distance = virtualDistance + Vector2.Distance(previousVirtualPosition, Utilities.FlattenedPos2D(redirection.currPos));
        if (sawReset)
        {
            resetIntervalCount++;
            resetIntervalSeconds += time - lastResetTime;
            resetIntervalMeters += distance - lastResetDistance;
        }

        sawReset = true;
        lastResetTime = time;
        lastResetDistance = distance;
    }

    public void AddSegmentFields(TourSessionLog.Entry entry)
    {
        segment.Write(entry);
        AddGainFields(entry, segmentGains);
    }

    public void AddTrialFields(TourSessionLog.Entry entry)
    {
        trial.Write(entry);
        AddGainFields(entry, trialGains);
        entry.resetIntervalCount = resetIntervalCount;
        entry.tebrSeconds = resetIntervalCount > 0 ? resetIntervalSeconds / resetIntervalCount : 0f;
        entry.vdbrMeters = resetIntervalCount > 0 ? resetIntervalMeters / resetIntervalCount : 0f;
    }

    private Vector2 GetPhysicalPosition()
    {
        return Utilities.FlattenedPos2D(redirection.GetPosReal(Utilities.FlattenedPos3D(redirection.headTransform.position)));
    }

    private float MeasureClearance(Vector2 from, Vector2 to)
    {
        if (configuration.trackingSpacePoints == null || configuration.obstaclePolygons == null)
            return 0f;
        float clearance = RDWClearance.MeasureStep(from, to, configuration.trackingSpacePoints, configuration.obstaclePolygons);
        return float.IsInfinity(clearance) || float.IsNaN(clearance) ? 0f : clearance;
    }

    internal static float GetPathDeviation(Vector2 position, Vector2 from, Vector2 to)
    {
        Vector2 edge = to - from;
        float progress = edge.sqrMagnitude > 0f ? Mathf.Clamp01(Vector2.Dot(position - from, edge) / edge.sqrMagnitude) : 0f;
        return Vector2.Distance(position, from + progress * edge);
    }

    private float? GetPathDeviation(Vector2 virtualPosition)
    {
        var activeSegment = avatar.TourSegment;
        int index = avatar.waypointIterator;
        if (activeSegment == null || avatar.ShouldHoldTourMovement || index < 0 || index >= activeSegment.Waypoints.Count)
            return null;

        Vector2 from = index == 0 ? segmentOrigin : activeSegment.Waypoints[index - 1];
        return GetPathDeviation(virtualPosition, from, activeSegment.Waypoints[index]);
    }

    private void AddGainFields(TourSessionLog.Entry entry,
        (float TranslationMeters, float RotationDegrees, float CurvatureDegrees) previous)
    {
        var totals = configuration.statisticsLogger.GetGainInjectionTotals(avatar.avatarId);
        entry.injectedTranslationMeters = totals.TranslationMeters - previous.TranslationMeters;
        entry.injectedRotationDegrees = totals.RotationDegrees - previous.RotationDegrees;
        entry.injectedCurvatureDegrees = totals.CurvatureDegrees - previous.CurvatureDegrees;
    }
}
