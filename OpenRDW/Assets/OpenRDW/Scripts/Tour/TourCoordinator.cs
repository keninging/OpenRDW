using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Serialization;
using Stopwatch = System.Diagnostics.Stopwatch;

public sealed partial class TourCoordinator : MonoBehaviour
{
    public const string DefaultIntent = "Explore the museum exhibits.";

    [SerializeField] private TourMap map;
    [SerializeField] private GlobalConfiguration configuration;
    [SerializeField] private string plannerEndpoint = HttpTourPlanner.DefaultEndpoint;
    [SerializeField, Min(1)] private int plannerTimeoutSeconds = HttpTourPlanner.DefaultTimeoutSeconds;
    [SerializeField] private bool showControls = true;
    [SerializeField] private bool optimizeAtPoi = true;
    [SerializeField] private bool useHttpPlanner;
    [Tooltip("Stop before starting a trial if the initial HTTP semantic plan fails.")]
    [SerializeField] private bool requireHttpSemanticPlan;
    [Tooltip("Additional exhibits required by this task. Leave empty for an open visit.")]
    [SerializeField] private string[] taskRequiredPoiIds = Array.Empty<string>();
    [SerializeField, FormerlySerializedAs("experimentMode")]
    private TourExperimentMode decisionMode = TourExperimentMode.LegacyAdaptive;
    [SerializeField, Min(0.01f)] private float manualWaypointArrivalRadius = 0.30f;
    [SerializeField, Min(0.01f)] private float hmdScenarioWalkingSpeed = 1.2f;
    [SerializeField, Min(1f)] private float hmdScenarioTurnSpeed = 90f;
    [SerializeField] private RDWPredictionSettings predictionSettings = new RDWPredictionSettings();
    [SerializeField] private TourRiskSettings riskSettings = new TourRiskSettings();
    [SerializeField, Min(1)] private int replanTimeoutSeconds = 15;
    [SerializeField, Min(1)] private int highRiskObservationsRequired = 2;
    [SerializeField, Min(0)] private float highRiskExpectedResets = 1.5f;
    [SerializeField, Range(0, 1)] private float highRiskProbability = 0.8f;
    [SerializeField, Min(1)] private int riskRefreshIntervalSeconds = 1;
    [SerializeField, Min(1)] private int riskRefreshTimeoutSeconds = 2;
    [SerializeField, Range(1, RDWPredictionSettings.MaximumSampleCount)] private int riskRefreshSamples = 10;
    [SerializeField] private TourOnlineAdaptationSettings adaptationSettings = new TourOnlineAdaptationSettings();

    public bool IsReadyToStart => plan != null && !started && !ended && isActiveAndEnabled;
    public bool IsAwaitingRouteDecision => decisionCancellation != null &&
        (avatar == null || !avatar.redirectionManager.inReset);
    public bool ShouldPauseForRouteDecision => IsAwaitingRouteDecision &&
        !((UsesDualModel || IsGoalTour) && !UsesAutoPilot);
    internal InitialConfiguration HmdEntrance => new InitialConfiguration(map.EntrancePosition, map.EntranceForward);
    internal InitialConfiguration TourEntrance => new InitialConfiguration(map.EntrancePosition, map.EntranceForward);

    public event System.Action<string, string> WalkingToPoi;
    public event System.Action<string, string> PoiArrived;
    public event System.Action<string> PlanReady;
    public event System.Action<MovementManager> TourStarted;
    public event System.Action TourCompleted;
    public event System.Action AwaitingRouteDecision;

    public bool IsStarted => started;


    public bool TryGetPoi(string id, out TourMap.Poi poi)
    {
        poi = null;
        return map != null && map.TryGetPoi(id, out poi);
    }

    private readonly HashSet<string> visited = new HashSet<string>(StringComparer.Ordinal);
    private readonly HashSet<string> targets = new HashSet<string>(StringComparer.Ordinal);
    private readonly List<string> arrivalOrder = new List<string>();
    private readonly List<string> requestedPoiIds = new List<string>();
    private readonly TourPredictionFeedback feedback = new TourPredictionFeedback();
    private TourPlan plan;
    private TourPlanRequest planRequest;
    private TourSessionLog log;
    private CancellationTokenSource requestCancellation;
    private CancellationTokenSource decisionCancellation;
    private CancellationTokenSource replanCancellation;
    private CancellationTokenSource probeCancellation;
    private Task<RDWRoutePrediction> riskProbe;
    private MovementManager avatar;
    private int requestGeneration;
    private int segmentId;
    private int decisionId;
    private int step;
    private int segmentStartStep;
    private int segmentStartResets;
    private int stateVersion;
    private readonly TourEventSequence runtimeEvents = new TourEventSequence();
    private int guidanceRequestSequence;
    private bool sessionUsesHttp;
    private TourExperimentMode sessionMode;
    private float totalPlannedDistance;
    private float trialStartTime;
    private double trialStartWallTime;
    private string participantCode = "";
    private TourExecutionTelemetry execution;
    private bool started;
    private bool ended;
    private string stopReason;
    private string planSource;
    private string initialFallbackReason;
    private string routeModelSource;
    private string routeFallbackReason;
    private int initialRequestBytes;
    private string semanticResponseJson;
    private string intent = DefaultIntent;
    private string budgetText = "120";
    private bool useTimeLimit;
    private string status = "Choose a plan source and start the tour.";
    private RDWRouteEvaluation segmentPrediction;
    private RDWResetStatistics segmentDistribution;
    private string revisedIntent;
    private int intentRevision;
    private int handledIntentRevision;
    private int highRiskObservations;
    private int nextProbeStep;
    private bool refreshRiskAfterReset;
    private bool riskReplanPending;

    private bool UsesAutoPilot => configuration != null &&
        configuration.movementController == GlobalConfiguration.MovementController.AutoPilot;
    private bool UsesDualModel => sessionMode == TourExperimentMode.DualModel;
    private bool UsesDistribution => sessionMode >= TourExperimentMode.ExpectedResets;
    private bool UsesDynamicSemantics => sessionMode == TourExperimentMode.Full || UsesDualModel;
    private float PlanningSpeed => configuration.movementController == GlobalConfiguration.MovementController.HMD
        ? hmdScenarioWalkingSpeed : configuration.translationSpeed;
    private RDWMotionModel MotionModel => TourStateMonitor.MotionModel(configuration.movementController);
    private string MotionModelId => RDWMotionModelIds.ToId(MotionModel);
    private RDWSnapshot CapturePrediction() => RDWStateMonitor.CaptureForTour(avatar.redirectionManager, MotionModel,
        PlanningSpeed, MotionModel == RDWMotionModel.HmdWaypoint ? hmdScenarioTurnSpeed : configuration.rotationSpeed,
        manualWaypointArrivalRadius);
    private TourRuntimeSnapshot CaptureRuntime()
    {
        var snapshot = TourStateMonitor.Capture(configuration, avatar, step,
            configuration.GetTime() - trialStartTime, stateVersion);
        if (UsesDualModel && MotionModel == RDWMotionModel.HmdWaypoint)
        {
            snapshot.Pose.speedMetersPerSecond = physicalMotion.Speed;
            snapshot.Pose.moving = physicalMotion.Speed > 0.05f;
        }
        return snapshot;
    }
    private IEnumerable<string> RequiredIds => planRequest.requiredPoiIds.Union(requestedPoiIds, StringComparer.Ordinal);
    internal bool IsGoalTour => planRequest != null && !planRequest.timeLimitEnabled;
    internal string ProgressText => $"已访问 {targets.Count(visited.Contains)}/{targets.Count}";
    private float RemainingBudget => IsGoalTour ? 0f : Mathf.Clamp(planRequest.timeBudgetSeconds - (configuration.GetTime() - trialStartTime),
        0, planRequest.timeBudgetSeconds);

