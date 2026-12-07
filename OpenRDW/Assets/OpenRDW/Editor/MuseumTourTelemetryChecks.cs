using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

public static class MuseumTourTelemetryChecks
{
    [MenuItem("Tools/OpenRDW/Check Museum Tour Telemetry")]
    public static void Run()
    {
        CheckFeedback();
        var root = new GameObject("Museum telemetry check") { hideFlags = HideFlags.HideAndDontSave };
        root.SetActive(false);
        try
        {
            CheckMotion(root);
        }
        finally
        {
            Object.DestroyImmediate(root);
        }

        Debug.Log("Museum tour telemetry checks passed. MAE, calibration, bounded adaptation, clearance, motion, " +
            "Gain totals and Reset intervals verified.");
    }

    private static void CheckFeedback()
    {
        var settings = new TourOnlineAdaptationSettings();
        var feedback = new TourPredictionFeedback();
        var first = new TourSessionLog.Entry();
        var second = new TourSessionLog.Entry();
        Require(!feedback.Observe(0.25, 0.25, 0.6, 2, true, 20, settings, first) && first.nextPredictionSampleCount == 20,
            "One high-error segment must preserve the sample count.");
        Require(feedback.Observe(2, 0.75, 0.8, 0, true, 20, settings, second) && second.nextPredictionSampleCount == 30,
            "Two consecutive high errors must increase the sample count.");
        Require(Near(first.resetCountError, 1.75) && Near(second.resetCountError, -2) && Near(second.resetCountMae, 1.875),
            "Signed error is actual minus expected and MAE averages absolute errors.");
        Require(Near(first.segmentBrierScore, 0.5625) && Near(second.brierScore, 0.5625) && Near(second.meanPredictionConfidence, 0.7),
            "Probability, outcomes and scenario precision must aggregate independently.");

        var trial = new TourSessionLog.Entry();
        feedback.AddTrialFields(trial);
        Require(trial.predictionObservationCount == 2 && trial.probabilityObservationCount == 2 &&
            trial.probabilityCalibrationBins.Length == 5 && trial.probabilityCalibrationBins[1].count == 1 &&
            Near(trial.probabilityCalibrationBins[1].observedFrequency, 1) &&
            Near(trial.probabilityCalibrationBins[3].observedFrequency, 0) && Near(trial.probabilityCalibrationEce, 0.75),
            "Calibration bins and weighted forecast/outcome gaps must match the observations.");
        Require(JsonUtility.ToJson(trial).Contains("\"probabilityCalibrationBins\":[{"),
            "Calibration bins must be present in Unity JSON telemetry.");

        for (int index = 0; index < 8; index++)
            feedback.Observe(0, null, null, 2, true, 20, settings, new TourSessionLog.Entry());
        Require(feedback.GetSampleCount(20) == 40 && feedback.GetSampleCount(56) == 56,
            "Adaptation must respect the configured bound and preserve a larger configured baseline.");

        var baseline = new TourPredictionFeedback();
        for (int index = 0; index < 4; index++)
            baseline.Observe(2, double.NaN, 2, 0, false, 20, settings, new TourSessionLog.Entry());
        var invalid = new TourSessionLog.Entry();
        Require(!baseline.Observe(double.NaN, null, null, 0, true, 20, settings, invalid) &&
            invalid.consecutiveHighPredictionErrors == 0 && invalid.probabilityObservationCount == 0 &&
            invalid.predictionObservationCount == 4 && invalid.nextPredictionSampleCount == 20,
            "Invalid forecasts must not count, and modes with adaptation disabled must preserve the baseline size.");
    }

    private static void CheckMotion(GameObject root)
    {
        var config = root.AddComponent<GlobalConfiguration>();
        config.useSimulationTime = true;
        config.targetFPS = 2f;
        config.trackingSpacePoints = new List<Vector2>
        {
            new Vector2(-2, -2), new Vector2(2, -2), new Vector2(2, 2), new Vector2(-2, 2)
        };
        config.obstaclePolygons = new List<List<Vector2>>();
        var avatar = Child(root.transform, "Avatar");
        var movement = avatar.gameObject.AddComponent<MovementManager>();
        var redirection = avatar.gameObject.AddComponent<RedirectionManager>();
        movement.redirectionManager = redirection;
        redirection.trackingSpace = Child(avatar, "Tracking Space");
        redirection.headTransform = Child(avatar, "Head");
        config.redirectedAvatars = new List<GameObject> { avatar.gameObject };
        config.statisticsLogger = root.AddComponent<StatisticsLogger>();
        // The inactive fixture skips Awake, which creates experiment output directories.
        typeof(StatisticsLogger).GetField("globalConfiguration", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(config.statisticsLogger, config);
        config.statisticsLogger.BeginLogging();
        var telemetry = new TourExecutionTelemetry(config, movement);
        telemetry.BeginSegment();

        Step(new Vector3(0, 0, 1), Quaternion.Euler(0, 90, 0), false);
        config.statisticsLogger.Event_Translation_Gain(0, 0.2f, Vector3.right * 0.2f);
        config.statisticsLogger.Event_Rotation_Gain(0, 0.1f, 10f);
        config.statisticsLogger.Event_Curvature_Gain(0, 0.05f, -5f);
        Step(new Vector3(0, 0, 1), Quaternion.identity, true);
        Step(new Vector3(2, 0, 1), Quaternion.identity, true);

        var segment = new TourSessionLog.Entry();
        var trial = new TourSessionLog.Entry();
        telemetry.AddSegmentFields(segment);
        telemetry.AddTrialFields(trial);
        Require(trial.observedMotionSteps == 3 && trial.safetyViolationSteps == 1 && Near(trial.safetyViolationRate, 1d / 3) &&
            Near(trial.actualMinimumClearance, 0), "A boundary touch must count against the observed-step safety rate.");
        Require(Near(segment.meanPhysicalSpeedMetersPerSecond, 2) && Near(segment.meanPhysicalTurnDegreesPerSecond, 180),
            "Physical speed and direction change must use completed non-Reset steps.");
        Require(Near(trial.tebrSeconds, 0.5) && Near(trial.vdbrMeters, 2) && trial.resetIntervalCount == 1,
            "Reset interval metrics must include only complete intervals, with triggering-step motion included.");
        Require(Near(segment.injectedTranslationMeters, 0.2) && Near(segment.injectedRotationDegrees, 10) &&
            Near(segment.injectedCurvatureDegrees, 5), "Gain totals must retain absolute per-channel injected magnitudes.");
        Require(Near(TourExecutionTelemetry.GetPathDeviation(Vector2.one, Vector2.zero, Vector2.right * 2), 1),
            "Path deviation must be the distance to the current virtual leg.");

        void Step(Vector3 position, Quaternion rotation, bool startsReset)
        {
            config.simulatedTime += config.GetDeltaTime();
            redirection.headTransform.SetPositionAndRotation(position, rotation);
            redirection.currPos = position;
            redirection.currPosReal = position;
            if (startsReset)
                telemetry.ObserveResetStart();
            telemetry.ObserveStep(startsReset);
        }
    }

    private static Transform Child(Transform parent, string name)
    {
        var child = new GameObject(name).transform;
        child.SetParent(parent, false);
        return child;
    }

    private static bool Near(double actual, double expected) => Math.Abs(actual - expected) < 0.001;

    private static void Require(bool condition, string reason)
    {
        if (!condition)
            throw new InvalidOperationException("Museum tour telemetry check failed. " + reason);
    }
}
