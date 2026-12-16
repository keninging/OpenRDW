using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

public static class MuseumTourOursChecks
{
    [MenuItem("Tools/OpenRDW/Check Ours Dual Output")]
    public static void Run()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Use Edit Mode.");
        var root = new GameObject("Ours contract fixtures");
        try
        {
            var map = MuseumTourGuidanceChecks.CreateMap(root.transform);
            Require(map.TryLoad(out var error), error);
            var task = map.CreateRequest("继续参观科技展品", 120, 1f);
            var state = new TourGuidanceState
            {
                physicalPositionMeters = new TourGuidancePosition(),
                virtualPositionMeters = new TourGuidancePosition { x = 0, z = 2 },
                clearanceMeters = 1
            };
            var risk = new TourRouteRisk { motionModel = RDWMotionModelIds.HmdWaypoint,
                expectedResets = 1, resetProbability = 0.5, cvar = 2, minimumClearanceMeters = 0.3f, estimatedSeconds = 20 };
            var candidate = new TourGuidanceCandidate
            {
                id = "route:0", nextPoiId = "B", name = "B", description = "Fixture POI B",
                reachable = true, required = true, visitOrder = new[] { "B", "C" },
                routeLengthMeters = 2, estimatedTravelSeconds = 2, prediction = risk,
                evaluation = new OursPhysicalEvaluation { nextSegment = risk, remainingTour = risk,
                    legacyResetCounts = new[] { 1, 1, 2 }, remainingRouteLengthMeters = 5 }
            };
            var request = new TourGuidanceRequest
            {
                schemaVersion = TourGuidanceSchema.OursVersion, sessionId = "ours-check", decisionId = 2, stateVersion = 5,
                reason = "poi_reached", state = state,
                runtime = new TourRuntimeSnapshot(state, RDWMotionModel.HmdWaypoint, null, 0, 12, 1, 5),
                candidates = new[] { candidate },
                task = new TourGuidanceTask
                {
                    currentPoiId = "A", intent = task.intent, theme = "Science", requiredPoiIds = new[] { "A", "B" },
                    visitedPoiIds = new[] { "A" }, remainingPoiIds = new[] { "B", "C" },
                    allowedTransitions = task.routes.Select(route => new TourGuidanceTransition { from = route.from, to = route.to }).ToArray(),
                    timeBudgetSeconds = 120, remainingTimeSeconds = 119
                },
                context = new OursSemanticContext
                {
                    planVersion = 1, originalIntent = task.intent, pois = task.pois,
                    plan = new TourPlan { theme = "Science", selectedOptionalPoiIds = new[] { "C" }, visitOrder = new[] { "A", "B", "C" } },
                    guidanceHistory = Array.Empty<OursGuidanceHistory>(), feedback = new OursFeedback(),
                    candidateSearch = new OursCandidateSearch { limit = 24, generated = 1 },
                    predictionSettings = new OursPredictionSettings
                    {
                        motionModel = RDWMotionModelIds.HmdWaypoint, nominalSpeedMetersPerSecond = 1.2f,
                        nominalTurnDegreesPerSecond = 90, sampleCount = 20, randomSeed = 20,
                        minimumSpeedMultiplier = 0.9f, maximumSpeedMultiplier = 1.1f, tailQuantile = 0.8
                    }
                }
            };
            map.TryGetRoute("A", "B", out var points);
            var segments = new Dictionary<string, Vector2[]> { [candidate.id] = points.ToArray() };
            var frozen = new OursDecisionContext(request, segments);
            var response = new TourGuidanceResponse
            {
                schemaVersion = request.schemaVersion, sessionId = request.sessionId, decisionId = 2, stateVersion = 5,
                selectedCandidateId = candidate.id, nextPoiId = "B", semanticGuidance = "接下来参观 B 展区。", modelSource = "fixture"
            };
            string json = JsonConvert.SerializeObject(response);
            Require(HttpTourPlanner.ParseGuidance(json, request.schemaVersion) != null, "v3 response must parse.");
            Require(TourKeyboardGuidance.TryResolveResponse(request, response, 5, map, 1f, out _, out error), error);
            response.nextPoiId = "C";
            Require(!TourKeyboardGuidance.TryResolveResponse(request, response, 5, map, 1f, out _, out _), "Mismatched next POI accepted.");
            response.nextPoiId = "B";
            Require(!TourKeyboardGuidance.TryResolveResponse(request, response, 6, map, 1f, out _, out _), "Stale state accepted.");
            foreach (string text in new[] { "", " ", new string('文', 1001), "bad\0text" })
            {
                response.semanticGuidance = text;
                Require(HttpTourPlanner.ParseGuidance(JsonConvert.SerializeObject(response), request.schemaVersion) == null,
                    "Invalid guidance text accepted.");
            }
            response.semanticGuidance = string.Concat(Enumerable.Repeat("🛰", 1000));
            Require(HttpTourPlanner.ParseGuidance(JsonConvert.SerializeObject(response), request.schemaVersion) != null,
                "Unicode code points must have the same length semantics on both ends.");
            Require(HttpTourPlanner.ParseGuidance(json.TrimEnd('}') + ",}", request.schemaVersion) == null,
                "Trailing comma accepted.");
            Require(HttpTourPlanner.ParseGuidance(json.TrimEnd('}') + ",\"nextPoiId\":\"C\"}", request.schemaVersion) == null,
                "Duplicate key accepted.");
            request.state.physicalPositionMeters.x = 50;
            request.task.remainingTimeSeconds = 0;
            request.context.plan.visitOrder[0] = "CHANGED";
            request.candidates[0].prediction.expectedResets = 99;
            segments[candidate.id][0] = new Vector2(99, 99);
            var copy = frozen.CreateRequest();
            Require(copy.state.physicalPositionMeters.x == 0 && copy.task.remainingTimeSeconds == 119 &&
                copy.context.plan.visitOrder[0] == "A" && copy.candidates[0].prediction.expectedResets == 1 &&
                frozen.NextSegment(candidate.id)[0] != new Vector2(99, 99), "Decision context was mutated through source references.");
            copy.candidates[0].prediction.expectedResets = 70;
            Require(frozen.CreateRequest().candidates[0].prediction.expectedResets == 1, "Request copies share state.");
            string output = Path.Combine(Application.dataPath, "../Library/OursGuidanceContract.json");
            File.WriteAllText(output, frozen.WireJson);
            CheckPhysicalSpeed();
            var coordinator = root.AddComponent<TourCoordinator>();
            var fields = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            typeof(TourCoordinator).GetField("sessionMode", fields).SetValue(coordinator, TourExperimentMode.DualModel);
            typeof(TourCoordinator).GetField("decisionCancellation", fields).SetValue(coordinator, new System.Threading.CancellationTokenSource());
            Require(!coordinator.ShouldPauseForRouteDecision, "Ours manual input must keep the live safety loop running.");
            Debug.Log("OURS_CHECKS_PASS v3 contract, Unicode, route-text pairing, immutable snapshots, physical speed and waiting guard. Wire fixture: " + output);
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }
    }

    private static void CheckPhysicalSpeed()
    {
        var sampler = new TourPhysicalMotionSampler();
        var pose = new TourGuidanceState { physicalPositionMeters = new TourGuidancePosition() };
        sampler.Observe(pose, 1, false);
        pose.physicalPositionMeters.x = 0.1f;
        sampler.Observe(pose, 1.1, false);
        Require(Mathf.Abs(sampler.Speed - 1) < 0.001f, "Physical speed must use actual elapsed time.");
        pose.resetEventVersion++;
        sampler.Observe(pose, 1.2, false);
        Require(sampler.Speed == 0, "Reset must rebase physical velocity.");
        pose.physicalPositionMeters.x = 5;
        sampler.Observe(pose, 1.3, false);
        Require(sampler.Speed == 0, "Tracking jumps must not create a measured walking speed.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