    private void AddProgress(TourSessionLog.Entry entry)
    {
        entry.timeLimitEnabled = planRequest.timeLimitEnabled;
        entry.timeBudgetSeconds = planRequest.timeBudgetSeconds;
        entry.targetPoiIds = targets.OrderBy(id => id, StringComparer.Ordinal).ToArray();
        entry.remainingPoiIds = entry.targetPoiIds.Where(id => !visited.Contains(id)).ToArray();
        entry.targetPoiCoverage = targets.Count == 0 ? 0f : (targets.Count - entry.remainingPoiIds.Length) / (float)targets.Count;
    }

    private void RecordPlanTargets(TourPlan accepted)
    {
        // Timed replans may replace the optional suffix. Goal tours can only expand it.
        if (!IsGoalTour) targets.Clear();
        targets.UnionWith(visited);
        targets.UnionWith(RequiredIds);
        targets.UnionWith(accepted.selectedOptionalPoiIds);
    }

    public void BeginFixedOrderTour()
    {
        BeginTour(DefaultIntent, 120, false, false);
    }

    public void BeginAdaptiveTour()
    {
        BeginTour(DefaultIntent, 120, false, true);
    }

    public bool SetParticipantCode(string code)
    {
        if (started || ended || code == null || code.Length > 64 ||
            code.Any(character => !char.IsLetterOrDigit(character) && character != '-' && character != '_'))
            return false;
        participantCode = code;
        return true;
    }

    public bool BeginTour(string userIntent, int budgetSeconds, bool fromHttp, bool optimize)
    {
        return BeginTour(userIntent, budgetSeconds, fromHttp,
            optimize ? TourExperimentMode.LegacyAdaptive : TourExperimentMode.Fixed);
    }

    public bool BeginTour(string userIntent, int budgetSeconds, bool fromHttp, TourExperimentMode mode)
        => BeginTour(userIntent, budgetSeconds, fromHttp, mode, null, taskRequiredPoiIds);

    public bool BeginGoalTour(string userIntent, bool fromHttp = true, TourExperimentMode mode = TourExperimentMode.DualModel)
        => BeginGoalTour(userIntent, fromHttp, mode, null, taskRequiredPoiIds);

    internal bool BeginGoalTour(string userIntent, bool fromHttp, TourExperimentMode mode,
        ISet<string> includedIds, string[] requiredIds)
        => BeginTour(userIntent, 0, fromHttp, mode, includedIds, requiredIds, timeLimitEnabled: false);

