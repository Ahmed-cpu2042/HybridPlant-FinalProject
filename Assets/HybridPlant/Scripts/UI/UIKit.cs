using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace HybridPlant.UI
{
    /// <summary>Tiny helper to build uGUI from code (legacy Text, no TMP essentials needed).</summary>
    public static class UIKit
    {
        static Font _font;
        public static Font Font => _font != null ? _font : (_font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"));

        public static readonly Color PanelBg = new Color(0.03f, 0.055f, 0.09f, 0.95f);
        public static readonly Color CardBg = new Color(0.07f, 0.11f, 0.17f, 0.95f);
        public static readonly Color ButtonBg = new Color(0.12f, 0.19f, 0.28f, 1f);
        public static readonly Color ButtonSel = new Color(0.10f, 0.45f, 0.62f, 1f);
        public static readonly Color Accent = new Color(0.25f, 0.80f, 1f, 1f);
        public static readonly Color TextDim = new Color(0.62f, 0.71f, 0.80f, 1f);
        public static readonly Color Danger = new Color(0.55f, 0.12f, 0.12f, 1f);

        public static RectTransform Rect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        public static Image Panel(Transform parent, string name, Color c)
        {
            var rt = Rect(name, parent);
            var img = rt.gameObject.AddComponent<Image>();
            img.color = c;
            return img;
        }

        public static Text Label(Transform parent, string text, int size, Color c, TextAnchor anchor = TextAnchor.MiddleLeft, FontStyle style = FontStyle.Normal)
        {
            var rt = Rect("Text", parent);
            var t = rt.gameObject.AddComponent<Text>();
            t.font = Font;
            t.text = text;
            t.fontSize = size;
            t.color = c;
            t.alignment = anchor;
            t.fontStyle = style;
            t.supportRichText = true;
            t.raycastTarget = false;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            return t;
        }

        public static Button Button(Transform parent, string label, UnityAction onClick, int fontSize = 14, float height = 30f, Color? bg = null)
        {
            var img = Panel(parent, "Btn " + label, bg ?? ButtonBg);
            var btn = img.gameObject.AddComponent<Button>();
            btn.targetGraphic = img;
            var cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(0.78f, 0.9f, 1f, 1f);
            cb.pressedColor = new Color(0.55f, 0.65f, 0.75f, 1f);
            cb.selectedColor = Color.white;
            cb.fadeDuration = 0.06f;
            btn.colors = cb;
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
            if (onClick != null) btn.onClick.AddListener(onClick);
            var t = Label(img.transform, label, fontSize, Color.white, TextAnchor.MiddleCenter);
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            Stretch(t.rectTransform, 4, 4, 2, 2);
            LE(img.gameObject, prefH: height, flexW: 1);
            return btn;
        }

        public static void SetButton(Button b, bool selected, Color? selColor = null)
        {
            if (b == null) return;
            ((Image)b.targetGraphic).color = selected ? (selColor ?? ButtonSel) : ButtonBg;
        }

        public static void SetButtonText(Button b, string text)
        {
            var t = b.GetComponentInChildren<Text>();
            if (t != null) t.text = text;
        }

        public static Slider Slider(Transform parent, float min, float max, float value, bool whole, UnityAction<float> onChange)
        {
            var root = Rect("Slider", parent);
            LE(root.gameObject, prefH: 24, flexW: 1);
            var bg = Panel(root, "Background", new Color(0.12f, 0.17f, 0.24f, 1f));
            bg.rectTransform.anchorMin = new Vector2(0, 0.38f);
            bg.rectTransform.anchorMax = new Vector2(1, 0.62f);
            bg.rectTransform.offsetMin = bg.rectTransform.offsetMax = Vector2.zero;

            var fillArea = Rect("Fill Area", root);
            fillArea.anchorMin = new Vector2(0, 0.38f);
            fillArea.anchorMax = new Vector2(1, 0.62f);
            fillArea.offsetMin = new Vector2(6, 0);
            fillArea.offsetMax = new Vector2(-6, 0);
            var fill = Panel(fillArea, "Fill", Accent);
            fill.rectTransform.offsetMin = fill.rectTransform.offsetMax = Vector2.zero;

            var handleArea = Rect("Handle Slide Area", root);
            Stretch(handleArea, 8, 8, 0, 0);
            var handle = Panel(handleArea, "Handle", Color.white);
            handle.rectTransform.sizeDelta = new Vector2(14, 0);

            var s = root.gameObject.AddComponent<Slider>();
            s.fillRect = fill.rectTransform;
            s.handleRect = handle.rectTransform;
            s.targetGraphic = handle;
            s.direction = UnityEngine.UI.Slider.Direction.LeftToRight;
            s.minValue = min;
            s.maxValue = max;
            s.wholeNumbers = whole;
            s.value = value;
            s.navigation = new Navigation { mode = Navigation.Mode.None };
            if (onChange != null) s.onValueChanged.AddListener(onChange);
            return s;
        }

        public static InputField Input(Transform parent, string value, float prefWidth = -1f)
        {
            var img = Panel(parent, "Input", new Color(0.02f, 0.04f, 0.07f, 1f));
            LE(img.gameObject, prefH: 28, prefW: prefWidth, flexW: prefWidth < 0 ? 1 : -1);
            var text = Label(img.transform, "", 14, Color.white);
            text.supportRichText = false;
            Stretch(text.rectTransform, 8, 8, 2, 2);
            var ph = Label(img.transform, "...", 14, TextDim);
            ph.fontStyle = FontStyle.Italic;
            Stretch(ph.rectTransform, 8, 8, 2, 2);
            var input = img.gameObject.AddComponent<InputField>();
            input.textComponent = text;
            input.placeholder = ph;
            input.targetGraphic = img;
            input.text = value;
            return input;
        }

        public static void Stretch(RectTransform rt, float left, float right, float top, float bottom)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(-right, -top);
        }

        public static void Place(RectTransform rt, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
        }

        public static VerticalLayoutGroup VLayout(GameObject go, float spacing, int pad = 0)
        {
            var v = go.AddComponent<VerticalLayoutGroup>();
            v.spacing = spacing;
            v.padding = new RectOffset(pad, pad, pad, pad);
            v.childControlHeight = true;
            v.childControlWidth = true;
            v.childForceExpandHeight = false;
            v.childForceExpandWidth = true;
            return v;
        }

        public static HorizontalLayoutGroup HLayout(GameObject go, float spacing, int pad = 0)
        {
            var h = go.AddComponent<HorizontalLayoutGroup>();
            h.spacing = spacing;
            h.padding = new RectOffset(pad, pad, pad, pad);
            h.childControlHeight = true;
            h.childControlWidth = true;
            h.childForceExpandHeight = true;
            h.childForceExpandWidth = false;
            h.childAlignment = TextAnchor.MiddleLeft;
            return h;
        }

        public static LayoutElement LE(GameObject go, float prefH = -1, float prefW = -1, float flexW = -1, float flexH = -1, float minH = -1)
        {
            var le = go.GetComponent<LayoutElement>();
            if (le == null) le = go.AddComponent<LayoutElement>();
            le.preferredHeight = prefH;
            le.preferredWidth = prefW;
            le.flexibleWidth = flexW;
            le.flexibleHeight = flexH;
            le.minHeight = minH;
            return le;
        }

        /// <summary>A row: [caption][children...]</summary>
        public static RectTransform Row(Transform parent, string caption, float height = 30f, float captionWidth = 78f)
        {
            var row = Rect("Row " + caption, parent);
            HLayout(row.gameObject, 4);
            LE(row.gameObject, prefH: height, flexH: 0); // flexH 0: never stretch into leftover space
            if (!string.IsNullOrEmpty(caption))
            {
                var t = Label(row, caption, 13, TextDim);
                LE(t.gameObject, prefW: captionWidth);
            }
            return row;
        }

        public static Text Header(Transform parent, string text)
        {
            var t = Label(parent, text, 14, Accent, TextAnchor.LowerLeft, FontStyle.Bold);
            LE(t.gameObject, prefH: 24);
            return t;
        }
    }
}
