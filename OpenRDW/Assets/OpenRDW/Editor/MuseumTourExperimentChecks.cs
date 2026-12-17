using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>Runs the authored AutoPilot scene with the production coordinator in a disposable batch Editor.</summary>
[InitializeOnLoad]
public static class MuseumTourExperimentChecks
{
    private const string MuseumPath = "Assets/OpenRDW/Scenes/MuseumTour.unity";
    private const string OriginalPath = "Assets/OpenRDW/Scenes/OpenRDW Scene.unity";
    private const string ModeKey = "OpenRDW.ExperimentChecks.Modes";
    private const string IndexKey = "OpenRDW.ExperimentChecks.Index";
    private const string StageKey = "OpenRDW.ExperimentChecks.Stage";
    private const string DeadlineKey = "OpenRDW.ExperimentChecks.Deadline";
    private const int TourBudgetSeconds = 120;
    private static int TightBudgetSeconds => legacyFixture ? 26 : 64;
    private const float TimeoutSeconds = 180;
    private static string OptionalPoiId => legacyFixture ? "HISTORY_01" : "227114";
    internal static readonly string[] CrossHallRequired = { "227492", "227495" };
    internal static readonly HashSet<string> CrossHallExhibits = new HashSet<string>(CrossHallRequired) { "227114" };
    private static bool legacyFixture;
    private static string[] requiredOrder;
    private static readonly TourExperimentMode[] ExperimentModes =
    {
        TourExperimentMode.Fixed, TourExperimentMode.LegacyAdaptive, TourExperimentMode.ExpectedResets,
        TourExperimentMode.RiskSensitive, TourExperimentMode.Full, TourExperimentMode.DualModel
    };

    private static GlobalConfiguration configuration;
    private static HashSet<string> existingLogs;
    private static TourSegment resettingSegment;
    private static Vector3 resetWaypointPosition;
    private static int resetWaypointIndex;
    private static int lastSegmentId;
    private static bool sawIntermediateWaypoint;
    private static bool sentIntentUpdate;
    private static bool sentSupersedingIntent;
    private static double nextRead;
    private static string revisedIntent;
    private static string supersedingIntent;
    private static Vector3 originalPosition;
    private static float originalTime;
    private static bool observedOriginalPose;

    private enum Stage { Idle, EnteringPlay, Running, ExitingPlay }

    [Serializable]
    private sealed class TourEvent
    {
        public string sessionId;
        public string eventName;
        public int step;
        public int decisionId;
        public int segmentId;
        public string poi;
        public int waypointIndex;
        public Vector2[] waypoints;
        public string[] order;
        public string planSource;
        public string reason;
        public string status;
        public int endState;
        public int resets;
        public int predictedResets;
        public int requestedSamples;
        public int completedSamples;
        public int[] resetSampleCounts;
        public bool observedPrediction;
        public double meanResets;
        public double resetProbability;
        public double predictionConfidence;
        public double cvar;
        public double riskCost;
        public double riskWeight;
        public double tailQuantile;
        public int requiredCount;
        public int requiredVisited;
        public bool overBudget;
        public bool feasible;
        public bool semanticValidated;
        public float simulatedSeconds;
        public double elapsedMilliseconds;
        public bool tourCompleted;
        public float actualMinimumClearance;
        public int observedMotionSteps;
        public int safetyViolationSteps;
        public float safetyViolationRate;
        public int resetIntervalCount;
        public float tebrSeconds;
        public float vdbrMeters;
        public int predictionObservationCount;
        public int probabilityObservationCount;
        public double resetCountError;
        public double resetCountMae;
        public double brierScore;
    }

    static MuseumTourExperimentChecks()
    {
        if (Application.isBatchMode && SessionState.GetInt(StageKey, 0) != (int)Stage.Idle)
            EditorApplication.update += Update;
    }

    // Launch with -batchmode -executeMethod MuseumTourExperimentChecks.Run, without -quit.
    public static void Run() => RunBatch(Argument("-openrdwExperiment") ?? "ABCDEF");

    public static void RunOriginal() => RunBatch("O");