    internal bool BeginTour(string userIntent, int budgetSeconds, bool fromHttp, TourExperimentMode mode,
        ISet<string> includedIds, string[] requiredIds, bool timeLimitEnabled = true)
    {
        if (started || ended || !isActiveAndEnabled || !Enum.IsDefined(typeof(TourExperimentMode), mode))
            return false;

        CancelRequest();
        plan = null;
        targets.Clear();
        planSource = initialFallbackReason = routeModelSource = routeFallbackReason = semanticResponseJson = null;
        initialRequestBytes = 0;
        if (requireHttpSemanticPlan && !fromHttp)
        {
            status = "This experiment requires an HTTP semantic plan. Enable Use LLM service.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(userIntent) || userIntent.Length > 1000 || (timeLimitEnabled && budgetSeconds <= 0))
        {
            status = timeLimitEnabled ? "Enter a tour request (up to 1,000 characters) and a positive time budget."
                : "Enter a tour request (up to 1,000 characters).";
            return false;
        }

        if (configuration == null || map == null)
        {
            status = "Bind the TourMap and GlobalConfiguration in the Inspector.";
            return false;
        }

        if (configuration.avatarNum != 1 || configuration.runInBackstage || configuration.networkingMode ||
            !(PlanningSpeed > 0) || float.IsInfinity(PlanningSpeed))
        {
            status = "The museum tour requires one local avatar in rendered mode and a positive planning speed.";
            return false;
        }

        if (UsesAutoPilot && !configuration.useSimulationTime)
        {
            status = "AutoPilot tours require a fixed simulation step.";
            return false;
        }

        if (!map.TryLoad(out var mapError))
        {
            status = mapError;
            return false;
        }

        decisionMode = mode;
        sessionMode = mode;
        sessionUsesHttp = fromHttp;
        optimizeAtPoi = mode != TourExperimentMode.Fixed;
        planRequest = map.CreateRequest(userIntent.Trim(), timeLimitEnabled ? budgetSeconds : 0, PlanningSpeed, includedIds);
        planRequest.timeLimitEnabled = timeLimitEnabled;
        var available = new HashSet<string>(planRequest.pois.Select(p => p.id), StringComparer.Ordinal);
        if (available.Count == 0 || (includedIds != null && !available.SetEquals(includedIds)) ||
            !(requiredIds ?? Array.Empty<string>()).All(available.Contains) ||
            (!string.IsNullOrEmpty(planRequest.firstPoiId) && !available.Contains(planRequest.firstPoiId)))
        {
            status = "The task contains an unavailable exhibit or has no eligible exhibits.";
            return false;
        }
        planRequest.requiredPoiIds = planRequest.requiredPoiIds.Union(requiredIds ?? Array.Empty<string>(),
            StringComparer.Ordinal).ToArray();
        requestCancellation = new CancellationTokenSource();
        status = fromHttp ? "Requesting a tour plan…" : "Preparing the fixed tour plan…";
        StartCoroutine(LoadPlan(planRequest, fromHttp, requestGeneration, requestCancellation.Token));
        return true;
    }

    public bool RequestIntentUpdate(string userIntent, params string[] additionalRequiredPoiIds)
    {
        if (!started || ended || !isActiveAndEnabled || !UsesDynamicSemantics ||
            string.IsNullOrWhiteSpace(userIntent) || userIntent.Length > 1000 || additionalRequiredPoiIds == null ||
            additionalRequiredPoiIds.Any(id => !planRequest.pois.Any(p => p.id == id)))
            return false;

        foreach (string id in additionalRequiredPoiIds)
        {
            targets.Add(id);
            if (!planRequest.requiredPoiIds.Contains(id) && !requestedPoiIds.Contains(id))
                requestedPoiIds.Add(id);
        }
        revisedIntent = userIntent.Trim();
        intentRevision++;
        stateVersion++;
        replanCancellation?.Cancel();
        log.Write("intent_updated", step, decisionId, segmentId, new TourSessionLog.Entry
        {
            intent = revisedIntent, requiredPoiIds = RequiredIds.ToArray(), stateVersion = stateVersion
        });
        return true;
    }

    private System.Collections.IEnumerator LoadPlan(TourPlanRequest request, bool fromHttp, int generation,
        CancellationToken token)
    {
        ITourPlanner planner = fromHttp
            ? (ITourPlanner)new NetworkTourPlanner(plannerEndpoint, plannerTimeoutSeconds)
            : new FixedTourPlanner(map, PlanningSpeed);
        TourPlan response = null;
        string error = null;
        yield return planner.Request(request, (value, failure) => { response = value; error = failure; }, token);
        if (generation != requestGeneration || token.IsCancellationRequested)
            yield break;

        planSource = fromHttp ? "http" : "fixed";
        initialRequestBytes = (planner as NetworkTourPlanner)?.RequestBytes ?? 0;
        semanticResponseJson = fromHttp && response != null ? JsonUtility.ToJson(response) : null;
        string validationError = null;
        if (error != null || !TourPlanning.TryValidate(map, request, response, PlanningSpeed, out validationError))
        {
            string reason = error ?? validationError;
            if (requireHttpSemanticPlan || (!UsesDualModel && (!fromHttp || string.IsNullOrEmpty(request.firstPoiId) ||
                !string.Equals(request.intent, DefaultIntent, StringComparison.Ordinal))))
            {
                status = reason;
                planSource = null;
                var failedLog = new TourSessionLog(configuration.statisticsLogger.RESULT_WITH_TIME_DIRECTORY,
                    rejectedBeforeStart: true);
                failedLog.Write("plan_rejected", 0, 0, 0, new TourSessionLog.Entry
                {
                    mode = sessionMode.ToString(), participantCode = participantCode,
                    intent = request.intent, timeLimitEnabled = request.timeLimitEnabled,
                    timeBudgetSeconds = request.timeBudgetSeconds, status = reason,
                    requestBytes = initialRequestBytes, availablePoiCount = request.pois.Length,
                    planSource = fromHttp ? "http" : "fixed", modelSource = response?.ModelSource,
                    requiredPoiIds = request.requiredPoiIds, responseJson = semanticResponseJson
                });
                Debug.LogWarning("Initial semantic plan rejected. " + reason, this);
                ReleaseRequest();
                yield break;
            }

            if (UsesDualModel)
            {
                response = TourPlanning.CreateDeterministicFallback(map, request, PlanningSpeed);
            }
            else
            {
                response = null;
                yield return new FixedTourPlanner(map, PlanningSpeed).Request(request, (value, _) => response = value, token);
            }
            if (generation != requestGeneration || token.IsCancellationRequested)
                yield break;

            if (!TourPlanning.TryValidate(map, request, response, PlanningSpeed, out validationError))
            {
                status = validationError;
                ReleaseRequest();
                yield break;
            }

            planSource = UsesDualModel ? "local-deterministic-fallback" : "fixed-fallback";
            initialFallbackReason = reason;
            Debug.LogWarning("Tour planning fell back to a validated local tour. " + reason, this);
        }

        plan = response;
        RecordPlanTargets(plan);
        if (UsesDualModel || IsGoalTour) planVersion++;
        status = plan.theme + " (" + planSource + ")";
        if (configuration.movementController == GlobalConfiguration.MovementController.HMD)
            status += "\nStand in the tracking area and press R when ready.";
        PlanReady?.Invoke(plan.theme);
        ReleaseRequest();
    }

    internal void SetHmdReadinessStatus(string message) => status = message;

    internal void OnHmdTrackingLost() => Abort("Headset tracking lost. Stop walking.");

    public void OnTrialStarted(MovementManager movement)
    {
        avatar = movement;
        started = true;
        stateVersion = 0;
        runtimeEvents.Reset();
        guidanceRequestSequence = 0;
        trialStartTime = configuration.GetTime();
        trialStartWallTime = Time.realtimeSinceStartupAsDouble;
        log = new TourSessionLog(configuration.statisticsLogger.RESULT_WITH_TIME_DIRECTORY, addProgress: AddProgress);
        log.Write("plan", 0, 0, 0, new TourSessionLog.Entry
        {
            clockSource = configuration.useSimulationTime ? "fixed_simulation" : "unity_game_time",
            theme = plan.theme, intent = planRequest.intent, order = plan.visitOrder,
            planSource = planSource, adaptive = optimizeAtPoi, requiredCount = planRequest.requiredPoiIds.Length,
            modelSource = plan.ModelSource ?? planSource, fallbackReason = initialFallbackReason,
            requiredPoiIds = planRequest.requiredPoiIds, selectedOptionalPoiIds = plan.selectedOptionalPoiIds,
            requestBytes = initialRequestBytes, availablePoiCount = planRequest.pois.Length, responseJson = semanticResponseJson,
            mode = sessionMode.ToString(), participantCode = participantCode,
            planVersion = planVersion, candidateLimit = riskSettings.candidateLimit,
            decisionTimeLimitSeconds = riskSettings.decisionTimeLimitSeconds,
            motionMode = configuration.movementController.ToString(), motionModel = MotionModelId,
            nominalScenarioSpeed = PlanningSpeed, timeBudgetSeconds = planRequest.timeBudgetSeconds,
            requestedSamples = UsesDistribution ? predictionSettings.SampleCount : 0,
            randomSeed = predictionSettings.RandomSeed, riskWeight = DecisionRiskWeight,
            tailQuantile = DecisionQuantile, minimumSpeedMultiplier = predictionSettings.MinimumSpeedMultiplier,
            maximumSpeedMultiplier = predictionSettings.MaximumSpeedMultiplier
        });

        var redirection = movement.redirectionManager;
        if (!(redirection.redirector is ThomasAPF_Redirector) || !(redirection.resetter is TwoOneTurnResetter) ||
            Vector2.Distance(Utilities.FlattenedPos2D(redirection.headTransform.position), map.EntrancePosition) >=
                configuration.distanceToWaypointThreshold)
        {
            Abort("The museum trial requires ThomasAPF, TwoOneTurn and a spawn at the entrance.");
            return;
        }

        execution = new TourExecutionTelemetry(configuration, avatar);
        redirection.ResetStarted += OnResetStarted;
        redirection.ResetEnded += OnResetEnded;
        TourStarted?.Invoke(movement);
        ContinueTour(TourMap.EntranceId, RemainingOrder(),
            UsesDualModel || IsGoalTour ? planRequest.firstPoiId : plan.visitOrder[0]);
    }

    public void OnAfterTourStep(MovementManager movement, bool resetOccurredThisStep)
    {
        step++;
        if (movement != avatar)
            return;
        if (UsesDualModel && MotionModel == RDWMotionModel.HmdWaypoint)
            physicalMotion.Observe(TourStateMonitor.Capture(configuration, movement.redirectionManager),
                Time.realtimeSinceStartupAsDouble, resetOccurredThisStep);
        execution?.ObserveStep(resetOccurredThisStep);
        if (movement.ifInvalid || resetOccurredThisStep)
            return;
        if (UsesDynamicSemantics)
            UpdateRiskProbe();
        float arrivalRadius = UsesAutoPilot ? configuration.distanceToWaypointThreshold : manualWaypointArrivalRadius;
        int previousWaypointIndex = movement.waypointIterator;
        bool reachedPoi = movement.TryAdvanceTourWaypoint(arrivalRadius);
        if (movement.waypointIterator != previousWaypointIndex)
            WriteWaypointReached(previousWaypointIndex, movement);
        if (!reachedPoi)
            return;

        CancelRiskProbe();
        var reached = movement.TourSegment;
        if (!visited.Add(reached.TargetPoiId))
            return;

        arrivalOrder.Add(reached.TargetPoiId);
        ClearCurrentGuidance();
        stateVersion++;
        int eventId = runtimeEvents.Next();
        PoiArrived?.Invoke(reached.TargetPoiId, map.TryGetPoi(reached.TargetPoiId, out var p) ? p.displayName : reached.TargetPoiId);
        var redirection = avatar.redirectionManager;
        var physicalPosition = Utilities.FlattenedPos2D(redirection.GetPosReal(
            Utilities.FlattenedPos3D(redirection.headTransform.position)));
        var physicalDirection = Utilities.FlattenedDir2D(redirection.GetDirReal(redirection.headTransform.forward));
        var arrival = new TourSessionLog.Entry
        {
            runtimeEventId = eventId, stateVersion = stateVersion,
            resetEventVersion = redirection.ResetEventVersion, currentPoiId = reached.TargetPoiId,
            poi = reached.TargetPoiId, resets = ResetCount - segmentStartResets,
            segmentSteps = step - segmentStartStep,
            hasSegmentPrediction = segmentPrediction != null,
            predictedResets = segmentPrediction?.ResetCount ?? -1,
            predictedArrivalSteps = segmentPrediction?.CompletedSteps ?? -1,
            positionErrorMeters = segmentPrediction == null ? -1 : Vector2.Distance(physicalPosition, segmentPrediction.FinalPhysicalPosition),
            headingErrorDegrees = segmentPrediction == null ? -1 : Vector2.Angle(physicalDirection, segmentPrediction.FinalPhysicalDirection),
            virtualPositionUnityWorldXZ = Utilities.FlattenedPos2D(redirection.headTransform.position),
            physicalPositionTrackingSpaceXZ = physicalPosition,
            virtualHeadingUnityWorldDegrees = KeyboardTourStateMonitor.HeadingDegrees(
                Utilities.FlattenedDir2D(redirection.headTransform.forward)),
            physicalHeadingTrackingSpaceDegrees = KeyboardTourStateMonitor.HeadingDegrees(
                Utilities.FlattenedDir2D(redirection.trackingSpace.InverseTransformDirection(redirection.headTransform.forward))),
            observedPrediction = segmentDistribution != null,
            meanResets = segmentDistribution?.ExpectedResetCount ?? -1,
            resetProbability = segmentDistribution?.ResetProbability ?? -1,
            predictionConfidence = segmentDistribution?.Confidence ?? -1
        };
        execution?.AddSegmentFields(arrival);
        double expected = segmentDistribution?.ExpectedResetCount ??
            (segmentPrediction?.Feasible == true ? segmentPrediction.ResetCount : -1);
        feedback.Observe(expected, segmentDistribution?.ResetProbability, segmentDistribution?.Confidence,
            arrival.resets, UsesDynamicSemantics, UsesDistribution ? predictionSettings.SampleCount : 0, adaptationSettings, arrival);
        arrival.motionModel = MotionModelId;
        arrival.elapsedSeconds = configuration.GetTime() - trialStartTime;
        arrival.clockSource = configuration.useSimulationTime ? "fixed_simulation" : "unity_game_time";
        arrival.simulatedSeconds = configuration.useSimulationTime ? arrival.elapsedSeconds : -1f;
        arrival.wallSeconds = Time.realtimeSinceStartupAsDouble - trialStartWallTime;
        log.Write("poi_reached", step, decisionId, reached.Id, arrival);

        var remaining = RemainingOrder();
        if (remaining.Count == 0 && intentRevision == handledIntentRevision)
        {
            movement.ifMissionComplete = true;
            return;
        }

        ContinueTour(reached.TargetPoiId, remaining);
    }

    private List<string> RemainingOrder()
    {
        var preference = oursPreferredOrder ?? plan.visitOrder;
        return preference.Union(requestedPoiIds, StringComparer.Ordinal).Union(targets, StringComparer.Ordinal)
            .Where(id => targets.Contains(id) && !visited.Contains(id)).ToList();
    }

    private void ContinueTour(string from, List<string> remaining, string firstPoi = null)
    {
        CancelRouteDecision();
        if (UsesDualModel || IsGoalTour)
        {
            AwaitingRouteDecision?.Invoke();
            decisionCancellation = new CancellationTokenSource();
            StartCoroutine(DecideStationRoute(from, firstPoi, decisionCancellation));
            return;
        }

        if (UsesDistribution)
        {
            AwaitingRouteDecision?.Invoke();
            decisionCancellation = new CancellationTokenSource();
            StartCoroutine(DecideRemainingRoute(from, remaining, firstPoi, decisionCancellation));
            return;
        }

        string next = firstPoi ?? (optimizeAtPoi ? SelectNext(from, remaining) : remaining[0]);
        if (next == null)
            Abort(stopReason ?? "No feasible route from " + from + ".");
        else
            Commit(from, next);
    }

    private bool IsCurrent(TourRuntimeSnapshot snapshot)
    {
        if (snapshot.StateVersion != stateVersion || snapshot.Segment != avatar.TourSegment ||
            snapshot.WaypointIndex != avatar.waypointIterator || avatar.redirectionManager.inReset)
            return false;
        if (snapshot.MotionModel != RDWMotionModel.HmdWaypoint)
            return true;

        // A tracked user can move while an asynchronous decision is pending.
        if (TourStateMonitor.IsPoseCurrent(snapshot.Pose, CaptureRuntime().Pose))
            return true;
        stateVersion++;
        return false;
    }

    private bool CanCommitDecision(TourGuidanceRequest request, int requestId)
    {
        bool isCurrent = requestId == guidanceRequestSequence &&
            TourKeyboardGuidance.IsDecisionCurrent(log.SessionId, request.sessionId, request.decisionId,
                decisionId + 1, request.stateVersion, stateVersion, stateVersion);
        return TourKeyboardGuidance.CanCommit(started, ended, avatar.IsTourTrial, configuration.experimentInProgress,
            avatar.ifInvalid, avatar.ifMissionComplete, avatar.redirectionManager.inReset, avatar.TourSegment != null,
            avatar.ShouldHoldTourMovement, isCurrent);
    }

    private static TourSessionLog.Entry CreateGuidanceEntry(TourGuidanceRequest request, int requestId,
        string source)
    {
        return new TourSessionLog.Entry
        {
            guidanceRequestId = requestId,
            guidanceSchemaVersion = request.schemaVersion,
            stateVersion = request.stateVersion,
            currentPoiId = request.task.currentPoiId,
            intent = request.task.intent,
            theme = request.task.theme,
            modelSource = source,
            motionModel = RDWMotionModelIds.ToId(request.runtime.MotionModel),
            requiredPoiIds = request.task.requiredPoiIds,
            elapsedSeconds = request.runtime.ElapsedSeconds,
            guidanceCandidates = TourKeyboardGuidance.ToLogRecords(request.candidates),
            virtualPositionUnityWorldXZ = new Vector2(request.state.virtualPositionMeters.x,
                request.state.virtualPositionMeters.z),
            physicalPositionTrackingSpaceXZ = new Vector2(request.state.physicalPositionMeters.x,
                request.state.physicalPositionMeters.z),
            virtualHeadingUnityWorldDegrees = request.state.virtualHeadingDegrees,
            physicalHeadingTrackingSpaceDegrees = request.state.physicalHeadingDegrees,
            physicalSpeedMetersPerSecond = request.state.speedMetersPerSecond,
            inReset = request.state.inReset,
            resetJustEnded = request.state.resetJustEnded,
            hasCurrentClearance = request.state.clearanceMeters.HasValue,
            currentClearanceMeters = request.state.clearanceMeters.GetValueOrDefault(),
            resetEventVersion = request.state.resetEventVersion
        };
    }

    private static TourSessionLog.Entry CreateGuidanceResultEntry(TourGuidanceRequest request, int requestId,
        TourGuidanceResponse response, string reason)
    {
        return new TourSessionLog.Entry
        {
            guidanceRequestId = requestId,
            guidanceSchemaVersion = request.schemaVersion,
            stateVersion = request.stateVersion,
            currentPoiId = request.task.currentPoiId,
            selectedCandidateId = response?.selectedCandidateId,
            modelSource = response?.modelSource,
            motionModel = RDWMotionModelIds.ToId(request.runtime.MotionModel),
            fallbackReason = reason,
            resetEventVersion = request.state.resetEventVersion
        };
    }

    private IEnumerator DecideRemainingRoute(string from, List<string> remaining, string firstPoi,
        CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        status = "Evaluating the remaining tour…";
        RDWRouteOptimizer.Decision decision = null;
        try
        {
            if (remaining.Count != 0)
                yield return EvaluateRemainingRoutes(from, remaining, firstPoi, token, value => decision = value);
            if (token.IsCancellationRequested || ended)
                yield break;

            if (UsesDynamicSemantics && from != TourMap.EntranceId)
            {
                while (!token.IsCancellationRequested)
                {
                    int revision = intentRevision;
                    var current = RemainingOrder();
                    if (!remaining.SequenceEqual(current))
                    {
                        remaining = current;
                        decision = null;
                        if (current.Count != 0)
                            yield return EvaluateRemainingRoutes(from, current, null, token, value => decision = value);
                        if (token.IsCancellationRequested)
                            yield break;
                    }

                    string reason = revision != handledIntentRevision ? "visitor_intent" :
                        riskReplanPending ? "sustained_reset_risk" :
                        decision != null && decision.Best == null ? "no_feasible_route" : null;
                    if (reason == null)
                        break;

                    TourPlan replacement = null;
                    RDWRouteOptimizer.Decision replacementDecision = null;
                    yield return TryReplan(from, remaining, decision, revision, reason, token,
                        (value, evaluated) => { replacement = value; replacementDecision = evaluated; });
                    if (token.IsCancellationRequested)
                        yield break;
                    if (revision != intentRevision)
                        continue;

                    handledIntentRevision = revision;
                    riskReplanPending = false;
                    highRiskObservations = 0;
                    if (replacement != null)
                    {
                        plan = replacement;
                        RecordPlanTargets(plan);
                        remaining = RemainingOrder();
                        decision = replacementDecision;
                    }
                    break;
                }
            }

            if (remaining.Count == 0)
            {
                avatar.ifMissionComplete = true;
                yield break;
            }

            ReportDecision(from, decision);
            if (decision.Best == null)
            {
                Abort(decision.Failure);
                yield break;
            }

            var best = decision.Best;
            Commit(from, best.Route.Order[0], best.Prediction.GetSegmentStatistics(0));
        }
        finally
        {
            if (ReferenceEquals(decisionCancellation, cancellation))
            {
                decisionCancellation = null;
                cancellation.Dispose();
            }
        }
    }

    private void CancelRouteDecision()
    {
        var cancellation = decisionCancellation;
        decisionCancellation = null;
        cancellation?.Cancel();
        cancellation?.Dispose();
    }

    private IEnumerator EvaluateRemainingRoutes(string from, List<string> remaining, string firstPoi,
        CancellationToken token, Action<RDWRouteOptimizer.Decision> complete)
    {
        if (!RDWRouteOptimizer.TryBuildRoutes(map, from, remaining, firstPoi, riskSettings.candidateLimit, out var routes))
        {
            complete(new RDWRouteOptimizer.Decision { Failure = "The remaining route set exceeds the candidate limit." });
            yield break;
        }

        RDWSnapshot snapshot = null;
        string snapshotFailure = null;
        try
        {
            snapshot = CapturePrediction();
        }
        catch (InvalidOperationException error)
        {
            snapshotFailure = error.Message;
        }
        if (snapshot == null)
        {
            complete(new RDWRouteOptimizer.Decision { Failure = snapshotFailure });
            yield break;
        }

        float seconds = RemainingBudget;
        var settings = CopyPredictionSettings();
        int sampleCount = feedback.GetSampleCount(settings.SampleCount);
        double weight = DecisionRiskWeight;
        double quantile = DecisionQuantile;
        long deadline = Stopwatch.GetTimestamp() +
                        Stopwatch.Frequency * Mathf.Clamp(riskSettings.decisionTimeLimitSeconds, 1, 120);
        var evaluation = Task.Run(() => RDWRouteOptimizer.Evaluate(snapshot, routes, settings, sampleCount,
            seconds, weight, quantile, deadline, token));
        while (!evaluation.IsCompleted && !token.IsCancellationRequested)
            yield return null;

        if (token.IsCancellationRequested)
            yield break;
        if (evaluation.IsFaulted)
        {
            complete(new RDWRouteOptimizer.Decision { Failure = evaluation.Exception.GetBaseException().Message });
            yield break;
        }

        complete(evaluation.Result);
    }

    private double DecisionRiskWeight =>
        sessionMode < TourExperimentMode.RiskSensitive || float.IsNaN(riskSettings.riskWeight) ||
        float.IsInfinity(riskSettings.riskWeight) ? 0 : Math.Max(0, riskSettings.riskWeight);

    private double DecisionQuantile => float.IsNaN(riskSettings.tailQuantile) ? 0.8 :
        Mathf.Clamp(riskSettings.tailQuantile, 0, 0.99f);

    private RDWPredictionSettings CopyPredictionSettings()
    {
        return new RDWPredictionSettings(predictionSettings.SampleCount, predictionSettings.RandomSeed,
            predictionSettings.MinimumSpeedMultiplier, predictionSettings.MaximumSpeedMultiplier);
    }

    private IEnumerator TryReplan(string from, List<string> remaining, RDWRouteOptimizer.Decision decision,
        int revision, string reason, CancellationToken token, Action<TourPlan, RDWRouteOptimizer.Decision> complete)
    {
        ReportCandidates(from, decision, "before_replan");
        string currentTheme = plan.theme.Trim();
        int version = stateVersion;
        var request = new TourReplanRequest
        {
            task = planRequest, currentPoiId = from, visitedPoiIds = arrivalOrder.ToArray(),
            remainingRequiredPoiIds = planRequest.requiredPoiIds.Where(id => !visited.Contains(id)).ToArray(),
            currentTheme = currentTheme.Substring(0, Math.Min(currentTheme.Length, TourReplanning.MaximumThemeLength)),
            currentVisitOrder = remaining.ToArray(), remainingTimeSeconds = RemainingBudget,
            userIntent = revisedIntent, userRequestedPoiIds = requestedPoiIds.Where(id => !visited.Contains(id)).ToArray(),
            candidateRisks = decision?.Candidates.Where(candidate => candidate.Prediction.Statistics != null)
                .Take(64).Select(candidate => new TourCandidateRisk
                {
                    order = candidate.Route.Order, nextPoiId = candidate.Route.Order[0],
                    expectedResetCount = (float)candidate.Prediction.Statistics.ExpectedResetCount,
                    resetProbability = (float)candidate.Prediction.Statistics.ResetProbability,
                    minimumClearance = candidate.Prediction.MinimumClearance,
                    cvar = (float)candidate.Cvar, predictedSeconds = candidate.Prediction.MaximumSimulatedSeconds,
                    feasible = candidate.Feasible
            }).ToArray() ?? Array.Empty<TourCandidateRisk>(), reason = reason,
            context = UsesDualModel ? new TourModelContext
            {
                sessionId = log.SessionId, decisionId = decisionId + 1, stateVersion = version
            } : null
        };
        var requestTimer = Stopwatch.StartNew();
        status = "Updating the remaining tour…";
        TourPlan response = null;
        string error = null;
        using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            replanCancellation = cancellation;
            try
            {
                yield return HttpTourPlanner.RequestReplan(plannerEndpoint, request,
                    (value, failure) => { response = value; error = failure; }, cancellation.Token,
                    Mathf.Clamp(replanTimeoutSeconds, 1, 60));
            }
            finally
            {
                replanCancellation = null;
            }
        }
        requestTimer.Stop();

        if (token.IsCancellationRequested)
            yield break;

        RDWRouteOptimizer.Decision replacement = null;
        bool validated = false;
        if (revision != intentRevision)
            error = "The visitor updated the request before it completed.";
        else if (version != stateVersion)
            error = "The tour state changed before the request completed.";
        else if (error == null)
        {
            request.remainingTimeSeconds = RemainingBudget;
            validated = TourReplanning.TryValidate(map, request, response, PlanningSpeed, out error);
            if (validated && response.visitOrder.Length > 0 && !UsesDualModel && !IsGoalTour)
            {
                yield return EvaluateRemainingRoutes(from, response.visitOrder.ToList(), null, token, value => replacement = value);
                if (token.IsCancellationRequested)
                    yield break;
                if (revision != intentRevision)
                    error = "The visitor updated the request before route validation completed.";
                else if (replacement.Best == null)
                    error = replacement.Failure;
                ReportCandidates(from, replacement, "replan_response");
            }
        }

        bool accepted = validated && error == null;
        log.Write("semantic_replan", step, decisionId + 1, segmentId + 1, new TourSessionLog.Entry
        {
            poi = from, intent = revisedIntent, theme = response?.theme, order = response?.visitOrder,
            previousOrder = request.currentVisitOrder, requiredPoiIds = RequiredIds.ToArray(),
            feasible = accepted, semanticValidated = validated, status = error, reason = reason,
            elapsedMilliseconds = requestTimer.Elapsed.TotalMilliseconds, stateVersion = version,
            modelSource = response?.ModelSource, motionModel = MotionModelId
        });
        if (accepted)
            complete(response, replacement);
    }

