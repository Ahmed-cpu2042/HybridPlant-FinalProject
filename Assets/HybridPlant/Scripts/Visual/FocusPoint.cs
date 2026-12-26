using UnityEngine;

namespace HybridPlant
{
    /// <summary>Camera focus target (unit key such as SOLAR, WT-1, GEN, BESS, SUB, F1...).</summary>
    public class FocusPoint : MonoBehaviour
    {
        public string key;
        public string displayName;
        public float distance = 60f;
        public float pitch = 25f;
        public float yaw = 200f;
    }
}
