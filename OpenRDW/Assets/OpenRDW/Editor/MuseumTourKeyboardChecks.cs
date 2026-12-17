using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>Runs the authored Keyboard scene with synthetic key samples through KeyboardController.</summary>
[InitializeOnLoad]
public static class MuseumTourKeyboardChecks
{
    private const string MuseumPath = "Assets/OpenRDW/Scenes/MuseumTour.unity";
    private const string StageKey = "OpenRDW.KeyboardChecks.Stage";
    private const string DeadlineKey = "OpenRDW.KeyboardChecks.Deadline";
    private const string ModesKey = "OpenRDW.KeyboardChecks.Modes";
    private const string IndexKey = "OpenRDW.KeyboardChecks.Index";
    private const string EditorArguments = "OpenRDW.KeyboardChecks.Editor.";
    private static TourExperimentMode Mode =>
        (TourExperimentMode)(SessionState.GetString(ModesKey, "F")[SessionState.GetInt(IndexKey, 0)] - 'A');
    private enum Stage { Idle, Entering, Running, Leaving }

    private static GlobalConfiguration configuration;
    private static TourCoordinator coordinator;
    private static HashSet<string> previousLogs;
    private static double nextRead;
    private static int inputFrame = -1;
    private static KeyCode selectedKey;
    private static int forwardSteps;
    private static int turnSteps;
    private static bool observedMovement;
    private static Vector3 initialPosition;
    private static bool observedInitialPosition;
    private static int previousCaptureFramerate;
    private static string expectation;
    private static string lastLogPath;
    private static readonly System.Reflection.FieldInfo PlannerStatus = typeof(TourCoordinator).GetField("status",
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
    private static readonly System.Reflection.FieldInfo PendingPlan = typeof(TourCoordinator).GetField("requestCancellation",
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    static MuseumTourKeyboardChecks()
    {
        if (SessionState.GetInt(StageKey, 0) != (int)Stage.Idle)
            EditorApplication.update += Update;
    }

    public static void RunInEditor(string modes, string endpoint, string intent, string firstPoi, int budget,
        string expectedGuidance = null, bool fullMuseum = false, bool goalTour = false)
    {
        Require(!EditorApplication.isPlayingOrWillChangePlaymode &&
            SessionState.GetInt(StageKey, 0) == (int)Stage.Idle, "Finish the active Play Mode check first.");
        Require(EditorSceneManager.GetActiveScene().path == MuseumPath, "Open MuseumTour before running the check.");
        SessionState.SetString(EditorArguments + "-openrdwKeyboardEndpoint", endpoint);
        SessionState.SetString(EditorArguments + "-openrdwFullMuseum", fullMuseum ? "true" : "");
        SessionState.SetString(EditorArguments + "-openrdwGoalTour", goalTour ? "true" : "");
        SessionState.SetString(EditorArguments + "-openrdwKeyboardIntent", intent);
        SessionState.SetString(EditorArguments + "-openrdwKeyboardFirstPoi", firstPoi);
        SessionState.SetString(EditorArguments + "-openrdwKeyboardBudget", budget.ToString());
        SessionState.SetString(EditorArguments + "-openrdwKeyboardExpect", expectedGuidance ??
            (endpoint == null ? "fallback" : "response"));
        SessionState.SetString(EditorArguments + "-openrdwKeyboardFast", "true");
        StartChecks(modes);
    }

    // Run in a disposable editor with -batchmode -executeMethod MuseumTourKeyboardChecks.Run (without -quit).
    // Optional: -openrdwKeyboardEndpoint URL, -openrdwKeyboardIntent TEXT, -openrdwKeyboardExpect response|fallback|rejected|failed.
    public static void Run()
    {
        if (!Application.isBatchMode)
            throw new InvalidOperationException("Run the Keyboard check in a dedicated batch Editor.");

        try
        {
            StartChecks(Argument("-openrdwKeyboardModes") ?? "F");
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    private static void StartChecks(string modes)
    {
        Require(!string.IsNullOrEmpty(modes) && modes.All(mode => mode >= 'A' && mode <= 'F') &&
            modes.Distinct().Count() == modes.Length, "Use distinct mode letters A through F.");
        SessionState.SetString(ModesKey, modes);
        SessionState.SetInt(IndexKey, 0);
        Directory.SetCurrentDirectory(Path.GetDirectoryName(Application.dataPath));
        StartMode();
        EditorApplication.update += Update;
    }

    private static void StartMode()
    {
        if (Application.isBatchMode)
            EditorSceneManager.OpenScene(MuseumPath, OpenSceneMode.Single);
        var authored = UnityEngine.Object.FindObjectOfType<GlobalConfiguration>();
        Require(authored != null && authored.movementController == GlobalConfiguration.MovementController.Keyboard &&
            !authored.useSimulationTime && authored.avatarNum == 1 && !authored.networkingMode && !authored.runInBackstage,
            "MuseumTour must use the authored one-avatar local Keyboard entry point and real-time clock.");
        Require(UnityEngine.Object.FindObjectOfType<TourCoordinator>() != null, "Missing TourCoordinator.");
        SessionState.SetFloat(DeadlineKey, (float)EditorApplication.timeSinceStartup + 240f);
        SessionState.SetInt(StageKey, (int)Stage.Entering);
        EditorApplication.EnterPlaymode();
    }

    private static void Update()
    {
        try
        {
            Require(EditorApplication.timeSinceStartup < SessionState.GetFloat(DeadlineKey, 0),
                "Keyboard Play Mode timed out. Status: " + (coordinator == null ? "" : PlannerStatus.GetValue(coordinator)) +
                ". Session log: " + lastLogPath);
            switch ((Stage)SessionState.GetInt(StageKey, 0))
            {
                case Stage.Entering when EditorApplication.isPlaying:
                    BeginTour();
                    break;
                case Stage.Running when EditorApplication.isPlaying:
                    Observe();
                    break;
                case Stage.Leaving when !EditorApplication.isPlayingOrWillChangePlaymode:
                    int index = SessionState.GetInt(IndexKey, 0) + 1;
                    if (index >= SessionState.GetString(ModesKey, "F").Length)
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

    private static void BeginTour()
    {
        configuration = UnityEngine.Object.FindObjectOfType<GlobalConfiguration>();
        coordinator = UnityEngine.Object.FindObjectOfType<TourCoordinator>();
        Require(configuration != null && coordinator != null &&
            configuration.movementController == GlobalConfiguration.MovementController.Keyboard,
            "Play Mode did not load the authored Keyboard components.");
        // OpenVR can log a missing headset on Play Mode entry even for the keyboard fixture.
        EditorApplication.isPaused = false;

        string endpoint = Argument("-openrdwKeyboardEndpoint") ?? Argument("-openrdwPlanEndpoint");
        string intent = Argument("-openrdwKeyboardIntent") ?? TourCoordinator.DefaultIntent;
        expectation = Argument("-openrdwKeyboardExpect") ?? (endpoint == null ? "fallback" : "response");
        Require(new[] { "response", "fallback", "rejected", "failed" }.Contains(expectation),
            "Use -openrdwKeyboardExpect response, fallback, rejected, or failed.");
        string budgetArgument = Argument("-openrdwKeyboardBudget");
        int budget = budgetArgument == null ? 120 : int.Parse(budgetArgument);
        if (endpoint != null)
        {
            var settings = new SerializedObject(coordinator);
            settings.FindProperty("plannerEndpoint").stringValue = endpoint;
            string timeoutArgument = Argument("-openrdwKeyboardRequestTimeout");
            if (timeoutArgument != null)
            {
                int timeout = int.Parse(timeoutArgument);
                settings.FindProperty("plannerTimeoutSeconds").intValue = timeout;
                settings.FindProperty("replanTimeoutSeconds").intValue = timeout;
            }
            settings.ApplyModifiedPropertiesWithoutUndo();
        }

        string resultRoot = Path.GetFullPath("Experiment Results");
        previousLogs = new HashSet<string>(Directory.Exists(resultRoot)
            ? Directory.GetFiles(resultRoot, "Tour-*.jsonl", SearchOption.AllDirectories)
            : Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

        // The local scenario can advance deterministic input samples faster than real time.
        // Network scenarios retain the normal Unity frame clock unless explicitly requested.
        previousCaptureFramerate = Time.captureFramerate;
        if (endpoint == null || HasArgument("-openrdwKeyboardFast"))
            Time.captureFramerate = 60;
        KeyboardController.TestInput = ReadSyntheticKey;
        bool full = HasArgument("-openrdwFullMuseum");
        bool started = HasArgument("-openrdwGoalTour")
            ? full ? coordinator.BeginGoalTour(intent, endpoint != null, Mode) :
                coordinator.BeginGoalTour(intent, endpoint != null, Mode,
                    MuseumTourExperimentChecks.CrossHallExhibits, MuseumTourExperimentChecks.CrossHallRequired)
            : full ? coordinator.BeginTour(intent, budget, endpoint != null, Mode) :
                coordinator.BeginTour(intent, budget, endpoint != null, Mode,
                    MuseumTourExperimentChecks.CrossHallExhibits, MuseumTourExperimentChecks.CrossHallRequired);
        Require(started, "The production Keyboard start request was rejected.");
        SessionState.SetInt(StageKey, (int)Stage.Running);
        nextRead = EditorApplication.timeSinceStartup;
    }

    private static bool ReadSyntheticKey(KeyCode key)
    {
        if (inputFrame != Time.frameCount)
        {
            inputFrame = Time.frameCount;
            selectedKey = KeyCode.None;
            MovementManager movement = configuration.redirectedAvatars[0].GetComponent<MovementManager>();
            RedirectionManager redirection = movement.redirectionManager;
            if (movement.TourSegment != null && !movement.ShouldHoldTourMovement && !redirection.inReset &&
                redirection.targetWaypoint != null)
            {
                Vector3 head = redirection.headTransform.position;
                if (!observedInitialPosition)
                {
                    initialPosition = head;
                    observedInitialPosition = true;
                }
                observedMovement |= Vector3.Distance(initialPosition, head) > 0.1f;

                Vector3 desired = Utilities.FlattenedDir3D(redirection.targetWaypoint.position - head);
                float angle = Vector3.SignedAngle(Utilities.FlattenedDir3D(redirection.headTransform.forward),
                    desired, Vector3.up);
                // Use ordinary W and arrow input. Unity applies the same movement, clearance checks, gains and resets.
                if (Mathf.Abs(angle) > Mathf.Max(3f, configuration.rotationSpeed * configuration.GetDeltaTime()))
                {
                    selectedKey = angle > 0f ? KeyCode.RightArrow : KeyCode.LeftArrow;
                    turnSteps++;
                }
                else
                {
                    selectedKey = KeyCode.W;
                    forwardSteps++;
                }
            }
        }
        return selectedKey == key;
    }

    private static void Observe()
    {
        if (EditorApplication.timeSinceStartup < nextRead)
            return;
        nextRead = EditorApplication.timeSinceStartup + 0.2;

        string directory = configuration.statisticsLogger?.RESULT_WITH_TIME_DIRECTORY;
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            return;
        string[] logs = Directory.GetFiles(Path.GetFullPath(directory), "Tour-*.jsonl")
            .Where(path => !previousLogs.Contains(path)).ToArray();
        Require(logs.Length <= 1, "More than one new Keyboard tour session was recorded.");
        if (logs.Length == 0)
        {
            Require(configuration.experimentInProgress || coordinator.IsReadyToStart || PendingPlan.GetValue(coordinator) != null,
                "The tour failed to start: " + PlannerStatus.GetValue(coordinator));
            return;
        }
        lastLogPath = logs[0];
        TourSessionLog.Entry[] events = File.ReadAllLines(lastLogPath)
            .Select(line => JsonUtility.FromJson<TourSessionLog.Entry>(line)).ToArray();
        if (!events.Any(entry => entry.eventName == "trial_end"))
            return;

        Validate(events);
        KeyboardController.TestInput = null;
        Time.captureFramerate = previousCaptureFramerate;
        SessionState.SetInt(StageKey, (int)Stage.Leaving);
        EditorApplication.ExitPlaymode();
    }

    private static void Validate(TourSessionLog.Entry[] events)
    {
        var plan = events.First();
        var end = events.Last();
        Require(plan.eventName == "plan" && end.eventName == "trial_end" &&
            plan.motionMode == "Keyboard" && plan.mode == Mode.ToString() &&
            plan.motionModel == RDWMotionModelIds.KeyboardWaypoint &&
            events.All(entry => entry.sessionId == plan.sessionId), "Keyboard session or event boundary differs.");
        Require(end.endState == 0 && end.tourCompleted && !end.overBudget,
            "Keyboard tour failed: " + end.status);
        if (HasArgument("-openrdwGoalTour"))
        {
            Require(events.All(item => !item.timeLimitEnabled && item.timeBudgetSeconds == 0) &&
                end.targetPoiCoverage == 1 && end.remainingPoiIds.Length == 0 &&
                end.completionReason == "all_targets_reached" && new HashSet<string>(plan.targetPoiIds).SetEquals(end.order),
                "A goal tour lost a target or used a budget.");
            var choices = events.Where(item => item.eventName == "decision").ToArray();
            Require(choices.Length == end.order.Length && choices.Select(item => item.poi).SequenceEqual(end.order) &&
                choices.All(choice => choice.order.Length == choice.remainingPoiIds.Length &&
                    new HashSet<string>(choice.order).SetEquals(choice.remainingPoiIds) &&
                    events.Any(item => item.eventName == "candidate" && item.decisionId == choice.decisionId &&
                        item.order.SequenceEqual(choice.order))), "A decision skipped evaluation or repeated a visited target.");
            if (Mode == TourExperimentMode.Fixed)
                Require(choices.First().order.SequenceEqual(end.order), "The fixed suffix changed.");
            if (Mode == TourExperimentMode.DualModel && plan.intent.StartsWith("MockOrder "))
                Require(plan.intent.Split(' ').Skip(1).SequenceEqual(end.order) &&
                    events.Count(item => item.eventName == "guidance_response") == end.order.Length,
                    "Model 2 did not select each of the requested Mock stops.");
        }
        Require(end.requiredVisited == end.requiredCount && end.requiredPoiIds.All(poi => end.order.Contains(poi)) &&
            end.order.Distinct().Count() == end.order.Length, "Required POI coverage or visit uniqueness failed.");
        var firstPoi = Argument("-openrdwKeyboardFirstPoi");
        if (firstPoi != null)
            Require(plan.planSource == "http" && end.order[0] == firstPoi,
                "The requested initial model exhibit was not the actual first stop.");
        Require(observedMovement && forwardSteps > 0 && turnSteps > 0,
            "The authored keyboard-controlled avatar did not move and turn through the synthetic key input.");
        if (Mode >= TourExperimentMode.ExpectedResets)
            Require(events.Any(entry => entry.eventName == "candidate" && entry.observedPrediction &&
                entry.motionModel == RDWMotionModelIds.KeyboardWaypoint), "Keyboard risk prediction is missing.");
        Require(end.safetyViolationSteps == 0 && end.actualMinimumClearance > 0f,
            "A simulated movement crossed the physical boundary or obstacle geometry.");

        var requests = events.Where(entry => entry.eventName == "guidance_request").ToArray();
        if (Mode == TourExperimentMode.DualModel)
        {
            Require(requests.Length > 0 && requests.All(entry =>
                entry.guidanceSchemaVersion == TourGuidanceSchema.OursVersion &&
                entry.guidanceCandidates != null && entry.guidanceCandidates.Length > 0 &&
                entry.guidanceCandidates.All(candidate => candidate.prediction?.motionModel == RDWMotionModelIds.KeyboardWaypoint) &&
                entry.hasCurrentClearance && entry.currentClearanceMeters > 0f),
                "Missing versioned predictions or valid physical clearance in Model 2 requests.");
            Require(events.Any(entry => entry.eventName == "guidance_" + expectation),
                "The expected guidance " + expectation + " event is missing.");
            var committed = events.Where(entry => entry.eventName == "segment_committed").ToArray();
            var published = events.Where(entry => entry.eventName == "guidance_published").ToArray();
            Require(published.Length == committed.Length && published.All(item =>
                OursGuidance.IsValidText(item.semanticGuidance) && committed.Any(segment =>
                    segment.segmentId == item.segmentId && segment.decisionId == item.decisionId &&
                    segment.poi == item.nextPoiId && segment.selectedCandidateId == item.selectedCandidateId &&
                    Array.IndexOf(events, segment) < Array.IndexOf(events, item))),
                "Visitor guidance must publish exactly once after a matching committed segment.");
        }
        else
            Require(requests.Length == 0, "An A–E condition called Model 2.");

        TourSessionLog.Entry activeSegment = null;
        TourSessionLog.Entry resetStart = null;
        var arrivals = new List<string>();
        int lastRuntimeEvent = 0;
        int resetCount = 0;
        int waypoints = 0;
        foreach (var entry in events)
        {
            if (entry.runtimeEventId > 0)
            {
                Require(entry.runtimeEventId > lastRuntimeEvent, "Runtime event IDs are not strictly ordered.");
                lastRuntimeEvent = entry.runtimeEventId;
            }
            switch (entry.eventName)
            {
                case "segment_committed":
                    Require(activeSegment == null && resetStart == null && entry.segmentId == arrivals.Count + 1 &&
                        entry.waypoints.Length > 0 && (Mode != TourExperimentMode.DualModel ||
                            requests.Any(request => request.decisionId == entry.decisionId &&
                                request.stateVersion == entry.stateVersion && request.guidanceRequestId == entry.guidanceRequestId &&
                                request.guidanceCandidates.Any(candidate => candidate.id == entry.selectedCandidateId &&
                                    candidate.nextPoiId == entry.poi))),
                        "A Keyboard segment committed outside a current legal Guidance decision.");
                    activeSegment = entry;
                    break;
                case "waypoint_reached":
                    Require(activeSegment != null && resetStart == null && entry.segmentId == activeSegment.segmentId &&
                        entry.waypointIndex < activeSegment.waypoints.Length - 1,
                        "An ordinary waypoint advanced during a reset or outside its segment.");
                    waypoints++;
                    break;
                case "reset_started":
                    Require(activeSegment != null && resetStart == null, "Reset began outside its committed segment.");
                    resetStart = entry;
                    resetCount++;
                    break;
                case "reset_ended":
                    Require(resetStart != null && resetStart.segmentId == entry.segmentId &&
                        resetStart.waypointIndex == entry.waypointIndex &&
                        resetStart.resetEventVersion < entry.resetEventVersion, "Reset did not resume its original waypoint.");
                    resetStart = null;
                    break;
                case "poi_reached":
                    Require(activeSegment != null && resetStart == null && entry.segmentId == activeSegment.segmentId &&
                        entry.poi == activeSegment.poi, "POI arrival did not match its current segment.");
                    arrivals.Add(entry.poi);
                    activeSegment = null;
                    break;
            }
        }
        Require(resetStart == null && activeSegment == null && arrivals.SequenceEqual(end.order) &&
            resetCount == end.resets && resetCount > 0, "Terminal events did not reconcile with POI and Reset history.");
        Require(events.Where(entry => entry.eventName == "segment_committed").Sum(entry => entry.waypoints.Length - 1) == waypoints,
            "Ordinary waypoint events do not reconcile with committed route corners.");
        Debug.Log($"OPENRDW_KEYBOARD_PASS {Mode} required={end.requiredVisited}/{end.requiredCount} resets={resetCount} " +
            $"waypoints={waypoints} forwardSteps={forwardSteps} turnSteps={turnSteps} minClearance={end.actualMinimumClearance:F3} " +
            $"elapsed={end.elapsedSeconds:F2}s wall={end.wallSeconds:F2}s clock={end.clockSource} " +
            $"source=synthetic-legacy-keyboard expectedGuidance={expectation} log={lastLogPath}");
    }

    private static string Argument(string flag)
    {
        if (!Application.isBatchMode)
        {
            var value = SessionState.GetString(EditorArguments + flag, "");
            return string.IsNullOrEmpty(value) ? null : value;
        }

        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, flag);
        if (index < 0)
            return null;
        Require(index + 1 < args.Length && !args[index + 1].StartsWith("-", StringComparison.Ordinal), flag + " requires a value.");
        return args[index + 1];
    }

    private static bool HasArgument(string flag) => !Application.isBatchMode
        ? Argument(flag) != null : Array.IndexOf(Environment.GetCommandLineArgs(), flag) >= 0;

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void Fail(Exception error)
    {
        Debug.LogException(error);
        Finish(1);
    }

    private static void Finish(int code)
    {
        KeyboardController.TestInput = null;
        SessionState.SetInt(StageKey, (int)Stage.Idle);
        EditorApplication.update -= Update;
        if (Application.isBatchMode)
            EditorApplication.Exit(code);
        else if (EditorApplication.isPlaying)
        {
            Time.captureFramerate = previousCaptureFramerate;
            EditorApplication.ExitPlaymode();
        }
    }
}