    private void ReportCandidates(string from, RDWRouteOptimizer.Decision decision, string context)
    {
        if (decision == null)
            return;
        foreach (var candidate in decision.Candidates)
        {
            var prediction = candidate.Prediction;
            var entry = new TourSessionLog.Entry
            {
                poi = from, order = candidate.Route.Order,
                minimumClearance = float.IsNaN(prediction.MinimumClearance) ||
                    float.IsInfinity(prediction.MinimumClearance) ? 0 : prediction.MinimumClearance,
                cvar = candidate.Cvar, riskCost = candidate.Cost, feasible = candidate.Feasible,
                simulatedSeconds = prediction.MaximumSimulatedSeconds,
                motionModel = prediction.MotionModelId, stateVersion = stateVersion,
                speedScenarioResets = prediction.Baseline.Select(sample => sample.ResetCount).ToArray(),
                completedSamples = prediction.Samples.Count(sample => sample.Feasible),
                sampleSpeedMultipliers = prediction.SampleSpeedMultipliers.ToArray(),
                elapsedMilliseconds = prediction.ElapsedMilliseconds, status = candidate.Failure, reason = context
            };
            AddDistribution(entry, prediction.Statistics, prediction.RequestedSampleCount);
            log.Write("candidate", step, decisionId + 1, segmentId + 1, entry);
        }
    }

