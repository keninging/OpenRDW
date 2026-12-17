using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

internal static class TourKeyboardGuidance
{
    private const int MaximumOrderSearchNodes = 8192;
    private const float NumericTolerance = 0.02f;

    internal static TourGuidanceCandidate FromPrediction(TourMap map, string from, TourGuidanceState state,
        RDWRouteOptimizer.Candidate candidate, int index, float walkingSpeed, HashSet<string> required)
    {
        string next = candidate.Route.Order[0];
        map.TryGetPoi(next, out var poi);
        var leg = candidate.Route.Segments[0];
        float length = map.GetRouteLength(from, leg);
        Vector2 direction = leg[0] - new Vector2(state.virtualPositionMeters.x, state.virtualPositionMeters.z);
        var prediction = candidate.Prediction;
        return new TourGuidanceCandidate
        {
            id = "route:" + index.ToString(System.Globalization.CultureInfo.InvariantCulture),
            nextPoiId = next,
            name = poi.displayName ?? "",
            description = poi.description ?? "",
            reachable = true,
            required = required.Contains(next),
            visitOrder = candidate.Route.Order,
            routeLengthMeters = length,
            estimatedTravelSeconds = length / walkingSpeed,
            turnAngleDegrees = direction.sqrMagnitude > 0f
                ? Mathf.DeltaAngle(state.virtualHeadingDegrees, KeyboardTourStateMonitor.HeadingDegrees(direction))
                : 0f,
            prediction = new TourRouteRisk
            {
                motionModel = prediction.MotionModelId,
                expectedResets = prediction.Statistics.ExpectedResetCount,
                resetProbability = prediction.Statistics.ResetProbability,
                cvar = candidate.Cvar,
                minimumClearanceMeters = prediction.MinimumClearance,
                estimatedSeconds = prediction.MaximumSimulatedSeconds
            }
        };
    }

    internal static bool TryBuildCandidates(TourMap map, string currentPoiId, List<string> remainingPoiIds,
        string requiredFirstPoiId, float walkingSpeed, float remainingSeconds, int candidateLimit,
        TourGuidanceState state, out TourGuidanceCandidate[] candidates, out string error,
        IEnumerable<string> requiredPoiIds = null)
    {
        candidates = Array.Empty<TourGuidanceCandidate>();
        error = "The route decision has invalid or incomplete POI data.";
        if (map == null || !IsKnownOrigin(map, currentPoiId) || remainingPoiIds == null || remainingPoiIds.Count == 0 ||
            !IsFinite(walkingSpeed) || walkingSpeed <= 0f || !IsFinite(remainingSeconds) || remainingSeconds < 0f ||
            !IsValidState(state))
            return false;

        var remaining = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in remainingPoiIds)
        {
            if (!map.TryGetPoi(id, out _) || id == currentPoiId || !remaining.Add(id))
                return false;
        }

        int candidateCount = Mathf.Clamp(candidateLimit, 1, 120);
        var result = new List<TourGuidanceCandidate>(Math.Min(candidateCount, remainingPoiIds.Count));
        int searchNodes = Mathf.Clamp(candidateCount * Math.Max(remainingPoiIds.Count + 1, 4) * 16,
            128, MaximumOrderSearchNodes);
        foreach (string nextPoiId in remainingPoiIds)
        {
            if (currentPoiId == TourMap.EntranceId && !string.IsNullOrEmpty(requiredFirstPoiId) &&
                nextPoiId != requiredFirstPoiId)
                continue;
            if (!map.TryGetRoute(currentPoiId, nextPoiId, out var firstLeg))
                continue;

            string[] visitOrder = null;
            TourPlanning.VisitOrders(map, currentPoiId, remainingPoiIds, nextPoiId, searchNodes,
                (order, segments) =>
                {
                    if (!TryMeasureOrder(map, currentPoiId, order, out float routeLength) ||
                        routeLength / walkingSpeed > remainingSeconds)
                        return true;

                    visitOrder = order;
                    return false;
                });
            if (visitOrder == null)
                continue;

            float legLength = map.GetRouteLength(currentPoiId, firstLeg);
            if (!IsFinite(legLength) || legLength < 0f)
                continue;

            Vector2 firstTarget = firstLeg[0];
            Vector2 currentPosition = new Vector2(state.virtualPositionMeters.x, state.virtualPositionMeters.z);
            Vector2 targetDirection = firstTarget - currentPosition;
            float turnAngle = targetDirection.sqrMagnitude > 0f
                ? Mathf.DeltaAngle(state.virtualHeadingDegrees, KeyboardTourStateMonitor.HeadingDegrees(targetDirection))
                : 0f;

            TourMap.Poi poi;
            map.TryGetPoi(nextPoiId, out poi);
            result.Add(new TourGuidanceCandidate
            {
                id = CandidateId(nextPoiId),
                nextPoiId = nextPoiId,
                name = poi.displayName,
                description = poi.description,
                routeLengthMeters = legLength,
                estimatedTravelSeconds = legLength / walkingSpeed,
                turnAngleDegrees = turnAngle,
                reachable = true,
                required = requiredPoiIds == null ? poi.required : requiredPoiIds.Contains(nextPoiId, StringComparer.Ordinal),
                visitOrder = visitOrder
            });

            if (result.Count >= candidateCount)
                break;
        }

