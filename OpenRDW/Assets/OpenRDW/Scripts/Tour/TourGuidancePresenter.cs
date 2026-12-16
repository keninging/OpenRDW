using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>A small camera-relative world canvas, visible in both HMD eyes.</summary>
public sealed class TourGuidancePresenter : MonoBehaviour
{
    private GameObject panel;
    private Text label;
    private Font font;
    private string target;
    private readonly List<string> pages = new List<string>();
    private double publishedAt;

    public void Publish(Transform head, string targetName, string guidance)
    {
        if (head == null || !OursGuidance.IsValidText(guidance)) return;
        if (panel == null) Build(head);
        panel.SetActive(true);
        target = targetName != null && targetName.Length > 24 ? targetName.Substring(0, 24) + "…" : targetName;
        pages.Clear();
        // Page at Unicode code point boundaries; long model text never overflows the panel.
        int start = 0, column = 0, line = 0;
        for (int i = 0; i < guidance.Length; i++)
        {
            if (char.IsHighSurrogate(guidance[i])) i++;
            if (guidance[i] == '\n') { line++; column = 0; }
            else if (++column >= 24) { line++; column = 0; }
            if (line < 4) continue;
            pages.Add(guidance.Substring(start, i + 1 - start));
            start = i + 1;
            column = line = 0;
        }
        if (start < guidance.Length) pages.Add(guidance.Substring(start));
        publishedAt = Time.realtimeSinceStartupAsDouble;
        Update();
    }

    private void Build(Transform head)
    {
        panel = new GameObject("Ours visitor guidance", typeof(RectTransform), typeof(Canvas), typeof(Image));
        panel.transform.SetParent(head, false);
        panel.transform.localPosition = new Vector3(0, -0.30f, 1.5f);
        panel.transform.localScale = Vector3.one * 0.0012f;
        var rect = (RectTransform)panel.transform;
        rect.sizeDelta = new Vector2(900, 320);
        panel.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
        panel.GetComponent<Image>().color = new Color(0.025f, 0.04f, 0.07f, 0.88f);
        var text = new GameObject("Plain text", typeof(RectTransform), typeof(Text));
        text.transform.SetParent(panel.transform, false);
        var textRect = (RectTransform)text.transform;
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(24, 20);
        textRect.offsetMax = new Vector2(-24, -20);
        font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "Microsoft YaHei UI", "Arial" }, 32);
        label = text.GetComponent<Text>();
        label.font = font;
        label.fontSize = 32;
        label.color = Color.white;
        label.supportRichText = false;
        label.raycastTarget = false;
        label.alignment = TextAnchor.UpperLeft;
        label.horizontalOverflow = HorizontalWrapMode.Wrap;
        label.verticalOverflow = VerticalWrapMode.Truncate;
        panel.GetComponent<Image>().raycastTarget = false;
    }

    private void Update()
    {
        if (label == null || pages.Count == 0) return;
        int page = (int)((Time.realtimeSinceStartupAsDouble - publishedAt) / 12) % pages.Count;
        label.text = target + (pages.Count > 1 ? "  (" + (page + 1) + "/" + pages.Count + ")" : "") +
            "\n\n" + pages[page];
    }

    public void Clear() { if (panel != null) panel.SetActive(false); }
    private void OnDisable() => Clear();
    private void OnDestroy()
    {
        if (panel != null) Destroy(panel);
        if (font != null) Destroy(font);
    }
}