    private void ReportDecision(string from, RDWRouteOptimizer.Decision decision)
    {
        ReportCandidates(from, decision, "final");
        var best = decision.Best;
        log.Write("decision", step, decisionId + 1, segmentId + 1, new TourSessionLog.Entry
        {
            poi = best?.Route.Order[0], order = best?.Route.Order, feasible = best != null,
            meanResets = best?.Prediction.Statistics.ExpectedResetCount ?? -1,
            cvar = best?.Cvar ?? -1, riskCost = best?.Cost ?? -1,
            elapsedMilliseconds = decision.ElapsedMilliseconds, status = decision.Failure,
            motionModel = MotionModelId, stateVersion = stateVersion
        });
    }

    private void UpdateRiskProbe()
    {
        if (riskProbe?.IsCompleted == true)
        {
            if (riskProbe.Status == TaskStatus.RanToCompletion)
            {
                var prediction = riskProbe.Result;
                var statistics = prediction.Statistics;
                if (statistics != null)
                {
                    bool high = statistics.ResetProbability >= highRiskProbability &&
                                statistics.ExpectedResetCount >= highRiskExpectedResets;
                    highRiskObservations = high ? highRiskObservations + 1 : 0;
                    riskReplanPending |= highRiskObservations >= Mathf.Max(1, highRiskObservationsRequired);
                }
                var entry = new TourSessionLog.Entry
                {
                    poi = avatar.TourSegment.TargetPoiId, feasible = prediction.Feasible, status = prediction.Failure,
                    reason = "after_reset", elapsedMilliseconds = prediction.ElapsedMilliseconds,
                    motionModel = prediction.MotionModelId, stateVersion = stateVersion
                };
                AddDistribution(entry, statistics, prediction.RequestedSampleCount);
                log.Write("risk_refresh", step, decisionId, segmentId, entry);
            }
            else if (riskProbe.IsFaulted)
            {
                Debug.LogWarning(riskProbe.Exception.GetBaseException().Message, this);
            }
            CancelRiskProbe(false);
        }

        if (!refreshRiskAfterReset || riskProbe != null || step < nextProbeStep || avatar.TourSegment == null)
            return;

        refreshRiskAfterReset = false;
        nextProbeStep = step + Mathf.Max(1, Mathf.RoundToInt(configuration.targetFPS *
            Mathf.Clamp(riskRefreshIntervalSeconds, 1, 120)));
        RDWSnapshot snapshot;
        try
        {
            snapshot = CapturePrediction();
        }
        catch (InvalidOperationException error)
        {
            Debug.LogWarning(error.Message, this);
            return;
        }
        var remaining = new[] { (IReadOnlyList<Vector2>)avatar.TourSegment.Waypoints.Skip(avatar.waypointIterator).ToArray() };
        var settings = CopyPredictionSettings();
        probeCancellation = new CancellationTokenSource();
        var token = probeCancellation.Token;
        var deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * Mathf.Clamp(riskRefreshTimeoutSeconds, 1, 60);
        int samples = Mathf.Clamp(riskRefreshSamples, 1, feedback.GetSampleCount(settings.SampleCount));
        bool timed = planRequest.timeLimitEnabled;
        riskProbe = Task.Run(() => RDWRouteEvaluator.Predict(snapshot, remaining, settings,
            samples, token, deadline, timed));
    }

