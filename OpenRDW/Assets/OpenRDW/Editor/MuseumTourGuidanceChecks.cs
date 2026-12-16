using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class MuseumTourGuidanceChecks
{
    [MenuItem("Tools/OpenRDW/Run Keyboard Guidance Checks")]
    public static void Run()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Run the Keyboard Guidance checks in Edit Mode.");

        var root = new GameObject("Keyboard Guidance Check Fixtures");
        try
        {
            CheckCoordinateFrames(root.transform);
            CheckAffordanceBounds();
            CheckCandidateAndResponseValidation(root.transform);
            CheckRoadNetwork(root.transform);
            CheckExecutionGuardsAndResetOrdering();
            Debug.Log("KEYBOARD_GUIDANCE_CHECKS_PASS coordinates, clearance, candidates, versions, commit guards and reset ordering.");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(root);
        }
    }

    private static void CheckCoordinateFrames(Transform parent)
    {
        var trackingSpace = new GameObject("Tracking Space Fixture").transform;
        trackingSpace.SetParent(parent, false);
        trackingSpace.position = new Vector3(10f, 0f, -5f);
        trackingSpace.rotation = Quaternion.Euler(0f, 90f, 0f);
        Vector3 worldPosition = trackingSpace.TransformPoint(new Vector3(2f, 0f, 3f));
        Vector2 physical = KeyboardTourStateMonitor.ToTrackingSpacePosition(trackingSpace, worldPosition);
        Require(Vector2.Distance(physical, new Vector2(2f, 3f)) < 0.001f,
            "Virtual world positions must convert to tracking-space XZ coordinates.");
        Require(Mathf.Abs(KeyboardTourStateMonitor.HeadingDegrees(Vector2.up)) < 0.001f &&
                Mathf.Abs(KeyboardTourStateMonitor.HeadingDegrees(Vector2.right) - 90f) < 0.001f &&
                Mathf.Abs(KeyboardTourStateMonitor.HeadingDegrees(Vector2.left) + 90f) < 0.001f,
            "Heading values must use Unity XZ degrees, positive toward +X from +Z.");
    }

    private static void CheckAffordanceBounds()
    {
        var boundary = new List<Vector2>
        {
            new Vector2(-1f, -1f), new Vector2(1f, -1f),
            new Vector2(1f, 1f), new Vector2(-1f, 1f)
        };
        var obstacles = new List<List<Vector2>>
        {
            new List<Vector2>
            {
                new Vector2(0.5f, -0.5f), new Vector2(0.75f, -0.5f),
                new Vector2(0.75f, 0.5f), new Vector2(0.5f, 0.5f)
            }
        };
        Require(KeyboardTourStateMonitor.TryMeasureCurrentClearance(Vector2.zero, boundary, obstacles,
                out float insideClearance) && Mathf.Abs(insideClearance - 0.5f) < 0.001f,
            "Clearance must include the nearest obstacle boundary.");
        Require(KeyboardTourStateMonitor.TryMeasureCurrentClearance(new Vector2(1f, 0f), boundary,
                new List<List<Vector2>>(), out float edgeClearance) && Mathf.Abs(edgeClearance) < 0.001f,
            "A point on the physical boundary must report zero clearance.");
        Require(KeyboardTourStateMonitor.TryMeasureCurrentClearance(new Vector2(1.1f, 0f), boundary,
                new List<List<Vector2>>(), out float outsideClearance) && outsideClearance < 0f,
            "A point outside the physical boundary must report negative clearance.");
        Require(!KeyboardTourStateMonitor.TryMeasureCurrentClearance(Vector2.zero, null, obstacles, out _),
            "Missing geometry must be represented as unavailable.");
        Require(KeyboardTourStateMonitor.TryMeasureStepClearance(Vector2.zero, new Vector2(0.9f, 0f),
                boundary, obstacles, out float sweptClearance) && sweptClearance <= 0f,
            "A translation crossing an obstacle must be blocked even when its endpoints are free.");
        Require(KeyboardTourStateMonitor.TryMeasureStepClearance(Vector2.zero, new Vector2(1.1f, 0f),
                boundary, obstacles, out float unsafeClearance) && unsafeClearance <= 0f,
            "A sideways translation outside tracking space must be blocked.");
        Require(Mathf.Abs(KeyboardTourStateMonitor.CalculateSpeed(Vector2.zero, new Vector2(0.3f, 0.4f), 0.25f) - 2f) < 0.001f &&
                KeyboardTourStateMonitor.CalculateSpeed(Vector2.zero, Vector2.one, 0f) == 0f,
            "Speed must be measured in meters per second from a finite physical movement step.");
    }

    private static void CheckCandidateAndResponseValidation(Transform parent)
    {
        TourMap map = CreateMap(parent);
        Require(map.TryLoad(out string mapError), "The route fixture failed to load: " + mapError);
        var state = new TourGuidanceState
        {
            virtualPositionMeters = new TourGuidancePosition { x = 0f, z = 2f },
            virtualHeadingDegrees = 0f,
            physicalPositionMeters = new TourGuidancePosition { x = 0f, z = 0f },
            physicalHeadingDegrees = 0f,
            clearanceMeters = 1f
        };
        var remaining = new List<string> { "B", "C" };
        Require(TourKeyboardGuidance.TryBuildCandidates(map, "A", remaining, null, 1f, 60f,
                24, state, out var candidates, out string candidateError),
            "Expected legal guidance candidates: " + candidateError);
        Require(candidates.Length == 2, "Both connected next POIs must be available as guidance candidates.");

        var request = new TourGuidanceRequest
        {
            sessionId = "session-check",
            decisionId = 1,
            stateVersion = 7,
            task = new TourGuidanceTask
            {
                currentPoiId = "A",
                intent = "Visit required displays.",
                theme = "Test",
                requiredPoiIds = new[] { "A", "B" },
                visitedPoiIds = new[] { "A" },
                remainingPoiIds = remaining.ToArray(),
                allowedTransitions = new[]
                {
                    new TourGuidanceTransition { from = "A", to = "B" },
                    new TourGuidanceTransition { from = "A", to = "C" },
                    new TourGuidanceTransition { from = "B", to = "A" },
                    new TourGuidanceTransition { from = "B", to = "C" },
                    new TourGuidanceTransition { from = "C", to = "A" },
                    new TourGuidanceTransition { from = "C", to = "B" }
                },
                remainingTimeSeconds = 60f
            },
            state = state,
            candidates = candidates
        };
        TourGuidanceCandidate selected = candidates.Single(candidate => candidate.nextPoiId == "C");
        var response = new TourGuidanceResponse
        {
            schemaVersion = TourGuidanceSchema.Version,
            sessionId = request.sessionId,
            decisionId = request.decisionId,
            stateVersion = request.stateVersion,
            selectedCandidateId = selected.id,
            modelSource = "mock"
        };
        Require(TourKeyboardGuidance.TryResolveResponse(request, response, request.stateVersion, map,
                1f, out var resolved, out string validationError) && resolved == selected,
            "A correlated response selecting a legal route must be accepted: " + validationError);

        response.stateVersion--;
        Require(!TourKeyboardGuidance.TryResolveResponse(request, response, request.stateVersion, map,
                1f, out _, out _), "A stale state-version response must be rejected.");
        response.stateVersion = request.stateVersion;
        response.selectedCandidateId = "visit:UNKNOWN";
        Require(!TourKeyboardGuidance.TryResolveResponse(request, response, request.stateVersion, map,
                1f, out _, out _), "A candidate outside the Unity-provided set must be rejected.");

        selected.visitOrder = new[] { "C" };
        Require(!TourKeyboardGuidance.TryValidateCandidateOrder(map, request, selected, 1f, out _),
            "A route omitting the remaining required POI must be rejected.");

        Require(!TourKeyboardGuidance.TryBuildCandidates(map, "A", remaining, null, 1f, 0f,
                24, state, out _, out _), "Routes beyond the remaining time budget must be excluded.");

        string validJson = "{\"schemaVersion\":\"keyboard-guidance.v1\",\"sessionId\":\"session-check\"," +
                    "\"decisionId\":1,\"stateVersion\":7,\"selectedCandidateId\":\"visit:C\",\"modelSource\":\"mock\"}";
        Require(HttpTourPlanner.ParseGuidance(validJson) != null,
            "The versioned guidance response parser must accept its declared schema.");
        Require(HttpTourPlanner.ParseGuidance(validJson.Replace("\"stateVersion\":7", "\"stateVersion\":7," +
                "\"stateVersion\":8")) == null,
            "Duplicate response properties must be rejected.");

        request.schemaVersion = TourGuidanceSchema.DualModelVersion;
        request.runtime = new TourRuntimeSnapshot(state, RDWMotionModel.HmdWaypoint, null, 0, 12, 0.5f, 7);
        selected.visitOrder = new[] { "C", "B" };
        selected.id = "route:0";
        selected.prediction = new TourRouteRisk
        {
            motionModel = RDWMotionModelIds.HmdWaypoint, expectedResets = 1.2, resetProbability = 0.8,
            cvar = 2, minimumClearanceMeters = 0.1f, estimatedSeconds = 50f
        };
        var wire = Newtonsoft.Json.Linq.JObject.Parse(HttpTourPlanner.SerializeGuidance(request));
        Require((string)wire["state"]["motionModel"] == RDWMotionModelIds.HmdWaypoint &&
            wire["semanticPlan"] != null && wire["task"] == null &&
            (double)wire["candidates"][1]["prediction"]["expectedResets"] == 1.2,
            "The v2 wire request must contain the semantic plan and scenario risk.");
        response.schemaVersion = request.schemaVersion;
        response.selectedCandidateId = selected.id;
        Require(TourKeyboardGuidance.TryResolveResponse(request, response, request.stateVersion, map,
            1f, out resolved, out _) && resolved == selected, "The predicted HMD candidate should resolve.");
        request.task.remainingTimeSeconds = 49f;
        Require(!TourKeyboardGuidance.TryResolveResponse(request, response, request.stateVersion, map,
            1f, out _, out _), "A model choice that no longer fits the forecast budget must be rejected.");
    }

    private static void CheckExecutionGuardsAndResetOrdering()
    {
        Require(TourKeyboardGuidance.CanCommit(true, false, true, true, false, false,
                false, false, true, true), "A current route at a reached legal decision point may commit.");
        Require(!TourKeyboardGuidance.CanCommit(true, false, true, true, false, false,
                true, false, true, true), "A route must not commit during Reset.");
        Require(!TourKeyboardGuidance.CanCommit(true, false, true, true, false, false,
                false, false, true, false), "A route must not commit after its response version expires.");
        Require(!TourKeyboardGuidance.CanCommit(true, false, true, true, false, false,
                false, true, false, true), "A new route must wait until the prior segment reaches its POI.");

        var events = new TourEventSequence();
        int resetStarted = events.Next();
        int resetEnded = events.Next();
        int nextWaypoint = events.Next();
        Require(resetStarted < resetEnded && resetEnded < nextWaypoint &&
                resetStarted != resetEnded && resetEnded != nextWaypoint,
            "Reset start, Reset end and following waypoint events must retain their runtime order.");
    }

    private static void CheckRoadNetwork(Transform parent)
    {
        TourMap map = CreateMap(parent);
        var data = new SerializedObject(map);
        var junction = CreateAnchor(parent, "Junction", new Vector3(0, 0, 1));
        var corner = CreateAnchor(parent, "Corner", new Vector3(-1, 0, 1.5f));
        var roads = data.FindProperty("roadNodes");
        roads.arraySize = 1;
        var road = roads.GetArrayElementAtIndex(0);
        road.FindPropertyRelative("id").stringValue = "Junction";
        road.FindPropertyRelative("anchor").objectReferenceValue = junction;
        var links = data.FindProperty("connections");
        SetConnection(links.GetArrayElementAtIndex(0), "START", "Junction", false);
        var gallery = links.GetArrayElementAtIndex(1);
        SetConnection(gallery, "Junction", "A", true);
        var corners = gallery.FindPropertyRelative("corners");
        corners.arraySize = 1;
        corners.GetArrayElementAtIndex(0).objectReferenceValue = corner;
        SetConnection(links.GetArrayElementAtIndex(2), "Junction", "B", false);
        SetConnection(links.GetArrayElementAtIndex(3), "B", "C", true);
        data.ApplyModifiedPropertiesWithoutUndo();

        Require(map.TryLoad(out string error), "Shared road fixture failed: " + error);
        Require(map.TryGetRoute("START", "A", out var approach) && approach.SequenceEqual(
            new[] { new Vector2(0, 1), new Vector2(-1, 1.5f), new Vector2(0, 2) }),
            "The entrance route must follow the graph through its junction and corner.");
        Require(map.TryGetRoute("A", "B", out var outbound) && outbound.SequenceEqual(
            new[] { new Vector2(-1, 1.5f), new Vector2(0, 1), new Vector2(2, 2) }),
            "A reversed connection must visit its corner before its original source.");
        Require(!map.TryGetRoute("B", "A", out _), "A one-way connection must remain directional.");

        var request = map.CreateRequest("Visit A and B.", 30, 1);
        var fixedPlan = TourPlanning.CreateDeterministicFallback(map, request, 1);
        Require(fixedPlan != null && fixedPlan.visitOrder.SequenceEqual(new[] { "A", "B" }) &&
            TourPlanning.TryValidate(map, request, fixedPlan, 1, out _), "The fixed first exhibit must still work.");
        Require(request.routes.Any(route => route.from == "START" && route.to == "C"),
            "The request must include indirect entrance reachability.");

        corner.position = junction.position;
        Require(!map.TryLoad(out error) && error.Contains("Junction") && error.Contains("zero-length"),
            "A zero-length leg must identify its connection.");
        corner.position = new Vector3(-1, 0, 1.5f);
        SetConnection(links.GetArrayElementAtIndex(2), "B", "Junction", false);
        data.ApplyModifiedPropertiesWithoutUndo();
        Require(!map.TryLoad(out error) && error.Contains("START") && error.Contains("'B'") &&
            !map.TryGetRoute("START", "A", out _), "A disconnected node must invalidate the previous cache.");
    }

    internal static TourMap CreateMap(Transform parent)
    {
        Transform entrance = CreateAnchor(parent, "START", Vector3.zero);
        Transform a = CreateAnchor(parent, "A", new Vector3(0f, 0f, 2f));
        Transform b = CreateAnchor(parent, "B", new Vector3(2f, 0f, 2f));
        Transform c = CreateAnchor(parent, "C", new Vector3(0f, 0f, 4f));
        var mapObject = new GameObject("Tour Map Fixture");
        mapObject.transform.SetParent(parent, false);
        TourMap map = mapObject.AddComponent<TourMap>();
        var serialized = new SerializedObject(map);
        serialized.FindProperty("entrance").objectReferenceValue = entrance;
        serialized.FindProperty("firstPoiId").stringValue = "A";
        var pois = serialized.FindProperty("exhibits");
        pois.arraySize = 3;
        SetPoi(pois.GetArrayElementAtIndex(0), a, "A", true);
        SetPoi(pois.GetArrayElementAtIndex(1), b, "B", true);
        SetPoi(pois.GetArrayElementAtIndex(2), c, "C", false);
        var connections = serialized.FindProperty("connections");
        connections.arraySize = 4;
        SetConnection(connections.GetArrayElementAtIndex(0), "START", "A", false);
        SetConnection(connections.GetArrayElementAtIndex(1), "A", "B", true);
        SetConnection(connections.GetArrayElementAtIndex(2), "A", "C", true);
        SetConnection(connections.GetArrayElementAtIndex(3), "B", "C", true);
        serialized.ApplyModifiedPropertiesWithoutUndo();
        return map;
    }

    private static Transform CreateAnchor(Transform parent, string name, Vector3 position)
    {
        var anchor = new GameObject(name).transform;
        anchor.SetParent(parent, false);
        anchor.localPosition = position;
        return anchor;
    }

    private static void SetPoi(SerializedProperty property, Transform anchor, string id, bool required)
    {
        property.FindPropertyRelative("id").stringValue = id;
        property.FindPropertyRelative("displayName").stringValue = id;
        property.FindPropertyRelative("description").stringValue = "Fixture POI " + id;
        property.FindPropertyRelative("anchor").objectReferenceValue = anchor;
        property.FindPropertyRelative("required").boolValue = required;
        property.FindPropertyRelative("tags").arraySize = 0;
    }

    private static void SetConnection(SerializedProperty property, string from, string to, bool bidirectional)
    {
        property.FindPropertyRelative("from").stringValue = from;
        property.FindPropertyRelative("to").stringValue = to;
        property.FindPropertyRelative("bidirectional").boolValue = bidirectional;
        property.FindPropertyRelative("corners").arraySize = 0;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
