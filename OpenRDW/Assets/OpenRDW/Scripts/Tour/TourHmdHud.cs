using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using DigitalMuseum.Exhibition;

namespace DigitalMuseum.Tour
{
    [DisallowMultipleComponent]
    public sealed class TourHmdHud : MonoBehaviour
    {
        [SerializeField] private TourCoordinator coordinator;
        [SerializeField] private GlobalConfiguration configuration;
        [SerializeField] private ExhibitionController primaryExhibitionController;
        [SerializeField] private TextAsset exhibitionCatalogJson;
        [SerializeField] private bool showDirectionArrow = true;

        private enum HmdHudState
        {
            Inactive,
            Intro,
            PlanLoading,
            PlanReady,
            Walking,
            PoiArrival,
            ResetActive,
            AwaitingDecision,
            TourEnd
        }

        private HmdHudState currentState = HmdHudState.Inactive;
        private Canvas mainCanvas;
        private Canvas resetCanvas;
        private Text mainTitle;
        private Text mainBody;
        private Text arrivalTitle;
        private Text arrivalBody;
        private Text resetBody;
        private GameObject directionArrow;
        private GameObject arrivalPanel;
        private Transform headTransform;
        private RedirectionManager redirectionManager;
        private MovementManager tourMovement;


        [Serializable]
        private sealed class PoiExhibitEntry
        {
            public string poiId;
            public ExhibitionController controller;
        }

        [SerializeField] private PoiExhibitEntry[] poiExhibits;

        private void Awake()
        {
            if (configuration == null)
            {
                Debug.LogError("[TourHmdHud] GlobalConfiguration is unassigned.", this);
                this.enabled = false;
                return;
            }

            // Only active in HMD mode
            if (configuration.movementController != GlobalConfiguration.MovementController.HMD)
            {
                this.enabled = false;
                return;
            }

            // Cache redirection manager
            redirectionManager = GetComponent<RedirectionManager>();
            if (redirectionManager == null)
            {
                Debug.LogError("[TourHmdHud] RedirectionManager not found.", this);
                this.enabled = false;
                return;
            }

            headTransform = redirectionManager.headTransform;

            // Initialize HUD
            BuildAllPanels();
            ShowIntro();
        }

        private void Start()
        {
            if (coordinator == null)
            {
                Debug.LogError("[TourHmdHud] TourCoordinator is unassigned.", this);
                return;
            }

            // Subscribe to coordinator events
            coordinator.PlanReady += OnPlanReady;
            coordinator.TourStarted += OnTourStarted;
            coordinator.WalkingToPoi += OnWalkingToPoi;
            coordinator.PoiArrived += OnPoiArrived;
            coordinator.TourCompleted += OnTourCompleted;
            coordinator.AwaitingRouteDecision += OnAwaitingRouteDecision;

            // Subscribe to redirection events
            redirectionManager.ResetStarted += OnResetStarted;
            redirectionManager.ResetEnded += OnResetEnded;
        }

        private void OnDestroy()
        {
            if (coordinator != null)
            {
                coordinator.PlanReady -= OnPlanReady;
                coordinator.TourStarted -= OnTourStarted;
                coordinator.WalkingToPoi -= OnWalkingToPoi;
                coordinator.PoiArrived -= OnPoiArrived;
                coordinator.TourCompleted -= OnTourCompleted;
                coordinator.AwaitingRouteDecision -= OnAwaitingRouteDecision;
            }

            if (redirectionManager != null)
            {
                redirectionManager.ResetStarted -= OnResetStarted;
                redirectionManager.ResetEnded -= OnResetEnded;
            }
        }

        private void Update()
        {
            if (currentState == HmdHudState.Walking && directionArrow != null && headTransform != null)
            {
                UpdateDirectionArrow();
            }
        }