    private void CancelRiskProbe(bool discardPendingRefresh = true)
    {
        probeCancellation?.Cancel();
        probeCancellation?.Dispose();
        probeCancellation = null;
        riskProbe = null;
        if (discardPendingRefresh)
            refreshRiskAfterReset = false;
    }

    private static void AddDistribution(TourSessionLog.Entry entry, RDWResetStatistics statistics, int requested)
    {
        entry.observedPrediction = statistics != null;
        entry.requestedSamples = requested;
        entry.resetSampleCounts = statistics?.ResetCounts.ToArray();
        entry.meanResets = statistics?.ExpectedResetCount ?? -1;
        entry.resetProbability = statistics?.ResetProbability ?? -1;
        entry.resetCountStandardDeviation = statistics?.ResetCountStandardDeviation ?? -1;
        entry.predictionConfidence = statistics?.Confidence ?? -1;
        entry.probabilityLowerBound = statistics?.ProbabilityLowerBound ?? -1;
        entry.probabilityUpperBound = statistics?.ProbabilityUpperBound ?? -1;
    }

    public void OnTrialEnding(int endState)
    {
        if (!started || ended)
            return;

        ended = true;
        ClearCurrentGuidance();
        CancelRouteDecision();
        CancelRiskProbe();
        CancelRequest();
        UnsubscribeFromReset();
        float distance = configuration.statisticsLogger.GetVirtualDistanceTravelled(avatar.avatarId);
        float elapsed = configuration.GetTime() - trialStartTime;
        bool overBudget = !IsGoalTour && elapsed > planRequest.timeBudgetSeconds;
        bool complete = endState == 0 && stopReason == null && !overBudget && targets.Count > 0 && targets.IsSubsetOf(visited);
        string reason = complete ? "all_targets_reached" : stopReason ?? (endState == 1 ? "user_stopped" :
            endState != 0 ? "invalid_execution" : overBudget ? "budget_exceeded" : "unvisited_targets");
        status = complete ? "Tour complete. Resets: " + ResetCount : "Tour incomplete. " + reason;
        var summary = new TourSessionLog.Entry
        {
            status = status, endState = endState, resets = ResetCount, order = arrivalOrder.ToArray(),
            requiredCount = RequiredIds.Count(), requiredVisited = RequiredIds.Count(visited.Contains),
            plannedDistance = totalPlannedDistance, actualDistance = distance,
            resetsPerMeter = distance > 0 ? ResetCount / distance : -1,
            clockSource = configuration.useSimulationTime ? "fixed_simulation" : "unity_game_time",
            elapsedSeconds = elapsed,
            simulatedSeconds = configuration.useSimulationTime ? elapsed : -1f,
            overBudget = overBudget, tourCompleted = complete, completionReason = reason,
            wallSeconds = Time.realtimeSinceStartupAsDouble - trialStartWallTime,
            participantCode = participantCode, motionMode = configuration.movementController.ToString(),
            mode = sessionMode.ToString(), theme = plan.theme, requiredPoiIds = RequiredIds.ToArray(),
            motionModel = MotionModelId,
            nextPredictionSampleCount = UsesDistribution ? feedback.GetSampleCount(predictionSettings.SampleCount) : 0
        };
        summary.requiredPoiCoverage = summary.requiredCount > 0 ? (float)summary.requiredVisited / summary.requiredCount : 1;
        execution?.AddTrialFields(summary);
        feedback.AddTrialFields(summary);
        log.Write("trial_end", step, decisionId, segmentId, summary);
        if (complete)
            TourCompleted?.Invoke();
    }

