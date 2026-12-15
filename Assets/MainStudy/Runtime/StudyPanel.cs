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

        // Only arithmetic uses this layout. The answer targets stay in the same places in both conditions.
        internal sealed class ArithmeticView
        {
            private static readonly Color Green = new Color32(89, 239, 144, 255);
            private static readonly Color Red = new Color32(255, 102, 108, 255);
            private static readonly Color Amber = new Color32(255, 184, 80, 255);
            private const float Inner = Width - 2 * Margin;
            private readonly StudyPanel panel;
            private readonly Text score, clock, message;
            private readonly Image bar;
            private readonly Image[] choices;
            private readonly bool high;
            private int lastTenth = -1;

            internal ArithmeticView(StudyPanel panel, bool high, int number, string problem, string[] answers,
                Action<int> choose, int correct, int wrong, int timeouts)
            {
                this.panel = panel;
                this.high = high;
                RectTransform host = panel.content;
                if (high)
                {
                    panel.Label(host, $"第 {number} 题", Margin, 23, Inner, 49, 23, Muted, TextAnchor.MiddleRight);
                    Rect("Live score", host, Margin, 104, Inner, 61, typeof(Image)).GetComponent<Image>().color = ButtonNormal;
                    score = panel.Label(host, "", Margin, 104, Inner, 61, 25, Ink, TextAnchor.MiddleCenter);
                    SetScore(correct, wrong, timeouts);
                    clock = panel.Label(host, "", Margin, 177, Inner, 90, 56, Ink, TextAnchor.MiddleCenter);
                    Rect("Time track", host, Margin, 279, Inner, 18, typeof(Image)).GetComponent<Image>().color = ButtonNormal;
                    bar = Rect("Time remaining", host, Margin, 279, Inner, 18, typeof(Image)).GetComponent<Image>();
                }
                else
                {
                    panel.Label(host, "按自己的节奏作答", Margin, 173, Inner, 64, 29, Ink, TextAnchor.MiddleCenter);
                    panel.Label(host, "每题不限时，不要求完成题数", Margin, 234, Inner, 48, 22, Muted, TextAnchor.MiddleCenter);
                }

                panel.Label(host, problem, Margin, 322, Inner, 89, 42, Ink, TextAnchor.MiddleCenter);
                choices = new Image[answers.Length];
                const float gap = 10;
                float width = (Inner - gap * (answers.Length - 1)) / answers.Length;
                for (int i = 0; i < answers.Length; i++)
                {
                    int index = i;
                    panel.AddButton(answers[i], Margin + i * (width + gap), 440, width, 76, 32,
                        () => choose(index), false, true);
                    choices[i] = panel.hotspots[^1].Background;
                }
                message = panel.Label(host, "", Margin, 535, Inner, 75, 32, Ink, TextAnchor.MiddleCenter);
                panel.top = 611;
            }

            private void SetScore(int correct, int wrong, int timeouts)
            {
                score.text = $"答对 {correct}　　答错 {wrong}　　超时 {timeouts}";
            }

            internal void Tick(double remaining, double limit)
            {
                if (!high) return;
                int tenth = Math.Max(0, (int)Math.Ceiling(remaining * 10));
                if (tenth != lastTenth)
                {
                    lastTenth = tenth;
                    clock.text = FormattableString.Invariant($"剩余 {tenth / 10d:0.0} 秒");
                    bar.color = clock.color = tenth <= 20 ? Red : tenth <= 40 ? Amber : new Color32(121, 211, 255, 255);
                }
                bar.rectTransform.sizeDelta = new Vector2(Inner * Mathf.Clamp01((float)(remaining / limit)), 18);
            }

            internal void Confirm(int? selection, bool correct, int hits, int misses, int timeouts)
            {
                // Lock input during the brief acknowledgement. Hover must not repaint the selected answer.
                panel.hotspots.Clear();
                foreach (Image choice in choices) choice.color = ButtonNormal;
                if (!high)
                {
                    if (selection.HasValue) choices[selection.Value].color = new Color32(67, 93, 115, 255);
                    message.color = Ink;
                    message.text = "已提交";
                    return;
                }
                SetScore(hits, misses, timeouts);
                if (!selection.HasValue)
                {
                    clock.text = "时间到";
                    bar.rectTransform.sizeDelta = new Vector2(0, 18);
                    clock.color = message.color = Amber;
                    message.text = "超时";
                    return;
                }
                bar.color = clock.color = Muted;
                choices[selection.Value].color = correct
                    ? new Color32(12, 125, 63, 255) : new Color32(189, 41, 51, 255);
                message.color = correct ? Green : Red;
                message.text = correct ? "答对" : "答错";
            }
        }

        internal void Button(string label, Action choose, bool enabled = true)
        {
            AddButton(label, Margin, top, Width - 2 * Margin, 47, 23, choose, false, enabled);
            top += 56;
        }

        private static readonly Color32[] ConditionColors =
        {
            new Color32(99, 227, 165, 255), new Color32(126, 196, 255, 255),
            new Color32(255, 143, 143, 255), new Color32(255, 190, 106, 255)
        };

        internal void BalanceTable(InFlow.MainStudy.MainStudyBalance balance, int selected, Action<int> select)
        {
            const int w = 558, rowHeight = 47;
            string[] conditions = { "A  低压下行", "B  低压上行", "C  高压下行", "D  高压上行" };
            for (int col = 0; col < 4; col++)
                Label(content, conditions[col], Margin + col * w / 4f, top, w / 4f, 35, 19,
                    ConditionColors[col], TextAnchor.MiddleCenter);
            top += 40;
            Label(content, "顺序", Margin, top, 52, 30, 17, Muted, TextAnchor.MiddleCenter);
            for (int col = 0; col < 4; col++)
                Label(content, $"第{col + 1}轮", Margin + 55 + col * 62, top, 62, 30, 16, Muted, TextAnchor.MiddleCenter);
            string[] headings = { "目标", "已完成", "剩余" };
            for (int i = 0; i < headings.Length; i++)
                Label(content, headings[i], Margin + 303 + i * 85, top, 85, 30, 17, Muted, TextAnchor.MiddleCenter);
            top += 33;
            for (int i = 0; i < balance.Available.Length; i++)
            {
                int seq = i + 1;
                bool canSelect = select != null && balance.Available[i] > 0;
                RectTransform row = Rect("Sequence " + seq, content, Margin, top, w, rowHeight, typeof(Image));
                var bg = row.GetComponent<Image>();
                bg.color = selected == seq ? ButtonSelected : canSelect ? ButtonNormal : new Color32(29, 45, 53, 255);
                Label(row, "S" + seq, 0, 0, 52, rowHeight, 21, Ink, TextAnchor.MiddleCenter);
                for (int j = 0; j < 4; j++)
                {
                    int key = InFlow.MainStudy.MainStudyAssignment.ConditionIndex(seq, j + 1);
                    var tag = Rect("Condition", row, 70 + j * 62, 8, 31, 31, typeof(Image));
                    tag.GetComponent<Image>().color = ConditionColors[key];
                    Label(tag, ((char)('A' + key)).ToString(), 0, 0, 31, 31, 20, Surface, TextAnchor.MiddleCenter);
                }
                int target = InFlow.MainStudy.MainStudyBalance.PerSequence;
                int[] counts = { target, balance.Completed[i], balance.Available[i] };
                for (int j = 0; j < counts.Length; j++)
                    Label(row, counts[j].ToString(), 303 + j * 85, 0, 85, rowHeight, 22,
                        j == 2 && counts[j] > 0 ? Accent : j == 0 ? Muted : Ink, TextAnchor.MiddleCenter);
                if (canSelect) hotspots.Add(new Hotspot(bg, bg.color, () => select(seq)));
                top += rowHeight + 5;
            }
        }

        internal void RandomSequence(bool selected, Action choose)
        {
            AddButton("按剩余名额随机分配", Margin, top, Width - 2 * Margin, 43, 21, choose, selected, true);
            top += 49;
        }

        internal void SectionRow(int number, string name, string duration, string action, bool done, Action choose)
        {
            const float w = Width - 2 * Margin;
            bool active = choose != null;
            Color bg = active ? ButtonSelected : new Color32(29, 45, 53, 255);
            Color ink = active ? Ink : done ? Accent : Muted;
            RectTransform row = Rect("Section " + number, content, Margin, top, w, 50, typeof(Image));
            Image surface = row.GetComponent<Image>();
            surface.color = bg;
            Label(row, number.ToString("00"), 14, 0, 42, 50, 21, ink, TextAnchor.MiddleLeft);
            Label(row, name, 68, 0, 125, 50, 23, ink, TextAnchor.MiddleLeft);
            Label(row, duration, 195, 0, 187, 50, 19, active ? Ink : Muted, TextAnchor.MiddleLeft);
            Label(row, action, w - 173, 0, 157, 50, 22, ink, TextAnchor.MiddleRight);
            if (active) hotspots.Add(new Hotspot(surface, new Color32(34, 139, 120, 255), choose));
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