        private void BuildAllPanels()
        {
            // Create main canvas (world space, attached to head)
            GameObject canvasObject = new GameObject("TourHmdHud", typeof(RectTransform), typeof(Canvas),
                typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasObject.transform.SetParent(headTransform, false);

            mainCanvas = canvasObject.GetComponent<Canvas>();
            mainCanvas.renderMode = RenderMode.WorldSpace;
            mainCanvas.sortingOrder = 10;

            RectTransform canvasRect = canvasObject.GetComponent<RectTransform>();
            canvasRect.localPosition = new Vector3(0f, 0f, 1.2f);
            canvasRect.localScale = Vector3.one * 0.001f;
            canvasRect.sizeDelta = new Vector2(900f, 600f);

            CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            // Build main content panels
            BuildMainContent(canvasObject.transform);

            // Create reset canvas (closer = more urgent, orange/red background)
            GameObject resetCanvasObject = new GameObject("TourHmdHud_Reset", typeof(RectTransform), typeof(Canvas));
            resetCanvasObject.transform.SetParent(headTransform, false);

            resetCanvas = resetCanvasObject.GetComponent<Canvas>();
            resetCanvas.renderMode = RenderMode.WorldSpace;
            resetCanvas.sortingOrder = 11;

            RectTransform resetRect = resetCanvasObject.GetComponent<RectTransform>();
            resetRect.localPosition = new Vector3(0f, 0f, 0.9f);
            resetRect.localScale = Vector3.one * 0.0008f;
            resetRect.sizeDelta = new Vector2(700f, 400f);

            // Reset panel background (orange/red)
            RectTransform resetPanel = MakePanel(resetCanvasObject.transform, "ResetPanel",
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(700f, 400f), new Color(0.7f, 0.25f, 0.25f, 0.9f));
            resetPanel.gameObject.SetActive(false);
            resetBody = MakeText(resetPanel, "ResetBody", "", 28, FontStyle.Normal, TextAnchor.MiddleCenter,
                new Color(0.95f, 0.95f, 0.95f), Vector2.zero, new Vector2(650f, 350f),
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
            resetBody.horizontalOverflow = HorizontalWrapMode.Wrap;
            resetBody.verticalOverflow = VerticalWrapMode.Truncate;
            resetBody.lineSpacing = 1.3f;
        }

        private void BuildMainContent(Transform parent)
        {
            // Main panel background
            RectTransform mainPanel = MakePanel(parent, "MainPanel",
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(850f, 500f), new Color(0.04f, 0.05f, 0.06f, 0.92f));
            mainPanel.pivot = new Vector2(0.5f, 0.5f);

            // Title (theme/theme)
            mainTitle = MakeText(mainPanel, "MainTitle", "", 32, FontStyle.Bold, TextAnchor.UpperCenter,
                new Color(0.96f, 0.89f, 0.73f), new Vector2(0f, 120f), new Vector2(800f, 60f),
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));

            // Body (status message)
            mainBody = MakeText(mainPanel, "MainBody", "", 22, FontStyle.Normal, TextAnchor.UpperCenter,
                new Color(0.85f, 0.87f, 0.88f), new Vector2(0f, 30f), new Vector2(800f, 280f),
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
            mainBody.horizontalOverflow = HorizontalWrapMode.Wrap;
            mainBody.verticalOverflow = VerticalWrapMode.Truncate;
            mainBody.lineSpacing = 1.2f;

            // Arrival panel (separate, shown when at POI)
            arrivalPanel = new GameObject("ArrivalPanel", typeof(RectTransform), typeof(Image)).gameObject;
            RectTransform arrivalRect = arrivalPanel.GetComponent<RectTransform>();
            arrivalRect.SetParent(parent, false);
            arrivalRect.anchorMin = new Vector2(0.5f, 0.5f);
            arrivalRect.anchorMax = new Vector2(0.5f, 0.5f);
            arrivalRect.pivot = new Vector2(0.5f, 0.5f);
            arrivalRect.anchoredPosition = new Vector3(0f, -60f, 0f);
            arrivalRect.localScale = Vector3.one;
            arrivalRect.sizeDelta = new Vector2(600f, 200f);
            arrivalPanel.GetComponent<Image>().color = new Color(0.1f, 0.7f, 0.3f, 0.85f);
            arrivalPanel.SetActive(false);

            arrivalTitle = MakeText(arrivalPanel.transform, "ArrivalTitle", "已到达", 28, FontStyle.Bold, TextAnchor.MiddleCenter,
                new Color(0.95f, 0.95f, 0.95f), new Vector2(0f, 40f), new Vector2(550f, 50f),
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));

            arrivalBody = MakeText(arrivalPanel.transform, "ArrivalBody", "", 20, FontStyle.Normal, TextAnchor.MiddleCenter,
                new Color(0.98f, 0.98f, 0.98f), new Vector2(0f, -10f), new Vector2(550f, 100f),
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
            arrivalBody.horizontalOverflow = HorizontalWrapMode.Wrap;
            arrivalBody.verticalOverflow = VerticalWrapMode.Truncate;
            arrivalBody.lineSpacing = 1.2f;

            // Direction arrow (green, APF arrow Prefab)
            if (showDirectionArrow && configuration != null && configuration.negArrow != null)
            {
                directionArrow = Instantiate(configuration.negArrow, headTransform, false);
                directionArrow.transform.localPosition = new Vector3(0f, -0.35f, 0.8f);
                directionArrow.transform.localScale = Vector3.one * 0.12f;

                // Change color to green (different from APF red arrow)
                var renderer = directionArrow.GetComponentInChildren<Renderer>();
                if (renderer != null && renderer.material != null)
                {
                    renderer.material.color = new Color(0.2f, 0.9f, 0.3f, 1f);
                }
                directionArrow.SetActive(false);
            }
        }

        private void ShowIntro()
        {
            if (exhibitionCatalogJson == null)
            {
                mainTitle.text = "博物馆导览";
                mainBody.text = "欢迎参观！\n\n研究员正在设定导览方案…";
                currentState = HmdHudState.Intro;
                return;
            }

            try
            {
                var catalog = JsonUtility.FromJson<ExhibitionCatalog>(exhibitionCatalogJson.text);
                mainTitle.text = catalog.exhibitionTitle ?? "博物馆导览";
                string introText = string.IsNullOrEmpty(catalog.intro)
                    ? "欢迎参观！"
                    : catalog.intro;
                mainBody.text = introText + "\n\n研究员正在设定导览方案…";
            }
            catch (Exception e)
            {
                Debug.LogWarning("[TourHmdHud] Failed to parse exhibition catalog: " + e.Message, this);
                mainTitle.text = "博物馆导览";
                mainBody.text = "欢迎参观！\n\n研究员正在设定导览方案…";
            }

            currentState = HmdHudState.Intro;
        }

        private void OnPlanReady(string theme)
        {
            if (currentState == HmdHudState.Inactive || currentState == HmdHudState.Intro)
            {
                mainTitle.text = theme;
                mainBody.text = (coordinator.IsGoalTour ? "不限时，按目标完成\n" : "") +
                    coordinator.ProgressText + "\n请稍候，实验员将为您开始导览。";
                currentState = HmdHudState.PlanReady;
            }
        }

        private void OnTourStarted(MovementManager movement)
        {
            tourMovement = movement;

            // Move to walking state, show route info
            mainTitle.text = "导览进行中";
            mainBody.text = coordinator.ProgressText + "\n正在选择第一站…";
            currentState = HmdHudState.Walking;
        }

        private void OnWalkingToPoi(string poiId, string displayName)
        {
            if (currentState != HmdHudState.Walking)
            {
                mainTitle.text = "导览进行中";
                currentState = HmdHudState.Walking;
            }
            if (arrivalPanel != null) arrivalPanel.SetActive(false);
            mainBody.text = coordinator.ProgressText + "\n前往 " + displayName;
            UpdateDirectionArrowVisibility(true);
        }

        private void OnPoiArrived(string poiId, string displayName)
        {
            currentState = HmdHudState.PoiArrival;

            // Show arrival panel
            if (arrivalPanel != null)
            {
                arrivalPanel.SetActive(true);
                arrivalTitle.text = $"已到达 {displayName}";
                arrivalBody.text = coordinator.ProgressText;
            }

            // Hide direction arrow
            UpdateDirectionArrowVisibility(false);

            // Show details via ExhibitionController
            ShowExhibitDetails(poiId, displayName);
        }

        private void ShowExhibitDetails(string poiId, string displayName)
        {
            ExhibitionController controller = null;
            if (poiExhibits != null)
            {
                controller = poiExhibits
                    .Where(entry => entry != null && entry.poiId == poiId)
                    .Select(entry => entry.controller)
                    .FirstOrDefault(candidate => candidate != null);
            }

            if (controller == null)
                controller = primaryExhibitionController;

            if (controller != null)
            {
                controller.ShowDetails();
                return;
            }

            Debug.LogWarning($"[TourHmdHud] No ExhibitionController mapped for POI '{poiId}' ({displayName}).", this);
        }

        private void OnTourCompleted()
        {
            currentState = HmdHudState.TourEnd;
            mainTitle.text = "参观完成";
            mainBody.text = "感谢您的参与！\n\n所有展品已访问完毕。";
            UpdateDirectionArrowVisibility(false);
        }

        private void OnAwaitingRouteDecision()
        {
            if (currentState == HmdHudState.Walking || currentState == HmdHudState.PoiArrival)
            {
                mainBody.text = coordinator.ProgressText + "\n正在规划路线…";
                currentState = HmdHudState.AwaitingDecision;
            }
        }

        private void OnResetStarted(RedirectionManager redirection)
        {
            currentState = HmdHudState.ResetActive;

            if (resetCanvas != null && resetBody != null)
            {
                int rotateDir = redirection.resetter?.LastHudRotateDir ?? 0;
                string hintText;
                switch (rotateDir)
                {
                    case 1:
                        hintText = "请原地缓慢\n向右环视一圈";
                        break;
                    case -1:
                        hintText = "请原地缓慢\n向左环视一圈";
                        break;
                    default:
                        hintText = "请原地缓慢\n环顾四周";
                        break;
                }
                resetBody.text = hintText;
                resetCanvas.gameObject.SetActive(true);
            }

            // Hide direction arrow during reset
            UpdateDirectionArrowVisibility(false);
        }

        private void OnResetEnded(RedirectionManager redirection)
        {
            if (currentState == HmdHudState.ResetActive)
            {
                currentState = HmdHudState.Walking;

                if (resetCanvas != null)
                {
                    resetCanvas.gameObject.SetActive(false);
                }

                // Restore arrow if we have a current target
                if (coordinator != null && coordinator.CurrentTargetPoiId != null && !coordinator.IsAwaitingRouteDecision)
                {
                    UpdateDirectionArrowVisibility(true);
                }
            }
        }

        private void UpdateDirectionArrow()
        {
            if (directionArrow == null || headTransform == null)
                return;

            // Get current target waypoint
            if (tourMovement == null)
                return;

            var segment = tourMovement.TourSegment;
            if (segment == null || segment.Waypoints == null || segment.Waypoints.Count == 0)
                return;

            // Use next waypoint as target
            int nextIndex = tourMovement.waypointIterator + 1;
            if (nextIndex >= segment.Waypoints.Count)
                nextIndex = segment.Waypoints.Count - 1;

            Vector3 targetPos = new Vector3(segment.Waypoints[nextIndex].x, 0f, segment.Waypoints[nextIndex].y);
            Vector3 toWaypoint = targetPos - headTransform.position;
            toWaypoint.y = 0f;

            if (toWaypoint.magnitude > 0.01f)
            {
                Vector3 localDir = headTransform.InverseTransformDirection(toWaypoint.normalized);
                directionArrow.transform.localRotation = Quaternion.LookRotation(localDir, Vector3.up);
            }
        }

        private void UpdateDirectionArrowVisibility(bool visible)
        {
            if (directionArrow != null)
            {
                directionArrow.SetActive(visible);
            }
        }

        private static RectTransform MakePanel(Transform parent, string name, Vector2 anchorMin,
            Vector2 anchorMax, Vector2 pivot, Vector2 anchoredPosition, Vector2 size, Color color)
        {
            GameObject obj = new GameObject(name, typeof(RectTransform), typeof(Image));
            RectTransform rect = obj.GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.pivot = pivot;
            rect.anchoredPosition = anchoredPosition;
            rect.sizeDelta = size;
            obj.GetComponent<Image>().color = color;
            return rect;
        }

        private static Text MakeText(Transform parent, string name, string value, int size, FontStyle style,
            TextAnchor alignment, Color color, Vector2 anchoredPosition, Vector2 sizeDelta, Vector2 anchorMin,
            Vector2 anchorMax)
        {
            GameObject obj = new GameObject(name, typeof(RectTransform), typeof(Text));
            RectTransform rect = obj.GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.pivot = new Vector2(anchorMin.x, anchorMax.y);
            rect.anchoredPosition = anchoredPosition;
            rect.sizeDelta = sizeDelta;

            Text text = obj.GetComponent<Text>();
            text.font = CreateChineseFont();
            text.fontSize = size;
            text.fontStyle = style;
            text.alignment = alignment;
            text.color = color;
            text.text = value;
            text.raycastTarget = false;
            return text;
        }

        private static Font CreateChineseFont()
        {
            string[] preferred =
            {
                "Microsoft YaHei UI", "Microsoft YaHei", "微软雅黑", "SimHei", "黑体",
                "Noto Sans CJK SC", "Source Han Sans SC", "Arial Unicode MS", "Arial"
            };

            HashSet<string> installed = new HashSet<string>(Font.GetOSInstalledFontNames());
            List<string> available = preferred.Where(installed.Contains).ToList();
            if (available.Count == 0)
                available.AddRange(new[] { "Microsoft YaHei UI", "Arial" });

            Font font = Font.CreateDynamicFontFromOSFont(available.ToArray(), 24);
            return font != null ? font : Resources.GetBuiltinResource<Font>("Arial.ttf");
        }
    }
}
