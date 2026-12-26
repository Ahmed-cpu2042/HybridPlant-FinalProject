using UnityEngine;

namespace HybridPlant
{
    /// <summary>Circuit breaker indicator: green = closed, red = open, blinking red = tripped by protection.</summary>
    public class BreakerLamp : MonoBehaviour
    {
        public string breakerId;
        public Renderer lamp;
        public Transform handle; // rotates when open

        void Update()
        {
            var pc = PlantController.Instance;
            if (pc == null || pc.State == null || lamp == null) return;
            var b = pc.State.Breaker(breakerId);
            if (b == null) return;
            if (b.closed) MatUtil.SetLamp(lamp, Palette.Ok, 2f);
            else if (b.tripped) MatUtil.SetLamp(lamp, Palette.Crit, 3.5f * MatUtil.Blink(2.5f));
            else MatUtil.SetLamp(lamp, Palette.Crit, 1.6f);
            if (handle != null)
                handle.localRotation = Quaternion.Slerp(handle.localRotation, Quaternion.Euler(b.closed ? 0f : 60f, 0f, 0f), 1f - Mathf.Exp(-Time.unscaledDeltaTime * 8f));
        }
    }
}
