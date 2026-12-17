using System;
using System.IO;
using UnityEngine;

internal sealed class TourSessionLog
{
    [Serializable]
    internal sealed class Entry
    {
        public string sessionId;
        public string eventName;
        public int step;
        public int decisionId;
        public int segmentId;
        public int runtimeEventId;
        public int stateVersion;
        public int resetEventVersion;
        public int guidanceRequestId;
        public string guidanceSchemaVersion;
        public int planVersion;
        public string nextPoiId;
        public string semanticGuidance;
        public string requestJson;
        public string responseJson;
        public bool candidatesTruncated;
        public int requestBytes;
        public int availablePoiCount;
        public string[] selectedOptionalPoiIds;
        public int candidateNextPoiCount;
        public int generatedRoutes;
        public int rejectedByBudget;
        public int rejectedByPrediction;
        public bool evaluationDeadlineReached;
        public bool resourceExhausted;
        public string currentPoiId;
        public string selectedCandidateId;
        public string modelSource;
        public string fallbackReason;
        public TourGuidanceCandidateLog[] guidanceCandidates;
        public float physicalSpeedMetersPerSecond;
        public bool inReset;
        public bool resetJustEnded;
        public bool hasCurrentClearance;
        public float currentClearanceMeters;
        public Vector2 virtualPositionUnityWorldXZ;
        public Vector2 physicalPositionTrackingSpaceXZ;
        public float virtualHeadingUnityWorldDegrees;
        public float physicalHeadingTrackingSpaceDegrees;
        public string theme;
        public string intent;
        public string planSource;
        public bool adaptive;
        public string mode;
        public string participantCode;
        public string motionMode;
        public string motionModel;
        public float nominalScenarioSpeed;
        public bool timeLimitEnabled = true;
        public string[] targetPoiIds;
        public string[] remainingPoiIds;
        public float targetPoiCoverage;
        public string completionReason;
        public int candidateLimit;
        public int decisionTimeLimitSeconds;
        public int timeBudgetSeconds;
        public int randomSeed;
        public double riskWeight;
        public double tailQuantile;
        public float minimumSpeedMultiplier;
        public float maximumSpeedMultiplier;
        public string poi;
        public string[] order;
        public string[] previousOrder;
        public string[] requiredPoiIds;
        public string reason;
        public bool semanticValidated;
        public Vector2[] waypoints;
        public int waypointIndex;
        public int endState;
        public string status;
        public int requiredCount;
        public int requiredVisited;
        public int resets;
        public bool hasSegmentPrediction;
        public int predictedResets;
        public int predictedArrivalSteps;
        public int segmentSteps;
        public int[] speedScenarioResets;
        public double meanResets;
        public bool observedPrediction;
        public int requestedSamples;
        public int completedSamples;
        public float[] sampleSpeedMultipliers;
        public int[] resetSampleCounts;
        public double resetProbability;
        public double resetCountStandardDeviation;
        public double predictionConfidence;
        public double probabilityLowerBound;
        public double probabilityUpperBound;
        public double cvar;
        public double riskCost;
        public float minimumClearance;
        public bool feasible;
        public Vector2 physicalPosition;
        public Vector2 physicalDirection;
        public float positionErrorMeters;
        public float headingErrorDegrees;
        public float plannedDistance;
        public float actualDistance;
        public float resetsPerMeter;
        public float simulatedSeconds;
        public string clockSource;
        public float elapsedSeconds;
        public double wallSeconds;
        public bool tourCompleted;
        public float requiredPoiCoverage;
        public float actualMinimumClearance;
        public int observedMotionSteps;
        public int safetyViolationSteps;
        public float safetyViolationRate;
        public int resetIntervalCount;
        public float tebrSeconds;
        public float vdbrMeters;
        public float meanPhysicalSpeedMetersPerSecond;
        public float meanPhysicalTurnDegreesPerSecond;
        public float meanPathDeviationMeters;
        public float injectedTranslationMeters;
        public float injectedRotationDegrees;
        public float injectedCurvatureDegrees;
        public double resetCountError;
        public double resetCountMae;
        public double brierScore;
        public double segmentBrierScore;
        public double probabilityCalibrationEce;
        public double meanPredictionConfidence;
        public int predictionObservationCount;
        public int probabilityObservationCount;
        public int consecutiveHighPredictionErrors;
        public int nextPredictionSampleCount;
        public bool sampleCountIncreased;
        public TourCalibrationBin[] probabilityCalibrationBins;
        public double elapsedMilliseconds;
        public bool overBudget;
    }

    private readonly string id = Guid.NewGuid().ToString("N");
    private readonly string path;
    private readonly Action<Entry> addProgress;
    private bool failed;

    public string SessionId => id;

    public TourSessionLog(string directory, bool rejectedBeforeStart = false, Action<Entry> addProgress = null)
    {
        this.addProgress = addProgress;
        path = Path.Combine(directory, (rejectedBeforeStart ? "RejectedPlan-" : "Tour-") + id + ".jsonl");
    }

    public void Write(string eventName, int step, int decisionId, int segmentId, Entry entry)
    {
        if (failed)
            return;

        addProgress?.Invoke(entry);
        entry.sessionId = id;
        entry.eventName = eventName;
        entry.step = step;
        entry.decisionId = decisionId;
        entry.segmentId = segmentId;
        try
        {
            File.AppendAllText(path, JsonUtility.ToJson(entry) + Environment.NewLine);
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            failed = true;
            Debug.LogWarning("Cannot write tour log. " + error.Message);
        }
    }
}
