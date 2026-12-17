using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit;

namespace DigitalMuseum.Exhibition
{
    [DisallowMultipleComponent]
    public sealed class ExhibitionController : MonoBehaviour
    {
        [SerializeField] private TextAsset catalogJson;
        [SerializeField] private string exhibitId = "227492";
        [SerializeField] private bool openPanelOnStart = true;
        [SerializeField] private bool autoRotate = true;
        [SerializeField] private float rotationSpeed = 10f;
        [SerializeField] private ExhibitionController primaryController;

        private ExhibitionCatalog catalog;
        private ExhibitData exhibit;
        private ExhibitData activeExhibit;
        private ExhibitionController activeController;
        private GameObject detailPanel;
        private Text detailTitle;
        private Text detailBody;
        private Text detailRelation;
        private Transform rotatingVisual;
        private XRSimpleInteractable xrSelectable;
        private bool panelVisible;
        private static Font chineseFont;

        public string ExhibitId => exhibitId;

        private void Awake()
        {
            LoadCatalog();
            rotatingVisual = transform.Find("ModelVisual");
            BuildInterface();
            BindXrInteraction();
        }

        private void Start()
        {
            if (primaryController == null)
                primaryController = this;
            if (openPanelOnStart && primaryController == this)
                ShowDetails();
        }

        private void Update()
        {
            if (primaryController == null)
                primaryController = this;

            if (primaryController == this)
            {
                if (Input.GetKeyDown(KeyCode.E))
                    ToggleActiveDetails();
                if (Input.GetKeyDown(KeyCode.Escape) && panelVisible)
                    HideDetails();
                if (Input.GetKeyDown(KeyCode.R))
                    autoRotate = !autoRotate;

                if (Input.GetMouseButtonDown(0) &&
                    (UnityEngine.EventSystems.EventSystem.current == null ||
                     !UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject()))
                {
                    TrySelectFromPointer();
                }
            }

            if (activeController == this && primaryController.autoRotate && rotatingVisual != null)
                rotatingVisual.Rotate(Vector3.up, rotationSpeed * Time.deltaTime, Space.Self);
        }

        private void LoadCatalog()
        {
            if (catalogJson == null)
            {
                Debug.LogWarning("[Exhibition] 未指定展品数据文件。", this);
                return;
            }

            catalog = JsonUtility.FromJson<ExhibitionCatalog>(catalogJson.text);
            exhibit = catalog != null ? catalog.Find(exhibitId) : null;
            if (exhibit == null)
                Debug.LogWarning("[Exhibition] 数据中找不到展品 " + exhibitId, this);
        }

        private void TrySelectFromPointer()
        {
            Camera activeCamera = Camera.main;
            if (activeCamera == null)
                return;

            Ray ray = activeCamera.ScreenPointToRay(Input.mousePosition);
            RaycastHit[] hits = Physics.RaycastAll(ray, 100f, ~0, QueryTriggerInteraction.Ignore);
            if (hits == null || hits.Length == 0)
                return;

            ExhibitionController target = hits
                .OrderBy(hit => hit.distance)
                .Select(hit => hit.collider.GetComponentInParent<ExhibitionController>())
                .FirstOrDefault(controller => controller != null);
            if (target != null)
                target.ShowDetails();
        }

        private void BindXrInteraction()
        {
            xrSelectable = GetComponent<XRSimpleInteractable>();
            if (xrSelectable == null)
                xrSelectable = gameObject.AddComponent<XRSimpleInteractable>();

            xrSelectable.selectEntered.AddListener(_ => ShowDetails());
        }

        public void ShowDetails()
        {
            if (primaryController != null && primaryController != this)
            {
                primaryController.ShowDetails(exhibit, this);
                return;
            }

            ShowDetails(exhibit, this);
        }

