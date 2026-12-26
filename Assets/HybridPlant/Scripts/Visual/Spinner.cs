using UnityEngine;

namespace HybridPlant
{
    /// <summary>Simple rotation helper (radiator fans, HVAC fans...).</summary>
    public class Spinner : MonoBehaviour
    {
        public Vector3 axis = Vector3.up;
        public float degreesPerSecond = 360f;
        [HideInInspector] public float speedFactor = 1f;

        void Update()
        {
            transform.Rotate(axis, degreesPerSecond * speedFactor * Time.deltaTime, Space.Self);
        }
    }
}
