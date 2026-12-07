using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

public sealed class TourCoordinator : MonoBehaviour
{
    public const string DefaultIntent = "Visit the AI, robotics and space exhibits.";

    [SerializeField] private TourMap map;
    [SerializeField] private GlobalConfiguration configuration;
    [SerializeField] private string plannerEndpoint = HttpTourPlanner.DefaultEndpoint;
    [SerializeField, Min(1)] private int plannerTimeoutSeconds = HttpTourPlanner.DefaultTimeoutSeconds;
    [SerializeField] private bool showControls = true;
    [SerializeField] private bool optimizeAtPoi = true;
    [SerializeField] private bool useHttpPlanner;

    public bool IsReadyToStart => plan != null && !started && !ended && isActiveAndEnabled;

    private readonly HashSet<string> visited = new HashSet<string>(StringComparer.Ordinal);
    private readonly List<string> arrivalOrder = new List<string>();
    private TourPlan plan;
    private TourPlanRequest planRequest;
    private TourSessionLog log;
    private CancellationTokenSource requestCancellation;
    private MovementManager avatar;
    private int requestGeneration;
    private int segmentId;
    private int decisionId;
    private int step;
    private int segmentStartStep;
    private int segmentStartResets;
    private float totalPlannedDistance;
    private float trialStartTime;
    private bool started;
    private bool ended;
    private string stopReason;
    private string planSource;
    private string intent = DefaultIntent;
    private string budgetText = "120";
    private string status = "Choose a plan source and start the tour.";
    private RDWRouteEvaluation segmentPrediction;

    public void BeginFixedOrderTour()
    {
        BeginTour(DefaultIntent, 120, false, false);
    }

    public void BeginAdaptiveTour()
    {
        BeginTour(DefaultIntent, 120, false, true);
    }

    public bool BeginTour(string userIntent, int budgetSeconds, bool fromHttp, bool optimize)
    {
        if (started || ended || !isActiveAndEnabled)
            return false;

        CancelRequest();
        plan = null;
        if (string.IsNullOrWhiteSpace(userIntent) || userIntent.Length > 1000 || budgetSeconds <= 0)
        {
            status = "Enter a tour request (up to 1,000 characters) and a positive time budget.";
            return false;
        }

        if (configuration == null || map == null)
        {
            status = "Bind the TourMap and GlobalConfiguration in the Inspector.";
            return false;
        }

        if (configuration.movementController != GlobalConfiguration.MovementController.AutoPilot ||
            configuration.avatarNum != 1 || configuration.runInBackstage || configuration.networkingMode ||
            !configuration.useSimulationTime || configuration.translationSpeed <= 0)
        {
            status = "The museum tour requires one AutoPilot avatar, a fixed simulation step and rendered mode.";
            return false;
        }

        if (!map.TryLoad(out var mapError))
        {
            status = mapError;
            return false;
        }

        optimizeAtPoi = optimize;
        planRequest = map.CreateRequest(userIntent.Trim(), budgetSeconds, configuration.translationSpeed);
        requestCancellation = new CancellationTokenSource();
        status = fromHttp ? "Requesting a tour plan…" : "Preparing the fixed tour plan…";
        StartCoroutine(LoadPlan(planRequest, fromHttp, requestGeneration, requestCancellation.Token));
        return true;
    }

    private System.Collections.IEnumerator LoadPlan(TourPlanRequest request, bool fromHttp, int generation,
        CancellationToken token)
    {
        ITourPlanner planner = fromHttp
            ? (ITourPlanner)new NetworkTourPlanner(plannerEndpoint, plannerTimeoutSeconds)
            : new FixedTourPlanner();
        TourPlan response = null;
        string error = null;
        yield return planner.Request(request, (value, failure) => { response = value; error = failure; }, token);
        if (generation != requestGeneration || token.IsCancellationRequested)
            yield break;

        planSource = fromHttp ? "http" : "fixed";
        string validationError = null;
        if (error != null || !TourPlanning.TryValidate(map, request, response, configuration.translationSpeed, out validationError))
        {
            string reason = error ?? validationError;
            if (!fromHttp || !string.Equals(request.intent, DefaultIntent, StringComparison.Ordinal))
            {
                status = reason;
                ReleaseRequest();
                yield break;
            }

            response = null;
            yield return new FixedTourPlanner().Request(request, (value, _) => response = value, token);
            if (generation != requestGeneration || token.IsCancellationRequested)
                yield break;

            if (!TourPlanning.TryValidate(map, request, response, configuration.translationSpeed, out validationError))
            {
                status = validationError;
                ReleaseRequest();
                yield break;
            }

            planSource = "fixed-fallback";
            Debug.LogWarning("Tour planner fell back to the default fixed tour. " + reason, this);
        }

        plan = response;
        status = plan.theme + " (" + planSource + ")";
        ReleaseRequest();
    }