        public bool ShowDetails(string exhibitId, string fallbackTitle, string fallbackDescription)
        {
            if (primaryController == null)
                primaryController = this;
            if (primaryController != this)
                return primaryController.ShowDetails(exhibitId, fallbackTitle, fallbackDescription);
            if (string.IsNullOrWhiteSpace(exhibitId))
                return false;

            ExhibitData data = catalog != null ? catalog.Find(exhibitId) : null;
            if (data == null)
            {
                data = new ExhibitData
                {
                    id = exhibitId,
                    title = string.IsNullOrWhiteSpace(fallbackTitle) ? exhibitId : fallbackTitle,
                    subtitle = "导览展品",
                    summary = string.IsNullOrWhiteSpace(fallbackDescription) ? "暂无详细介绍。" : fallbackDescription,
                    description = System.Array.Empty<string>(),
                    highlights = System.Array.Empty<string>(),
                    keywords = System.Array.Empty<string>()
                };
            }

            ExhibitionController source = FindObjectsOfType<ExhibitionController>(true)
                .FirstOrDefault(controller => controller.ExhibitId == exhibitId);
            ShowDetails(data, source);
            return true;
        }

        private void ShowDetails(ExhibitData data, ExhibitionController source)
        {
            if (detailPanel == null || data == null)
                return;

            PopulateDetailText(data);
            activeExhibit = data;
            activeController = source;
            panelVisible = true;
            detailPanel.SetActive(true);
        }

        public void HideDetails()
        {
            if (detailPanel == null)
                return;

            panelVisible = false;
            detailPanel.SetActive(false);
        }

        public void ToggleDetails()
        {
            if (primaryController == null)
                primaryController = this;
            if (primaryController != this)
                primaryController.ToggleActiveDetails();
        }

        private void ToggleActiveDetails()
        {
            if (panelVisible)
                HideDetails();
            else
                ShowDetails(activeExhibit != null ? activeExhibit : exhibit,
                    activeController != null ? activeController : this);
        }

