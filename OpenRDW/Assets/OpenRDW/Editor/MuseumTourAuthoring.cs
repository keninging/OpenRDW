using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class MuseumTourAuthoring
{
    private const string Source = "Assets/OpenRDW/Scenes/OpenRDW Scene.unity";
    private const string Target = "Assets/OpenRDW/Scenes/MuseumTour.unity";

    [MenuItem("Tools/OpenRDW/Author Museum Tour")]
    public static void Create()
    {
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(Target) != null)
            throw new InvalidOperationException(Target + " already exists. Open it and edit its existing content in place.");
        if (!AssetDatabase.CopyAsset(Source, Target))
            throw new InvalidOperationException("Could not create " + Target);

        var previous = SceneManager.GetActiveScene();
        var scene = EditorSceneManager.OpenScene(Target, OpenSceneMode.Additive);
        SceneManager.SetActiveScene(scene);
        try
        {
            var root = scene.GetRootGameObjects().Single(item => item.name == "OpenRDW");
            var world = root.transform.Find("Virtual World");
            world.Find("Maze").gameObject.SetActive(false);
            var exhibits = Child(world, "Exhibits", Vector3.zero);
            var navigation = Child(world, "Tour Anchors", Vector3.zero);
            Block(world, "Museum Floor", new Vector3(0, -0.13f, 8), new Vector3(24, 0.24f, 20), PrimitiveType.Cube, "VE_Floor");
            var entrance = Child(navigation, "START", new Vector3(-0.5f, 0, -0.5f));
            var corner = Child(navigation, "Robot–Space Corner", new Vector3(0, 0, 9));
            var ai = Exhibit(exhibits, navigation, "AI_01", "Artificial Intelligence", new Vector3(0, 0, 6), new Vector3(0, 0, 1.55f), PrimitiveType.Sphere, "waypoint");
            var robot = Exhibit(exhibits, navigation, "ROBOT_01", "Robotics", new Vector3(-8, 0, 10), new Vector3(-1.55f, 0, 0), PrimitiveType.Capsule, "white");
            var space = Exhibit(exhibits, navigation, "SPACE_01", "Space Exploration", new Vector3(8, 0, 10), new Vector3(1.55f, 0, 0), PrimitiveType.Sphere, "NgArrow");
            var history = Exhibit(exhibits, navigation, "HISTORY_01", "Computing History", new Vector3(0, 0, 15), new Vector3(0, 0, 1.55f), PrimitiveType.Cube, "Brown");

            var system = Child(root.transform, "TourSystem", Vector3.zero).gameObject;
            var map = system.AddComponent<TourMap>();
            var mapData = new SerializedObject(map);
            mapData.FindProperty("entrance").objectReferenceValue = entrance;
            var pois = mapData.FindProperty("exhibits");
            pois.arraySize = 4;
            SetPoi(pois.GetArrayElementAtIndex(0), ai, "Artificial Intelligence", "Learning systems and how they make predictions.", true, "AI", "machine learning");
            SetPoi(pois.GetArrayElementAtIndex(1), robot, "Robotics", "Sensors, actuators and autonomous robots.", true, "robotics", "automation");
            SetPoi(pois.GetArrayElementAtIndex(2), space, "Space Exploration", "Space missions, spacecraft and exploration.", true, "space", "exploration");
            SetPoi(pois.GetArrayElementAtIndex(3), history, "Computing History", "Milestones in computing that connect early machinery and modern AI.", false, "history", "computing");
            var connections = mapData.FindProperty("connections");
            connections.arraySize = 7;
            SetConnection(connections.GetArrayElementAtIndex(0), entrance, ai, false);
            SetConnection(connections.GetArrayElementAtIndex(1), ai, robot, true);
            SetConnection(connections.GetArrayElementAtIndex(2), ai, space, true);
            SetConnection(connections.GetArrayElementAtIndex(3), ai, history, true);
            SetConnection(connections.GetArrayElementAtIndex(4), robot, space, true, corner);
            SetConnection(connections.GetArrayElementAtIndex(5), robot, history, true);
            SetConnection(connections.GetArrayElementAtIndex(6), space, history, true);
            mapData.ApplyModifiedPropertiesWithoutUndo();

            var config = root.GetComponent<GlobalConfiguration>();
            var coordinator = system.AddComponent<TourCoordinator>();
            var coordinatorData = new SerializedObject(coordinator);
            coordinatorData.FindProperty("map").objectReferenceValue = map;
            coordinatorData.FindProperty("configuration").objectReferenceValue = config;
            coordinatorData.FindProperty("experimentMode").enumValueIndex = (int)TourExperimentMode.KeyboardGuidance;
            coordinatorData.FindProperty("useHttpPlanner").boolValue = true;
            coordinatorData.ApplyModifiedPropertiesWithoutUndo();
            var configData = new SerializedObject(config);
            configData.FindProperty("tourCoordinator").objectReferenceValue = coordinator;
            configData.ApplyModifiedPropertiesWithoutUndo();

            config.movementController = GlobalConfiguration.MovementController.Keyboard;
            config.trackingSpaceChoice = GlobalConfiguration.TrackingSpaceChoice.Square;
            config.squareWidth = 5;
            config.obstacleType = 0;
            config.avatarNum = 1;
            config.targetFPS = 60;
            config.useSimulationTime = false;
            config.loadFromTxt = false;
            config.runInBackstage = false;
            config.networkingMode = false;
            config.passiveHaptics = false;
            config.firstWayPointIsStartPoint = false;
            config.alignToInitialForward = false;
            config.trialsForRepeating = 1;
            config.exportImage = false;
            var redirection = root.transform.Find("Redirected Avatar").GetComponent<RedirectionManager>();
            redirection.redirectorChoice = RedirectionManager.RedirectorChoice.ThomasAPF;
            redirection.resetterChoice = RedirectionManager.ResetterChoice.TwoOneTurn;
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene))
                throw new InvalidOperationException("Could not save " + Target);
            Debug.Log("Museum tour scene saved.");
        }
        finally
        {
            SceneManager.SetActiveScene(previous);
            EditorSceneManager.CloseScene(scene, true);
        }
    }

    [MenuItem("Tools/OpenRDW/Set Museum Tour as Play Mode Start Scene")]
    public static void SetStartScene()
    {
        EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(Target);
        Debug.Log("Set museum tour as the Play Mode start scene.");
    }

    [MenuItem("Tools/OpenRDW/Clear Museum Tour Test Scene")]
    public static void ClearStartScene()
    {
        EditorSceneManager.playModeStartScene = null;
    }

    private static Transform Child(Transform parent, string name, Vector3 position)
    {
        var item = new GameObject(name).transform;
        item.SetParent(parent, false);
        item.localPosition = position;
        return item;
    }

    private static void Block(Transform parent, string name, Vector3 position, Vector3 scale, PrimitiveType type, string material)
    {
        var item = GameObject.CreatePrimitive(type);
        item.name = name;
        item.transform.SetParent(parent, false);
        item.transform.localPosition = position;
        item.transform.localScale = scale;
        item.GetComponent<Renderer>().sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/OpenRDW/Materials/" + material + ".mat");
    }

    private static Transform Exhibit(Transform exhibits, Transform navigation, string id, string displayName, Vector3 position,
        Vector3 displayOffset, PrimitiveType type, string material)
    {
        var stand = Child(exhibits, displayName, position + displayOffset);
        Block(stand, "Pedestal", Vector3.up * 0.45f, new Vector3(1, 0.9f, 1), PrimitiveType.Cube, "white");
        Block(stand, "Model", Vector3.up * 1.24f, Vector3.one * 0.65f, type, material);
        var label = Child(stand, "Label", Vector3.up * 1.85f);
        label.rotation = Quaternion.LookRotation(displayOffset.normalized, Vector3.up);
        var caption = label.gameObject.AddComponent<TextMesh>();
        caption.text = displayName;
        caption.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        caption.GetComponent<MeshRenderer>().sharedMaterial = caption.font.material;
        caption.alignment = TextAlignment.Center;
        caption.anchor = TextAnchor.MiddleCenter;
        caption.fontSize = 70;
        caption.characterSize = 0.07f;
        caption.color = Color.white;
        return Child(navigation, id, position);
    }

    private static void SetPoi(SerializedProperty property, Transform anchor, string name, string description, bool required,
        params string[] tags)
    {
        property.FindPropertyRelative("id").stringValue = anchor.name;
        property.FindPropertyRelative("displayName").stringValue = name;
        property.FindPropertyRelative("description").stringValue = description;
        property.FindPropertyRelative("anchor").objectReferenceValue = anchor;
        property.FindPropertyRelative("required").boolValue = required;
        var tagList = property.FindPropertyRelative("tags");
        tagList.arraySize = tags.Length;
        for (int i = 0; i < tags.Length; i++)
            tagList.GetArrayElementAtIndex(i).stringValue = tags[i];
    }

    private static void SetConnection(SerializedProperty property, Transform from, Transform to, bool bidirectional,
        params Transform[] corners)
    {
        property.FindPropertyRelative("from").stringValue = from.name;
        property.FindPropertyRelative("to").stringValue = to.name;
        property.FindPropertyRelative("bidirectional").boolValue = bidirectional;
        var path = property.FindPropertyRelative("corners");
        path.arraySize = corners.Length;
        for (int i = 0; i < corners.Length; i++)
            path.GetArrayElementAtIndex(i).objectReferenceValue = corners[i];
    }
}
