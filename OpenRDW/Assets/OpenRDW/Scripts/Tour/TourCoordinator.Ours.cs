using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

public sealed partial class TourCoordinator
{
    private int planVersion;
    private readonly TourPhysicalMotionSampler physicalMotion = new TourPhysicalMotionSampler();
    private readonly List<OursGuidanceHistory> publishedGuidance = new List<OursGuidanceHistory>();
    private TourGuidancePresenter guidancePresenter;
    private string[] oursPreferredOrder;
    public string CurrentSemanticGuidance { get; private set; }
    public string CurrentTargetPoiId { get; private set; }

    private IEnumerator DecideStationRoute(string from, string firstPoi, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        bool localOnly = false;
        bool waitForStability = false;
        bool attemptedBudgetReplan = false;
        try
        {
            while (!token.IsCancellationRequested && !ended)
            {
                if (!IsGoalTour && RemainingBudget <= 0f) { Abort("The tour budget expired while awaiting a route."); yield break; }
                if (avatar.redirectionManager.inReset) { yield return null; continue; }
                if (waitForStability)
                {
                    status = "Waiting for a stable pose at the current exhibit…";
                    var stable = CaptureRuntime();
                    double since = Time.realtimeSinceStartupAsDouble;
                    while (!token.IsCancellationRequested && !ended &&
                        Time.realtimeSinceStartupAsDouble - since < 0.5)
                    {
                        yield return null;
                        if (!IsGoalTour && RemainingBudget <= 0) break;
                        if (!IsOursCurrent(stable, from)) { stable = CaptureRuntime(); since = Time.realtimeSinceStartupAsDouble; }
                    }
                    if (token.IsCancellationRequested || ended) yield break;
                    waitForStability = false;
                    localOnly = false;
                    continue;
                }

                int revision = intentRevision;
                string reason = revision != handledIntentRevision ? "visitor_intent" :
                    riskReplanPending ? "sustained_reset_risk" : null;
                if (UsesDynamicSemantics && reason != null && from != TourMap.EntranceId)
                {
                    TourPlan replacement = null;
                    int version = stateVersion;
                    if (sessionUsesHttp)
                        yield return TryReplan(from, RemainingOrder(), null, revision, reason, token,
                            (value, _) => replacement = value);
                    if (token.IsCancellationRequested || ended) yield break;
                    if (version != stateVersion || revision != intentRevision) continue;
                    handledIntentRevision = revision;
                    riskReplanPending = false;
                    highRiskObservations = 0;
                    if (replacement != null) AcceptOursPlan(replacement);
                }
                // Requested obligations remain active even if Model 1 failed.
                var remaining = RemainingOrder();
                if (remaining.Count == 0) { avatar.ifMissionComplete = true; yield break; }
                var snapshot = CaptureRuntime();
                OursRouteEvaluation evaluation = null;
                status = "Evaluating routes and physical affordance…";
                var evaluationTimer = Stopwatch.StartNew();
                yield return EvaluateOursRoutes(from, remaining, firstPoi, token, value => evaluation = value);
                if (token.IsCancellationRequested || ended) yield break;
                log.Write("route_search", step, decisionId + 1, segmentId, new TourSessionLog.Entry
                {
                    currentPoiId = from, planVersion = planVersion, stateVersion = snapshot.StateVersion,
                    generatedRoutes = evaluation?.Search?.generated ?? 0,
                    candidatesTruncated = evaluation?.Search?.truncated ?? false,
                    candidateNextPoiCount = evaluation?.Options.Select(o => o.Candidate.Route.Order[0]).Distinct().Count() ?? 0,
                    rejectedByBudget = evaluation?.RejectedByBudget ?? 0,
                    rejectedByPrediction = evaluation?.RejectedByPrediction ?? 0,
                    evaluationDeadlineReached = evaluation?.DeadlineReached ?? false,
                    resourceExhausted = evaluation?.ResourceExhausted ?? false,
                    status = evaluation?.Failure, elapsedMilliseconds = evaluationTimer.Elapsed.TotalMilliseconds
                });
                if (!IsOursCurrent(snapshot, from))
                {
                    waitForStability = localOnly;
                    localOnly = true;
                    continue;
                }
                if (evaluation == null || evaluation.Options.Count == 0)
                {
                    if (!IsGoalTour && !attemptedBudgetReplan && sessionUsesHttp)
                    {
                        attemptedBudgetReplan = true;
                        TourPlan revised = null;
                        int version = stateVersion;
                        yield return TryOursBudgetReplan(from, token, value => revised = value);
                        if (token.IsCancellationRequested || ended) yield break;
                        if (version != stateVersion) continue;
                        if (revised != null)
                        {
                            AcceptOursPlan(revised);
                            continue;
                        }
                    }
                    Abort(evaluation?.Failure ?? "No legal candidate is available.");
                    yield break;
                }

                if (!UsesDualModel)
                {
                    CommitLocalChoice(from, evaluation, evaluationTimer.Elapsed.TotalMilliseconds);
                    yield break;
                }

                var context = BuildOursContext(from, remaining, snapshot, evaluation, reason);
                var report = new RDWRouteOptimizer.Decision();
                report.Candidates.AddRange(evaluation.Options.Select(item => item.Candidate));
                ReportCandidates(from, report, "ours_candidates");
                var request = context.CreateRequest();
                int requestId = ++guidanceRequestSequence;
                var entry = CreateGuidanceEntry(request, requestId, sessionUsesHttp && !localOnly ? "http" : "local");
                entry.planVersion = context.PlanVersion;
                entry.requestJson = context.WireJson;
                entry.requestBytes = System.Text.Encoding.UTF8.GetByteCount(context.WireJson);
                entry.candidateNextPoiCount = request.candidates.Select(item => item.nextPoiId).Distinct().Count();
                entry.candidatesTruncated = evaluation.Search.truncated;
                log.Write("guidance_request", step, request.decisionId, segmentId, entry);
                var timer = Stopwatch.StartNew();
                TourGuidanceResponse response = null;
                string failure = localOnly ? "The previous decision expired; reevaluated locally." : "The model service is disabled.";
                if (sessionUsesHttp && !localOnly)
                {
                    status = "Requesting a route and semantic guidance from Model 2…";
                    yield return HttpTourPlanner.RequestGuidance(plannerEndpoint, request,
                        (value, error) => { response = value; failure = error; }, token,
                        Mathf.Clamp(replanTimeoutSeconds, 1, 60));
                }
                if (token.IsCancellationRequested || ended) yield break;
                if (context.PlanVersion != planVersion || !IsOursCurrent(snapshot, from))
                {
                    WriteOursResult("guidance_rejected", request, requestId, response,
                        "The plan, pose or execution state changed.", timer.Elapsed.TotalMilliseconds);
                    waitForStability = localOnly;
                    localOnly = true;
                    continue;
                }

                // Validate against fresh state using a copy; the recorded request stays frozen.
                var liveRequest = context.CreateRequest();
                liveRequest.task.remainingTimeSeconds = RemainingBudget;
                liveRequest.state = CaptureRuntime().Pose;
                TourGuidanceCandidate selected = null;
                if (response != null && !TourKeyboardGuidance.TryResolveResponse(liveRequest, response,
                    stateVersion, map, PlanningSpeed, out selected, out failure))
                    WriteOursResult("guidance_rejected", request, requestId, response, failure, timer.Elapsed.TotalMilliseconds);
                else if (response == null && sessionUsesHttp && !localOnly)
                    WriteOursResult("guidance_failed", request, requestId, null, failure, timer.Elapsed.TotalMilliseconds);

                bool modelAccepted = selected != null;
                if (!modelAccepted)
                    selected = liveRequest.candidates.OrderBy(item =>
                        item.prediction.expectedResets + DecisionRiskWeight * item.prediction.cvar)
                        .ThenByDescending(item => item.prediction.minimumClearanceMeters)
                        .ThenBy(item => item.id, StringComparer.Ordinal)
                        .FirstOrDefault(item => TourKeyboardGuidance.TryValidateCandidateOrder(map, liveRequest,
                            item, PlanningSpeed, out _));
                if (selected == null)
                {
                    if (IsGoalTour) { Abort("No validated candidate remains at commit."); yield break; }
                    localOnly = true;
                    continue;
                }
                if (!CanCommitDecision(liveRequest, requestId) || !IsOursCurrent(snapshot, from))
                {
                    localOnly = true;
                    continue;
                }
                string source = modelAccepted ? response.modelSource : "local-deterministic";
                string text = modelAccepted ? response.semanticGuidance :
                    OursGuidance.FallbackText(liveRequest.task.intent, selected.name);
                var selectedOption = evaluation.Options.First(item =>
                    item.Candidate.Route.Order.SequenceEqual(selected.visitOrder));
                WriteOursResult(modelAccepted ? "guidance_response" : "guidance_fallback", request, requestId,
                    new TourGuidanceResponse
                    {
                        schemaVersion = request.schemaVersion, sessionId = request.sessionId,
                        decisionId = request.decisionId, stateVersion = request.stateVersion,
                        selectedCandidateId = selected.id, nextPoiId = selected.nextPoiId,
                        semanticGuidance = text, modelSource = source
                    }, modelAccepted ? null : failure, timer.Elapsed.TotalMilliseconds);
                if (!ValidateStationOrder(from, selectedOption.Candidate.Route)) yield break;
                WriteStationChoice(from, selectedOption, selected.id, source, evaluationTimer.Elapsed.TotalMilliseconds);
                if (!Commit(from, selected.nextPoiId, selectedOption.NextSegment.Statistics,
                    selected.id, source, context.NextSegment(selected.id))) yield break;
                routeModelSource = source;
                routeFallbackReason = modelAccepted ? null : failure;
                // Preserve Model 1's task and record the chosen remaining route preference.
                oursPreferredOrder = (string[])selected.visitOrder.Clone();
                PublishOursGuidance(selected, text, source, requestId);
                yield break;
            }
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

    private void CommitLocalChoice(string from, OursRouteEvaluation evaluation, double milliseconds)
    {
        if (UsesDistribution)
        {
            var report = new RDWRouteOptimizer.Decision();
            report.Candidates.AddRange(evaluation.Options.Select(option => option.Candidate));
            ReportCandidates(from, report, "final");
        }
        else
        {
            foreach (var option in evaluation.Options)
            {
                var probes = option.LegacyProbes;
                log.Write("candidate", step, decisionId + 1, segmentId + 1, new TourSessionLog.Entry
                {
                    poi = from, order = option.Candidate.Route.Order, feasible = true, stateVersion = stateVersion,
                    plannedDistance = option.Candidate.Route.Length, motionModel = MotionModelId,
                    meanResets = probes == null ? -1 : option.Candidate.Cost,
                    minimumClearance = probes?.Min(p => p.MinimumClearance) ?? -1,
                    speedScenarioResets = probes?.Select(p => p.ResetCount).ToArray()
                });
            }
        }
        var selected = evaluation.SelectLocal();
        var route = selected.Candidate.Route;
        if (!ValidateStationOrder(from, route)) return;
        string id = "route:" + evaluation.Options.IndexOf(selected);
        WriteStationChoice(from, selected, id, sessionMode.ToString(), milliseconds);
        if (Commit(from, route.Order[0], selected.Candidate.Prediction?.GetSegmentStatistics(0),
            id, sessionMode.ToString(), route.Segments[0].ToArray()))
            oursPreferredOrder = (string[])route.Order.Clone();
    }

    private bool ValidateStationOrder(string from, RDWRouteOptimizer.Route route)
    {
        var remaining = new HashSet<string>(RemainingOrder(), StringComparer.Ordinal);
        string first = from == TourMap.EntranceId ? planRequest.firstPoiId : null;
        bool valid = route.Order.Length == remaining.Count && remaining.SetEquals(route.Order) &&
            (string.IsNullOrEmpty(first) || route.Order[0] == first);
        for (int i = 0; valid && i < route.Order.Length; i++)
        {
            valid = map.TryGetRoute(from, route.Order[i], out var points) && points.SequenceEqual(route.Segments[i]);
            from = route.Order[i];
        }
        if (!valid) Abort("The chosen route no longer covers the connected remaining targets.");
        return valid;
    }

    private void WriteStationChoice(string from, OursRouteOption option, string id, string source, double milliseconds)
    {
        var candidate = option.Candidate;
        log.Write("decision", step, decisionId + 1, segmentId + 1, new TourSessionLog.Entry
        {
            currentPoiId = from, poi = candidate.Route.Order[0], order = candidate.Route.Order, feasible = true,
            selectedCandidateId = id, modelSource = source, plannedDistance = candidate.Route.Length,
            meanResets = candidate.Prediction?.Statistics.ExpectedResetCount ?? option.LegacyProbes?.Average(p => p.ResetCount) ?? -1,
            cvar = candidate.Cvar, riskCost = candidate.Cost, elapsedMilliseconds = milliseconds,
            motionModel = MotionModelId, stateVersion = stateVersion, planVersion = planVersion
        });
    }

    private void AcceptOursPlan(TourPlan replacement)
    {
        plan = replacement;
        RecordPlanTargets(plan);
        oursPreferredOrder = null;
        planVersion++;
        stateVersion++;
        log.Write("plan_accepted", step, decisionId + 1, segmentId, new TourSessionLog.Entry
        {
            planVersion = planVersion, stateVersion = stateVersion, theme = plan.theme,
            order = plan.visitOrder, requiredPoiIds = RequiredIds.ToArray(), modelSource = plan.ModelSource,
            selectedOptionalPoiIds = plan.selectedOptionalPoiIds
        });
    }

    private IEnumerator TryOursBudgetReplan(string from, CancellationToken token,
        Action<TourPlan> complete)
    {
        if (from != TourMap.EntranceId)
        {
            yield return TryReplan(from, RemainingOrder(), null, intentRevision, "no_feasible_candidate", token,
                (value, _) => complete(value));
            yield break;
        }
        int version = stateVersion;
        var request = JsonConvert.DeserializeObject<TourPlanRequest>(JsonConvert.SerializeObject(planRequest));
        request.intent = revisedIntent ?? request.intent;
        request.timeBudgetSeconds = Mathf.FloorToInt(RemainingBudget);
        request.requiredPoiIds = RequiredIds.ToArray();
        if (request.timeBudgetSeconds <= 0) yield break;
        TourPlan response = null;
        string error = null;
        yield return HttpTourPlanner.Request(plannerEndpoint, request,
            (value, failure) => { response = value; error = failure; }, token,
            Mathf.Clamp(replanTimeoutSeconds, 1, 60));
        if (token.IsCancellationRequested || ended) yield break;
        request.timeBudgetSeconds = Mathf.FloorToInt(RemainingBudget);
        bool accepted = version == stateVersion && error == null &&
            TourPlanning.TryValidate(map, request, response, PlanningSpeed, out error);
        log.Write("semantic_replan", step, decisionId + 1, segmentId, new TourSessionLog.Entry
        {
            reason = "no_feasible_candidate", feasible = accepted, semanticValidated = accepted,
            stateVersion = version, planVersion = planVersion, status = error,
            order = response?.visitOrder, modelSource = response?.ModelSource, motionModel = MotionModelId
        });
        if (accepted) complete(response);
    }

    private bool IsOursCurrent(TourRuntimeSnapshot snapshot, string from)
    {
        var live = CaptureRuntime();
        if (snapshot.StateVersion != stateVersion || snapshot.Segment != avatar.TourSegment ||
            snapshot.WaypointIndex != avatar.waypointIterator || live.Pose.inReset ||
            snapshot.Pose.resetEventVersion != live.Pose.resetEventVersion) return false;
        if (UsesAutoPilot) return true;
        Vector2 prior = new Vector2(snapshot.Pose.virtualPositionMeters.x, snapshot.Pose.virtualPositionMeters.z);
        Vector2 current = new Vector2(live.Pose.virtualPositionMeters.x, live.Pose.virtualPositionMeters.z);
        Vector2 anchor = from == TourMap.EntranceId ? map.EntrancePosition :
            map.TryGetPoi(from, out var poi) ? Utilities.FlattenedPos2D(poi.anchor.position) : current;
        return TourStateMonitor.IsPoseCurrent(snapshot.Pose, live.Pose) &&
            Vector2.Distance(prior, current) <= 0.15f && Vector2.Distance(current, anchor) <= manualWaypointArrivalRadius &&
            Mathf.Abs(Mathf.DeltaAngle(snapshot.Pose.virtualHeadingDegrees, live.Pose.virtualHeadingDegrees)) <= 15f;
    }

    private IEnumerator EvaluateOursRoutes(string from, List<string> remaining, string first,
        CancellationToken token, Action<OursRouteEvaluation> complete)
    {
        var mode = sessionMode;
        bool timed = planRequest.timeLimitEnabled;
        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * Mathf.Clamp(riskSettings.decisionTimeLimitSeconds, 1, 120);
        var routes = OursRouteEvaluator.Build(map, from, remaining, first, riskSettings.candidateLimit, out var search,
            fixedSuffix: mode == TourExperimentMode.Fixed && from != TourMap.EntranceId);
        if (routes.Count == 0)
        {
            complete(new OursRouteEvaluation { Search = search, Failure = search.truncated ?
                "Insufficient search resources to find a complete route." : "No connected candidate." });
            yield break;
        }
        RDWSnapshot snapshot = null;
        string error = null;
        try { snapshot = CapturePrediction(); }
        catch (InvalidOperationException failure) { error = failure.Message; }
        if (snapshot == null) { complete(new OursRouteEvaluation { Search = search, Failure = error }); yield break; }
        var settings = CopyPredictionSettings();
        int samples = feedback.GetSampleCount(settings.SampleCount);
        float seconds = RemainingBudget;
        double weight = DecisionRiskWeight, quantile = DecisionQuantile;
        var task = Task.Run(() => OursRouteEvaluator.Evaluate(snapshot, routes, search, settings, samples,
            seconds, weight, quantile, deadline, token, timed, mode));
        while (!task.IsCompleted && !token.IsCancellationRequested) yield return null;
        if (token.IsCancellationRequested) yield break;
        complete(task.IsFaulted ? new OursRouteEvaluation { Search = search, Failure = task.Exception.GetBaseException().Message } : task.Result);
    }

    private OursDecisionContext BuildOursContext(string from, List<string> remaining, TourRuntimeSnapshot snapshot,
        OursRouteEvaluation evaluation, string reason)
    {
        var required = new HashSet<string>(RequiredIds, StringComparer.Ordinal);
        var destinations = new HashSet<string>(remaining, StringComparer.Ordinal);
        var segments = new Dictionary<string, Vector2[]>();
        var candidates = evaluation.Options.Select((option, index) =>
        {
            var candidate = TourKeyboardGuidance.FromPrediction(map, from, snapshot.Pose, option.Candidate,
                index, PlanningSpeed, required);
            candidate.evaluation = new OursPhysicalEvaluation
            {
                nextSegment = OursGuidance.Risk(option.NextSegment, DecisionQuantile),
                remainingTour = candidate.prediction,
                legacyResetCounts = option.Candidate.Prediction.Baseline.Select(probe => probe.ResetCount).ToArray(),
                remainingRouteLengthMeters = option.Candidate.Route.Length
            };
            segments.Add(candidate.id, option.Candidate.Route.Segments[0].ToArray());
            return candidate;
        }).ToArray();
        var feedbackEntry = new TourSessionLog.Entry();
        feedback.AddTrialFields(feedbackEntry);
        var request = new TourGuidanceRequest
        {
            schemaVersion = TourGuidanceSchema.OursVersion, sessionId = log.SessionId,
            decisionId = decisionId + 1, stateVersion = snapshot.StateVersion,
            reason = reason ?? (from == TourMap.EntranceId ? "tour_start" : "poi_reached"),
            runtime = snapshot, state = snapshot.Pose, candidates = candidates,
            task = new TourGuidanceTask
            {
                currentPoiId = from, intent = revisedIntent ?? planRequest.intent, theme = plan.theme,
                requiredPoiIds = RequiredIds.ToArray(), visitedPoiIds = arrivalOrder.ToArray(),
                remainingPoiIds = remaining.ToArray(), timeBudgetSeconds = planRequest.timeBudgetSeconds,
                timeLimitEnabled = planRequest.timeLimitEnabled, remainingTimeSeconds = RemainingBudget,
                allowedTransitions = planRequest.routes
                    .Where(route => (route.from == from || destinations.Contains(route.from)) && destinations.Contains(route.to))
                    .Select(route => new TourGuidanceTransition { from = route.from, to = route.to }).ToArray()
            },
            context = new OursSemanticContext
            {
                planVersion = planVersion, originalIntent = planRequest.intent,
                plan = new TourPlan
                {
                    theme = plan.theme, selectedOptionalPoiIds = IsGoalTour
                        ? targets.Except(required, StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToArray()
                        : plan.selectedOptionalPoiIds,
                    visitOrder = plan.visitOrder.Union(requestedPoiIds, StringComparer.Ordinal)
                        .Union(IsGoalTour ? arrivalOrder : Enumerable.Empty<string>(), StringComparer.Ordinal).ToArray()
                },
                pois = planRequest.pois, guidanceHistory = publishedGuidance.Skip(Math.Max(0, publishedGuidance.Count - 8)).ToArray(),
                candidateSearch = evaluation.Search,
                predictionSettings = new OursPredictionSettings
                {
                    motionModel = MotionModelId, nominalSpeedMetersPerSecond = PlanningSpeed,
                    nominalTurnDegreesPerSecond = MotionModel == RDWMotionModel.HmdWaypoint ? hmdScenarioTurnSpeed : configuration.rotationSpeed,
                    sampleCount = feedback.GetSampleCount(predictionSettings.SampleCount), randomSeed = predictionSettings.RandomSeed,
                    minimumSpeedMultiplier = predictionSettings.MinimumSpeedMultiplier,
                    maximumSpeedMultiplier = predictionSettings.MaximumSpeedMultiplier, tailQuantile = DecisionQuantile
                },
                feedback = new OursFeedback { observations = feedbackEntry.predictionObservationCount,
                    resetCountMae = feedbackEntry.resetCountMae >= 0 ? feedbackEntry.resetCountMae : (double?)null }
            }
        };
        return new OursDecisionContext(request, segments);
    }

    private void WriteOursResult(string name, TourGuidanceRequest request, int requestId,
        TourGuidanceResponse response, string failure, double milliseconds)
    {
        var entry = CreateGuidanceResultEntry(request, requestId, response, failure);
        entry.planVersion = request.context.planVersion;
        entry.nextPoiId = response?.nextPoiId;
        entry.semanticGuidance = response?.semanticGuidance;
        entry.responseJson = response == null ? null : JsonConvert.SerializeObject(response);
        entry.elapsedMilliseconds = milliseconds;
        log.Write(name, step, request.decisionId, segmentId, entry);
    }

    private void PublishOursGuidance(TourGuidanceCandidate selected, string text, string source, int requestId)
    {
        CurrentTargetPoiId = selected.nextPoiId;
        CurrentSemanticGuidance = text;
        if (guidancePresenter == null) guidancePresenter = gameObject.AddComponent<TourGuidancePresenter>();
        guidancePresenter.Publish(avatar.redirectionManager.headTransform, selected.name, text);
        publishedGuidance.Add(new OursGuidanceHistory
        {
            decisionId = decisionId, segmentId = segmentId, nextPoiId = selected.nextPoiId, semanticGuidance = text
        });
        log.Write("guidance_published", step, decisionId, segmentId, new TourSessionLog.Entry
        {
            planVersion = planVersion, stateVersion = stateVersion, guidanceRequestId = requestId,
            guidanceSchemaVersion = TourGuidanceSchema.OursVersion, selectedCandidateId = selected.id,
            nextPoiId = selected.nextPoiId, semanticGuidance = text, modelSource = source
        });
    }
}