    private string SelectNext(string from, List<string> remaining)
    {
        string selected = null;
        int bestResetSum = int.MaxValue;
        float bestClearance = float.NegativeInfinity;
        RDWSnapshot snapshot;
        try
        {
            snapshot = CapturePrediction();
        }
        catch (InvalidOperationException error)
        {
            stopReason = error.Message;
            return null;
        }
        var timer = System.Diagnostics.Stopwatch.StartNew();
        TourPlanning.EvaluateOrders(map, from, remaining, snapshot, (order, results, milliseconds) =>
        {
            bool feasible = results.All(result => result.Feasible);
            int resetSum = results.Sum(result => result.ResetCount);
            float clearance = results.Min(result => result.MinimumClearance);
            log.Write("candidate", step, decisionId + 1, segmentId + 1, new TourSessionLog.Entry
            {
                poi = from, order = order, feasible = feasible, meanResets = resetSum / (float)results.Length,
                speedScenarioResets = results.Select(result => result.ResetCount).ToArray(),
                minimumClearance = clearance, elapsedMilliseconds = milliseconds,
                motionModel = snapshot.MotionModelId, stateVersion = stateVersion,
                status = feasible ? null : string.Join(", ", results.Where(result => !result.Feasible).Select(result => result.Failure))
            });

            if (!feasible || resetSum > bestResetSum ||
                (resetSum == bestResetSum && clearance <= bestClearance))
                return;

            selected = order[0];
            bestResetSum = resetSum;
            bestClearance = clearance;
        });
        log.Write("decision", step, decisionId + 1, segmentId + 1, new TourSessionLog.Entry
        {
            poi = selected, elapsedMilliseconds = timer.Elapsed.TotalMilliseconds, feasible = selected != null,
            meanResets = selected == null ? -1 : bestResetSum / 3f,
            minimumClearance = selected == null ? 0 : bestClearance,
            motionModel = snapshot.MotionModelId, stateVersion = stateVersion
        });
        return selected;
    }

    private bool Commit(string from, string target, RDWResetStatistics distribution = null,
        string selectedCandidateId = null, string modelSource = null, Vector2[] frozenWaypoints = null)
    {
        if (!targets.Contains(target) || visited.Contains(target) ||
            !map.TryGetRoute(from, target, out var waypoints) ||
            (frozenWaypoints != null && !waypoints.SequenceEqual(frozenWaypoints)))
        {
            Abort("No route to " + target + ".");
            return false;
        }

        var segment = new TourSegment(segmentId + 1, target, (IReadOnlyList<Vector2>)frozenWaypoints ?? waypoints);
        if (!avatar.TrySetTourSegment(segment))
        {
            Abort("OpenRDW rejected the route to " + target + ".");
            return false;
        }

        decisionId++;
        segmentId = segment.Id;
        segmentPrediction = null;
        try
        {
            var snapshot = CapturePrediction();
            segmentPrediction = RDWRouteEvaluator.Evaluate(snapshot, new[] { segment.Waypoints }, 1f, planRequest.timeLimitEnabled);
        }
        catch (InvalidOperationException error)
        {
            Debug.LogWarning(error.Message, this);
        }
        segmentDistribution = distribution;
        execution?.BeginSegment();
        segmentStartStep = step;
        segmentStartResets = ResetCount;
        var plannedDistance = map.GetRouteLength(from, segment.Waypoints);
        totalPlannedDistance += plannedDistance;
        status = "Walking to " + (map.TryGetPoi(target, out var poi) && !string.IsNullOrEmpty(poi.displayName)
            ? poi.displayName : target);
        CurrentTargetPoiId = target;
        WalkingToPoi?.Invoke(target, map.TryGetPoi(target, out var p) ? p.displayName : target);
        var entry = new TourSessionLog.Entry
        {
            stateVersion = stateVersion,
            guidanceRequestId = UsesDualModel ? guidanceRequestSequence : 0,
            selectedCandidateId = selectedCandidateId, modelSource = modelSource, motionModel = MotionModelId,
            semanticValidated = UsesDualModel,
            planVersion = planVersion,
            poi = target, waypoints = segment.Waypoints.ToArray(), plannedDistance = plannedDistance,
            hasSegmentPrediction = segmentPrediction != null,
            predictedResets = segmentPrediction?.ResetCount ?? -1, predictedArrivalSteps = segmentPrediction?.CompletedSteps ?? -1,
            minimumClearance = segmentPrediction?.MinimumClearance ?? -1f, feasible = segmentPrediction?.Feasible ?? false,
            status = segmentPrediction?.Failure
        };
        AddDistribution(entry, segmentDistribution, segmentDistribution?.ResetCounts.Count ?? 0);
        log.Write("segment_committed", step, decisionId, segmentId, entry);
        return true;
    }

    private int ResetCount => configuration.statisticsLogger.GetResetCount(avatar.avatarId);

    private void OnResetStarted(RedirectionManager redirection)
    {
        execution?.ObserveResetStart();
        WriteReset("reset_started", redirection);
    }

    private void OnResetEnded(RedirectionManager redirection)
    {
        WriteReset("reset_ended", redirection);
        refreshRiskAfterReset = UsesDynamicSemantics;
    }

