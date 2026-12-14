using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed class MuseumTourRoadNetworkWindow : EditorWindow
{
    private const string MuseumScenePath = "Assets/OpenRDW/Scenes/MuseumTour.unity";
    private const float FootClearance = 0.05f;
    private const float BodyHeight = 1.65f;
    private const float MinimumLegLength = 0.0001f;

    [SerializeField] private float maximumDistance = 12f;
    [SerializeField] private float radius = 0.3f;
    [SerializeField] private float floorOffset;
    [SerializeField] private bool includeDeferred = true;
    [SerializeField] private bool showLabels;
    private Preview preview;
    private Link highlighted;
    private Vector2 scroll;

    private sealed class Node
    {
        internal string Id;
        internal Transform Anchor;
        internal Vector3 Position;
        internal Collider Blocker;
    }

    private sealed class Link
    {
        internal Node From;
        internal Node To;
        internal Transform[] Corners = Array.Empty<Transform>();
        internal Vector3[] Points;
        internal bool Bidirectional;
        internal Collider Blocker;

        internal string Label => From.Id + (Bidirectional ? " ↔ " : " → ") + To.Id;
        internal bool Connects(Node node) => From == node || To == node;
    }

    private sealed class Preview
    {
        internal TourMap Map;
        internal readonly List<Node> Roads = new List<Node>();
        internal readonly List<Node> Exhibits = new List<Node>();
        internal readonly List<Link> Links = new List<Link>();
        internal readonly List<Link> Blocked = new List<Link>();
        internal readonly List<string> Notes = new List<string>();
        internal readonly List<string> Errors = new List<string>();
        internal string[] Unreachable = Array.Empty<string>();
        internal int UnreachableExhibits;
        internal int ReachablePairs;
        internal int RemovedRoads;
        internal int RemovedLinks;
        internal int DeferredCount;

        internal int TotalPairs => Exhibits.Count * Math.Max(0, Exhibits.Count - 1);
        internal bool CanApply => Map != null && Errors.Count == 0 && Exhibits.Count > 0 &&
            Unreachable.Length == 0 && ReachablePairs == TotalPairs;

        internal string Summary => $"通道路点 {Roads.Count}，展品 {Exhibits.Count}，拟写入连线 {Links.Count}，碰撞拦截 {Blocked.Count}\n" +
            $"拟清理道路记录 {RemovedRoads} 条、连线记录 {RemovedLinks} 条\n" +
            $"入口可到达展品 {Exhibits.Count - UnreachableExhibits}/{Exhibits.Count}，展品间可达 {ReachablePairs}/{TotalPairs} 条有向路线";

        internal string Report()
        {
            var blockedNodes = Roads.Concat(Exhibits).Where(node => node.Blocker != null)
                .Select(node => node.Id + "：" + Describe(node.Blocker));
            var blockers = Blocked.Where(link => link.Blocker != null).GroupBy(link => link.Blocker)
                .OrderByDescending(group => group.Count())
                .Select(group => Describe(group.Key) + "，例如 " + group.First().Label);
            return string.Join("\n", new[] { Summary, CanApply ? "预览通过" : "预览需要处理" }
                .Concat(Errors).Concat(Notes)
                .Concat(Unreachable.Length == 0 ? Array.Empty<string>() : new[] { "从入口不可达：" + string.Join("、", Unreachable) })
                .Concat(blockedNodes.Select(line => "点位净空不足：" + line))
                .Concat(blockers.Take(8).Select(line => "路段受阻：" + line)));
        }
    }

    [MenuItem("Tools/OpenRDW/Museum Tour Road Network")]
    public static void Open()
    {
        PreviewActiveScene();
    }

    public static string PreviewActiveScene()
    {
        var window = GetWindow<MuseumTourRoadNetworkWindow>("博物馆路网");
        window.minSize = new Vector2(420, 320);
        window.RefreshPreview();
        return window.preview.Report();
    }

    private void OnEnable() => SceneView.duringSceneGui += DrawPreview;
    private void OnDisable() => SceneView.duringSceneGui -= DrawPreview;

    private void OnGUI()
    {
        EditorGUI.BeginChangeCheck();
        maximumDistance = Mathf.Clamp(EditorGUILayout.FloatField("候选连线最大距离（米）", maximumDistance), 0.1f, 100f);
        radius = Mathf.Clamp(EditorGUILayout.FloatField("通行半径（米）", radius), 0.05f, 0.75f);
        floorOffset = EditorGUILayout.FloatField("相对入口的地面高度（米）", floorOffset);
        includeDeferred = EditorGUILayout.ToggleLeft("纳入延期展品（应用时同步启用）", includeDeferred);
        if (EditorGUI.EndChangeCheck())
        {
            preview = null;
            highlighted = null;
            SceneView.RepaintAll();
        }

        if (GUILayout.Button("扫描并预览"))
            RefreshPreview();
        if (preview == null)
            return;

        showLabels = EditorGUILayout.ToggleLeft("在 Scene 视图显示节点 ID", showLabels);
        using (new EditorGUI.DisabledScope(!preview.CanApply))
        {
            if (GUILayout.Button("应用到 TourMap…"))
                ApplyPreview();
        }

        scroll = EditorGUILayout.BeginScrollView(scroll);
        EditorGUILayout.HelpBox(preview.Summary, preview.CanApply ? MessageType.Info : MessageType.Warning);
        if (preview.DeferredCount > 0)
            EditorGUILayout.HelpBox($"应用会启用 {preview.DeferredCount} 件延期展品。全馆模型请求仍需单独核对 32 KiB 限制。", MessageType.Info);
        foreach (string message in preview.Errors)
            EditorGUILayout.HelpBox(message, MessageType.Error);
        foreach (string message in preview.Notes)
            EditorGUILayout.LabelField(message, EditorStyles.wordWrappedLabel);
        if (preview.Unreachable.Length > 0)
            EditorGUILayout.HelpBox("从入口不可达：" + string.Join("、", preview.Unreachable), MessageType.Warning);

        foreach (var node in preview.Roads.Concat(preview.Exhibits).Where(node => node.Blocker != null))
            ShowCollider(node.Id, node.Blocker, null);

        foreach (var group in preview.Blocked.Where(link => link.Blocker != null).GroupBy(link => link.Blocker)
                     .OrderByDescending(group => group.Count()))
        {
            var sample = group.First();
            ShowCollider($"{group.Count()} 条候选受阻，例如 {sample.Label}", group.Key, sample);
        }

        EditorGUILayout.EndScrollView();
    }

    private static string Describe(Collider blocker)
    {
        bool hidden = SceneVisibilityManager.instance.IsHidden(blocker.gameObject, false);
        return blocker.name + "（" + blocker.GetType().Name + (hidden ? "，Scene 中已隐藏，碰撞仍启用" : "") + "）";
    }

    private void ShowCollider(string label, Collider blocker, Link link)
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUILayout.LabelField(label + "：" + Describe(blocker), EditorStyles.wordWrappedLabel);
            if (GUILayout.Button("定位", GUILayout.Width(54)))
            {
                Selection.activeGameObject = blocker.gameObject;
                EditorGUIUtility.PingObject(blocker);
                highlighted = link;
                SceneView.RepaintAll();
            }
        }
    }

    private void RefreshPreview()
    {
        highlighted = null;
        preview = BuildPreview();
        Repaint();
        SceneView.RepaintAll();
    }

    private Preview BuildPreview()
    {
        var result = new Preview();
        var scene = SceneManager.GetActiveScene();
        if (EditorApplication.isPlayingOrWillChangePlaymode || scene.path != MuseumScenePath)
        {
            result.Errors.Add("请在编辑模式中打开 MuseumTour 场景。");
            return result;
        }

        var maps = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<TourMap>(true)).ToArray();
        if (maps.Length != 1 || !maps[0].isActiveAndEnabled)
        {
            result.Errors.Add("MuseumTour 需要一个启用的 TourMap。");
            return result;
        }

        result.Map = maps[0];
        var data = new SerializedObject(result.Map);
        var entrance = ReadAnchor(data.FindProperty("entrance"));
        var anchors = entrance != null ? entrance.parent : null;
        var roadRoot = anchors != null ? anchors.Find("Road Nodes") : null;
        if (roadRoot == null || anchors.parent == null)
        {
            result.Errors.Add("请绑定入口，并在同一 Tour Anchors 下保留 Road Nodes。");
            return result;
        }

        float floor = entrance.position.y + floorOffset;
        Vector3 Position(Transform anchor) => new Vector3(anchor.position.x, floor, anchor.position.z);

        var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        var start = new Node { Id = TourMap.EntranceId, Anchor = entrance, Position = Position(entrance) };
        nodes.Add(start.Id, start);
        usedIds.Add(start.Id);

        var exhibits = data.FindProperty("exhibits");
        bool validFirstPoi = string.IsNullOrEmpty(result.Map.FirstPoiId);
        for (int i = 0; i < exhibits.arraySize; i++)
        {
            var item = exhibits.GetArrayElementAtIndex(i);
            string id = item.FindPropertyRelative("id").stringValue;
            var anchor = ReadAnchor(item.FindPropertyRelative("anchor"));
            bool deferred = item.FindPropertyRelative("deferred").boolValue;
            if (string.IsNullOrWhiteSpace(id) || anchor == null || anchor.gameObject.scene != scene || !usedIds.Add(id))
            {
                result.Errors.Add($"展品 {id} 的 ID 或观察点无效。");
                continue;
            }
            if (deferred && !includeDeferred)
                continue;

            var node = new Node { Id = id, Anchor = anchor, Position = Position(anchor) };
            result.Exhibits.Add(node);
            nodes.Add(node.Id, node);
            if (deferred)
                result.DeferredCount++;
            if (id == result.Map.FirstPoiId && item.FindPropertyRelative("required").boolValue)
                validFirstPoi = true;
        }
        if (result.Exhibits.Count == 0)
            result.Errors.Add("请选择至少一个有效展品。");
        if (!validFirstPoi)
            result.Errors.Add("固定首站必须属于当前纳入的必访展品。");

        var registered = new Dictionary<Transform, string>();
        var roads = data.FindProperty("roadNodes");
        for (int i = 0; i < roads.arraySize; i++)
        {
            var item = roads.GetArrayElementAtIndex(i);
            string id = item.FindPropertyRelative("id").stringValue;
            var anchor = ReadAnchor(item.FindPropertyRelative("anchor"));
            if (anchor == null || anchor.parent != roadRoot || registered.ContainsKey(anchor))
            {
                result.RemovedRoads++;
                continue;
            }
            registered.Add(anchor, id);
        }

        var roadAnchors = roadRoot.Cast<Transform>().OrderBy(anchor => !registered.ContainsKey(anchor))
            .ThenBy(anchor => anchor.GetSiblingIndex());
        foreach (var anchor in roadAnchors)
        {
            if (anchor == entrance || result.Exhibits.Any(node => node.Anchor == anchor))
            {
                result.Errors.Add($"中间点 {anchor.name} 已被用作入口或展品观察点。");
                continue;
            }

            registered.TryGetValue(anchor, out string originalId);
            string baseId = string.IsNullOrWhiteSpace(originalId) ? anchor.name.Trim() : originalId;
            if (string.IsNullOrWhiteSpace(baseId))
                baseId = "ROAD";
            string id = baseId;
            for (int suffix = 2; !usedIds.Add(id); suffix++)
                id = baseId + "_" + suffix;
            if (id != baseId)
                result.Notes.Add($"重名节点 {anchor.name} 暂用 ID {id}。");
            var node = new Node { Id = id, Anchor = anchor, Position = Position(anchor) };
            nodes.Add(id, node);
            result.Roads.Add(node);
        }

        var collision = new CollisionCheck(anchors, floor, radius);
        if (collision.Count == 0)
        {
            result.Errors.Add("Virtual World 下没有可检查的非触发 Collider。");
            return result;
        }
        Physics.SyncTransforms();
        foreach (var node in nodes.Values)
            node.Blocker = collision.At(node.Position);

        var directed = new HashSet<(string, string)>();
        var connections = data.FindProperty("connections");
        for (int i = 0; i < connections.arraySize; i++)
        {
            var item = connections.GetArrayElementAtIndex(i);
            string fromId = item.FindPropertyRelative("from").stringValue;
            string toId = item.FindPropertyRelative("to").stringValue;
            bool bidirectional = item.FindPropertyRelative("bidirectional").boolValue;
            if (!nodes.TryGetValue(fromId, out var from) || !nodes.TryGetValue(toId, out var to) ||
                from == to || directed.Contains((fromId, toId)) || bidirectional && directed.Contains((toId, fromId)))
            {
                result.RemovedLinks++;
                continue;
            }
            var property = item.FindPropertyRelative("corners");
            var corners = Enumerable.Range(0, property.arraySize).Select(index => ReadAnchor(property.GetArrayElementAtIndex(index))).ToArray();
            if (corners.Any(anchor => anchor == null || anchor.gameObject.scene != scene))
            {
                result.RemovedLinks++;
                continue;
            }
            var points = new[] { from.Position }.Concat(corners.Select(Position)).Append(to.Position).ToArray();
            if (points.Zip(points.Skip(1), Vector3.Distance).Any(length => length <= MinimumLegLength))
            {
                result.RemovedLinks++;
                continue;
            }

            var link = new Link { From = from, To = to, Bidirectional = bidirectional, Corners = corners, Points = points };
            link.Blocker = collision.OnPolyline(link.Points);
            if (link.Blocker != null)
            {
                result.Blocked.Add(link);
                result.RemovedLinks++;
                continue;
            }
            Add(link);
        }

        bool HasLink(Link link) => directed.Contains((link.From.Id, link.To.Id)) || directed.Contains((link.To.Id, link.From.Id));
        IEnumerable<Link> Candidates(Node source, IEnumerable<Node> targets, bool bidirectional)
        {
            foreach (var target in targets.OrderBy(node => (source.Position - node.Position).sqrMagnitude)
                         .ThenBy(node => node.Id, StringComparer.Ordinal))
            {
                float distance = Vector3.Distance(source.Position, target.Position);
                if (distance <= MinimumLegLength || distance > maximumDistance)
                    continue;
                var link = new Link
                {
                    From = source, To = target, Bidirectional = bidirectional,
                    Points = new[] { source.Position, target.Position }
                };
                if (HasLink(link))
                    continue;
                link.Blocker = source.Blocker ?? target.Blocker ?? collision.Between(source.Position, target.Position);
                if (link.Blocker != null)
                    result.Blocked.Add(link);
                else
                    yield return link;
            }
        }

        var roadCandidates = result.Roads.SelectMany((road, index) => Candidates(road, result.Roads.Skip(index + 1), true))
            .OrderBy(link => (link.From.Position - link.To.Position).sqrMagnitude).ToList();
        foreach (var road in result.Roads)
        {
            foreach (var link in roadCandidates.Where(link => link.Connects(road)).Take(2))
                if (!HasLink(link))
                    Add(link);
        }
        foreach (var link in roadCandidates)
        {
            if (!HasLink(link) && (!Reachable(link.From.Id, result.Links).Contains(link.To.Id) ||
                                   !Reachable(link.To.Id, result.Links).Contains(link.From.Id)))
                Add(link);
        }

        foreach (var exhibit in result.Exhibits)
        {
            int alreadyConnected = result.Links.Count(link => link.Connects(exhibit));
            foreach (var link in Candidates(exhibit, result.Roads, true).Take(Math.Max(0, 2 - alreadyConnected)))
                Add(link);
        }
        if (!directed.Any(edge => edge.Item1 == start.Id))
        {
            var link = Candidates(start, result.Roads.Concat(result.Exhibits), false).FirstOrDefault();
            if (link != null)
                Add(link);
        }

        var fromEntrance = Reachable(start.Id, result.Links);
        result.Unreachable = nodes.Keys.Where(id => !fromEntrance.Contains(id)).ToArray();
        result.UnreachableExhibits = result.Exhibits.Count(exhibit => !fromEntrance.Contains(exhibit.Id));
        foreach (var exhibit in result.Exhibits)
        {
            var reachable = Reachable(exhibit.Id, result.Links);
            result.ReachablePairs += result.Exhibits.Count(other => other != exhibit && reachable.Contains(other.Id));
        }
        return result;

        void Add(Link link)
        {
            result.Links.Add(link);
            directed.Add((link.From.Id, link.To.Id));
            if (link.Bidirectional)
                directed.Add((link.To.Id, link.From.Id));
        }
    }

    private static Transform ReadAnchor(SerializedProperty property) => property.objectReferenceValue as Transform;

    private static HashSet<string> Reachable(string start, List<Link> links)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal) { start };
        var queue = new Queue<string>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            string current = queue.Dequeue();
            foreach (var edge in links)
            {
                string next = edge.From.Id == current ? edge.To.Id :
                    edge.Bidirectional && edge.To.Id == current ? edge.From.Id : null;
                if (next != null && visited.Add(next))
                    queue.Enqueue(next);
            }
        }
        return visited;
    }

    private sealed class CollisionCheck
    {
        private readonly HashSet<Collider> obstacles;
        private readonly float floor;
        private readonly float radius;
        internal int Count => obstacles.Count;

        internal CollisionCheck(Transform anchors, float floor, float radius)
        {
            this.floor = floor;
            this.radius = radius;
            obstacles = new HashSet<Collider>(anchors.parent.GetComponentsInChildren<Collider>()
                .Where(collider => collider.enabled && !collider.isTrigger && !collider.transform.IsChildOf(anchors)));
        }

        private Vector3 Lower(Vector3 point) => new Vector3(point.x, floor + FootClearance + radius, point.z);
        private Vector3 Upper(Vector3 point) => new Vector3(point.x, floor + BodyHeight - radius, point.z);

        internal Collider At(Vector3 point) => Physics.OverlapCapsule(Lower(point), Upper(point), radius, ~0,
            QueryTriggerInteraction.Ignore).Where(obstacles.Contains).OrderBy(collider => collider.GetInstanceID()).FirstOrDefault();

        internal Collider Between(Vector3 from, Vector3 to)
        {
            Vector3 delta = to - from;
            return Physics.CapsuleCastAll(Lower(from), Upper(from), radius, delta.normalized, delta.magnitude,
                    ~0, QueryTriggerInteraction.Ignore)
                .Where(hit => obstacles.Contains(hit.collider)).OrderBy(hit => hit.distance)
                .Select(hit => hit.collider).FirstOrDefault();
        }

        internal Collider OnPolyline(Vector3[] points)
        {
            for (int i = 0; i < points.Length; i++)
            {
                var blocker = At(points[i]);
                if (blocker == null && i + 1 < points.Length)
                    blocker = Between(points[i], points[i + 1]);
                if (blocker != null)
                    return blocker;
            }
            return null;
        }
    }

    private void ApplyPreview()
    {
        var confirmed = preview;
        var current = BuildPreview();
        preview = current;
        highlighted = null;
        SceneView.RepaintAll();
        bool same = current.CanApply && current.Map == confirmed.Map && current.DeferredCount == confirmed.DeferredCount &&
            current.Roads.Select(node => (node.Id, node.Anchor, node.Position))
                .SequenceEqual(confirmed.Roads.Select(node => (node.Id, node.Anchor, node.Position))) &&
            current.Exhibits.Select(node => (node.Id, node.Anchor, node.Position))
                .SequenceEqual(confirmed.Exhibits.Select(node => (node.Id, node.Anchor, node.Position))) &&
            current.Links.Count == confirmed.Links.Count &&
            current.Links.Zip(confirmed.Links, (left, right) => left.Label == right.Label &&
                left.Corners.SequenceEqual(right.Corners) && left.Points.SequenceEqual(right.Points)).All(match => match);
        if (!same)
        {
            EditorUtility.DisplayDialog("预览已更新", "场景或可通行路线发生变化。请检查更新后的预览再应用。", "确定");
            return;
        }
        if (!EditorUtility.DisplayDialog("写入 TourMap",
                current.Summary + (current.DeferredCount > 0 ? $"\n将启用 {current.DeferredCount} 件延期展品。" : ""),
                "确认应用", "返回预览"))
            return;

        var data = new SerializedObject(current.Map);
        var roads = data.FindProperty("roadNodes");
        roads.arraySize = current.Roads.Count;
        for (int i = 0; i < current.Roads.Count; i++)
        {
            var item = roads.GetArrayElementAtIndex(i);
            item.FindPropertyRelative("id").stringValue = current.Roads[i].Id;
            item.FindPropertyRelative("anchor").objectReferenceValue = current.Roads[i].Anchor;
        }

        var connections = data.FindProperty("connections");
        connections.arraySize = current.Links.Count;
        for (int i = 0; i < current.Links.Count; i++)
        {
            var link = current.Links[i];
            var item = connections.GetArrayElementAtIndex(i);
            item.FindPropertyRelative("from").stringValue = link.From.Id;
            item.FindPropertyRelative("to").stringValue = link.To.Id;
            item.FindPropertyRelative("bidirectional").boolValue = link.Bidirectional;
            var corners = item.FindPropertyRelative("corners");
            corners.arraySize = link.Corners.Length;
            for (int j = 0; j < link.Corners.Length; j++)
                corners.GetArrayElementAtIndex(j).objectReferenceValue = link.Corners[j];
        }

        if (includeDeferred)
        {
            var exhibits = data.FindProperty("exhibits");
            for (int i = 0; i < exhibits.arraySize; i++)
                exhibits.GetArrayElementAtIndex(i).FindPropertyRelative("deferred").boolValue = false;
        }
        if (data.ApplyModifiedProperties())
            EditorSceneManager.MarkSceneDirty(current.Map.gameObject.scene);
        RefreshPreview();
    }

    private void DrawPreview(SceneView view)
    {
        if (preview?.Map == null || preview.Map.gameObject.scene != SceneManager.GetActiveScene() ||
            EditorApplication.isPlayingOrWillChangePlaymode || Event.current.type != EventType.Repaint)
            return;
        var previous = Handles.color;
        Handles.color = new Color(0.15f, 0.9f, 0.45f);
        Vector3 lift = Vector3.up * 0.10f;
        foreach (var link in preview.Links)
            Handles.DrawAAPolyLine(3f, link.Points.Select(point => point + lift).ToArray());
        if (highlighted != null)
        {
            Handles.color = new Color(1f, 0.25f, 0.15f);
            Handles.DrawAAPolyLine(5f, highlighted.Points.Select(point => point + lift).ToArray());
        }
        foreach (var node in preview.Roads.Concat(preview.Exhibits))
        {
            Handles.color = node.Blocker != null || preview.Unreachable.Contains(node.Id)
                ? new Color(1f, 0.35f, 0.2f) : new Color(0.15f, 0.75f, 1f);
            var point = node.Position + lift;
            Handles.SphereHandleCap(0, point, Quaternion.identity, 0.27f, EventType.Repaint);
            if (showLabels)
                Handles.Label(point + Vector3.up * 0.25f, node.Id);
        }
        Handles.color = previous;
    }
}
