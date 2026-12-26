using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace HybridPlant
{
    /// <summary>
    /// Orbit / pan / zoom camera with smooth focus on units.
    ///  Right or Left drag: orbit   Middle drag / WASD: pan   Wheel: zoom
    ///  1..8: focus units   0: overview   T: auto-orbit tour   H: hide HUD (handled by PlantHUD)
    ///  Left click on a unit: focus it   Left click on a breaker: toggle it
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class OrbitCameraRig : MonoBehaviour
    {
        public Vector3 pivot = new Vector3(0f, 5f, 10f);
        public float distance = 300f;
        public float yaw = 200f;
        public float pitch = 30f;
        public float minDistance = 12f, maxDistance = 650f;
        public bool autoOrbit;
        public float autoOrbitSpeed = 4f;

        Vector3 _tPivot;
        float _tDist, _tYaw, _tPitch;
        readonly Dictionary<string, FocusPoint> _points = new Dictionary<string, FocusPoint>();
        Vector2 _pressPos;
        bool _pressed;
        bool _dragging;
        public string CurrentFocus { get; private set; } = "OVERVIEW";

        static readonly string[] HotKeys = { "SOLAR", "WIND", "GEN", "BESS", "SUB", "F1", "F2", "F3" };

        void Start()
        {
            foreach (var fp in FindObjectsByType<FocusPoint>(FindObjectsSortMode.None))
                if (!string.IsNullOrEmpty(fp.key)) _points[fp.key] = fp;
            _tPivot = pivot; _tDist = distance; _tYaw = yaw; _tPitch = pitch;
            if (PlantController.Instance != null) PlantController.Instance.CriticalAlarm += OnCritical;
        }

        void OnDestroy()
        {
            if (PlantController.Instance != null) PlantController.Instance.CriticalAlarm -= OnCritical;
        }

        void OnCritical(AlarmRecord a)
        {
            var pc = PlantController.Instance;
            if (pc != null && pc.autoFocusOnCritical) Focus(a.unit);
        }

        public IEnumerable<FocusPoint> FocusPoints => _points.Values;

        public void Focus(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (!_points.TryGetValue(key, out var fp))
            {
                if (key.StartsWith("WT") && _points.TryGetValue("WIND", out fp)) { }
                else if (!_points.TryGetValue("SUB", out fp)) return;
            }
            _tPivot = fp.transform.position;
            _tDist = fp.distance;
            _tPitch = fp.pitch;
            _tYaw = fp.yaw;
            autoOrbit = false;
            CurrentFocus = key;
        }

        public void Overview() => Focus("OVERVIEW");

        bool PointerOverUI()
        {
            return EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        }

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            HandleInput(dt);

            if (autoOrbit) _tYaw += autoOrbitSpeed * dt;
            float k = 1f - Mathf.Exp(-dt * 4f);
            pivot = Vector3.Lerp(pivot, _tPivot, k);
            distance = Mathf.Lerp(distance, _tDist, k);
            yaw = Mathf.LerpAngle(yaw, _tYaw, k);
            pitch = Mathf.Lerp(pitch, _tPitch, k);

            var rot = Quaternion.Euler(pitch, yaw, 0f);
            transform.position = pivot - rot * Vector3.forward * distance;
            transform.rotation = rot;
            if (transform.position.y < 2f) transform.position = new Vector3(transform.position.x, 2f, transform.position.z);
        }

        void HandleInput(float dt)
        {
#if ENABLE_INPUT_SYSTEM
            var mouse = Mouse.current;
            var kb = Keyboard.current;
            var sel = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            bool typing = sel != null && sel.GetComponent<UnityEngine.UI.InputField>() != null;
            if (kb != null && !typing)
            {
                for (int i = 0; i < HotKeys.Length; i++)
                {
                    var key = kb[(Key)((int)Key.Digit1 + i)];
                    if (key != null && key.wasPressedThisFrame) Focus(HotKeys[i]);
                }
                if (kb.digit0Key.wasPressedThisFrame) Overview();
                if (kb.tKey.wasPressedThisFrame) autoOrbit = !autoOrbit;

                Vector3 move = Vector3.zero;
                if (kb.wKey.isPressed) move += Vector3.forward;
                if (kb.sKey.isPressed) move += Vector3.back;
                if (kb.aKey.isPressed) move += Vector3.left;
                if (kb.dKey.isPressed) move += Vector3.right;
                if (move != Vector3.zero)
                {
                    var flat = Quaternion.Euler(0f, yaw, 0f);
                    _tPivot += flat * move * (_tDist * 0.8f) * dt;
                }
                if (kb.qKey.isPressed) _tYaw -= 60f * dt;
                if (kb.eKey.isPressed) _tYaw += 60f * dt;
            }

            if (mouse == null) return;
            bool overUI = PointerOverUI();
            Vector2 delta = mouse.delta.ReadValue();
            Vector2 pos = mouse.position.ReadValue();

            if (!overUI)
            {
                float scroll = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(scroll) > 0.01f)
                    _tDist = Mathf.Clamp(_tDist * (1f - Mathf.Sign(scroll) * 0.12f), minDistance, maxDistance);
            }

            if (mouse.leftButton.wasPressedThisFrame && !overUI) { _pressed = true; _dragging = false; _pressPos = pos; }
            if (_pressed && mouse.leftButton.isPressed && (pos - _pressPos).sqrMagnitude > 36f) _dragging = true;
            if (_pressed && mouse.leftButton.wasReleasedThisFrame)
            {
                if (!_dragging) ClickAt(pos);
                _pressed = false;
            }

            bool orbit = (mouse.rightButton.isPressed && !overUI) || (_pressed && _dragging && mouse.leftButton.isPressed);
            if (orbit)
            {
                _tYaw += delta.x * 0.2f;
                _tPitch = Mathf.Clamp(_tPitch - delta.y * 0.2f, 5f, 85f);
                autoOrbit = false;
            }
            if (mouse.middleButton.isPressed && !overUI)
            {
                var rot = Quaternion.Euler(0f, yaw, 0f);
                _tPivot -= rot * new Vector3(delta.x, 0f, delta.y) * (_tDist * 0.0025f);
            }
#endif
        }

        void ClickAt(Vector2 screenPos)
        {
            var cam = GetComponent<Camera>();
            var ray = cam.ScreenPointToRay(screenPos);
            if (!Physics.Raycast(ray, out var hit, 2000f)) return;
            var ct = hit.collider.GetComponentInParent<ClickTarget>();
            if (ct == null) return;
            var pc = PlantController.Instance;
            if (!string.IsNullOrEmpty(ct.breakerId) && pc != null) pc.ToggleBreaker(ct.breakerId);
            else Focus(ct.focusKey);
        }
    }
}
