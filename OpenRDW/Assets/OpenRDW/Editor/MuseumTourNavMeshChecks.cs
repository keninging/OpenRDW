using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;

public static class MuseumTourNavMeshChecks
{
    [MenuItem("Tools/OpenRDW/Run NavMesh Route Checks")]
    public static void Run()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Run the NavMesh route checks in Edit Mode.");

        var root = new GameObject("NavMesh Route Check Fixtures");
        NavMeshData navMeshData = null;
        NavMeshDataInstance navMeshInstance = default;
        try
        {
            var map = CreateMap(root.transform);
            Require(map.RouteSource == TourRouteSource.GeometryRoadNetwork,
                "Geometry route planning must remain the default provider.");
            Require(map.TryLoad(out string geometryError), "The geometry provider failed: " + geometryError);
            Require(map.TryGetRoute(TourMap.EntranceId, "A", out var geometryRoute) &&
                    geometryRoute.SequenceEqual(new[] { new Vector2(0f, 2f) }),
                "The geometry provider must still route through its configured connections.");

            navMeshData = BuildTestNavMesh();
            navMeshInstance = NavMesh.AddNavMeshData(navMeshData);
            Require(navMeshInstance.valid, "The temporary NavMesh fixture could not be activated.");

            SetRouteSource(map, TourRouteSource.NavMesh);
            Require(map.TryLoad(out string navMeshError), "The NavMesh provider failed: " + navMeshError);
            Require(map.TryGetRoute(TourMap.EntranceId, "A", out var navMeshRoute) &&
                    navMeshRoute.Count > 0 &&
                    Vector2.Distance(navMeshRoute[navMeshRoute.Count - 1], new Vector2(0f, 2f)) < 0.05f,
                "The NavMesh provider must return executable XZ waypoints ending at the target.");
            Require(map.TryGetRoute("A", "B", out var poiRoute) && poiRoute.Count > 0,
                "The NavMesh provider must cache routes between reachable POIs.");

            var request = map.CreateRequest("Visit A and B.", 60, 1f);
            Require(request.routes.Any(route => route.from == TourMap.EntranceId && route.to == "A"),
                "The semantic planner request must use cached NavMesh route costs.");

            SetAreaMask(map, 0);
            Require(!map.TryLoad(out _) && !map.TryGetRoute(TourMap.EntranceId, "A", out _),
                "A failed NavMesh reload must clear the previous route cache.");

            SetRouteSource(map, TourRouteSource.GeometryRoadNetwork);
            Require(map.TryLoad(out string fallbackError) &&
                    map.TryGetRoute(TourMap.EntranceId, "A", out _),
                "Switching back to geometry must remain available after a NavMesh failure: " + fallbackError);

            Debug.Log("MUSEUM_TOUR_NAVMESH_CHECKS_PASS geometry, NavMesh waypoints, route costs, cache reset and source switching.");
        }
        finally
        {
            if (navMeshInstance.valid)
                navMeshInstance.Remove();
            if (navMeshData != null)
                UnityEngine.Object.DestroyImmediate(navMeshData);
            UnityEngine.Object.DestroyImmediate(root);
        }
    }

    private static NavMeshData BuildTestNavMesh()
    {
        var settings = NavMesh.GetSettingsByID(0);
        if (settings.agentTypeID != 0)
            throw new InvalidOperationException("The test requires Unity's default NavMesh agent type.");

        var floor = new NavMeshBuildSource
        {
            shape = NavMeshBuildSourceShape.Box,
            size = new Vector3(20f, 0.2f, 20f),
            transform = Matrix4x4.TRS(new Vector3(0f, -0.1f, 0f), Quaternion.identity, Vector3.one),
            area = 0
        };

        var sources = new List<NavMeshBuildSource> { floor };
        return NavMeshBuilder.BuildNavMeshData(settings, sources,
            new Bounds(Vector3.zero, new Vector3(24f, 5f, 24f)), Vector3.zero, Quaternion.identity);
    }

    private static TourMap CreateMap(Transform parent)
    {
        var entrance = CreateAnchor(parent, "START", Vector3.zero);
        var a = CreateAnchor(parent, "A", new Vector3(0f, 0f, 2f));
        var b = CreateAnchor(parent, "B", new Vector3(2f, 0f, 2f));
        var mapObject = new GameObject("Tour Map Fixture");
        mapObject.transform.SetParent(parent, false);

        var map = mapObject.AddComponent<TourMap>();
        var serialized = new SerializedObject(map);
        serialized.FindProperty("entrance").objectReferenceValue = entrance;
        serialized.FindProperty("firstPoiId").stringValue = "A";

        var pois = serialized.FindProperty("exhibits");
        pois.arraySize = 2;
        SetPoi(pois.GetArrayElementAtIndex(0), a, "A", true);
        SetPoi(pois.GetArrayElementAtIndex(1), b, "B", true);

        var connections = serialized.FindProperty("connections");
        connections.arraySize = 2;
        SetConnection(connections.GetArrayElementAtIndex(0), "START", "A");
        SetConnection(connections.GetArrayElementAtIndex(1), "A", "B");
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
        property.FindPropertyRelative("tags").arraySize = 0;
        property.FindPropertyRelative("anchor").objectReferenceValue = anchor;
        property.FindPropertyRelative("required").boolValue = required;
        property.FindPropertyRelative("deferred").boolValue = false;
    }

    private static void SetConnection(SerializedProperty property, string from, string to)
    {
        property.FindPropertyRelative("from").stringValue = from;
        property.FindPropertyRelative("to").stringValue = to;
        property.FindPropertyRelative("corners").arraySize = 0;
        property.FindPropertyRelative("bidirectional").boolValue = true;
    }

    private static void SetRouteSource(TourMap map, TourRouteSource source)
    {
        var serialized = new SerializedObject(map);
        serialized.FindProperty("routeSource").enumValueIndex = (int)source;
        serialized.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void SetAreaMask(TourMap map, int areaMask)
    {
        var serialized = new SerializedObject(map);
        serialized.FindProperty("navMeshAreaMask").intValue = areaMask;
        serialized.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
