using UnityEngine;
using UnityEngine.UI;

namespace HybridPlant
{
    /// <summary>Floating SCADA tag above a unit (billboard, live values, status color).</summary>
    public class WorldLabel : MonoBehaviour
    {
        public static bool ShowAll = true;   // toggled with the L key (PlantHUD)

        public string key;
        public float baseScale = 0.045f;
        public float referenceDistance = 120f;

        Text _title, _body;
        Image _bg, _bar;
        Transform _canvasT;
        float _refresh;
        Camera _cam;

        void Start()
        {
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var go = new GameObject("Label", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
            go.transform.SetParent(transform, false);
            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = 5;
            go.GetComponent<CanvasScaler>().dynamicPixelsPerUnit = 4f;
            var rt = (RectTransform)go.transform;
            rt.sizeDelta = new Vector2(340f, 96f);
            _canvasT = go.transform;

            _bg = NewImage(go.transform, "Bg", new Color(0.04f, 0.07f, 0.11f, 0.82f));
            Stretch(_bg.rectTransform, 0, 0, 0, 0);
            _bar = NewImage(go.transform, "Bar", Palette.Ok);
            var br = _bar.rectTransform;
            br.anchorMin = new Vector2(0, 0); br.anchorMax = new Vector2(0, 1);
            br.pivot = new Vector2(0, 0.5f);
            br.sizeDelta = new Vector2(8f, 0f);
            br.anchoredPosition = Vector2.zero;

            _title = NewText(go.transform, "Title", font, 22, FontStyle.Bold, new Color(0.85f, 0.93f, 1f));
            Stretch(_title.rectTransform, 18, 8, 8, 58);
            _title.text = PlantText.Title(key);
            _body = NewText(go.transform, "Body", font, 19, FontStyle.Normal, Color.white);
            Stretch(_body.rectTransform, 18, 8, 34, 6);
        }

        static Image NewImage(Transform parent, string name, Color c)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.color = c;
            img.raycastTarget = false;
            return img;
        }

        static Text NewText(Transform parent, string name, Font font, int size, FontStyle style, Color c)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var t = go.GetComponent<Text>();
            t.font = font;
            t.fontSize = size;
            t.fontStyle = style;
            t.color = c;
            t.alignment = TextAnchor.UpperLeft;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            t.supportRichText = true;
            return t;
        }

        static void Stretch(RectTransform rt, float left, float right, float top, float bottom)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(-right, -top);
        }

        void LateUpdate()
        {
            if (_canvasT == null) return;
            if (_canvasT.gameObject.activeSelf != ShowAll) _canvasT.gameObject.SetActive(ShowAll);
            if (!ShowAll) return;
            if (_cam == null) _cam = Camera.main;
            if (_cam == null) return;
            _canvasT.rotation = _cam.transform.rotation;
            float d = Vector3.Distance(_cam.transform.position, _canvasT.position);
            _canvasT.localScale = Vector3.one * baseScale * Mathf.Clamp(d / referenceDistance, 0.35f, 3f);

            _refresh -= Time.unscaledDeltaTime;
            if (_refresh > 0f) return;
            _refresh = 0.25f;
            var pc = PlantController.Instance;
            if (pc == null || pc.State == null) return;
            _body.text = PlantText.Short(key, pc.State);
            int st = PlantText.Status(key, pc.State);
            Color c = Palette.ForStatus(st);
            if (st == 2) c *= MatUtil.Blink(2f) > 0.5f ? 1f : 0.5f;
            _bar.color = c;
        }
    }
}