        if (result.Count == 0)
        {
            error = "No connected route covers the remaining POIs within the time budget.";
            return false;
        }

        candidates = result.ToArray();
        error = null;
        return true;
    }

    internal static bool TryResolveResponse(TourGuidanceRequest request, TourGuidanceResponse response,
        int currentStateVersion, TourMap map, float walkingSpeed, out TourGuidanceCandidate selected,
        out string error)
    {
        selected = null;
        error = "The guidance response is missing or has a different schema version.";
        if (request == null || response == null || response.schemaVersion != request.schemaVersion)
            return false;

        error = "The guidance response belongs to a different session, decision or state version.";
        if (response.sessionId != request.sessionId || response.decisionId != request.decisionId ||
            response.stateVersion != request.stateVersion || currentStateVersion != request.stateVersion)
            return false;

        error = "The guidance response has no bounded model source or selected candidate.";
        if (string.IsNullOrWhiteSpace(response.modelSource) || response.modelSource.Length > 64 ||
            string.IsNullOrWhiteSpace(response.selectedCandidateId))
            return false;

        foreach (TourGuidanceCandidate candidate in request.candidates)
        {
            if (candidate.id != response.selectedCandidateId)
                continue;
            if (selected != null)
            {
                selected = null;
                error = "The candidate ID is ambiguous.";
                return false;
            }
            selected = candidate;
        }

        error = "The response selected a candidate outside the legal candidate set.";
        if (selected == null)
            return false;

        if (request.schemaVersion == TourGuidanceSchema.OursVersion &&
            (response.nextPoiId != selected.nextPoiId || !OursGuidance.IsValidText(response.semanticGuidance)))
        {
            selected = null;
            error = "The semantic guidance is missing or disagrees with the selected route.";
            return false;
        }
        if (TryValidateCandidateOrder(map, request, selected, walkingSpeed, out error))
            return true;
        selected = null;
        return false;
    }

    internal static bool TryValidateCandidateOrder(TourMap map, TourGuidanceRequest request,
        TourGuidanceCandidate candidate, float walkingSpeed, out string error)
    {
        error = "The guidance request or candidate is incomplete.";
        bool dualModel = TourGuidanceSchema.IsJoint(request?.schemaVersion);
        if (map == null || request?.task == null || candidate == null ||
            (!dualModel && request.schemaVersion != TourGuidanceSchema.Version) || request.state == null ||
            !IsValidState(request.state) || request.state.inReset || !IsFinite(walkingSpeed) || walkingSpeed <= 0f)
            return false;

        error = "The candidate must be reachable from the current POI and included in the remaining POIs.";
        if (!candidate.reachable || (dualModel
                ? !request.candidates.Contains(candidate)
                : candidate.id != CandidateId(candidate.nextPoiId)) ||
            request.task.remainingPoiIds == null ||
            !request.task.remainingPoiIds.Contains(candidate.nextPoiId, StringComparer.Ordinal) ||
            !map.TryGetRoute(request.task.currentPoiId, candidate.nextPoiId, out _))
            return false;

        error = "The candidate order must uniquely cover every remaining POI and every unvisited required POI.";
        if (!IsExactPermutation(request.task.remainingPoiIds, candidate.visitOrder) ||
            candidate.visitOrder.Length == 0 || candidate.visitOrder[0] != candidate.nextPoiId ||
            request.task.requiredPoiIds == null || request.task.visitedPoiIds == null)
            return false;

        var visited = new HashSet<string>(request.task.visitedPoiIds, StringComparer.Ordinal);
        if (candidate.visitOrder.Any(visited.Contains))
            return false;
        foreach (string requiredPoiId in request.task.requiredPoiIds)
        {
            if (!map.TryGetPoi(requiredPoiId, out _))
                return false;
            if (!visited.Contains(requiredPoiId) && !candidate.visitOrder.Contains(requiredPoiId, StringComparer.Ordinal))
                return false;
        }

        error = "The candidate order contains a disconnected, unknown or over-budget route.";
        if (!IsFinite(request.task.remainingTimeSeconds) || request.task.remainingTimeSeconds < 0f ||
            (dualModel && (request.runtime == null || candidate.prediction == null ||
                candidate.prediction.motionModel != RDWMotionModelIds.ToId(request.runtime.MotionModel) ||
                !IsFinite(candidate.prediction.estimatedSeconds) || candidate.prediction.estimatedSeconds < 0f ||
                (request.task.timeLimitEnabled && candidate.prediction.estimatedSeconds > request.task.remainingTimeSeconds))) ||
            !TryMeasureOrder(map, request.task.currentPoiId, candidate.visitOrder, out float routeLength) ||
            (request.task.timeLimitEnabled && routeLength / walkingSpeed > request.task.remainingTimeSeconds) ||
            !IsFinite(candidate.routeLengthMeters) ||
            Mathf.Abs(candidate.routeLengthMeters - map.GetRouteLength(request.task.currentPoiId,
                GetFirstRoute(map, request.task.currentPoiId, candidate.nextPoiId))) > NumericTolerance)
            return false;

        error = null;
        return true;
    }

    internal static bool IsDecisionCurrent(string activeSessionId, string responseSessionId,
        int requestDecisionId, int responseDecisionId, int requestStateVersion, int responseStateVersion,
        int currentStateVersion)
    {
        return !string.IsNullOrEmpty(activeSessionId) && activeSessionId == responseSessionId &&
               requestDecisionId == responseDecisionId && requestStateVersion == responseStateVersion &&
               requestStateVersion == currentStateVersion;
    }

    internal static bool CanCommit(bool isStarted, bool isEnded, bool isTourTrial, bool experimentInProgress,
        bool movementInvalid, bool missionComplete, bool inReset, bool hasPriorSegment,
        bool priorSegmentReached, bool responseIsCurrent)
    {
        return isStarted && !isEnded && isTourTrial && experimentInProgress && !movementInvalid &&
               !missionComplete && !inReset && responseIsCurrent &&
               (!hasPriorSegment || priorSegmentReached);
    }

    internal static TourGuidanceCandidateLog[] ToLogRecords(TourGuidanceCandidate[] candidates)
    {
        if (candidates == null)
            return Array.Empty<TourGuidanceCandidateLog>();

        return candidates.Select(candidate => new TourGuidanceCandidateLog
        {
            id = candidate.id,
            nextPoiId = candidate.nextPoiId,
            routeLengthMeters = candidate.routeLengthMeters,
            estimatedTravelSeconds = candidate.estimatedTravelSeconds,
            turnAngleDegrees = candidate.turnAngleDegrees,
            required = candidate.required,
            visitOrder = candidate.visitOrder,
            prediction = candidate.prediction
        }).ToArray();
    }

    internal static string CandidateId(string poiId) => "visit:" + poiId;

    private static bool TryMeasureOrder(TourMap map, string currentPoiId, string[] order, out float length)
    {
        length = 0f;
        if (order == null || order.Length == 0)
            return false;

        string from = currentPoiId;
        foreach (string poiId in order)
        {
            if (!map.TryGetPoi(poiId, out _) || !map.TryGetRoute(from, poiId, out var route))
                return false;
            float segmentLength = map.GetRouteLength(from, route);
            if (!IsFinite(segmentLength) || segmentLength < 0f)
                return false;
            length += segmentLength;
            from = poiId;
        }
        return IsFinite(length);
    }

    private static bool IsExactPermutation(string[] source, string[] value)
    {
        if (source == null || value == null || source.Length != value.Length)
            return false;

        var expected = new HashSet<string>(source, StringComparer.Ordinal);
        if (expected.Count != source.Length)
            return false;
        foreach (string id in value)
        {
            if (!expected.Remove(id))
                return false;
        }
        return expected.Count == 0;
    }

    private static IReadOnlyList<Vector2> GetFirstRoute(TourMap map, string from, string to)
    {
        return map.TryGetRoute(from, to, out var route) ? route : Array.Empty<Vector2>();
    }

    private static bool IsKnownOrigin(TourMap map, string id) =>
        id == TourMap.EntranceId || map.TryGetPoi(id, out _);

    private static bool IsValidState(TourGuidanceState state)
    {
        return state?.virtualPositionMeters != null && IsFinite(state.virtualPositionMeters.x) &&
               IsFinite(state.virtualPositionMeters.z) && IsFinite(state.virtualHeadingDegrees) &&
               state.physicalPositionMeters != null && IsFinite(state.physicalPositionMeters.x) &&
               IsFinite(state.physicalPositionMeters.z) && IsFinite(state.physicalHeadingDegrees) &&
               state.clearanceMeters.HasValue && IsFinite(state.clearanceMeters.Value) && state.clearanceMeters.Value > 0f;
    }

    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
