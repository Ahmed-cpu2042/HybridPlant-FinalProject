using UnityEngine;

namespace HybridPlant
{
    /// <summary>Clickable object in the 3D scene: focus a unit or toggle a breaker.</summary>
    public class ClickTarget : MonoBehaviour
    {
        public string focusKey;
        public string breakerId;
    }
}