        private void BuildInterface()
        {
            chineseFont = chineseFont != null ? chineseFont : CreateChineseFont();

            GameObject canvasObject = new GameObject("展品语义界面", typeof(RectTransform), typeof(Canvas),
                typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasObject.transform.SetParent(transform, false);
            Canvas canvas = canvasObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 20;

            CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            if (primaryController == null || primaryController == this)
            {
                CreateHeader(canvasObject.transform);
                CreateFooter(canvasObject.transform);
                CreateDetailPanel(canvasObject.transform);
            }
            CreateWorldLabel();
        }

        private void CreateHeader(Transform parent)
        {
            RectTransform header = MakePanel(parent, "展览标题",
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(54f, -52f), new Vector2(760f, 128f), new Color(0.035f, 0.045f, 0.055f, 0.82f));

            MakeText(header, "标题",
                catalog != null ? catalog.exhibitionTitle : "大唐陶韵",
                36, FontStyle.Bold, TextAnchor.MiddleLeft, new Color(0.96f, 0.88f, 0.69f),
                new Vector2(28f, -12f), new Vector2(704f, 55f), new Vector2(0f, 1f), new Vector2(0f, 1f));

            MakeText(header, "副标题",
                catalog != null ? catalog.exhibitionSubtitle : "唐代陶瓷器物与物质文化交流",
                20, FontStyle.Normal, TextAnchor.MiddleLeft, new Color(0.84f, 0.87f, 0.88f),
                new Vector2(30f, -65f), new Vector2(700f, 42f), new Vector2(0f, 1f), new Vector2(0f, 1f));
        }

        private void CreateFooter(Transform parent)
        {
            RectTransform footer = MakePanel(parent, "操作提示",
                new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f),
                new Vector2(54f, 42f), new Vector2(730f, 52f), new Color(0.035f, 0.045f, 0.055f, 0.74f));

            MakeText(footer, "提示文字",
                "WASD 移动   ·   按住右键环顾   ·   点击展品/E 详情   ·   R 旋转   ·   Esc 关闭",
                18, FontStyle.Normal, TextAnchor.MiddleCenter, new Color(0.9f, 0.9f, 0.86f),
                Vector2.zero, new Vector2(700f, 44f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
        }

        private void CreateDetailPanel(Transform parent)
        {
            RectTransform panel = MakePanel(parent, "展品详情",
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(-44f, 0f), new Vector2(610f, 820f), new Color(0.045f, 0.055f, 0.065f, 0.94f));

            RectTransform accent = MakePanel(panel, "金色强调线",
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
                Vector2.zero, new Vector2(8f, 820f), new Color(0.79f, 0.62f, 0.31f, 1f));
            accent.pivot = new Vector2(0f, 1f);

            detailTitle = MakeText(panel, "展品名称",
                exhibit != null ? exhibit.title : "展品",
                34, FontStyle.Bold, TextAnchor.UpperLeft, new Color(0.96f, 0.89f, 0.73f),
                new Vector2(36f, -32f), new Vector2(530f, 58f), new Vector2(0f, 1f), new Vector2(0f, 1f));

            detailBody = MakeText(panel, "展品内容", "", 19, FontStyle.Normal, TextAnchor.UpperLeft,
                new Color(0.87f, 0.88f, 0.87f), new Vector2(36f, -102f), new Vector2(530f, 535f),
                new Vector2(0f, 1f), new Vector2(0f, 1f));
            detailBody.horizontalOverflow = HorizontalWrapMode.Wrap;
            detailBody.verticalOverflow = VerticalWrapMode.Truncate;
            detailBody.lineSpacing = 1.18f;

            RectTransform relationBox = MakePanel(panel, "语义关系",
                new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f),
                new Vector2(36f, 28f), new Vector2(530f, 132f), new Color(0.09f, 0.12f, 0.13f, 0.94f));

            detailRelation = MakeText(relationBox, "关系内容", "", 17, FontStyle.Normal, TextAnchor.UpperLeft,
                new Color(0.82f, 0.85f, 0.81f), new Vector2(18f, -12f), new Vector2(494f, 108f),
                new Vector2(0f, 1f), new Vector2(0f, 1f));
            detailRelation.lineSpacing = 1.12f;

            detailPanel = panel.gameObject;
            PopulateDetailText(exhibit);
            detailPanel.SetActive(false);
        }

        private void PopulateDetailText(ExhibitData data)
        {
            if (data == null || detailBody == null)
                return;

            detailTitle.text = data.title;
            StringBuilder body = new StringBuilder();
            body.Append("<b>").Append(data.subtitle).Append("</b>\n");
            body.Append(data.gallery).Append("  ·  ").Append(data.category).Append("\n\n");
            body.Append(data.summary).Append("\n\n");

            if (data.description != null)
            {
                foreach (string paragraph in data.description.Take(2))
                    body.Append(paragraph).Append("\n\n");
            }

            if (data.highlights != null && data.highlights.Length > 0)
            {
                body.Append("<b>观察提示</b>\n");
                foreach (string highlight in data.highlights.Take(3))
                    body.Append("· ").Append(highlight).Append('\n');
                body.Append('\n');
            }

            if (data.keywords != null && data.keywords.Length > 0)
                body.Append("<b>关键词</b>  ").Append(string.Join("  ·  ", data.keywords));

            detailBody.supportRichText = true;
            detailBody.text = body.ToString();

            if (data.relation != null)
            {
                detailRelation.supportRichText = true;
                detailRelation.text = "<b>展品关系｜" + data.relation.theme + "</b>\n" +
                                      data.relation.label + "\n" + data.relation.description;
            }
        }

        private void CreateWorldLabel()
        {
            GameObject canvasObject = new GameObject("展品标牌", typeof(RectTransform), typeof(Canvas));
            canvasObject.transform.SetParent(transform, false);
            Canvas canvas = canvasObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            RectTransform canvasRect = canvasObject.GetComponent<RectTransform>();
            canvasRect.sizeDelta = new Vector2(400f, 104f);
            canvasRect.localScale = Vector3.one * 0.0016f;
            canvasRect.localPosition = new Vector3(0f, 1.03f, -0.12f);
            canvasRect.localRotation = Quaternion.identity;

            RectTransform background = MakePanel(canvasObject.transform, "标牌底板",
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(400f, 104f), new Color(0.035f, 0.045f, 0.052f, 0.92f));

            MakeText(background, "标牌名称",
                exhibit != null ? exhibit.title : "唐代陶瓷器",
                32, FontStyle.Bold, TextAnchor.MiddleCenter, new Color(0.96f, 0.89f, 0.72f),
                new Vector2(0f, 10f), new Vector2(360f, 46f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));

            MakeText(background, "标牌编号",
                exhibit != null ? exhibit.subtitle + "  ·  " + exhibit.id : "陶瓷 · 唐",
                16, FontStyle.Normal, TextAnchor.MiddleCenter, new Color(0.84f, 0.85f, 0.82f),
                new Vector2(0f, -24f), new Vector2(360f, 30f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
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
            text.font = chineseFont;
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

