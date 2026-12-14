using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace InFlow.RouteStudy
{
    internal sealed class StudyPanel
    {
        private const float Width = 610;
        private const float Height = 690;
        private const float Margin = 26;
        private const float PointingDistance = 3f;
        private static readonly Color Ink = new Color32(235, 246, 246, 255);
        private static readonly Color Muted = new Color32(164, 192, 198, 255);
        private static readonly Color Accent = new Color32(100, 233, 199, 255);
        private static readonly Color Surface = new Color32(20, 35, 45, 255);
        private static readonly Color ButtonNormal = new Color32(40, 61, 72, 255);
        private static readonly Color ButtonSelected = new Color32(27, 116, 99, 255);
        private static readonly Color ButtonHover = new Color32(49, 108, 108, 255);
        private readonly RectTransform root;
        private readonly Font font;
        private readonly List<Hotspot> hotspots = new List<Hotspot>();
        private RectTransform content;
        private float top;

        internal StudyPanel(Transform parent, Camera camera)
        {
            root = (RectTransform)new GameObject("Study interface", typeof(RectTransform), typeof(Canvas), typeof(Image)).transform;
            root.SetParent(parent, false);
            root.sizeDelta = new Vector2(Width, Height);
            root.localScale = Vector3.one * .00105f;
            var canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = camera;
            root.GetComponent<Image>().color = Surface;
            font = Resources.Load<Font>("InFlow/CJK") ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        }

        internal void Clear()
        {
            if (content != null)
            {
                content.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(content.gameObject);
            }
            content = Rect("Controls", root, 0, 0, Width, Height);
            hotspots.Clear();
            top = 23;
        }

        internal bool Visible => root.gameObject.activeSelf;
        internal void SetVisible(bool visible) => root.gameObject.SetActive(visible);

        internal void SamIcons(string axis)
        {
            const float gap = 6;
            float cellWidth = (Width - 2 * Margin - gap * 8) / 9;
            for (int i = 0; i < 5; i++)
            {
                var icon = Rect("SAM " + axis + (i + 1), content, Margin + 2 * i * (cellWidth + gap), top,
                    cellWidth, 68, typeof(RawImage)).GetComponent<RawImage>();
                icon.texture = Resources.Load<Texture2D>("SAM/" + axis + (i + 1));
                icon.raycastTarget = false;
            }
            top += 76;
        }

        internal void Title(string value)
        {
            Label(content, value, Margin, top, Width - 2 * Margin, 49, 35, Ink, TextAnchor.MiddleLeft);
            top += 56;
            Rect("Separator", content, Margin, top, Width - 2 * Margin, 2, typeof(Image)).GetComponent<Image>().color = Accent;
            top += 14;
        }

        internal Text Text(string value, float height)
        {
            Text label = Label(content, value ?? "", Margin, top, Width - 2 * Margin, height, 24, Ink, TextAnchor.MiddleLeft);
            top += height;
            return label;
        }

        internal void Countdown(int seconds)
        {
            Label(content, seconds.ToString(), Margin, top + 25, Width - 2 * Margin, 150, 100, Accent,
                TextAnchor.MiddleCenter);
            top += 175;
        }

        internal void Button(string label, Action choose, bool enabled = true)
        {
            AddButton(label, Margin, top, Width - 2 * Margin, 47, 23, choose, false, enabled);
            top += 56;
        }

        internal void Options(string[] labels, int selected, Action<int> choose, bool enabled = true)
        {
            const float gap = 6;
            float width = (Width - 2 * Margin - gap * (labels.Length - 1)) / labels.Length;
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                int size = labels.Length is 4 or 5 ? 18 : 21;
                AddButton(labels[i], Margin + (width + gap) * i, top, width, 44, size, () => choose(index), i == selected, enabled);
            }
            top += 50;
        }

        internal void PressureScale(int? value, Action<int> choose)
        {
            float width = Width - 2 * Margin;
            var track = Rect("Pressure scale", content, Margin, top, width, 42, typeof(Image)).GetComponent<Image>();
            track.color = ButtonNormal;
            Rect("Scale line", track.rectTransform, 0, 19, width, 4, typeof(Image)).GetComponent<Image>().color = Muted;
            if (value.HasValue)
            {
                float x = Mathf.Clamp(value.Value / 100f * width - 6, 0, width - 12);
                Rect("Scale thumb", track.rectTransform, x, 5, 12, 32, typeof(Image)).GetComponent<Image>().color = Accent;
            }
            hotspots.Add(new Hotspot(track, ButtonNormal, null, x => choose(Mathf.RoundToInt(Mathf.Clamp01(x / width) * 100))));
            top += 50;
        }

        internal void Hint(string value) => Label(content, value, Margin, Height - 50, Width - 2 * Margin, 30, 18, Muted, TextAnchor.MiddleLeft);

        internal Hit Trace(Ray ray)
        {
            var plane = new Plane(root.forward, root.position);
            if (!root.gameObject.activeInHierarchy || !plane.Raycast(ray, out float distance) || distance > PointingDistance)
                return new Hit(ray.GetPoint(PointingDistance));

            Vector3 point = ray.GetPoint(distance);
            if (!root.rect.Contains(root.InverseTransformPoint(point))) return new Hit(ray.GetPoint(PointingDistance));
            foreach (Hotspot hotspot in hotspots)
            {
                RectTransform button = hotspot.Background.rectTransform;
                Vector3 local = button.InverseTransformPoint(point);
                if (!button.rect.Contains(local)) continue;
                Action choose = hotspot.SelectAt == null ? hotspot.Choose : () => hotspot.SelectAt(local.x);
                return new Hit(point, hotspot.Background, choose);
            }
            return new Hit(point);
        }

        internal void Point(Hit right, bool rightSelect, Hit left = default, bool leftSelect = false)
        {
            foreach (Hotspot hotspot in hotspots)
            {
                bool over = hotspot.Background == right.Button || hotspot.Background == left.Button;
                hotspot.Background.color = over ? ButtonHover : hotspot.RestingColor;
            }
            Action action = rightSelect ? right.Choose : null;
            if (action == null && leftSelect) action = left.Choose;
            action?.Invoke();
        }

        internal readonly struct Hit
        {
            internal readonly Vector3 End;
            internal readonly Image Button;
            internal readonly Action Choose;

            internal Hit(Vector3 end, Image button = null, Action choose = null)
            {
                End = end;
                Button = button;
                Choose = choose;
            }
        }

        private void AddButton(string label, float x, float y, float width, float height, int size, Action choose, bool selected, bool enabled)
        {
            var rect = Rect(label, content, x, y, width, height, typeof(Image));
            Image background = rect.GetComponent<Image>();
            Color resting = !enabled ? new Color32(29, 45, 53, 255) : selected ? ButtonSelected : ButtonNormal;
            background.color = resting;
            Label(rect, label, 3, 0, width - 6, height, size, enabled ? Ink : Muted, TextAnchor.MiddleCenter);
            if (enabled) hotspots.Add(new Hotspot(background, resting, choose));
        }

        private Text Label(Transform parent, string value, float x, float y, float width, float height, int size, Color color, TextAnchor alignment)
        {
            Text text = Rect("Text", parent, x, y, width, height, typeof(Text)).GetComponent<Text>();
            text.font = font;
            text.fontSize = size;
            text.color = color;
            text.alignment = alignment;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.text = value;
            text.raycastTarget = false;
            return text;
        }

        private static RectTransform Rect(string name, Transform parent, float x, float y, float width, float height, params Type[] components)
        {
            var node = new GameObject(name, typeof(RectTransform));
            foreach (Type component in components) node.AddComponent(component);
            var rect = (RectTransform)node.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
            rect.sizeDelta = new Vector2(width, height);
            rect.anchoredPosition = new Vector2(x, -y);
            return rect;
        }

        private readonly struct Hotspot
        {
            internal readonly Image Background;
            internal readonly Color RestingColor;
            internal readonly Action Choose;
            internal readonly Action<float> SelectAt;

            internal Hotspot(Image background, Color restingColor, Action choose, Action<float> selectAt = null)
            {
                Background = background;
                RestingColor = restingColor;
                Choose = choose;
                SelectAt = selectAt;
            }
        }
    }
}