    public void OnTrialStarted(MovementManager movement)
    {
        avatar = movement;
        started = true;
        trialStartTime = configuration.GetTime();
        log = new TourSessionLog(configuration.statisticsLogger.RESULT_WITH_TIME_DIRECTORY);
        log.Write("plan", 0, 0, 0, new TourSessionLog.Entry
        {
            theme = plan.theme, intent = planRequest.intent, order = plan.visitOrder,
            planSource = planSource, adaptive = optimizeAtPoi, requiredCount = planRequest.requiredPoiIds.Length
        });

        var redirection = movement.redirectionManager;
        if (!(redirection.redirector is ThomasAPF_Redirector) || !(redirection.resetter is TwoOneTurnResetter) ||
            Vector2.Distance(Utilities.FlattenedPos2D(redirection.headTransform.position), map.EntrancePosition) >=
                configuration.distanceToWaypointThreshold)
        {
            Abort("The museum trial requires ThomasAPF, TwoOneTurn and a spawn at the entrance.");
            return;
        }

        redirection.ResetStarted += OnResetStarted;
        redirection.ResetEnded += OnResetEnded;
        Commit(TourMap.EntranceId, plan.visitOrder[0]);
    }

    public void OnAfterTourStep(MovementManager movement, bool resetOccurredThisStep)
    {
        step++;
        if (movement != avatar || movement.ifInvalid || resetOccurredThisStep || !movement.TryAdvanceTourWaypoint())
            return;

        var reached = movement.TourSegment;
        if (!visited.Add(reached.TargetPoiId))
            return;

        arrivalOrder.Add(reached.TargetPoiId);
        var redirection = avatar.redirectionManager;
        var physicalPosition = Utilities.FlattenedPos2D(redirection.GetPosReal(
            Utilities.FlattenedPos3D(redirection.headTransform.position)));
        var physicalDirection = Utilities.FlattenedDir2D(redirection.GetDirReal(redirection.headTransform.forward));
        log.Write("poi_reached", step, decisionId, reached.Id, new TourSessionLog.Entry
        {
            poi = reached.TargetPoiId, resets = ResetCount - segmentStartResets,
            segmentSteps = step - segmentStartStep,
            predictedResets = segmentPrediction?.ResetCount ?? -1,
            predictedArrivalSteps = segmentPrediction?.CompletedSteps ?? 0,
            positionErrorMeters = segmentPrediction == null ? -1 : Vector2.Distance(physicalPosition, segmentPrediction.FinalPhysicalPosition),
            headingErrorDegrees = segmentPrediction == null ? -1 : Vector2.Angle(physicalDirection, segmentPrediction.FinalPhysicalDirection)
        });

        var remaining = plan.visitOrder.Where(id => !visited.Contains(id)).ToList();
        if (remaining.Count == 0)
        {
            movement.ifMissionComplete = true;
            return;
        }

        string next = optimizeAtPoi ? SelectNext(reached.TargetPoiId, remaining) : remaining[0];
        if (next == null)
            Abort("No feasible route from " + reached.TargetPoiId + ".");
        else
            Commit(reached.TargetPoiId, next);
    }