    private void WriteReset(string eventName, RedirectionManager redirection)
    {
        stateVersion++;
        int eventId = runtimeEvents.Next();
        var segment = avatar.TourSegment;
        Vector2 virtualPosition = Utilities.FlattenedPos2D(redirection.headTransform.position);
        Vector2 physicalPosition = Utilities.FlattenedPos2D(redirection.GetPosReal(
            Utilities.FlattenedPos3D(redirection.headTransform.position)));
        Vector2 virtualDirection = Utilities.FlattenedDir2D(redirection.headTransform.forward);
        Vector2 physicalDirection = Utilities.FlattenedDir2D(
            redirection.trackingSpace.InverseTransformDirection(redirection.headTransform.forward));

        log.Write(eventName, step + 1, decisionId, segment?.Id ?? segmentId, new TourSessionLog.Entry
        {
            runtimeEventId = eventId, stateVersion = stateVersion,
            resetEventVersion = redirection.ResetEventVersion, currentPoiId = segment?.TargetPoiId,
            poi = segment?.TargetPoiId, waypointIndex = avatar.waypointIterator, resets = ResetCount,
            physicalPosition = physicalPosition, physicalDirection = physicalDirection,
            virtualPositionUnityWorldXZ = virtualPosition, physicalPositionTrackingSpaceXZ = physicalPosition,
            virtualHeadingUnityWorldDegrees = KeyboardTourStateMonitor.HeadingDegrees(virtualDirection),
            physicalHeadingTrackingSpaceDegrees = KeyboardTourStateMonitor.HeadingDegrees(physicalDirection),
            inReset = redirection.inReset, resetJustEnded = redirection.ifJustEndReset
        });
    }

    private void WriteWaypointReached(int waypointIndex, MovementManager movement)
    {
        stateVersion++;
        int eventId = runtimeEvents.Next();
        var redirection = movement.redirectionManager;
        Vector2 virtualPosition = Utilities.FlattenedPos2D(redirection.headTransform.position);
        Vector2 physicalPosition = Utilities.FlattenedPos2D(redirection.GetPosReal(
            Utilities.FlattenedPos3D(redirection.headTransform.position)));
        Vector2 virtualDirection = Utilities.FlattenedDir2D(redirection.headTransform.forward);
        Vector2 physicalDirection = Utilities.FlattenedDir2D(
            redirection.trackingSpace.InverseTransformDirection(redirection.headTransform.forward));

        log.Write("waypoint_reached", step, decisionId, movement.TourSegment.Id, new TourSessionLog.Entry
        {
            runtimeEventId = eventId, stateVersion = stateVersion,
            resetEventVersion = redirection.ResetEventVersion, currentPoiId = movement.TourSegment.TargetPoiId,
            poi = movement.TourSegment.TargetPoiId, waypointIndex = waypointIndex,
            physicalPosition = physicalPosition, physicalDirection = physicalDirection,
            virtualPositionUnityWorldXZ = virtualPosition, physicalPositionTrackingSpaceXZ = physicalPosition,
            virtualHeadingUnityWorldDegrees = KeyboardTourStateMonitor.HeadingDegrees(virtualDirection),
            physicalHeadingTrackingSpaceDegrees = KeyboardTourStateMonitor.HeadingDegrees(physicalDirection),
            inReset = redirection.inReset, resetJustEnded = redirection.ifJustEndReset
        });
    }

    private void ClearCurrentGuidance()
    {
        CurrentTargetPoiId = CurrentSemanticGuidance = null;
        guidancePresenter?.Clear();
    }

    private void Abort(string reason)
    {
        stopReason = reason;
        avatar.AbortTourTrial();
    }

    private void OnDisable()
    {
        guidancePresenter?.Clear();
        CancelRouteDecision();
        CancelRiskProbe();
        CancelRequest();
        UnsubscribeFromReset();
        if (started && !ended && avatar != null)
        {
            Abort("The tour coordinator was disabled.");
            OnTrialEnding(-1);
        }
    }

    private void UnsubscribeFromReset()
    {
        if (avatar == null || avatar.redirectionManager == null)
            return;

        avatar.redirectionManager.ResetStarted -= OnResetStarted;
        avatar.redirectionManager.ResetEnded -= OnResetEnded;
    }

    private void CancelRequest()
    {
        requestGeneration++;
        requestCancellation?.Cancel();
        ReleaseRequest();
    }

    private void ReleaseRequest()
    {
        requestCancellation?.Dispose();
        requestCancellation = null;
    }

    private void OnGUI()
    {
        if (!showControls)
            return;

        GUILayout.BeginArea(new Rect(12, 12, 395, DocumentHeight()), GUI.skin.box);
        GUILayout.Label("Museum tour");
        if (!started && !ended)
        {
            GUILayout.Label("Tour request");
            intent = GUILayout.TextField(intent, 1000);
            useTimeLimit = GUILayout.Toggle(useTimeLimit, "限时导览");
            if (useTimeLimit)
            {
                GUILayout.Label("Time budget (seconds)");
                budgetText = GUILayout.TextField(budgetText, 6);
            }
            else GUILayout.Label("不限时，按目标完成");
            useHttpPlanner = GUILayout.Toggle(useHttpPlanner, "Use LLM service");
            decisionMode = (TourExperimentMode)GUILayout.SelectionGrid((int)decisionMode,
                new[] { "A Fixed", "B Legacy", "C Expected", "D CVaR", "E Full", "Dual Model" }, 3);
            if (GUILayout.Button(requestCancellation == null ? "Start tour" : "Replace pending request"))
            {
                if (useTimeLimit)
                    BeginTour(intent, int.TryParse(budgetText, out int budget) ? budget : 0, useHttpPlanner, decisionMode);
                else BeginGoalTour(intent, useHttpPlanner, decisionMode);
            }
        }

        GUILayout.Label(status);
        if (plan != null)
        {
            GUILayout.Label("Semantic plan: " + (plan.ModelSource ?? planSource));
            if (initialFallbackReason != null) GUILayout.Label("Initial plan fallback: " + initialFallbackReason);
        }
        if (routeModelSource != null)
            GUILayout.Label("Route selection: " + routeModelSource +
                (routeFallbackReason == null ? "" : " (" + routeFallbackReason + ")"));
        if (started)
        {
            GUILayout.Label((IsGoalTour ? "不限时，按目标完成" : $"限时 {planRequest.timeBudgetSeconds} 秒") + " · " + ProgressText);
            if (CurrentTargetPoiId != null && map.TryGetPoi(CurrentTargetPoiId, out var target))
                GUILayout.Label("当前目标  " + target.displayName);
            if (CurrentSemanticGuidance != null) GUILayout.Label(CurrentSemanticGuidance);
            GUILayout.Label("Visited: " + string.Join(", ", arrivalOrder));
        }
        if (started && !ended && UsesDynamicSemantics)
        {
            GUILayout.Label("Update visitor intent");
            intent = GUILayout.TextField(intent, 1000);
            if (GUILayout.Button("Queue intent update"))
                RequestIntentUpdate(intent);
        }
        GUILayout.EndArea();
    }

    private float DocumentHeight() => Mathf.Min(Screen.height - 24f,
        (started && !ended && UsesDynamicSemantics ? 245f : started || ended ? 145f : 320f)
        + (plan == null ? 0f : 28f) + (routeModelSource == null ? 0f : 48f) + (initialFallbackReason == null ? 0f : 52f)
        + (CurrentSemanticGuidance == null ? 0f : 96f));
}