    public static void RunInEditor(string modes)
    {
        Require(!EditorApplication.isPlayingOrWillChangePlaymode && modes.Length > 0 &&
            modes.All(mode => mode >= 'A' && mode <= 'F') && modes.Distinct().Count() == modes.Length,
            "Use distinct A–F modes in an idle Editor.");
        Directory.SetCurrentDirectory(Path.GetDirectoryName(Application.dataPath));
        SessionState.SetString(ModeKey, modes);
        SessionState.SetInt(IndexKey, 0);
        StartMode();
        EditorApplication.update += Update;
    }

    private static void RunBatch(string modes)
    {
        if (!Application.isBatchMode)
            throw new InvalidOperationException("Run this check in a dedicated Unity batch Editor.");

        try
        {
            Require(modes == "O" || modes.Length > 0 && modes.All(mode => mode >= 'A' && mode <= 'F') &&
                modes.Distinct().Count() == modes.Length, "Use distinct experiment letters A through F.");
            string expectation = Argument("-openrdwExpectReplan");
            bool updateIntent = Argument("-openrdwIntentUpdate") != null;
            Require(!updateIntent || modes == "E",
                "Run an intent-update scenario separately with -openrdwExperiment E.");
            Require(expectation == null || updateIntent && (expectation == "accepted" || expectation == "rejected"),
                "Use -openrdwExpectReplan accepted or rejected with an intent-update scenario.");
            Require(!HasArgument("-openrdwAddHistoryRequirement") || updateIntent,
                "Use -openrdwAddHistoryRequirement with an intent-update scenario.");
            Require(Argument("-openrdwSupersedeWith") == null ||
                updateIntent && expectation == "accepted" && !HasArgument("-openrdwAddHistoryRequirement"),
                "Use -openrdwSupersedeWith with an accepted replacement and no added required POI.");
            Require(!HasArgument("-openrdwExerciseTightBudget") || modes == "C",
                "Run the tight-budget scenario separately with -openrdwExperiment C.");
            Require(!HasArgument("-openrdwExerciseSustainedRisk") || modes == "E" && !updateIntent,
                "Run the sustained-risk scenario separately with -openrdwExperiment E and no intent update.");
            Require(AssetDatabase.LoadAssetAtPath<SceneAsset>(OriginalPath) != null,
                "The original OpenRDW scene is unavailable.");
            Directory.SetCurrentDirectory(Path.GetDirectoryName(Application.dataPath));
            SessionState.SetString(ModeKey, modes);
            SessionState.SetInt(IndexKey, 0);
            StartMode();
            EditorApplication.update += Update;
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    private static void StartMode()
    {
        EditorSceneManager.OpenScene(Mode == 'O' ? OriginalPath : Argument("-openrdwExperimentScene") ?? MuseumPath,
            OpenSceneMode.Single);
        var config = UnityEngine.Object.FindObjectOfType<GlobalConfiguration>();
        Require(config != null, "The scene has no GlobalConfiguration.");
        config.movementController = GlobalConfiguration.MovementController.AutoPilot;
        config.useSimulationTime = true;
        if (Mode != 'O')
        {
            var redirect = UnityEngine.Object.FindObjectOfType<RedirectionManager>(true);
            Require(config.useSimulationTime && config.trackingSpaceChoice == GlobalConfiguration.TrackingSpaceChoice.Square &&
                Mathf.Approximately(config.squareWidth, 5f) && config.obstacleType == 0 && config.avatarNum == 1 &&
                Mathf.Approximately(config.targetFPS, 60f), "Baseline AutoPilot or tracking configuration differs.");
            Require(redirect != null && redirect.redirectorChoice == RedirectionManager.RedirectorChoice.ThomasAPF &&
                redirect.resetterChoice == RedirectionManager.ResetterChoice.TwoOneTurn,
                "Baseline ThomasAPF / TwoOneTurn configuration differs.");
        }
        SessionState.SetFloat(DeadlineKey, (float)EditorApplication.timeSinceStartup + TimeoutSeconds);
        SessionState.SetInt(StageKey, (int)Stage.EnteringPlay);
        EditorApplication.EnterPlaymode();
    }

    private static void Update()
    {
        try
        {
            Require(EditorApplication.timeSinceStartup < SessionState.GetFloat(DeadlineKey, 0),
                "Experiment " + Mode + " exceeded its batch timeout.");
            switch ((Stage)SessionState.GetInt(StageKey, 0))
            {
                case Stage.EnteringPlay when EditorApplication.isPlaying:
                    if (Mode == 'O')
                    {
                        configuration = UnityEngine.Object.FindObjectOfType<GlobalConfiguration>();
                        Require(configuration != null && UnityEngine.Object.FindObjectOfType<TourCoordinator>() == null,
                            "The original scene unexpectedly uses the tour coordinator.");
                        observedOriginalPose = false;
                        SessionState.SetInt(StageKey, (int)Stage.Running);
                    }
                    else
                        BeginTour();
                    break;
                case Stage.Running when EditorApplication.isPlaying:
                    if (Mode == 'O')
                        ObserveOriginal();
                    else
                        ObserveTour();
                    break;
                case Stage.ExitingPlay when !EditorApplication.isPlayingOrWillChangePlaymode:
                    int index = SessionState.GetInt(IndexKey, 0) + 1;
                    if (index >= SessionState.GetString(ModeKey, "").Length)
                        Finish(0);
                    else
                    {
                        SessionState.SetInt(IndexKey, index);
                        StartMode();
                    }
                    break;
            }
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    private static void ObserveOriginal()
    {
        if (!configuration.experimentInProgress || configuration.redirectedAvatars.Count == 0)
            return;
        var movement = configuration.redirectedAvatars[0].GetComponent<MovementManager>();
        Require(movement != null && !movement.IsTourTrial && !movement.ifInvalid,
            "The original scene failed to start a regular avatar trial.");
        Vector3 position = movement.redirectionManager.headTransform.position;
        float elapsed = configuration.GetTime();
        if (!observedOriginalPose)
        {
            originalPosition = position;
            originalTime = elapsed;
            observedOriginalPose = true;
            return;
        }
        if (elapsed - originalTime < 0.5f || Vector3.Distance(originalPosition, position) < 0.1f)
            return;

        Debug.Log("OPENRDW_ORIGINAL_SCENE_PASS Original scene AutoPilot advanced in Play Mode.");
        ExitTrial();
    }

    private static void BeginTour()
    {
        string experimentRoot = Path.GetFullPath("Experiment Results");
        existingLogs = new HashSet<string>(Directory.Exists(experimentRoot)
            ? Directory.GetFiles(experimentRoot, "Tour-*.jsonl", SearchOption.AllDirectories)
            : Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        configuration = UnityEngine.Object.FindObjectOfType<GlobalConfiguration>();
        var coordinator = UnityEngine.Object.FindObjectOfType<TourCoordinator>();
        Require(configuration != null && coordinator != null, "The museum configuration or coordinator is missing.");
        var map = UnityEngine.Object.FindObjectOfType<TourMap>();
        string mapError = null;
        Require(map != null && map.TryLoad(out mapError), "Museum route fixture failed to load: " + mapError);
        legacyFixture = map.FirstPoiId == "AI_01";
        bool crossHall = !legacyFixture && !HasArgument("-openrdwFullMuseum") &&
            (Argument("-openrdwExperimentScene") ?? MuseumPath) == MuseumPath;
        requiredOrder = crossHall ? CrossHallRequired : map.CreateRequest(TourCoordinator.DefaultIntent, TourBudgetSeconds,
            configuration.translationSpeed).requiredPoiIds;
        string endpoint = Argument("-openrdwPlanEndpoint");
        bool exerciseSustainedRisk = HasArgument("-openrdwExerciseSustainedRisk");
        if (endpoint != null || exerciseSustainedRisk)
        {
            var settings = new SerializedObject(coordinator);
            if (endpoint != null)
                settings.FindProperty("plannerEndpoint").stringValue = endpoint;
            if (exerciseSustainedRisk)
            {
                settings.FindProperty("highRiskProbability").floatValue = 0f;
                settings.FindProperty("highRiskExpectedResets").floatValue = 0f;
                settings.FindProperty("highRiskObservationsRequired").intValue = 1;
            }
            settings.ApplyModifiedPropertiesWithoutUndo();
        }
        bool fromHttp = HasArgument("-openrdwUseInitialHttp");
        int budget = HasArgument("-openrdwExerciseTightBudget") ? TightBudgetSeconds : TourBudgetSeconds;
        Require(crossHall ? coordinator.BeginTour(TourCoordinator.DefaultIntent, budget, fromHttp,
            ExperimentModes[Mode - 'A'], CrossHallExhibits, CrossHallRequired) :
            coordinator.BeginTour(TourCoordinator.DefaultIntent, budget, fromHttp, ExperimentModes[Mode - 'A']),
            "The production coordinator rejected the start request.");
        resettingSegment = null;
        lastSegmentId = 0;
        sawIntermediateWaypoint = false;
        sentIntentUpdate = false;
        sentSupersedingIntent = false;
        revisedIntent = Argument("-openrdwIntentUpdate");
        supersedingIntent = Argument("-openrdwSupersedeWith");
        nextRead = EditorApplication.timeSinceStartup;
        SessionState.SetInt(StageKey, (int)Stage.Running);
    }

    private static void ObserveTour()
    {
        if (configuration.experimentInProgress && configuration.redirectedAvatars.Count == 1)
            ObserveMovement(configuration.redirectedAvatars[0].GetComponent<MovementManager>());

        double now = EditorApplication.timeSinceStartup;
        if (now < nextRead)
            return;
        nextRead = now + 0.2;

        string directory = configuration.statisticsLogger.RESULT_WITH_TIME_DIRECTORY;
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            return;
        string[] logs = Directory.GetFiles(Path.GetFullPath(directory), "Tour-*.jsonl")
            .Where(path => !existingLogs.Contains(path)).ToArray();
        Require(logs.Length <= 1, "More than one new tour session was recorded for mode " + Mode + ".");
        if (logs.Length == 0)
            return;
        var events = File.ReadAllLines(logs[0]).Select(line => JsonUtility.FromJson<TourEvent>(line)).ToArray();
        if (supersedingIntent != null && sentIntentUpdate && !sentSupersedingIntent &&
            events.Any(entry => entry.eventName == "candidate" && entry.reason == "before_replan"))
        {
            var coordinator = UnityEngine.Object.FindObjectOfType<TourCoordinator>();
            sentSupersedingIntent = coordinator.RequestIntentUpdate(supersedingIntent);
            Require(sentSupersedingIntent, "The coordinator rejected the superseding intent.");
        }
        if (!events.Any(entry => entry.eventName == "trial_end"))
            return;

        ValidateEvents(events, logs[0]);
        Require(revisedIntent == null || sentIntentUpdate,
            "The configured intent update was never requested during a Reset.");
        Require(supersedingIntent == null || sentSupersedingIntent, "The superseding intent was never delivered.");
        ExitTrial();
    }

    private static void ExitTrial()
    {
        SessionState.SetInt(StageKey, (int)Stage.ExitingPlay);
        EditorApplication.ExitPlaymode();
    }

    private static void ObserveMovement(MovementManager movement)
    {
        var segment = movement.TourSegment;
        var redirection = movement.redirectionManager;
        if (segment == null || redirection == null)
            return;
        if (lastSegmentId == segment.Id && movement.waypointIterator > 0)
            sawIntermediateWaypoint = true;
        lastSegmentId = segment.Id;
        if (!redirection.inReset)
        {
            resettingSegment = null;
            return;
        }
        if (resettingSegment == null)
        {
            resettingSegment = segment;
            resetWaypointIndex = movement.waypointIterator;
            resetWaypointPosition = redirection.targetWaypoint.position;
            if (!sentIntentUpdate && revisedIntent != null)
            {
                var coordinator = UnityEngine.Object.FindObjectOfType<TourCoordinator>();
                sentIntentUpdate = coordinator.RequestIntentUpdate(revisedIntent,
                    HasArgument("-openrdwAddHistoryRequirement") ? new[] { OptionalPoiId } : Array.Empty<string>());
                Require(sentIntentUpdate, "The production coordinator rejected the configured intent update.");
            }
        }
        Require(ReferenceEquals(resettingSegment, segment) && resetWaypointIndex == movement.waypointIterator &&
            resetWaypointPosition == redirection.targetWaypoint.position, "A Reset changed the active route or waypoint.");
    }

    private static void ValidateEvents(TourEvent[] events, string path)
    {
        var first = events[0];
        var end = events[events.Length - 1];
        Require(first.eventName == "plan" && end.eventName == "trial_end" &&
            events.All(entry => entry.sessionId == first.sessionId), "Session or event boundaries differ.");
        bool fromHttp = HasArgument("-openrdwUseInitialHttp");
        Require(!fromHttp || first.planSource == "http", "The HTTP startup plan fell back to the fixed planner.");
        if (HasArgument("-openrdwExerciseTightBudget"))
        {
            Require(end.endState != 0 && !end.tourCompleted && end.requiredVisited == 0 && end.resets == 0 &&
                events.All(entry => entry.eventName != "segment_committed") &&
                events.Any(entry => entry.eventName == "candidate" && entry.simulatedSeconds > TightBudgetSeconds) &&
                events.Any(entry => entry.eventName == "decision" && !entry.feasible),
                "The hard time budget did not prevent submission at the entrance.");
            Debug.Log("OPENRDW_TIGHT_BUDGET_PASS Expected-Reset optimization refused the tour at START. " + path);
            return;
        }
        Require(end.endState == 0, "Tour failed: " + end.status);
        var required = HasArgument("-openrdwAddHistoryRequirement")
            ? requiredOrder.Concat(new[] { OptionalPoiId }).ToArray()
            : requiredOrder;
        Require(!end.overBudget && end.requiredCount == required.Length &&
            end.requiredVisited == end.requiredCount && required.All(poi => end.order.Contains(poi)) &&
            end.order.Length == end.order.Distinct().Count(), "Budget or unique required POI coverage failed.");
        Require(end.resets > 0, "The AutoPilot regression must exercise a Reset lifecycle.");

        TourEvent committed = null;
        TourEvent resetStart = null;
        var arrivals = new List<string>();
        int resets = 0;
        int segmentResets = 0;
        int previousStep = 0;
        int intentUpdates = 0;
        bool usedIntermediateRoute = false;
        foreach (var entry in events)
        {
            Require(entry.step >= previousStep, "Event steps are not monotonic.");
            previousStep = entry.step;
            switch (entry.eventName)
            {
                case "segment_committed":
                    Require(committed == null && resetStart == null && entry.segmentId == arrivals.Count + 1 &&
                        entry.waypoints.Length > 0, "A route was committed outside a legal decision point.");
                    usedIntermediateRoute |= entry.waypoints.Length > 1;
                    committed = entry;
                    segmentResets = 0;
                    break;
                case "reset_started":
                    Require(SameSegment(entry, committed) && resetStart == null && entry.resets == ++resets,
                        "Reset start has an invalid segment or count.");
                    segmentResets++;
                    resetStart = entry;
                    break;
                case "reset_ended":
                    Require(SameSegment(entry, resetStart) && entry.waypointIndex == resetStart.waypointIndex &&
                        entry.resets == resets, "Reset end did not resume its original waypoint.");
                    resetStart = null;
                    break;
                case "poi_reached":
                    Require(SameSegment(entry, committed) && resetStart == null && entry.resets == segmentResets,
                        "POI arrival did not match the committed segment and its Reset count.");
                    if (Mode == 'A' || Mode == 'B')
                        Require(entry.resets == committed.predictedResets, "Nominal baseline Reset prediction drifted.");
                    double predicted = committed.observedPrediction ? committed.meanResets : committed.predictedResets;
                    Require(Near(entry.resetCountError, entry.resets - predicted),
                        "The paired Reset count error disagrees with the prediction recorded at commit.");
                    arrivals.Add(entry.poi);
                    committed = null;
                    break;
                case "intent_updated":
                    intentUpdates++;
                    if (intentUpdates == 1)
                        Require(SameSegment(committed, resetStart), "The initial intent update did not occur during a Reset.");
                    else
                        Require(supersedingIntent != null && intentUpdates == 2 && committed == null && resetStart == null,
                            "Superseding an intent changed the active route.");
                    break;
                case "semantic_replan":
                    Require(committed == null && resetStart == null && arrivals.Count > 0 &&
                        entry.poi == arrivals[arrivals.Count - 1], "Semantic replanning ran outside a POI decision.");
                    if (entry.feasible)
                        Require(entry.semanticValidated && !entry.order.Intersect(arrivals).Any(),
                            "The accepted semantic plan included already visited POIs or skipped validation.");
                    break;
            }
        }
        Require(resets == end.resets && resetStart == null && committed == null &&
            arrivals.SequenceEqual(end.order), "Trial summary did not reconcile with segment events.");
        ValidateMetrics(events, end);
        if (Mode >= 'C' && Mode <= 'E')
            ValidateOptimization(events, first);
        if (Mode == 'F')
        {
            Require(events.Count(entry => entry.eventName == "guidance_request") == arrivals.Count &&
                events.Count(entry => entry.eventName == "guidance_response" ||
                    entry.eventName == "guidance_fallback") == arrivals.Count,
                "The AutoPilot dual-model trial is missing decision correlation.");
        }
        else
            Require(events.All(entry => entry.eventName != "guidance_request"), "An A–E condition called Model 2.");
        if (HasArgument("-openrdwExerciseSustainedRisk"))
        {
            Require(events.Any(entry => entry.eventName == "risk_refresh") &&
                events.Any(entry => entry.eventName == "semantic_replan" && entry.reason == "sustained_reset_risk" &&
                    entry.feasible && entry.semanticValidated), "The post-Reset risk refresh did not lead to a legal replan.");
        }
        if (usedIntermediateRoute)
            Require(sawIntermediateWaypoint, "The AutoPilot did not advance an ordinary intermediate waypoint.");
        if (legacyFixture && !fromHttp && (Mode == 'A' || Mode == 'B'))
            Require(end.order.SequenceEqual(requiredOrder) && end.resets == 6,
                "The default first-version 3-POI / 6-Reset baseline changed.");

        string expectation = Argument("-openrdwExpectReplan");
        if (expectation != null)
        {
            var replans = events.Where(entry => entry.eventName == "semantic_replan" && entry.reason == "visitor_intent").ToArray();
            bool accepted = expectation == "accepted";
            int expectedCount = supersedingIntent == null ? 1 : 2;
            Require(replans.Length == expectedCount, "The number of visitor replans differs from the expected count.");
            var latest = replans[replans.Length - 1];
            Require(latest.feasible == accepted &&
                (accepted ? latest.semanticValidated : !string.IsNullOrEmpty(latest.status)),
                "The expected successful replan or rejection was missing.");
            if (supersedingIntent != null)
            {
                Require(!replans[0].feasible && !string.IsNullOrEmpty(replans[0].status) &&
                    replans[0].status.IndexOf("visitor updated", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    end.order.SequenceEqual(first.order), "A superseded model response replaced the active tour.");
            }
            else if (accepted || HasArgument("-openrdwAddHistoryRequirement"))
                Require(end.order.Contains(OptionalPoiId), "The revised visit omitted the requested optional exhibit.");
            else
                Require(end.order.SequenceEqual(first.order), "Rejected replan changed the baseline visit.");
        }

        double maxDecisionMs = events.Where(entry => entry.eventName == "decision")
            .Select(entry => entry.elapsedMilliseconds).DefaultIfEmpty().Max();
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "OPENRDW_EXPERIMENT_PASS {0} resets={1} required={2}/{3} simulatedSeconds={4:F2} maxDecisionMs={5:F2} {6}",
            Mode, end.resets, end.requiredVisited, end.requiredCount, end.simulatedSeconds, maxDecisionMs, path));
    }

    private static void ValidateMetrics(TourEvent[] events, TourEvent end)
    {
        Require(end.tourCompleted && end.observedMotionSteps > 0 && end.actualMinimumClearance > 0 &&
            end.safetyViolationSteps == 0 && end.safetyViolationRate == 0, "Safety telemetry or completion failed.");
        Require(end.resetIntervalCount == end.resets - 1 && end.tebrSeconds > 0f && end.vdbrMeters > 0f,
            "Reset intervals were not measured consistently.");
        var reached = events.Where(entry => entry.eventName == "poi_reached").ToArray();
        Require(end.predictionObservationCount == reached.Length &&
            Near(end.resetCountMae, reached.Average(entry => Math.Abs(entry.resetCountError))),
            "Trial MAE does not match the paired segment errors.");
        var observed = reached.Where(entry => entry.observedPrediction).ToArray();
        Require(end.probabilityObservationCount == observed.Length,
            "Probability observation count does not match the segment events.");
        if (Mode >= 'C')
        {
            Require(observed.Length == reached.Length && observed.All(entry => entry.predictionConfidence >= 0 &&
                entry.predictionConfidence <= 1), "A probabilistic segment is missing prediction confidence.");
            double brier = observed.Average(entry =>
            {
                double error = entry.resetProbability - (entry.resets > 0 ? 1 : 0);
                return error * error;
            });
            Require(Near(end.brierScore, brier), "Trial Brier score disagrees with segment outcomes.");
        }
    }

    private static void ValidateOptimization(TourEvent[] events, TourEvent first)
    {
        var decisions = events.Where(entry => entry.eventName == "decision").ToArray();
        Require(decisions.Length == events.Count(entry => entry.eventName == "segment_committed"),
            "Every committed segment must correspond to exactly one risk decision.");
        foreach (var decision in decisions)
        {
            var feasible = events.Where(entry => entry.eventName == "candidate" && entry.reason == "final" &&
                entry.decisionId == decision.decisionId && entry.segmentId == decision.segmentId && entry.feasible).ToArray();
            Require(feasible.Length > 0, "The risk decision had no feasible candidate.");
            foreach (var candidate in feasible)
            {
                int[] resets = candidate.resetSampleCounts;
                Require(resets.Length == candidate.completedSamples && resets.Length == candidate.requestedSamples &&
                    resets.Length > 0, "A feasible candidate has incomplete samples.");
                double tailMass = resets.Length * (1 - first.tailQuantile);
                Require(tailMass > 0 && tailMass <= resets.Length, "The recorded CVaR quantile is invalid.");
                var descending = resets.OrderByDescending(count => count).ToArray();
                int full = (int)Math.Floor(tailMass);
                double sum = descending.Take(full).Sum();
                if (full < descending.Length)
                    sum += descending[full] * (tailMass - full);
                double expected = resets.Average();
                double cvar = sum / tailMass;
                Require(Near(candidate.meanResets, expected) && Near(candidate.cvar, cvar) &&
                    Near(candidate.riskCost, expected + first.riskWeight * cvar) &&
                    Near(candidate.resetProbability, (double)resets.Count(count => count > 0) / resets.Length),
                    "A candidate risk score disagrees with its Reset samples.");
            }

            var chosen = feasible.SingleOrDefault(entry => entry.order.SequenceEqual(decision.order));
            Require(chosen != null && decision.feasible && Near(chosen.riskCost, feasible.Min(entry => entry.riskCost)) &&
                Near(decision.meanResets, chosen.meanResets) && Near(decision.cvar, chosen.cvar) &&
                Near(decision.riskCost, chosen.riskCost), "The selected route is not the minimum-cost feasible candidate.");
            var committed = events.Single(entry => entry.eventName == "segment_committed" && SameSegment(entry, decision));
            Require(chosen.order[0] == committed.poi, "The optimizer did not submit the selected order's next POI.");
        }
    }

    private static bool Near(double left, double right) => Math.Abs(left - right) <= 1e-6;

    private static bool SameSegment(TourEvent entry, TourEvent reference) =>
        entry != null && reference != null && entry.segmentId == reference.segmentId && entry.decisionId == reference.decisionId &&
        entry.poi == reference.poi;

    private static char Mode => SessionState.GetString(ModeKey, "")[SessionState.GetInt(IndexKey, 0)];

    private static string Argument(string flag)
    {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, flag);
        if (index < 0)
            return null;
        Require(index + 1 < args.Length && !args[index + 1].StartsWith("-", StringComparison.Ordinal),
            flag + " needs a value.");
        return args[index + 1];
    }

    private static bool HasArgument(string flag) => Array.IndexOf(Environment.GetCommandLineArgs(), flag) >= 0;

    private static void Require(bool condition, string reason)
    {
        if (!condition)
            throw new InvalidOperationException(reason);
    }

    private static void Fail(Exception error)
    {
        Debug.LogException(error);
        Finish(1);
    }

    private static void Finish(int code)
    {
        SessionState.SetInt(StageKey, (int)Stage.Idle);
        EditorApplication.update -= Update;
        if (Application.isBatchMode)
            EditorApplication.Exit(code);
        else if (EditorApplication.isPlaying)
            EditorApplication.ExitPlaymode();
        else
            EditorSceneManager.OpenScene(MuseumPath, OpenSceneMode.Single);
    }
}
