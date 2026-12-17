using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

public static class MuseumTourPredictionChecks
{
    [MenuItem("Tools/OpenRDW/Check Museum Tour Prediction")]
    public static void Run()
    {
        var root = new GameObject("Museum prediction check") { hideFlags = HideFlags.HideAndDontSave };
        root.SetActive(false);
        try
        {
            CheckPrediction(root);
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    private static void CheckPrediction(GameObject root)
    {
        var configuration = root.AddComponent<GlobalConfiguration>();
        configuration.movementController = GlobalConfiguration.MovementController.AutoPilot;
        configuration.useSimulationTime = true;
        configuration.targetFPS = 60f;
        configuration.translationSpeed = 1.4f;
        configuration.trackingSpacePoints = Square(-2.5f, 2.5f);
        configuration.obstaclePolygons = new List<List<Vector2>>();

        var avatar = Child(root.transform, "Avatar");
        var redirection = avatar.gameObject.AddComponent<RedirectionManager>();
        redirection.globalConfiguration = configuration;
        redirection.redirector = avatar.gameObject.AddComponent<ThomasAPF_Redirector>();
        redirection.resetter = avatar.gameObject.AddComponent<TwoOneTurnResetter>();
        redirection.trackingSpace = Child(avatar, "Tracking Space");
        redirection.headTransform = Child(avatar, "Head");
        redirection.targetWaypoint = Child(avatar, "Waypoint");
        var waypoint = new Vector3(0f, 0f, 6f);
        redirection.targetWaypoint.position = waypoint;
        var position = new Vector3(-0.5f, 0f, -0.5f);
        var direction = new Vector3(1f, 0f, 1f).normalized;
        redirection.headTransform.SetPositionAndRotation(position, Quaternion.LookRotation(direction));
        redirection.currPos = redirection.prevPos = redirection.currPosReal = position;
        redirection.currDir = redirection.prevDir = redirection.currDirReal = direction;
        redirection.ifJustEndReset = true;
        configuration.redirectedAvatars = new List<GameObject> { avatar.gameObject };

        var snapshot = RDWStateMonitor.Capture(redirection);
        // A large empty tracking space isolates the time horizon from collisions and resets.
        configuration.trackingSpacePoints = Square(-5000, 5000);
        var openSpace = RDWStateMonitor.Capture(redirection);
        configuration.trackingSpacePoints = Square(-2.5f, 2.5f);
        IReadOnlyList<Vector2>[] extended = { new[] { new Vector2(200, 200) } };
        var unlimited = RDWRouteEvaluator.Evaluate(openSpace, extended, 1f, timeLimitEnabled: false);
        Require(!RDWRouteEvaluator.Evaluate(openSpace, extended, 1f).Feasible &&
            unlimited.Feasible && unlimited.SimulatedSeconds > 180f, "The time horizon must apply only to timed trials. " + unlimited.Failure);
        IReadOnlyList<Vector2>[] excessive = { new[] { new Vector2(3000, 3000) } };
        var exhausted = RDWRouteEvaluator.Evaluate(openSpace, excessive, 1f, timeLimitEnabled: false);
        Require(!exhausted.Feasible && exhausted.ResourceExhausted, "Step exhaustion must be distinct from disconnection.");
        var settings = new RDWPredictionSettings(10, 2112);
        IReadOnlyList<Vector2>[] shortRoute = { Array.AsReadOnly(new[] { new Vector2(-0.25f, -0.25f) }) };
        IReadOnlyList<Vector2>[] longRoute =
        {
            Array.AsReadOnly(new[] { new Vector2(0f, 6f) }),
            Array.AsReadOnly(new[] { new Vector2(-8f, 10f) })
        };

        var prediction = RDWRouteEvaluator.Predict(snapshot, longRoute, settings);
        Require(prediction.Feasible, prediction.Failure);
        Require(prediction.Samples.Count == 10 && prediction.Baseline.Count == 3,
            "The route must run ten independent samples and three probes.");
        Require(prediction.SampleSpeedMultipliers.Distinct().Count() == 10 &&
            prediction.SampleSpeedMultipliers.All(speed => speed >= 0.9f && speed <= 1.1f),
            "The seeded speeds must vary inside the supported range.");

        var shorter = RDWRouteEvaluator.Predict(snapshot, shortRoute, settings);
        Require(shorter.Feasible && shorter.Statistics.ExpectedResetCount == 0d &&
            prediction.Statistics.ExpectedResetCount > 0d, "The two routes must keep distinct outcomes.");
        Require(shorter.SampleSpeedMultipliers.SequenceEqual(prediction.SampleSpeedMultipliers),
            "Candidates must receive the same speed draws to support direct comparisons.");

        var repeated = Task.Run(() => RDWRouteEvaluator.Predict(snapshot, longRoute, settings)).GetAwaiter().GetResult();
        Require(repeated.Feasible && repeated.Samples.Zip(prediction.Samples, (a, b) =>
            a.ResetSteps.SequenceEqual(b.ResetSteps) && a.ArrivalSteps.SequenceEqual(b.ArrivalSteps) &&
            a.FinalPhysicalPosition.Equals(b.FinalPhysicalPosition) && a.FinalPhysicalDirection.Equals(b.FinalPhysicalDirection))
            .All(equal => equal), "A worker must reproduce the main-thread simulation from the same snapshot.");

        var counts = prediction.Samples.Select(sample => sample.ResetCount).ToList();
        Require(prediction.Statistics.ResetCounts.SequenceEqual(counts) &&
            prediction.Statistics.ExpectedResetCount == counts.Average() &&
            prediction.Statistics.ResetProbability == (double)counts.Count(count => count > 0) / counts.Count &&
            counts.GroupBy(count => count).All(group => prediction.Statistics.ResetCountDistribution[group.Key] == group.Count()),
            "The Reset distribution must match the completed scenarios.");
        double segmentMean = prediction.GetSegmentStatistics(0).ExpectedResetCount + prediction.GetSegmentStatistics(1).ExpectedResetCount;
        Require(Math.Abs(segmentMean - prediction.Statistics.ExpectedResetCount) < 1e-9d &&
            prediction.Samples.All(sample => sample.ArrivalSteps.Count == 2),
            "Full-route statistics must include both segments of every simulation.");
        Require(prediction.MinimumClearance > 0f && prediction.Statistics.Confidence > 0d &&
            prediction.Statistics.Confidence < 1d && prediction.ElapsedMilliseconds > 0d,
            "Clearance, finite-sample precision and latency must be measured.");

        var nominal = RDWRouteEvaluator.Evaluate(snapshot, longRoute, 1f);
        Require(nominal.Feasible && nominal.ResetSteps.SequenceEqual(prediction.Baseline[1].ResetSteps) &&
            nominal.ArrivalSteps.SequenceEqual(prediction.Baseline[1].ArrivalSteps),
            "The nominal probe must agree with the original single-scenario entry point.");
        Require(redirection.headTransform.position.Equals(position) &&
            Vector3.Angle(redirection.headTransform.forward, direction) < 0.01f && redirection.currPos.Equals(position) &&
            redirection.targetWaypoint.position.Equals(waypoint) && redirection.ResetEventVersion == 0,
            "Prediction must leave live pose, cached state, Waypoint and Reset version unchanged.");

        CheckMovementModes(configuration, redirection, shortRoute, settings);

        configuration.obstaclePolygons.Add(Square(-0.8f, -0.2f));
        var blockedSnapshot = RDWStateMonitor.Capture(redirection);
        configuration.obstaclePolygons[0].Clear();
        configuration.trackingSpacePoints.Clear();
        var blocked = RDWRouteEvaluator.Predict(blockedSnapshot, shortRoute, settings);
        Require(!blocked.Feasible && blocked.Statistics == null && blocked.MinimumClearance < 0f,
            "Physical violations must remain hard failures against the original copied geometry.");
        Require(RDWRouteEvaluator.Evaluate(snapshot, shortRoute, 1f).Feasible,
            "A different snapshot must retain its own geometry.");

        var canceled = RDWRouteEvaluator.Predict(snapshot, shortRoute, settings,
            cancellationToken: new CancellationToken(true));
        var expired = RDWRouteEvaluator.Predict(snapshot, shortRoute, settings, deadlineTimestamp: Stopwatch.GetTimestamp());
        Require(!canceled.Feasible && canceled.Samples.Count == 0 && !expired.Feasible && expired.Samples.Count == 0,
            "Cancellation and an expired wall deadline must not produce a usable estimate.");

        Debug.Log($"Museum tour prediction checks passed. Route samples {prediction.Samples.Count}, baseline probes " +
            $"{prediction.Baseline.Count}, expected Resets {prediction.Statistics.ExpectedResetCount:F2}, " +
            $"minimum clearance {prediction.MinimumClearance:F3} m, elapsed {prediction.ElapsedMilliseconds:F1} ms.");
    }

    private static void CheckMovementModes(GlobalConfiguration configuration, RedirectionManager redirection,
        IReadOnlyList<Vector2>[] route, RDWPredictionSettings settings)
    {
        var movement = redirection.gameObject.AddComponent<MovementManager>();
        movement.redirectionManager = redirection;
        foreach (GlobalConfiguration.MovementController mode in
                 Enum.GetValues(typeof(GlobalConfiguration.MovementController)))
        {
            configuration.movementController = mode;
            configuration.useSimulationTime = mode == GlobalConfiguration.MovementController.AutoPilot;
            var state = TourStateMonitor.Capture(configuration, movement, 12, 0.5f, 4);
            Require(state.Step == 12 && state.ElapsedSeconds == 0.5f && state.StateVersion == 4 &&
                state.Segment == null && state.Pose.clearanceMeters > 0f &&
                state.Pose.virtualPositionMeters.x == state.Pose.physicalPositionMeters.x,
                "The shared state must preserve the pose and decision context for " + mode);

            var scenario = RDWStateMonitor.CaptureForTour(redirection, state.MotionModel, 1.2f, 90f, 0.3f);
            var result = RDWRouteEvaluator.Predict(scenario, route, settings);
            Require(result.Feasible && result.MotionModel == state.MotionModel &&
                result.Samples.All(sample => sample.MotionModel == state.MotionModel) &&
                result.Statistics.ResetProbability == 0 && result.MinimumClearance > 0 &&
                result.MaximumSimulatedSeconds >= 0, "The motion model must preserve the prediction contract for " + mode);

            redirection.inReset = true;
            var reset = TourStateMonitor.Capture(configuration, movement, 13, 0.6f, 5);
            Require(reset.Pose.inReset && !reset.Pose.moving && reset.Pose.speedMetersPerSecond == 0f,
                "A Reset must suppress walking speed in the shared snapshot.");
            redirection.inReset = false;
        }

        var captured = TourStateMonitor.Capture(configuration, redirection);
        redirection.headTransform.position += Vector3.right * 0.2f;
        Require(!TourStateMonitor.IsPoseCurrent(captured, TourStateMonitor.Capture(configuration, redirection)),
            "Mock HMD displacement must invalidate a captured decision pose.");
        redirection.headTransform.position -= Vector3.right * 0.2f;
        configuration.movementController = GlobalConfiguration.MovementController.AutoPilot;
        configuration.useSimulationTime = true;
    }

    private static List<Vector2> Square(float minimum, float maximum)
    {
        return new List<Vector2>
        {
            new Vector2(minimum, minimum), new Vector2(maximum, minimum),
            new Vector2(maximum, maximum), new Vector2(minimum, maximum)
        };
    }

    private static Transform Child(Transform parent, string name)
    {
        var child = new GameObject(name).transform;
        child.SetParent(parent, false);
        return child;
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition)
            throw new InvalidOperationException("Museum tour prediction check failed. " + reason);
    }
}
