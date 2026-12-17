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
    [MenuItem("Tools/OpenRDW/Check Full Museum POI Selection")]
    public static void CheckFullMuseum()
    {
        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        Require(!EditorApplication.isPlayingOrWillChangePlaymode &&
            scene.path == "Assets/OpenRDW/Scenes/MuseumTour.unity", "Open MuseumTour in Edit Mode.");
        var map = UnityEngine.Object.FindObjectOfType<TourMap>();
        Require(map != null, "TourMap is missing.");
        Require(map.TryLoad(out string error), error);
        var task = map.CreateRequest("我想看山水图", 180, 1.4f);
        Require(task.pois.Length == 24 && task.requiredPoiIds.Length == 0 && task.firstPoiId == "",
            "Expected the open museum task with all 24 POIs.");
        var wire = HttpTourPlanner.SerializePlanRequest(task);
        var matrix = JObject.Parse(wire)["travelSeconds"];
        var indices = task.pois.Select((poi, index) => (poi.id, index)).ToDictionary(x => x.id, x => x.index);
        foreach (var edge in task.routes)
        {
            int row = edge.from == TourMap.EntranceId ? 0 : indices[edge.from] + 1;
            Require((float)matrix[row][indices[edge.to]] == edge.estimatedSeconds, "Graph duration differs.");
        }
        int bytes = System.Text.Encoding.UTF8.GetByteCount(wire);
        Require(bytes < 32 * 1024, "The full museum fixture no longer fits the original transport budget.");
        var ids = task.pois.Take(5).Select(p => p.id).ToList();
        var orders = OursRouteEvaluator.Build(map, TourMap.EntranceId, ids, null, 24, out var search);
        Require(search.truncated && orders.Count == 24 && orders.Select(r => r.Order[0]).Distinct().Count() == 5 &&
            orders.Select(r => string.Join(",", r.Order)).Distinct().Count() == 24 &&
            orders.All(r => new HashSet<string>(r.Order).SetEquals(ids)), "Candidate truncation lost next-stop coverage.");
        var pinned = OursRouteEvaluator.Build(map, TourMap.EntranceId, ids, ids[1], 24, out search);
        Require(!search.truncated && pinned.Count == 24 && pinned.All(r => r.Order[0] == ids[1]),
            "A fixed first stop must constrain every order.");
        Debug.Log($"FULL_MUSEUM_POI_PASS pois={task.pois.Length} routes={task.routes.Length} bytes={bytes} nextStops=5");
    }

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
            CheckGoalTour(map);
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
            var goal = frozen.CreateRequest();
            goal.task.timeLimitEnabled = false;
            goal.task.remainingTimeSeconds = goal.task.timeBudgetSeconds = 0;
            goal.candidates[0].prediction.estimatedSeconds = 300;
            Require(TourKeyboardGuidance.TryResolveResponse(goal, response, 5, map, 1f, out _, out error), error);
            goal.state.inReset = true;
            Require(!TourKeyboardGuidance.TryResolveResponse(goal, response, 5, map, 1f, out _, out _),
                "An active Reset cannot accept a goal decision.");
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

    private static void CheckGoalTour(TourMap map)
    {
        var task = map.CreateRequest("A B C", 0, 1f);
        task.timeLimitEnabled = false;
        var ids = new List<string> { "A", "B", "C" };
        var plan = new TourPlan { theme = "ABC", selectedOptionalPoiIds = new[] { "C" },
            visitOrder = new[] { "C", "B", "A" } };
        Require(TourPlanning.TryValidate(map, task, plan, 1, out var error), error);
        var wire = JObject.Parse(HttpTourPlanner.SerializePlanRequest(task));
        Require(!(bool)wire["timeLimitEnabled"] && (int)wire["timeBudgetSeconds"] == 0, "Goal protocol differs.");
        var pinned = OursRouteEvaluator.Build(map, "START", ids, task.firstPoiId, 24, out _);
        Require(pinned.Count > 0 && pinned.All(r => r.Order[0] == "A"), "Pinned goal branch lost.");
        task.firstPoiId = "";
        var routes = OursRouteEvaluator.Build(map, "START", ids, null, 24, out var search);
        Require(routes.Count == 6 && !search.truncated, "Expected a complete three-goal fixture.");
        foreach (string first in ids)
        {
            var scored = new OursRouteEvaluation();
            foreach (var route in routes)
                scored.Options.Add(new OursRouteOption { Candidate = new RDWRouteOptimizer.Candidate
                    { Route = route, Cost = route.Order[0] == first ? 0 : 1 } });
            Require(scored.SelectLocal().Candidate.Route.Order[0] == first, "First stop bound to semantic order.");
        }
        var afterB = OursRouteEvaluator.Build(map, "B", new List<string> { "A", "C" }, null, 24, out _);
        Require(afterB.Count == 2 && afterB.All(route => !route.Order.Contains("B")) &&
            afterB.Any(route => route.Order[0] == "C"), "Unable to change the suffix after B.");
        var expired = OursRouteEvaluator.Evaluate(null, routes, search, null, 0, 0, 0, 0.8, 0,
            default, false, TourExperimentMode.Fixed);
        Require(expired.ResourceExhausted && expired.Options.Count == 0 && expired.RejectedByBudget == 0,
            "A deadline must not masquerade as a budget or connectivity failure.");
        var shortest = OursRouteEvaluator.Evaluate(null, routes, search, null, 0, 0, 0, 0.8, long.MaxValue,
            default, false, TourExperimentMode.Fixed).SelectLocal();
        Require(shortest.Candidate.Route.Length == routes.Min(r => r.Length), "Fixed did not select minimum distance.");
        var update = new TourReplanRequest { task = task, currentPoiId = "B", visitedPoiIds = new[] { "B" },
            remainingRequiredPoiIds = new[] { "A" }, currentVisitOrder = new[] { "A", "C" } };
        plan.selectedOptionalPoiIds = Array.Empty<string>();
        plan.visitOrder = new[] { "A" };
        Require(!TourReplanning.TryValidate(map, update, plan, 1, out _), "Replan dropped selected C.");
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
