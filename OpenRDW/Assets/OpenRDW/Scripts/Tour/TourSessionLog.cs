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
        public string theme;
        public string intent;
        public string planSource;
        public bool adaptive;
        public string mode;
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
        public int predictedResets;
        public int predictedArrivalSteps;
        public int segmentSteps;
        public int[] speedScenarioResets;
        public double meanResets;
        public bool observedPrediction;
        public int requestedSamples;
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
        public double elapsedMilliseconds;
        public bool overBudget;
    }

    private readonly string id = Guid.NewGuid().ToString("N");
    private readonly string path;
    private bool failed;

    public TourSessionLog(string directory)
    {
        path = Path.Combine(directory, "Tour-" + id + ".jsonl");
    }

    public void Write(string eventName, int step, int decisionId, int segmentId, Entry entry)
    {
        if (failed)
            return;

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