    public void OnTrialEnding(int endState)
    {
        if (!started || ended)
            return;

        ended = true;
        CancelRequest();
        UnsubscribeFromReset();
        float distance = configuration.statisticsLogger.GetVirtualDistanceTravelled(avatar.avatarId);
        float elapsed = configuration.GetTime() - trialStartTime;
        status = endState == 0 ? "Tour complete. Resets: " + ResetCount : stopReason ?? "Tour ended before completion.";
        log.Write("trial_end", step, decisionId, segmentId, new TourSessionLog.Entry
        {
            status = status, endState = endState, resets = ResetCount, order = arrivalOrder.ToArray(),
            requiredCount = planRequest.requiredPoiIds.Length, requiredVisited = planRequest.requiredPoiIds.Count(visited.Contains),
            plannedDistance = totalPlannedDistance, actualDistance = distance,
            resetsPerMeter = distance > 0 ? ResetCount / distance : -1,
            simulatedSeconds = elapsed, overBudget = elapsed > planRequest.timeBudgetSeconds
        });
    }

    private string SelectNext(string from, List<string> remaining)
    {
        string selected = null;
        int bestResetSum = int.MaxValue;
        float bestClearance = float.NegativeInfinity;
        var snapshot = RDWStateMonitor.Capture(avatar.redirectionManager);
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
            minimumClearance = selected == null ? 0 : bestClearance
        });
        return selected;
    }

    private void Commit(string from, string target)
    {
        if (!map.TryGetRoute(from, target, out var waypoints))
        {
            Abort("No route to " + target + ".");
            return;
        }

        var segment = new TourSegment(segmentId + 1, target, waypoints);
        if (!avatar.TrySetTourSegment(segment))
        {
            Abort("OpenRDW rejected the route to " + target + ".");
            return;
        }

        decisionId++;
        segmentId = segment.Id;
        var snapshot = RDWStateMonitor.Capture(avatar.redirectionManager);
        segmentPrediction = RDWRouteEvaluator.Evaluate(snapshot, new[] { segment.Waypoints }, 1f);
        segmentStartStep = step;
        segmentStartResets = ResetCount;
        var plannedDistance = map.GetRouteLength(from, segment.Waypoints);
        totalPlannedDistance += plannedDistance;
        status = "Walking to " + target;
        log.Write("segment_committed", step, decisionId, segmentId, new TourSessionLog.Entry
        {
            poi = target, waypoints = segment.Waypoints.ToArray(), plannedDistance = plannedDistance,
            predictedResets = segmentPrediction.ResetCount, predictedArrivalSteps = segmentPrediction.CompletedSteps,
            minimumClearance = segmentPrediction.MinimumClearance, feasible = segmentPrediction.Feasible,
            status = segmentPrediction.Failure
        });
    }

    private int ResetCount => configuration.statisticsLogger.GetResetCount(avatar.avatarId);

    private void OnResetStarted(RedirectionManager redirection) => WriteReset("reset_started", redirection);

    private void OnResetEnded(RedirectionManager redirection) => WriteReset("reset_ended", redirection);

    private void WriteReset(string eventName, RedirectionManager redirection)
    {
        var segment = avatar.TourSegment;
        if (segment == null)
            return;

        log.Write(eventName, step + 1, decisionId, segment.Id, new TourSessionLog.Entry
        {
            poi = segment.TargetPoiId, waypointIndex = avatar.waypointIterator, resets = ResetCount,
            physicalPosition = Utilities.FlattenedPos2D(redirection.GetPosReal(
                Utilities.FlattenedPos3D(redirection.headTransform.position))),
            physicalDirection = Utilities.FlattenedDir2D(redirection.GetDirReal(redirection.headTransform.forward))
        });
    }

    private void Abort(string reason)
    {
        stopReason = reason;
        avatar.AbortTourTrial();
    }

    private void OnDisable()
    {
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
            GUILayout.Label("Time budget (seconds)");
            budgetText = GUILayout.TextField(budgetText, 6);
            useHttpPlanner = GUILayout.Toggle(useHttpPlanner, "Use LLM service");
            optimizeAtPoi = GUILayout.Toggle(optimizeAtPoi, "Optimize at POI arrivals");
            if (GUILayout.Button(requestCancellation == null ? "Start tour" : "Replace pending request"))
                BeginTour(intent, int.TryParse(budgetText, out int budget) ? budget : 0, useHttpPlanner, optimizeAtPoi);
        }

        GUILayout.Label(status);
        if (started)
            GUILayout.Label("Visited: " + string.Join(", ", arrivalOrder));
        GUILayout.EndArea();
    }

    private float DocumentHeight() => started || ended ? 88f : 220f;
}
